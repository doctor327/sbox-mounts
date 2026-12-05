using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

[Hide]
public sealed class DawnDistrictStreamer : Component
{
	[Property] public string MapIdent { get; set; }
	[Property] public Vector3 SpawnPosition { get; set; }
	[Property] public DawnEnvironmentLighting EnvironmentLighting { get; set; }
	internal DawnStaticDistrict Layout => _layout;

	private const int Radius = 2;
	private const int SecurityViewRadius = 1;
	private const float SecurityViewStartRadius = 4f * DawnModelLoader.UnitsPerMeter;
	private const int VistaRadius = 5;
	private const int MaxPlacementsPerFrame = 32;
	private const int MaxNearbyPlacementsPerFrame = 16;
	private const int MaxSecurityPlacementsPerFrame = 10;
	private readonly Dictionary<SectorKey, Sector> _sectors = new();
	private readonly Dictionary<SectorKey, int> _wanted = new();
	private readonly List<SectorKey> _removed = new();
	private readonly List<Sector> _nearWork = new();
	private readonly List<Sector> _localWork = new();
	private readonly List<Sector> _vistaWork = new();
	private readonly List<Sector> _securityWork = new();
	private readonly HashSet<DawnStaticDistrict.Cell> _localObservers = new();
	private readonly HashSet<DawnStaticDistrict.Cell> _vistaObservers = new();
	private readonly HashSet<DawnStaticDistrict.Cell> _previousLocal = new();
	private readonly HashSet<DawnStaticDistrict.Cell> _previousVista = new();
	private readonly HashSet<DawnMapMission.Scenario> _scenarios = new();
	private readonly HashSet<ulong> _activeLayers = new();
	private readonly List<PlayerController> _players = new();
	private readonly HashSet<string> _disabledCameras = new( StringComparer.Ordinal );
	private Vector3? _previousSecurityView;
	private DawnSecurityTerminal _securityTerminal;
	private DawnStaticDistrict _layout;
	private DawnDistrictModels _models;
	private DawnSceneLights _lighting;
	private DawnSecurityAlarms _alarms;
	private DawnLondonGuardSector _londonGuard;
	private float _refreshAt;
	private int _nextNear;
	private int _nextLocal;
	private int _nextVista;
	private int _nextSecurity;
	private bool _needsRefresh;
	private PlayerController _elevatorRider;
	private float _elevatorRequested;

	private readonly record struct SectorKey( DawnStaticDistrict.Cell Cell, ulong Layer, bool Vista );

	private sealed class Sector( SectorKey key, GameObject root, IReadOnlyList<DawnStaticDistrict.Placement> placements )
	{
		public SectorKey Key { get; } = key;
		public GameObject Root { get; } = root;
		public IReadOnlyList<DawnStaticDistrict.Placement> Placements { get; } = placements;
		public DawnVistaObjects Skyline { get; } = key.Vista ? new() : null;
		public int Distance { get; set; }
		public int Next { get; set; }
		public bool Complete => Next >= Placements.Count;

		public void Destroy()
		{
			Root?.Destroy();
			Skyline?.Dispose();
		}
	}

