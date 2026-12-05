using System;
using Sandbox;
using Sandbox.Npcs;
using Numerics = System.Numerics;

namespace DawnEngine;

[Hide]
public sealed class DawnLondonGuard : BaseNpc
{
	private const float PatrolSpeed = 0.849f * DawnModelLoader.UnitsPerMeter;
	private const float AlertSpeed = 0.608f * DawnModelLoader.UnitsPerMeter;
	private const float WaypointRetryDelay = 0.3f;
	private DawnDistrictStreamer _district;
	private DawnNpcMotion _motion;
	private Transform[] _patrol;
	private Transform[][] _alarmRoutes;
	private DawnLondonGuardData.RoutePlane[] _routePlanes;
	private string _alarmGroup;
	private int _alarmRouteIndex;
	private int _waypoint;
	private int _alarmWaypoint;
	private float _nextWaypointAttempt;
	private bool _atPost;
	private bool _animatedWalking;
	private bool _animatedAlarmed;
	[Sync] internal bool IsWalking { get; private set; }
	[Sync] internal bool IsAlarmed { get; private set; }

	internal void SetRoutes( DawnDistrictStreamer district, DawnLondonGuardData.Placement placement, Transform[] patrol, Transform[][] alarmRoutes )
	{
		_district = district;
		_patrol = patrol;
		_alarmRoutes = alarmRoutes;
		_routePlanes = placement.RoutePlanes;
		_alarmGroup = placement.AlarmGroup;
		_alarmRouteIndex = placement.InitialAlarmRoute;
		_motion = new( GameObject );
	}

	internal void ResumePatrol()
	{
		_motion.ClearPath();
		_nextWaypointAttempt = 0f;
		_animatedWalking = !IsWalking;
		_animatedAlarmed = !IsAlarmed;
	}

	protected override void OnUpdate()
	{
		if ( Renderer.IsValid() )
		{
			if ( IsWalking != _animatedWalking )
				Renderer.Animation.Parameters.Set( "walking", _animatedWalking = IsWalking );
			if ( IsAlarmed != _animatedAlarmed )
				Renderer.Animation.Parameters.Set( "alarmed", _animatedAlarmed = IsAlarmed );
		}
		base.OnUpdate();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !_district.IsValid() || Health < 1f )
			return;
		Advance( MathF.Min( Time.Delta, 0.1f ) );
	}

	private void Advance( float dt )
	{
		bool alarm = _district.IsSecurityAlarmActive( _alarmGroup );
		if ( alarm != IsAlarmed )
		{
			IsAlarmed = alarm;
			_alarmWaypoint = 0;
			_atPost = false;
			_nextWaypointAttempt = 0f;
		}
		var route = alarm ? _alarmRoutes[_alarmRouteIndex] : _patrol;
		ref int waypoint = ref (alarm ? ref _alarmWaypoint : ref _waypoint);
		var target = route[waypoint];
		Vector3? destination = target.Position;
		if ( _atPost || Time.Now < _nextWaypointAttempt )
			destination = null;
		var start = WorldPosition;
		var (travel, arrived, unreachable) = _motion.Advance( dt, destination, alarm ? AlertSpeed : PatrolSpeed );
		IsWalking = travel.Length > 0.01f;
		// A closed passage or a pending collision sector can disconnect an authored waypoint.
		bool skipWaypoint = unreachable && route.Length > 1;
		if ( skipWaypoint )
			_nextWaypointAttempt = Time.Now + WaypointRetryDelay;
		if ( arrived || skipWaypoint )
		{
			if ( route.Length == 1 )
				_atPost = true;
			else
				waypoint = (waypoint + 1) % route.Length;
		}

		if ( IsWalking || _atPost )
		{
			var facing = IsWalking ? DawnNpcMotion.Face( travel.Normal ) : target.Rotation;
			WorldRotation = Rotation.Slerp( WorldRotation, facing, MathF.Min( 1f, 12f * dt ) );
		}
		if ( _routePlanes.Length > 0 && start != WorldPosition )
			UpdateAlarmRoute( start, WorldPosition );
	}

	private void UpdateAlarmRoute( Vector3 start, Vector3 end )
	{
		var from = TriggerPosition( start );
		var to = TriggerPosition( end );
		int selected = _alarmRouteIndex;
		float last = -1f;
		foreach ( var plane in _routePlanes )
		{
			int route = plane.CrossedRoute( from, to, out float fraction );
			if ( route >= 0 && fraction > last )
			{
				selected = route;
				last = fraction;
			}
		}
		if ( selected == _alarmRouteIndex )
			return;
		_alarmRouteIndex = selected;
		if ( IsAlarmed )
		{
			_alarmWaypoint = 0;
			_atPost = false;
			_nextWaypointAttempt = 0f;
			_motion.ClearPath();
		}
	}

	private static Numerics.Vector3 TriggerPosition( Vector3 position ) =>
		new Numerics.Vector3( position.x, position.y, position.z + DawnNpcMotion.Height * 0.5f ) / DawnModelLoader.UnitsPerMeter;
}
