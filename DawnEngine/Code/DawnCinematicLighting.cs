using System;
using System.Linq;
using Sandbox;

namespace DawnEngine;

[Title( "Cinematic Lighting" )]
public sealed class DawnCinematicLighting : Component
{
	[Property, Hide] public DawnDistrictStreamer District { get; set; }
	[Property, Hide] public string SequenceId { get; set; }
	[Property, Description( "Time in seconds within the original sequence in the editor viewport." )]
	public float PreviewTime { get; set; }

	private DawnCinematicSequence _sequence;
	private SceneLight[] _lights;
	private float _startedAt;
	private float _lastSample = float.NaN;

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || Application.IsDedicatedServer )
			return;
		if ( _sequence is null )
		{
			if ( !Resolve( District?.Layout ) )
				return;
			_startedAt = Time.Now;
		}

		float elapsed = Time.Now - _startedAt;
		if ( elapsed >= _sequence.Duration )
			GameObject.Enabled = false;
		else
			Apply( elapsed );
	}

	internal void UpdatePreview( DawnStaticDistrict layout )
	{
		if ( !Active )
		{
			Clear();
			return;
		}
		if ( Resolve( layout ) )
			Apply( Math.Clamp( float.IsFinite( PreviewTime ) ? PreviewTime : 0f, 0f, _sequence.Duration ) );
	}

	private bool Resolve( DawnStaticDistrict layout )
	{
		if ( _sequence is null && layout?.Cinematics.FirstOrDefault( sequence => sequence.Id == SequenceId ) is { } source )
		{
			_sequence = source;
			_lights = new SceneLight[source.Lights.Length];
		}
		return _sequence is not null;
	}

	private void Apply( float time )
	{
		if ( _lastSample == time )
			return;
		_lastSample = time;
		for ( int i = 0; i < _lights.Length; i++ )
		{
			var source = _sequence.Lights[i];
			float power = source.PowerAt( time );
			bool visible = power > 0f && source.VisibleAt( time );
			var light = _lights[i];
			if ( visible )
			{
				if ( light is null )
				{
					_lights[i] = light = DawnSceneLights.Create( Scene.SceneWorld, source.Placement );
					light.ShadowsEnabled = source.Placement.Shadows;
				}
				var color = DawnSceneLights.LightColor( source.Placement, power );
				if ( light.LightColor != color )
					light.LightColor = color;
			}
			if ( light is not null && light.RenderingEnabled != visible )
				light.RenderingEnabled = visible;
		}
	}

	protected override void OnDisabled() => Clear();
	protected override void OnDestroy() => Clear();

	internal void Clear()
	{
		if ( _lights is not null && Scene.IsValid() )
			foreach ( var light in _lights )
				light?.Delete();
		_lights = null;
		_sequence = null;
		_lastSample = float.NaN;
	}
}
