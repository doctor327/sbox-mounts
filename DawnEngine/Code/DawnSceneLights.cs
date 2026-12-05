using System;
using System.Collections.Generic;
using Sandbox;

namespace DawnEngine;

internal sealed class DawnSceneLights( Scene scene, IReadOnlyList<DawnMapLight.Placement> lights ) : IDisposable
{
	private const int MaxLights = 96;
	private const int MaxShadowLights = 8;
	private const float Prefetch = 18f * DawnModelLoader.UnitsPerMeter;
	private const float RadiansToDegrees = 180f / MathF.PI;
	// Dawn's diffuse power precedes its exposure curve. Convert to the
	// light intensity scale used by the s&box viewport and gameplay cameras.
	private const float DiffusePowerScale = 0.10f;
	private readonly List<(int Index, float Distance)> _nearby = new();
	private readonly Dictionary<int, SceneLight> _active = new();
	private readonly HashSet<int> _wanted = new();
	private readonly List<int> _retired = new();
	private Vector3? _lastPosition;
	private Vector3? _lastSecurityView;

	public void Update( Vector3 position, Vector3? securityView = null )
	{
		if ( _lastPosition is { } last && (position - last).LengthSquared < 32f * 32f && _lastSecurityView == securityView )
			return;
		_lastPosition = position;
		_lastSecurityView = securityView;
		_nearby.Clear();
		for ( int i = 0; i < lights.Count; i++ )
		{
			var light = lights[i];
			var location = Position( light );
			float distance = (location - position).Length;
			if ( securityView is { } remote )
				distance = MathF.Min( distance, (location - remote).Length );
			if ( distance < (light.Radius + light.CapsuleHeight * 0.5f) * DawnModelLoader.UnitsPerMeter + Prefetch )
				_nearby.Add( (i, distance) );
		}
		_nearby.Sort( ( a, b ) => a.Distance.CompareTo( b.Distance ) );
		_wanted.Clear();
		int shadows = 0;
		for ( int i = 0; i < Math.Min( MaxLights, _nearby.Count ); i++ )
		{
			int index = _nearby[i].Index;
			var source = lights[index];
			_wanted.Add( index );
			if ( !_active.TryGetValue( index, out var light ) )
				_active[index] = light = Create( scene.SceneWorld, source );
			bool cast = source.Shadows && shadows < MaxShadowLights;
			if ( light.ShadowsEnabled != cast )
				light.ShadowsEnabled = cast;
			if ( cast )
				shadows++;
		}

		_retired.Clear();
		foreach ( var index in _active.Keys )
			if ( !_wanted.Contains( index ) )
				_retired.Add( index );
		foreach ( var index in _retired )
		{
			_active[index].Delete();
			_active.Remove( index );
		}
	}

	internal static SceneLight Create( SceneWorld world, DawnMapLight.Placement source )
	{
		var position = Position( source );
		var color = LightColor( source, source.Power );
		float radius = source.Radius * DawnModelLoader.UnitsPerMeter;
		if ( source.Type == DawnMapLight.Kind.Omni )
			return new ScenePointLight( world, position, radius, color );
		var rotation = Rotation.LookAt( new Vector3( source.Direction.X, source.Direction.Y, source.Direction.Z ) );
		if ( source.Type == DawnMapLight.Kind.Capsule )
			return new ScenePointLight( world, position, radius, color )
			{
				Shape = SceneLight.LightShape.Capsule,
				ShapeSize = new Vector2( Math.Max( 0.01f, source.NearRadius ), source.CapsuleHeight ) * DawnModelLoader.UnitsPerMeter,
				Rotation = rotation
			};

		float outer = Math.Clamp( source.Angles.Y * RadiansToDegrees, 0.1f, 89.9f );
		return new SceneSpotLight( world, position, color )
		{
			Radius = radius,
			Rotation = rotation,
			ConeInner = Math.Clamp( source.Angles.X * RadiansToDegrees, 0f, outer ),
			ConeOuter = outer
		};
	}

	internal static Color LightColor( DawnMapLight.Placement light, float power )
	{
		float intensity = power * DiffusePowerScale;
		return new( light.Color.X * intensity, light.Color.Y * intensity, light.Color.Z * intensity );
	}

	private static Vector3 Position( DawnMapLight.Placement light ) =>
		new Vector3( light.Position.X, light.Position.Y, light.Position.Z ) * DawnModelLoader.UnitsPerMeter;

	public void Dispose()
	{
		if ( scene.IsValid() )
			foreach ( var light in _active.Values )
				light.Delete();
		_active.Clear();
	}
}