	protected override void OnUpdate()
	{
		if ( _layout is null )
		{
			if ( Sandbox.Mounting.Directory.Get( "dxmd" ) is not GameMount mount
				|| mount.GetCampaignLayout( MapIdent ) is not { } ready )
				return;
			_layout = ready;
			_models = new( mount );
			_alarms = new( Scene, ready.AlarmFixtures );
			if ( ready.LondonGuards.Count > 0 )
				_londonGuard = new( this, ready.LondonGuards );
			if ( !Application.IsDedicatedServer && ready.Lights.Count > 0 )
				_lighting = new( Scene, ready.Lights );
			_needsRefresh = true;
		}

		UpdateElevator();
		var securityView = SecurityCameraPosition( _securityTerminal?.MonitoredCamera );
		var view = Scene.Camera;
		var eye = view?.WorldPosition ?? SpawnPosition;
		_lighting?.Update( eye, securityView );
		EnvironmentLighting?.UpdateEnvironment( _layout, eye, view );
		if ( _needsRefresh || Time.Now >= _refreshAt )
		{
			_refreshAt = Time.Now + 0.125f;
			RefreshSectors( securityView );
			if ( Game.IsPlaying && Networking.IsHost )
			{
				foreach ( var camera in Scene.GetAllComponents<DawnSecurityCameraController>() )
					camera.Detect( _players, this );
				_alarms.Update();
				_londonGuard?.Update( _players );
			}
		}

		long start = Stopwatch.GetTimestamp();
		int remaining = MaxPlacementsPerFrame;
		BuildSlice( _securityWork, ref _nextSecurity, ref remaining, MaxSecurityPlacementsPerFrame, start, budgetMilliseconds: 2 );
		BuildSlice( _nearWork, ref _nextNear, ref remaining, Math.Min( remaining, MaxNearbyPlacementsPerFrame ), start, budgetMilliseconds: 3 );
		BuildSlice( _vistaWork, ref _nextVista, ref remaining, 1, start );
		BuildSlice( _localWork, ref _nextLocal, ref remaining, remaining, start );
		BuildSlice( _vistaWork, ref _nextVista, ref remaining, remaining, start );
	}

	private void BuildSlice( List<Sector> work, ref int cursor, ref int remaining, int limit, long start, double budgetMilliseconds = 4 )
	{
		while ( limit > 0 && work.Count > 0 && Stopwatch.GetElapsedTime( start ).TotalMilliseconds < budgetMilliseconds )
		{
			var sector = work[cursor];
			if ( sector.Complete )
			{
				work.RemoveAt( cursor );
				if ( cursor == work.Count )
					cursor = 0;
				continue;
			}
			cursor = (cursor + 1) % work.Count;
			for ( int burst = 0; limit > 0 && burst < 6 && !sector.Complete; ++burst )
			{
				var part = sector.Placements[sector.Next++];
				if ( sector.Key.Vista )
				{
					if ( _models.TryGetVista( part, out var model, out var transform, out bool instance ) )
						sector.Skyline.Add( Scene.SceneWorld, model, transform, instance );
					if ( sector.Complete )
						sector.Skyline.Finish( Scene.SceneWorld );
				}
				else if ( sector.Key.Layer != 0 || (part != _layout.SpawnFloor && part != _layout.ElevatorFloor
					&& !DawnCampaignSceneLoader.IsSeed( part, SpawnPosition, _layout.StreamByFloor, sector.Key.Cell.Height )) )
					_models.Place( sector.Root, part, out _ );
				remaining--;
				limit--;
				if ( Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= budgetMilliseconds )
					return;
			}
		}
	}

	private void RefreshSectors( Vector3? securityView )
	{
		_localObservers.Clear();
		_vistaObservers.Clear();
		_players.Clear();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			_players.Add( player );
			Observe( player.WorldPosition );
			CheckScenarioTriggers( player.WorldPosition + Vector3.Up * 36f );
		}
		if ( Scene.Camera is { IsValid: true } camera )
			Observe( camera.WorldPosition );
		if ( _elevatorRider.IsValid() && _layout.Mission?.Lift is { } lift )
			Observe( ToWorld( lift.Landing.Translation ) );
		if ( _localObservers.Count == 0 )
			Observe( SpawnPosition );
		if ( !_needsRefresh && _previousLocal.SetEquals( _localObservers ) && _previousVista.SetEquals( _vistaObservers )
			&& _previousSecurityView == securityView )
			return;
		_needsRefresh = false;
		_previousSecurityView = securityView;
		DawnStaticDistrict.Cell? securityObserver = securityView is { } position ? LocalCell( position / DawnModelLoader.UnitsPerMeter ) : null;
		(DawnStaticDistrict.Cell Min, DawnStaticDistrict.Cell Max)? securityBounds = securityView is { } origin ? SecurityViewBounds( origin ) : null;
		_previousLocal.Clear();
		_previousLocal.UnionWith( _localObservers );
		_previousVista.Clear();
		_previousVista.UnionWith( _vistaObservers );

