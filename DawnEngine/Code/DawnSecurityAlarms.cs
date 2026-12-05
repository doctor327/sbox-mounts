using System;
using System.Collections.Generic;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnSecurityAlarms( Scene scene, IReadOnlyDictionary<string, List<Numerics.Vector3>> fixtures ) : IDisposable
{
	private const float HoldSeconds = 30f;
	private const float FixtureRange = 24f * DawnModelLoader.UnitsPerMeter;
	private const float LightRadius = 140f;
	private const int MaxLights = 4;
	private static readonly Color AlarmColor = new( 1f, 0.025f, 0.01f );
	private readonly Dictionary<string, Alarm> _active = new( StringComparer.Ordinal );
	private readonly HashSet<string> _disabled = new( StringComparer.Ordinal );
	private readonly List<string> _expired = new();
	private SoundEvent _siren;

	public bool IsActive( string group ) => group is not null && _active.TryGetValue( group, out var alarm ) && Time.Now < alarm.Until;
	public bool IsDisabled( string group ) => _disabled.Contains( group );

	public void SetDisabled( string group, bool disabled )
	{
		if ( !disabled )
		{
			_disabled.Remove( group );
			return;
		}
		_disabled.Add( group );
		if ( _active.Remove( group, out var alarm ) )
			alarm.Stop();
	}

	private sealed class Alarm( Vector3 position )
	{
		public Vector3 Position { get; } = position;
		public float Until { get; set; }
		public SoundHandle Sound { get; set; }
		public List<ScenePointLight> Lights { get; } = new();

		public void Stop()
		{
			Sound?.Stop();
			foreach ( var light in Lights )
				light.Delete();
		}
	}

	public void Raise( string group, Vector3 source )
	{
		if ( IsDisabled( group ) )
			return;
		if ( !_active.TryGetValue( group, out var alarm ) )
		{
			_active.Add( group, alarm = Create( group, source ) );
			Log.Info( "DXMD security alarm activated." );
		}
		alarm.Until = Time.Now + HoldSeconds;
	}

	public void Update()
	{
		_expired.Clear();
		foreach ( var (group, alarm) in _active )
		{
			if ( Time.Now >= alarm.Until )
			{
				alarm.Stop();
				_expired.Add( group );
				continue;
			}
			if ( _siren is not null && alarm.Sound?.IsPlaying != true )
				alarm.Sound = Sound.Play( _siren, alarm.Position );
			var flash = Time.Now % 1f < 0.45f ? AlarmColor : Color.Black;
			foreach ( var light in alarm.Lights )
				light.LightColor = flash;
		}
		foreach ( var group in _expired )
			_active.Remove( group );
	}

	private Alarm Create( string group, Vector3 source )
	{
		if ( Application.IsDedicatedServer )
			return new( source );

		var positions = new List<Vector3>();
		if ( fixtures.TryGetValue( group, out var entries ) )
			foreach ( var entry in entries )
			{
				var position = new Vector3( entry.X, entry.Y, entry.Z ) * DawnModelLoader.UnitsPerMeter;
				if ( (position - source).LengthSquared <= FixtureRange * FixtureRange )
					positions.Add( position );
			}
		positions.Sort( ( a, b ) => (a - source).LengthSquared.CompareTo( (b - source).LengthSquared ) );
		var alarm = new Alarm( positions.Count > 0 ? positions[0] : source );
		if ( positions.Count == 0 )
			alarm.Lights.Add( new( scene.SceneWorld, source, 48f, AlarmColor ) { ShadowsEnabled = false } );
		for ( int i = 0; i < Math.Min( MaxLights, positions.Count ); ++i )
			alarm.Lights.Add( new( scene.SceneWorld, positions[i], LightRadius, AlarmColor ) { ShadowsEnabled = false } );

		if ( _siren is null )
		{
			var bank = FormattableString.Invariant( $"archive/{DawnSecurityCamera.AlarmBank:x16}.pc_fsb" );
			var path = "mount://dxmd/" + DawnSoundLoader.GetMountPath( bank, 0, "alarm_light_a" );
			if ( SoundFile.Load( path ) is { IsValid: true } sample )
				_siren = new SoundEvent
				{
					Sounds = [sample],
					Volume = 0.75f,
					DistanceAttenuation = true,
					MinDistance = 90f,
					Distance = 1000f
				};
		}
		return alarm;
	}

	public void Dispose()
	{
		foreach ( var alarm in _active.Values )
			alarm.Stop();
		_active.Clear();
		_disabled.Clear();
	}
}
