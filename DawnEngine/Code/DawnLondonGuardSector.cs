using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnLondonGuardSector
{
	private readonly DawnDistrictStreamer _district;
	private readonly GuardSlot[] _guards;
	private readonly BBox _bounds;
	private BBox? _requestedBounds;
	private bool _routeGeometryReady;
	private float _nextNavigationRefresh;

	internal DawnLondonGuardSector( DawnDistrictStreamer district, IReadOnlyList<DawnLondonGuardData.Placement> placements )
	{
		_district = district;
		_guards = placements.Select( placement => GuardSlot.Read( district, placement ) ).Where( guard => guard is not null ).ToArray();
		foreach ( var guard in _guards )
			_bounds = guard == _guards[0] ? guard.NavigationBounds : _bounds.AddBBox( guard.NavigationBounds );
	}

	internal void Update( IReadOnlyList<PlayerController> players )
	{
		BBox? demand = null;
		bool geometryReady = true;
		bool canSpawn = true;
		foreach ( var guard in _guards )
		{
			if ( !guard.Update( players, ref canSpawn ) )
				continue;
			demand = demand is { } current ? current.AddBBox( guard.NavigationBounds ) : guard.NavigationBounds;
			geometryReady &= _district.IsSightReady( guard.RouteBounds.Mins, guard.RouteBounds.Maxs );
		}

		var nav = _district.Scene.NavMesh;
		if ( nav.IsGenerating )
			return;
		if ( demand is not { } requested )
		{
			if ( _requestedBounds.HasValue )
			{
				nav.UnloadTiles( _bounds );
				_requestedBounds = null;
				_routeGeometryReady = false;
				_nextNavigationRefresh = 0f;
			}
			return;
		}
		if ( Nullable.Equals( demand, _requestedBounds ) && geometryReady == _routeGeometryReady && Time.Now < _nextNavigationRefresh )
			return;

		if ( !nav.IsEnabled )
		{
			nav.CustomBounds = true;
			nav.Bounds = _bounds;
			nav.DeferGeneration = true;
			nav.AgentHeight = DawnNpcMotion.Height;
			nav.AgentRadius = DawnNpcMotion.Radius;
			nav.AgentStepSize = DawnNpcMotion.StepHeight;
			nav.GenerateLinks = false;
			nav.ExcludedBodies.Add( "npc" );
			nav.IsEnabled = true;
		}
		nav.RequestTilesGeneration( requested );
		_requestedBounds = demand;
		_routeGeometryReady = geometryReady;
		_nextNavigationRefresh = geometryReady ? float.PositiveInfinity : Time.Now + 3f;
	}

	private sealed class GuardSlot
	{
		private const float ActivationRadius = 32f * DawnModelLoader.UnitsPerMeter;
		private const float ActivationHeight = 10f * DawnModelLoader.UnitsPerMeter;
		private readonly DawnDistrictStreamer _district;
		private readonly DawnLondonGuardData.Placement _placement;
		private readonly Transform[] _patrol;
		private readonly Transform _spawn;
		private readonly Transform[][] _alarmRoutes;
		private DawnLondonGuard _guard;
		private bool _created;

		public BBox RouteBounds { get; }
		public BBox NavigationBounds { get; }

		private GuardSlot( DawnDistrictStreamer district, DawnLondonGuardData.Placement placement, Transform spawn, Transform[] patrol, Transform[][] alarmRoutes )
		{
			_district = district;
			_placement = placement;
			_patrol = patrol;
			_spawn = spawn;
			_alarmRoutes = alarmRoutes;
			var bounds = new BBox( spawn.Position, spawn.Position );
			foreach ( var point in _patrol )
				bounds = bounds.AddPoint( point.Position );
			foreach ( var route in _alarmRoutes )
				foreach ( var point in route )
					bounds = bounds.AddPoint( point.Position );
			RouteBounds = bounds;
			NavigationBounds = new( bounds.Mins - new Vector3( 390, 390, 96 ), bounds.Maxs + new Vector3( 390, 390, 144 ) );
		}

		internal static GuardSlot Read( DawnDistrictStreamer district, DawnLondonGuardData.Placement placement )
		{
			if ( !DawnCampaignSceneLoader.TryPlacement( placement.Spawn, out var spawn, out bool reflected ) || reflected
				|| ReadRoute( placement.Patrol ) is not { } patrol )
				return null;

			var alarmRoutes = Array.ConvertAll( placement.AlarmRoutes, ReadRoute );
			return Array.Exists( alarmRoutes, route => route is null ) ? null : new( district, placement, spawn, patrol, alarmRoutes );
		}

		private static Transform[] ReadRoute( Numerics.Matrix4x4[] source )
		{
			var route = new Transform[source.Length];
			for ( int i = 0; i < route.Length; ++i )
				if ( !DawnCampaignSceneLoader.TryPlacement( source[i], out route[i], out bool reflected ) || reflected )
					return null;
			return route;
		}

		internal bool Update( IReadOnlyList<PlayerController> players, ref bool canSpawn )
		{
			bool exists = _guard.IsValid();
			if ( _created && !exists )
				return false;

			var current = exists ? _guard.WorldPosition : _spawn.Position;
			bool nearby = players.Any( p => p.Active && MathF.Abs( p.WorldPosition.z - current.z ) <= ActivationHeight
				&& (p.WorldPosition - current).WithZ( 0 ).LengthSquared <= ActivationRadius * ActivationRadius );
			if ( !nearby )
			{
				if ( exists && _guard.GameObject.Enabled )
					_guard.GameObject.Enabled = false;
				return false;
			}
			if ( exists && _guard.GameObject.Enabled )
				return true;
			if ( !exists && !canSpawn )
				return false;

			var trace = DawnNpcMotion.CapsuleTrace( _district.Scene );
			if ( exists )
				trace = trace.IgnoreGameObjectHierarchy( _guard.GameObject );
			var ground = trace.FromTo( current + Vector3.Up * 12f, current + Vector3.Down * 16f ).Run();
			if ( !DawnNpcMotion.Walkable( ground ) )
				return false;

			if ( !exists )
			{
				_created = true;
				canSpawn = false;
				return Create( ground.EndPosition + Vector3.Up * 0.1f );
			}

			_guard.ResumePatrol();
			_guard.GameObject.Enabled = true;
			return true;
		}

		private bool Create( Vector3 position )
		{
			var source = _placement.Character;
			var model = Model.Load( $"mount://dxmd/{source.ModelPath}" );
			var graph = Sandbox.Animation.Graph.Load( $"mount://dxmd/{source.GraphPath}" );
			if ( model is not { IsValid: true, IsError: false } || graph is null )
			{
				Log.Warning( $"DXMD could not mount the character kit and motion graph for {source.Name}." );
				return false;
			}

			var actor = new GameObject( _district.GameObject, false, source.EntityName ) { NetworkMode = NetworkMode.Never };
			actor.WorldPosition = position;
			actor.WorldRotation = _spawn.Rotation;
			actor.Tags.Add( "npc" );
			var capsule = actor.AddComponent<CapsuleCollider>();
			capsule.Radius = DawnNpcMotion.Radius;
			capsule.Start = Vector3.Up * DawnNpcMotion.Radius;
			capsule.End = Vector3.Up * (DawnNpcMotion.Height - DawnNpcMotion.Radius);
			var renderer = actor.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = true;
			renderer.Animation.Graph = graph;
			_guard = actor.AddComponent<DawnLondonGuard>();
			_guard.Renderer = renderer;
			_guard.DisplayName = source.Name;
			_guard.SetRoutes( _district, _placement, _patrol, _alarmRoutes );
			actor.Enabled = true;
			return true;
		}
	}
}