		_wanted.Clear();
		RequestLocal( _layout.Cells, 0 );
		foreach ( var layer in _activeLayers )
			RequestLocal( _layout.ScenarioLayers[layer], layer );
		if ( !Application.IsDedicatedServer && _layout.Vista.Count > 0 )
			Request( _layout.Vista, 0, true, _vistaObservers, VistaRadius );

		_removed.Clear();
		foreach ( var (key, sector) in _sectors )
		{
			if ( _wanted.ContainsKey( key ) )
				continue;
			var observers = key.Vista ? _vistaObservers : _localObservers;
			int limit = (key.Vista ? VistaRadius : Radius) + 1;
			if ( WithinRange( observers, key.Cell, limit, !key.Vista && _layout.StreamByFloor ) )
				continue;
			sector.Destroy();
			_removed.Add( key );
		}
		foreach ( var key in _removed )
			_sectors.Remove( key );

		_nearWork.Clear();
		_localWork.Clear();
		_vistaWork.Clear();
		_securityWork.Clear();
		foreach ( var (key, distance) in _wanted )
		{
			if ( !_sectors.TryGetValue( key, out var sector ) )
			{
				var cells = key.Vista ? _layout.Vista : key.Layer == 0 ? _layout.Cells : _layout.ScenarioLayers[key.Layer];
				var root = key.Vista ? null : new GameObject( GameObject, true,
					$"District sector {key.Cell.X},{key.Cell.Y}:{key.Cell.Height}" )
				{
					NetworkMode = NetworkMode.Never
				};
				_sectors.Add( key, sector = new( key, root, cells[key.Cell] ) );
			}
			if ( !sector.Complete )
			{
				sector.Distance = distance;
				if ( key.Vista )
					_vistaWork.Add( sector );
				else if ( securityBounds is { } bounds && key.Cell.X >= bounds.Min.X && key.Cell.X <= bounds.Max.X
					&& key.Cell.Y >= bounds.Min.Y && key.Cell.Y <= bounds.Max.Y
					&& (key.Cell.Height == bounds.Min.Height || key.Cell.Height == DawnStaticDistrict.SharedHeight) )
					_securityWork.Add( sector );
				else if ( _layout.StreamByFloor && distance == 0 )
					_nearWork.Add( sector );
				else
					_localWork.Add( sector );
			}
		}
		_localWork.Sort( ( a, b ) => a.Distance.CompareTo( b.Distance ) );
		_vistaWork.Sort( ( a, b ) => a.Distance.CompareTo( b.Distance ) );
		_nextNear = 0;
		_nextLocal = 0;
		_nextVista = 0;
		_nextSecurity = 0;

		void RequestLocal( IReadOnlyDictionary<DawnStaticDistrict.Cell, List<DawnStaticDistrict.Placement>> index, ulong layer )
		{
			Request( index, layer, false, _localObservers, Radius );
			if ( securityObserver is { } center && !_localObservers.Contains( center ) )
				Request( index, layer, false, [center], SecurityViewRadius, distanceBias: 1 );
		}
	}

	internal void RaiseSecurityAlarm( string group, Vector3 position ) => _alarms.Raise( group, position );

	internal bool IsSecurityAlarmActive( string group ) => _alarms?.IsActive( group ) == true;
	internal bool IsAlarmDisabled( string group ) => _alarms?.IsDisabled( group ) == true;
	internal bool IsCameraDisabled( string camera ) => _disabledCameras.Contains( camera );

	internal void SetAlarmDisabled( string group, bool disabled ) => _alarms?.SetDisabled( group, disabled );

	internal void SetCameraDisabled( string camera, bool disabled )
	{
		if ( disabled )
			_disabledCameras.Add( camera );
		else
			_disabledCameras.Remove( camera );
	}

	internal bool TryUseSecurityTerminal( DawnSecurityTerminal terminal )
	{
		if ( _securityTerminal.IsValid() )
			return false;
		_securityTerminal = terminal;
		return true;
	}

	internal void ReleaseSecurityTerminal( DawnSecurityTerminal terminal )
	{
		if ( _securityTerminal == terminal )
			_securityTerminal = null;
	}

	internal Vector3? SecurityCameraPosition( string name )
	{
		if ( name is null || _layout is null || !_layout.SecurityCameras.TryGetValue( name, out var camera )
			|| (camera.ScenarioLayer != 0 && !_activeLayers.Contains( camera.ScenarioLayer )) )
			return null;
		return new Vector3( camera.Position.X, camera.Position.Y, camera.Position.Z ) * DawnModelLoader.UnitsPerMeter;
	}

	internal bool IsSecurityViewReady( Vector3 position )
	{
		var (min, max) = SecurityViewBounds( position );
		return AreSectorsReady( min, max );
	}

	private (DawnStaticDistrict.Cell Min, DawnStaticDistrict.Cell Max) SecurityViewBounds( Vector3 position )
	{
		var extent = new Vector3( SecurityViewStartRadius, SecurityViewStartRadius, 0f );
		return (LocalCell( (position - extent) / DawnModelLoader.UnitsPerMeter ), LocalCell( (position + extent) / DawnModelLoader.UnitsPerMeter ));
	}

	internal bool IsSightReady( Vector3 from, Vector3 to ) => AreSectorsReady( LocalCell( from / DawnModelLoader.UnitsPerMeter ),
		LocalCell( to / DawnModelLoader.UnitsPerMeter ) );

	private bool AreSectorsReady( DawnStaticDistrict.Cell a, DawnStaticDistrict.Cell b )
	{
		for ( int x = Math.Min( a.X, b.X ); x <= Math.Max( a.X, b.X ); x++ )
			for ( int y = Math.Min( a.Y, b.Y ); y <= Math.Max( a.Y, b.Y ); y++ )
			{
				if ( _layout.StreamByFloor && Pending( new( x, y, DawnStaticDistrict.SharedHeight ) ) )
					return false;
				for ( int z = Math.Min( a.Height, b.Height ); z <= Math.Max( a.Height, b.Height ); z++ )
					if ( Pending( new( x, y, z ) ) )
						return false;
			}
		return true;

		bool Pending( DawnStaticDistrict.Cell cell )
		{
			if ( _layout.Cells.ContainsKey( cell ) && (!_sectors.TryGetValue( new( cell, 0, false ), out var sector ) || !sector.Complete) )
				return true;
			foreach ( var layer in _activeLayers )
				if ( _layout.ScenarioLayers[layer].ContainsKey( cell ) && (!_sectors.TryGetValue( new( cell, layer, false ), out sector ) || !sector.Complete) )
					return true;
			return false;
		}
	}

	private void Observe( Vector3 position )
	{
		var meters = position / DawnModelLoader.UnitsPerMeter;
		_localObservers.Add( LocalCell( meters ) );
		_vistaObservers.Add( DawnStaticDistrict.VistaCellAt( meters.x, meters.y ) );
	}

	private DawnStaticDistrict.Cell LocalCell( Vector3 meters ) =>
		DawnStaticDistrict.CellAt( meters.x, meters.y, _layout.StreamByFloor ? DawnStaticDistrict.FloorAt( meters.z ) : 0 );

	private void CheckScenarioTriggers( Vector3 position )
	{
		if ( _layout.Mission is not { } mission )
			return;
		var p = position / DawnModelLoader.UnitsPerMeter;
		var original = new Numerics.Vector3( p.x, p.y, p.z ) + _layout.Origin;
		foreach ( var trigger in mission.Triggers )
		{
			if ( !_scenarios.Contains( trigger.Scenario ) && trigger.Contains( original ) )
				Activate( trigger );
		}
	}

	private void UpdateElevator()
	{
		if ( _layout.Mission?.Lift is not { } lift )
			return;
		if ( !_elevatorRider.IsValid() )
		{
			if ( Input.Pressed( "Use" ) )
				foreach ( var player in Scene.GetAllComponents<PlayerController>() )
					if ( TryUseElevator( player ) )
						break;
			return;
		}

		float elapsed = Time.Now - _elevatorRequested;
		if ( elapsed < 0.35f )
			return;
		if ( !AtElevator( _elevatorRider, lift ) || elapsed >= 8f )
		{
			_elevatorRider = null;
			_needsRefresh = true;
			return;
		}

		var playerObject = _elevatorRider.GameObject;
		var landing = ToWorld( lift.Landing.Translation );
		var ground = Scene.Trace.Ray( landing + Vector3.Up * 32f, landing + Vector3.Down * 32f )
			.IgnoreGameObjectHierarchy( playerObject ).Run();
		if ( !ground.Hit || ground.Normal.z < 0.65f )
			return;
		var feet = ground.EndPosition + Vector3.Up * 3f;
		float radius = MathF.Max( 1f, _elevatorRider.BodyRadius - 1f );
		var body = new BBox( new Vector3( -radius, -radius, 0f ), new Vector3( radius, radius, _elevatorRider.BodyHeight ) );
		if ( Scene.Trace.Box( body, feet, feet + Vector3.Up ).IgnoreGameObjectHierarchy( playerObject ).Run().StartedSolid )
			return;

		// The authored trigger is in the closed shaft between these two stops.
		foreach ( var trigger in _layout.Mission.Triggers )
			if ( trigger.Crosses( lift.UpperFloor, lift.LowerFloor, radius / DawnModelLoader.UnitsPerMeter ) )
				Activate( trigger );

		playerObject.WorldPosition = feet;
		if ( playerObject.GetComponent<Rigidbody>() is { } rigidbody )
			rigidbody.Velocity = Vector3.Zero;
		var pose = lift.Landing;
		pose.Translation -= _layout.Origin;
		if ( DawnCampaignSceneLoader.TryPlacement( pose, out var authored, out _ ) )
			_elevatorRider.EyeAngles = authored.Rotation.Angles();
		_elevatorRider = null;
		_needsRefresh = true;
	}

	private bool TryUseElevator( PlayerController player )
	{
		if ( _layout.Mission?.Lift is not { } lift || player.IsProxy || player.Network.Owner != Connection.Local
			|| _elevatorRider.IsValid() || !AtElevator( player, lift ) )
			return false;
		_elevatorRider = player;
		_elevatorRequested = Time.Now;
		_needsRefresh = true;
		return true;
	}

	private bool AtElevator( PlayerController player, DawnMapMission.Elevator lift )
	{
		var delta = player.WorldPosition - ToWorld( lift.UpperFloor );
		return MathF.Abs( delta.z ) <= 80f && delta.x * delta.x + delta.y * delta.y <= 130f * 130f;
	}

	private Vector3 ToWorld( Numerics.Vector3 original )
	{
		var meters = original - _layout.Origin;
		return new Vector3( meters.X, meters.Y, meters.Z ) * DawnModelLoader.UnitsPerMeter;
	}

	private void Activate( DawnMapMission.Trigger trigger )
	{
		if ( !_scenarios.Add( trigger.Scenario ) )
			return;
		foreach ( var layer in trigger.Scenario.Layers )
			if ( _layout.ScenarioLayers.ContainsKey( layer.Id ) )
				_needsRefresh |= _activeLayers.Add( layer.Id );
		Log.Info( $"{trigger.Name} activated {trigger.Scenario.Name}." );
	}

	private void Request( IReadOnlyDictionary<DawnStaticDistrict.Cell, List<DawnStaticDistrict.Placement>> index,
		ulong layer, bool vista, IEnumerable<DawnStaticDistrict.Cell> observers, int radius, int distanceBias = 0 )
	{
		bool byFloor = !vista && _layout.StreamByFloor;
		foreach ( var center in observers )
			for ( int x = -radius; x <= radius; ++x )
				for ( int y = -radius; y <= radius; ++y )
				{
					var cell = new DawnStaticDistrict.Cell( center.X + x, center.Y + y );
					int distance = Math.Max( Math.Abs( x ), Math.Abs( y ) ) + distanceBias;
					if ( !byFloor )
					{
						Add( cell, distance );
						continue;
					}
					Add( cell with { Height = DawnStaticDistrict.SharedHeight }, distance );
					for ( int z = -DawnStaticDistrict.FloorRadius; z <= DawnStaticDistrict.FloorRadius; ++z )
						Add( cell with { Height = center.Height + z }, distance + Math.Abs( z ) );
				}

		void Add( DawnStaticDistrict.Cell cell, int distance )
		{
			if ( !index.ContainsKey( cell ) )
				return;
			var key = new SectorKey( cell, layer, vista );
			if ( !_wanted.TryGetValue( key, out int current ) || distance < current )
				_wanted[key] = distance;
		}
	}

	private static bool WithinRange( HashSet<DawnStaticDistrict.Cell> observers, DawnStaticDistrict.Cell cell, int limit, bool byFloor )
	{
		foreach ( var observer in observers )
			if ( DawnStaticDistrict.Distance( cell, observer ) <= limit && (!byFloor || cell.Height == DawnStaticDistrict.SharedHeight
				|| Math.Abs( cell.Height - observer.Height ) <= DawnStaticDistrict.FloorRadius + 1) )
				return true;
		return false;
	}

	protected override void OnDestroy()
	{
		_lighting?.Dispose();
		_alarms?.Dispose();
		foreach ( var sector in _sectors.Values )
			sector.Destroy();
		_sectors.Clear();
	}
}

internal sealed class DawnVistaObjects : IDisposable
{
	private const int MaxBatchSize = 16;
	private readonly Dictionary<Model, List<Transform>> _pending = new();
	private readonly List<SceneObject> _objects = new();

	public void Add( SceneWorld world, Model model, Transform transform, bool instance )
	{
		if ( !instance )
		{
			AddSingle( world, model, transform );
			return;
		}
		if ( !_pending.TryGetValue( model, out var transforms ) )
			_pending.Add( model, transforms = new() );
		transforms.Add( transform );
		if ( transforms.Count == MaxBatchSize )
		{
			AddBatch( world, model, transforms );
			transforms.Clear();
		}
	}

	public void Finish( SceneWorld world )
	{
		foreach ( var (model, transforms) in _pending )
			AddBatch( world, model, transforms );
		_pending.Clear();
	}

	private void AddBatch( SceneWorld world, Model model, List<Transform> transforms )
	{
		if ( transforms.Count == 1 )
			AddSingle( world, model, transforms[0] );
		else if ( transforms.Count > 1 )
			_objects.Add( new Batch( world, model, transforms.ToArray() ) );
	}

	private void AddSingle( SceneWorld world, Model model, Transform transform )
	{
		var scenery = new SceneObject( world, model, transform );
		scenery.Flags.IsStatic = true;
		scenery.Flags.CastShadows = false;
		_objects.Add( scenery );
	}

	public void Dispose()
	{
		foreach ( var scenery in _objects )
			scenery.Delete();
		_objects.Clear();
		_pending.Clear();
	}

	private sealed class Batch : SceneCustomObject
	{
		private readonly Model _model;
		private readonly Transform[] _transforms;

		public Batch( SceneWorld world, Model model, Transform[] transforms ) : base( world )
		{
			_model = model;
			_transforms = transforms;
			var bounds = model.Bounds.Transform( transforms[0] );
			for ( int i = 1; i < transforms.Length; ++i )
				bounds = bounds.AddBBox( model.Bounds.Transform( transforms[i] ) );
			Bounds = bounds;
			Flags.IsStatic = true;
			Flags.IsOpaque = true;
			Flags.CastShadows = false;
		}

		public override void RenderSceneObject() => Graphics.DrawModelInstanced( _model, _transforms.AsSpan() );
	}
}

internal sealed class DawnDistrictModels( GameMount mount )
{
	private const int MaxCachedModels = 2048;
	private readonly record struct ModelKey( DawnAssetCatalog.Entry Entry, bool Reflected, bool Vista, Numerics.Matrix4x4? Basis, DawnAssetCatalog.MaterialBinding MaterialOverride );
	private readonly Dictionary<ModelKey, CachedModel> _models = new();
	private readonly Queue<ModelKey> _loaded = new();

	private sealed class CachedModel( string path, Model visual )
	{
		public string Path { get; } = path;
		public Model Visual { get; } = visual;
		public bool? CanInstance { get; set; }
		public Model Collision { get; set; }
		public bool CollisionLoaded { get; set; }
	}

	public bool Place( GameObject parent, DawnStaticDistrict.Placement part, out bool hasCollision )
	{
		hasCollision = false;
		if ( !DawnCampaignSceneLoader.TryModelPlacement( part.Transform, out var placement, out bool reflected, out var basis ) )
			return false;

		var model = Visual( part.Visual, reflected, basis, part.MaterialOverride );
		if ( !model.CollisionLoaded )
		{
			model.Collision = Collision( model.Path, part.Visual, reflected, basis );
			model.CollisionLoaded = true;
		}
		hasCollision = model.Collision.IsValid() && !model.Collision.IsError;
		bool rendered = model.Visual.IsValid() && !model.Visual.IsError;
		if ( !rendered && !hasCollision )
			return false;

		var obj = new GameObject( parent, true, DawnStaticDistrict.ObjectName( part.Source, part.Row ) )
		{
			WorldTransform = placement,
			NetworkMode = NetworkMode.Never
		};
		if ( rendered && part.Visual.Id == DawnSecurityCamera.ModelId && basis is null )
		{
			var renderer = obj.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model.Visual;
			renderer.UseAnimGraph = false;
			renderer.Sequence.Name = DawnSecurityCamera.Sweep;
			renderer.Sequence.Looping = true;
			obj.AddComponent<DawnSecurityCameraController>().AlarmGroup = part.AlarmGroup ?? obj.Name;
		}
		else if ( rendered && part.AlarmPanel && part.Visual.Id == DawnAlarmPanel.PlateId && basis is null )
		{
			obj.AddComponent<SkinnedModelRenderer>().Model = model.Visual;
			obj.AddComponent<DawnAlarmPanelPlate>();
		}
		else if ( rendered )
			obj.AddComponent<ModelRenderer>().Model = model.Visual;
		if ( hasCollision )
			obj.AddComponent<ModelCollider>().Model = model.Collision;
		if ( hasCollision && part.AlarmPanel && part.Visual.Id == DawnAlarmPanel.BodyId )
			obj.AddComponent<DawnAlarmPanelInteraction>().AlarmGroup = part.AlarmGroup;
		if ( hasCollision && part.Hub is { } hub )
		{
			var terminal = obj.AddComponent<DawnSecurityTerminal>();
			terminal.PasswordKey = hub.Password;
			terminal.Cameras = hub.Cameras;
			terminal.AlarmGroups = hub.AlarmGroups;
		}
		return true;
	}

	public bool TryGetVista( DawnStaticDistrict.Placement part, out Model visual, out Transform placement, out bool instance )
	{
		visual = null;
		instance = false;
		if ( !DawnCampaignSceneLoader.TryModelPlacement( part.Transform, out placement, out bool reflected, out var basis ) )
			return false;
		var model = Visual( part.Visual, reflected, basis, part.MaterialOverride, vista: true );
		visual = model.Visual;
		if ( !visual.IsValid() || visual.IsError )
			return false;
		instance = model.CanInstance ??= visual.Materials.Length > 0 && visual.Materials.All( material =>
			material is { IsValid: true, IsError: false, ShaderName: "shaders/dawnengine/standard.shader" } && material.GetFeature( "F_TRANSLUCENT" ) == 0 );
		return true;
	}

	private CachedModel Visual( DawnAssetCatalog.Entry entry, bool reflected, Numerics.Matrix4x4? basis, DawnAssetCatalog.MaterialBinding materialOverride, bool vista = false )
	{
		var key = new ModelKey( entry, reflected, vista, basis, materialOverride );
		if ( _models.TryGetValue( key, out var model ) )
			return model;
		string path = $"mount://{mount.Ident}/{entry.MountPath}";
		var child = (reflected, vista) switch
		{
			(true, true ) => DawnModelLoader.ReflectedVistaChild,
			(false, true ) => DawnModelLoader.VistaChild,
			(true, false ) => DawnModelLoader.ReflectedChild,
			_ => null
		};
		if ( child is null && basis is null && entry.Name.StartsWith( "[assembly:/environment_assets/20_props/", StringComparison.OrdinalIgnoreCase ) )
			child = DawnModelLoader.PropLodChild;
		if ( materialOverride is not null )
			child = DawnModelLoader.MaterialChild( materialOverride, reflected, vista );
		Model visual = null;
		if ( !DawnStaticDistrict.IsCollisionGuide( entry ) )
		{
			visual = basis is { } affine
				? BuildPlacementModel( entry, affine, vista, materialOverride )
				: Model.Load( child is null ? path : $"{path}/{child}" );
			if ( child == DawnModelLoader.PropLodChild && (!visual.IsValid() || visual.IsError) )
				visual = Model.Load( path );
			if ( vista && (!visual.IsValid() || visual.IsError) )
				visual = Visual( entry, reflected, basis, materialOverride ).Visual;
		}
		_models.Add( key, model = new( path, visual ) );
		_loaded.Enqueue( key );
		if ( _models.Count > MaxCachedModels )
			_models.Remove( _loaded.Dequeue() );
		return model;
	}

	private Model BuildPlacementModel( DawnAssetCatalog.Entry entry, Numerics.Matrix4x4 basis, bool vista, DawnAssetCatalog.MaterialBinding materialOverride )
	{
		try
		{
			var references = mount.Data.ReadReferences( entry );
			var primitive = mount.Data.ReadModel( entry, mount.Catalog, references, out _, vistaLod: vista );
			DawnModelLoader.BakePlacement( primitive, basis );
			var quality = vista ? DawnMaterialQuality.Preview : DawnMaterialQuality.Full;
			return DawnModelLoader.Build( $"dxmd placed {entry.Id:x16}:{basis.GetHashCode():x8}:{vista}:{materialOverride?.Id:x16}:{materialOverride?.Variant}", new( primitive.Sections, null ),
				index => DawnModelLoader.TryLoadMaterial( mount.Ident, mount.Catalog, entry, references, index, quality, materialOverride ), null );
		}
		catch ( Exception ex ) when ( ex is IOException or ArgumentException or InvalidDataException or NotSupportedException )
		{
			Log.Warning( $"Could not build the Dawn placement of '{entry.Name}'. {ex.Message}" );
			return null;
		}
	}

	private Model Collision( string path, DawnAssetCatalog.Entry entry, bool reflected, Numerics.Matrix4x4? basis )
	{
		var original = mount.Catalog.FindCollision( entry, reflected, out _ );
		if ( basis is { } affine )
			return original is null ? null : DawnStaticColliderLoader.Build( $"dxmd placed collision {original.Id:x16}:{affine.GetHashCode():x8}", original, affine );

		var shape = original is null ? null : Model.Load( $"{path}/{(reflected ? DawnModelLoader.ReflectedCollisionChild : DawnModelLoader.CollisionChild)}" );
		if ( (!shape.IsValid() || shape.IsError) && !reflected && DawnPavementCollisionLoader.IsPavement( entry ) )
			shape = Model.Load( $"mount://{mount.Ident}/{DawnPavementCollisionLoader.PathFor( entry.Id )}" );
		return shape;
	}
}
