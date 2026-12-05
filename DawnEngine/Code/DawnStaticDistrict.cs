using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnStaticDistrict
{
	internal const float CellSizeMeters = 24f;
	internal const float VistaCellSizeMeters = 256f;
	internal const int FloorRadius = 1;
	private const float FloorHeightMeters = 16f;
	private const ulong LondonMeetingRooms = 0x00e920c67dc05f3d;
	private const ulong PickupSpawnerClass = 0x00d70d07535e8d0a;
	private const ulong MultitoolModel = 0x006baead19180562;
	internal const int SharedHeight = int.MinValue;
	internal readonly record struct Cell( int X, int Y, int Height = 0 );
	internal readonly record struct Placement( ulong Source, int Row, DawnAssetCatalog.Entry Visual, Numerics.Matrix4x4 Transform, int Priority,
		DawnAssetCatalog.MaterialBinding MaterialOverride = null, string AlarmGroup = null, bool AlarmPanel = false, DawnSecurityHubData.Binding Hub = null );
	internal readonly record struct CameraLocation( Numerics.Vector3 Position, ulong ScenarioLayer );

	internal static int Distance( Cell a, Cell b ) => Math.Max( Math.Abs( a.X - b.X ), Math.Abs( a.Y - b.Y ) );
	internal static string ObjectName( ulong layer, int row ) => FormattableString.Invariant( $"DXMD {layer:x16}:{row}" );
	// The cover and collision templates use these meshes to visualize authored helper volumes.
	internal static bool IsCollisionGuide( DawnAssetCatalog.Entry entry ) => entry.Id is 0x00183f780ba1ced3 or 0x008a7154f59e3422;

	public Numerics.Vector3 Origin { get; }
	public Placement SpawnFloor { get; }
	public Placement? ElevatorFloor { get; }
	public IReadOnlyDictionary<Cell, List<Placement>> Cells { get; }
	public IReadOnlyDictionary<Cell, List<Placement>> Vista { get; }
	public IReadOnlyList<DawnMapLight.Placement> Lights { get; }
	public IReadOnlyList<DawnCinematicSequence> Cinematics { get; }
	public IReadOnlyList<DawnMapProbe.Reflection> Reflections { get; }
	public DawnMapProbe.Irradiance Irradiance { get; }
	public IReadOnlyDictionary<string, List<Numerics.Vector3>> AlarmFixtures { get; }
	public IReadOnlyDictionary<string, CameraLocation> SecurityCameras { get; }
	public IReadOnlyList<DawnLondonGuardData.Placement> LondonGuards { get; }
	public DawnMapMission Mission { get; }
	public IReadOnlyDictionary<ulong, Dictionary<Cell, List<Placement>>> ScenarioLayers { get; }
	public bool StreamByFloor { get; }
	public int PlacedEntities { get; }
	public int Placements { get; }
	public int UnsupportedFactories { get; }

	private DawnStaticDistrict( Numerics.Vector3 origin, Placement spawnFloor, Placement? elevatorFloor, Dictionary<Cell, List<Placement>> cells,
		Dictionary<Cell, List<Placement>> vista, DawnMapMission mission, Dictionary<ulong, Dictionary<Cell, List<Placement>>> scenarioLayers,
		IReadOnlyList<DawnMapLight.Placement> lights, IReadOnlyList<DawnCinematicSequence> cinematics, IReadOnlyDictionary<string, List<Numerics.Vector3>> alarmFixtures,
		IReadOnlyDictionary<string, CameraLocation> securityCameras, IReadOnlyList<DawnLondonGuardData.Placement> londonGuards,
		IReadOnlyList<DawnMapProbe.Reflection> reflections, DawnMapProbe.Irradiance irradiance,
		bool streamByFloor, int placedEntities, int placements, int unsupportedFactories )
	{
		Origin = origin;
		SpawnFloor = spawnFloor;
		ElevatorFloor = elevatorFloor;
		Cells = cells;
		Vista = vista;
		Lights = lights;
		Cinematics = cinematics;
		Reflections = reflections;
		Irradiance = irradiance;
		AlarmFixtures = alarmFixtures;
		SecurityCameras = securityCameras;
		LondonGuards = londonGuards;
		Mission = mission;
		ScenarioLayers = scenarioLayers;
		StreamByFloor = streamByFloor;
		PlacedEntities = placedEntities;
		Placements = placements;
		UnsupportedFactories = unsupportedFactories;
	}

	public static Cell CellAt( float xMeters, float yMeters, int height = 0 ) =>
		new( (int)MathF.Floor( xMeters / CellSizeMeters ), (int)MathF.Floor( yMeters / CellSizeMeters ), height );
	public static int FloorAt( float zMeters ) => (int)MathF.Floor( zMeters / FloorHeightMeters );
	public static Cell VistaCellAt( float xMeters, float yMeters ) =>
		new( (int)MathF.Floor( xMeters / VistaCellSizeMeters ), (int)MathF.Floor( yMeters / VistaCellSizeMeters ) );

	public static DawnStaticDistrict Read( DawnGameData data, DawnAssetCatalog catalog, IReadOnlyList<DawnAssetCatalog.Entry> layers,
		int spawnRow, ulong spawnModel, DawnCampaignMap map = null )
	{
		if ( layers.Count == 0 )
			throw new ArgumentException( "A campaign map must have a spawn layer.", nameof( layers ) );

		var lightClass = map?.AuthoredLighting == true ? catalog.Find( DawnMapLight.ClassId ) : null;
		DawnMapLight.Properties? lightDefaults = lightClass is null ? null : DawnMapLight.ReadDefaults( lightClass );
		var reader = new FactoryReader( data, catalog, map?.AuthoredLighting == true );
		var spawnLayer = layers[0];
		var origin = Numerics.Vector3.Zero;
		var cells = new Dictionary<Cell, List<Placement>>();
		var vista = new Dictionary<Cell, List<Placement>>();
		var scenarioLayers = new Dictionary<ulong, Dictionary<Cell, List<Placement>>>();
		var lights = new HashSet<DawnMapLight.Placement>();
		var cinematics = new List<DawnCinematicSequence>();
		var reflections = new HashSet<DawnMapProbe.Reflection>();
		DawnAssetCatalog.Entry irradiance = null;
		var alarmFixtures = new Dictionary<string, List<Numerics.Vector3>>( StringComparer.Ordinal );
		var securityCameras = new Dictionary<string, CameraLocation>( StringComparer.Ordinal );
		var baseInstances = new HashSet<(ulong Visual, Numerics.Matrix4x4 Transform)>();
		var vistaInstances = new HashSet<(ulong Visual, Numerics.Matrix4x4 Transform)>();
		bool streamByFloor = map?.StreamByFloor == true;
		var bounds = new Dictionary<DawnAssetCatalog.Entry, DawnPrimitive.Bounds?>();
		Placement floor = default;
		Placement? elevatorFloor = null;
		int placedEntities = 0;
		int placements = 0;
		DawnMapMission mission = null;
		IReadOnlyList<DawnLondonGuardData.Placement> londonGuards = [];
		foreach ( var layer in layers )
		{
			bool isMissionMaster = map?.MissionMaster == layer.Id;
			bool hasLondonGuards = map?.Ident == "london" && layer.Id == DawnLondonGuardData.LayerId;
			var (table, references) = reader.ReadTemplate( layer, isMissionMaster || hasLondonGuards, readEnvironment: isMissionMaster && map.AuthoredLighting );
			if ( layer == spawnLayer )
			{
				if ( (uint)spawnRow >= (uint)table.Count || !table.TryWorld( spawnRow, out var anchor, applyScale: true ) )
					throw new InvalidDataException( "The original map spawn placement is missing." );
				origin = anchor.Translation;
			}
			if ( isMissionMaster )
			{
				mission = DawnMapMission.Read( data, catalog, layer, table, references, map.EntryMarker, map.Elevator, map.AuthoredLighting );
				if ( lightDefaults is { } defaults )
					foreach ( var overlay in DawnMapMission.CinematicOverlays( catalog, table, references ) )
						cinematics.AddRange( DawnCinematicSequence.Read( data, catalog, overlay, defaults, origin ) );
			}
			if ( hasLondonGuards )
				londonGuards = DawnLondonGuardData.Read( table, DawnMapBlueprint.Read( catalog, layer, table, references ), references, origin );

			bool isVista = map?.VistaLayers?.Contains( layer.Id ) == true;
			Import( layer, table, references, isVista ? vista : cells, isVista ? vistaInstances : baseInstances, isVista );
		}

		if ( floor.Visual is null )
			throw new InvalidDataException( "The original map spawn floor could not be resolved." );
		if ( mission?.Lift is not null && !elevatorFloor.HasValue )
			throw new InvalidDataException( "The original elevator landing floor could not be resolved." );

		if ( mission is not null )
		{
			foreach ( var layer in mission.Triggers.SelectMany( trigger => trigger.Scenario.Layers ).DistinctBy( layer => layer.Id ) )
			{
				if ( layers.Contains( layer ) )
					continue;
				var (table, references) = reader.ReadTemplate( layer );
				var gated = new Dictionary<Cell, List<Placement>>();
				Import( layer, table, references, gated, new(), isVista: false );
				scenarioLayers.Add( layer.Id, gated );
			}
		}
		Sort( cells );
		Sort( vista );
		foreach ( var index in scenarioLayers.Values )
			Sort( index );

		return new( origin, floor, elevatorFloor, cells, vista, mission, scenarioLayers, lights.ToArray(), cinematics, alarmFixtures, securityCameras, londonGuards,
			reflections.ToArray(), irradiance is null ? null : PlanIrradiance( irradiance ), streamByFloor, placedEntities, placements, reader.UnsupportedFactories );

		DawnMapProbe.Irradiance PlanIrradiance( DawnAssetCatalog.Entry source )
		{
			// Grid density follows the playable district, without filling the skyline's bounds.
			var min = floor.Transform.Translation;
			var max = min;
			foreach ( var placements in cells.Values )
				foreach ( var placement in placements )
				{
					min = Numerics.Vector3.Min( min, placement.Transform.Translation );
					max = Numerics.Vector3.Max( max, placement.Transform.Translation );
				}
			return new( source, DawnIrradianceGrid.Plan( min, max ) );
		}

		void Import( DawnAssetCatalog.Entry layer, DawnMapTemplate table, ulong[] references, Dictionary<Cell, List<Placement>> index,
			HashSet<(ulong Visual, Numerics.Matrix4x4 Transform)> instances, bool isVista )
		{
			bool isScenario = index != cells && index != vista;
			bool importProbes = !isVista && !isScenario && map?.AuthoredLighting == true;
			bool importLights = importProbes && lightDefaults.HasValue;
			var materials = reader.ReadBindings( layer, table, references );
			for ( int row = 0; row < table.Count; row++ )
			{
				var entity = table[row];
				if ( entity.Hidden || entity.GetTransform( true ) is null || !table.TryWorld( row, out var world, applyScale: true ) )
					continue;

				if ( importProbes && entity.Factory >= 0 )
				{
					ulong source = references[entity.Factory];
					if ( source == DawnMapProbe.IrradianceClass && entity.Probe.Irradiance is { } volume
						&& reader.Find( layer, references, volume ) is { Resource.Type: DawnIrradianceGrid.ResourceType } baked )
						irradiance = baked;
					if ( source is DawnMapProbe.CubemapClass or DawnMapProbe.StreamingCubemapClass && entity.Probe.Cubemap is { } image
						&& entity.Probe.Radius is { } radius && reader.Find( layer, references, image ) is { Resource.Type: DawnTexture.ResourceType } capture )
						reflections.Add( new( capture, world.Translation - origin, radius ) );
				}

				placedEntities++;
				if ( reader.Find( layer, references, entity.Geometry ) is { Resource.Type: DawnAssetCatalog.RenderPrimitive } visual )
					Add( row, visual, world, materials.Find( row, null ) );
				// The authored multitool spawners have no PRIM attached to the scene entity.
				else if ( layer.Id == LondonMeetingRooms && row is 10481 or 10482 && entity.Factory >= 0
					&& references[entity.Factory] == PickupSpawnerClass && catalog.Find( MultitoolModel ) is { Resource.Type: DawnAssetCatalog.RenderPrimitive } multitool )
					Add( row, multitool, world, null );
				else
				{
					var factory = reader.Find( layer, references, entity.Factory );
					if ( !isVista && !isScenario && factory?.Id is DawnSecurityCamera.AlarmFixtureAspect or DawnSecurityCamera.AlarmFixtureTemplate
						&& entity.AlarmGroup is { } group )
					{
						string key = AlarmKey( group );
						if ( !alarmFixtures.TryGetValue( key, out var fixtures ) )
							alarmFixtures.Add( key, fixtures = new() );
						fixtures.Add( world.Translation - origin );
					}
					if ( importLights && DawnMapLight.IsLight( factory ) )
					{
						AddLight( entity.Light, world );
						continue;
					}
					foreach ( var instance in reader.ExpandPlacement( layer, references, entity, factory, depth: 0 ) )
					{
						var transform = instance.Transform * world;
						if ( instance.Visual is { } model )
							Add( row, model, transform, materials.Find( row, instance.Path ) ?? instance.MaterialOverride );
						else if ( importLights && instance.Light is { } light )
							AddLight( light, transform );
					}
				}
			}
			string AlarmKey( int group ) => FormattableString.Invariant( $"{layer.Id:x16}:{group:x8}" );

			void AddLight( DawnMapLight.Properties values, Numerics.Matrix4x4 world )
			{
				world.Translation -= origin;
				if ( UsableTransform( world ) && DawnMapLight.Place( values, lightDefaults.Value, world ) is { } light )
					lights.Add( light );
			}
			void Add( int row, DawnAssetCatalog.Entry visual, Numerics.Matrix4x4 world, DawnAssetCatalog.MaterialBinding materialOverride )
			{
				if ( visual.Name.Contains( "/meta_objects/", StringComparison.OrdinalIgnoreCase ) || reader.IsSceneHelper( visual ) || !UsableTransform( world ) )
					return;
				if ( IsCollisionGuide( visual ) && (isVista || catalog.FindCollision( visual, world.GetDeterminant() < 0f, out _ ) is null) )
					return;
				world.Translation -= origin;
				var key = (visual.Id, world);
				if ( isScenario && baseInstances.Contains( key ) )
					return;
				var cell = isVista ? VistaCellAt( world.M41, world.M42 ) : CellAt( world.M41, world.M42, streamByFloor ? HeightOf( visual, world ) : 0 );
				bool isSpawn = layer == spawnLayer && row == spawnRow && visual.Id == spawnModel;
				bool isLanding = map?.Elevator is { } link && link.LandingLayer == layer.Id && link.LandingRow == row && link.LandingModel == visual.Id;
				if ( !instances.Add( key ) )
				{
					if ( isSpawn || isLanding )
						SetFloor( index[cell].Find( item => item.Visual.Id == visual.Id && item.Transform == world ), isSpawn, isLanding );
					return;
				}
				bool panel = visual.Id is DawnAlarmPanel.BodyId or DawnAlarmPanel.PlateId
					&& reader.Find( layer, references, table[row].Factory )?.Id is DawnAlarmPanel.AspectId or DawnAlarmPanel.TemplateId;
				if ( !isVista && visual.Id == DawnSecurityCamera.ModelId )
					securityCameras.TryAdd( ObjectName( layer.Id, row ), new( world.Translation, isScenario ? layer.Id : 0 ) );
				string alarmGroup = (panel || visual.Id == DawnSecurityCamera.ModelId) && table[row].AlarmGroup is { } group ? AlarmKey( group ) : null;
				var hub = visual.Id == DawnSecurityHubData.LaptopId ? SecurityHub( row ) : null;
				var placement = new Placement( layer.Id, row, visual, world, Priority( visual ), materialOverride, alarmGroup, panel, hub );
				SetFloor( placement, isSpawn, isLanding );
				if ( !index.TryGetValue( cell, out var list ) )
					index.Add( cell, list = new() );
				list.Add( placement );
				placements++;
			}

			DawnSecurityHubData.Binding SecurityHub( int row )
			{
				uint password = DawnSecurityHubData.PasswordKey( layer.Id, row );
				var source = table[row];
				if ( password == 0 || source.SecurityCameras is not { Length: > 0 } cameras
					|| reader.Find( layer, references, source.Factory )?.Name.Contains( "zsecurityhubcamerasapplication.class]", StringComparison.OrdinalIgnoreCase ) != true )
					return null;

				var linkedCameras = cameras.Where( target => target >= 0 ).Select( target => ObjectName( layer.Id, target ) ).Distinct().ToArray();
				var linkedAlarms = (source.SecurityAlarmPanels ?? []).Where( target => target >= 0 && table[target].AlarmGroup.HasValue )
					.Select( target => AlarmKey( table[target].AlarmGroup.Value ) ).Distinct().ToArray();
				return linkedCameras.Length > 0 ? new( password, linkedCameras, linkedAlarms ) : null;
			}
		}

		int HeightOf( DawnAssetCatalog.Entry visual, Numerics.Matrix4x4 world )
		{
			if ( !bounds.TryGetValue( visual, out var local ) )
			{
				try
				{
					using var resource = DawnHeaderLibrary.OpenResource( visual.Archive, visual.Library, visual.Resource );
					local = DawnPrimitive.ReadBounds( resource );
				}
				catch ( Exception ex ) when ( ex is IOException or InvalidDataException ) { local = null; }
				bounds.Add( visual, local );
			}
			if ( local is not { } shape )
				return SharedHeight;
			var delta = shape.Max - shape.Min;
			float extent = MathF.Abs( world.M13 ) * delta.X + MathF.Abs( world.M23 ) * delta.Y + MathF.Abs( world.M33 ) * delta.Z;
			if ( extent >= FloorHeightMeters )
				return SharedHeight;
			float height = Numerics.Vector3.Transform( (shape.Min + shape.Max) * 0.5f, world ).Z;
			return float.IsFinite( height ) ? FloorAt( height ) : SharedHeight;
		}

		void SetFloor( Placement part, bool isSpawn, bool isLanding )
		{
			if ( isSpawn )
				floor = part;
			if ( isLanding )
				elevatorFloor = part;
		}
	}

	private static void Sort( Dictionary<Cell, List<Placement>> index )
	{
		foreach ( var parts in index.Values )
			parts.Sort( ( a, b ) => a.Priority.CompareTo( b.Priority ) );
	}

	private static int Priority( DawnAssetCatalog.Entry visual )
	{
		var name = visual.Name;
		if ( name.Contains( "floor", StringComparison.OrdinalIgnoreCase ) || name.Contains( "pavement", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "road", StringComparison.OrdinalIgnoreCase ) || name.Contains( "terrain", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "stair", StringComparison.OrdinalIgnoreCase ) || name.Contains( "catwalk", StringComparison.OrdinalIgnoreCase ) )
			return 0;
		return name.Contains( "/20_structure/", StringComparison.OrdinalIgnoreCase ) ? 1 : 2;
	}

	private static bool UsableTransform( Numerics.Matrix4x4 world )
	{
		float determinant = world.GetDeterminant();
		return float.IsFinite( determinant ) && MathF.Abs( determinant ) > 1e-6f && float.IsFinite( world.Translation.LengthSquared() );
	}

	private sealed class FactoryReader( DawnGameData data, DawnAssetCatalog catalog, bool readLighting )
	{
		internal sealed record EntityPath( int Row, EntityPath Child = null );
		internal readonly record struct Instance( DawnAssetCatalog.Entry Visual, Numerics.Matrix4x4 Transform, DawnMapLight.Properties? Light = null,
			EntityPath Path = null, DawnAssetCatalog.MaterialBinding MaterialOverride = null );

		internal sealed class MaterialBindings
		{
			private readonly Dictionary<int, List<(EntityPath Tail, DawnAssetCatalog.MaterialBinding Material)>> _byRow = new();

			public void Add( EntityPath path, DawnAssetCatalog.MaterialBinding material )
			{
				if ( !_byRow.TryGetValue( path.Row, out var targets ) )
					_byRow.Add( path.Row, targets = new() );
				targets.Add( (path.Child, material) );
			}

			public DawnAssetCatalog.MaterialBinding Find( int row, EntityPath child )
			{
				if ( !_byRow.TryGetValue( row, out var targets ) )
					return null;
				for ( int i = targets.Count - 1; i >= 0; i-- )
					if ( Contains( targets[i].Tail, child ) )
						return targets[i].Material;
				return null;
			}

			private static bool Contains( EntityPath target, EntityPath instance ) => target is null
				|| (instance is not null && target.Row == instance.Row && Contains( target.Child, instance.Child ));
		}

		private readonly Dictionary<DawnAssetCatalog.Entry, IReadOnlyList<Instance>> _factories = new();
		private readonly Dictionary<DawnAssetCatalog.Entry, DawnAssetCatalog.Entry> _aspects = new();
		private readonly Dictionary<DawnAssetCatalog.Entry, IReadOnlyDictionary<string, EntityPath>> _exposed = new();
		private readonly Dictionary<DawnAssetCatalog.Entry, GeometryInterface> _geometryInterfaces = new();
		private readonly Dictionary<(DawnAssetCatalog.Entry Entry, uint Property), EntityPath[]> _geometryPaths = new();
		private readonly HashSet<DawnAssetCatalog.Entry> _active = new();
		private readonly HashSet<DawnAssetCatalog.Entry> _unsupported = new();
		private readonly Dictionary<DawnAssetCatalog.Entry, bool> _visibilityHelpers = new();
		private sealed record GeometryInterface( DawnMapTemplate Table, ulong[] References, DawnMapBlueprint.PropertyAlias[] Aliases );

		public int UnsupportedFactories => _unsupported.Count;

		public bool IsSceneHelper( DawnAssetCatalog.Entry visual )
		{
			// This volume belongs to the security camera's activated light effect.
			if ( visual.Id == DawnSecurityCamera.ConeId )
				return true;
			// Destructible props use this empty replacement state in Dawn.
			if ( visual.Name.Equals( "[assembly:/objects/base/nocoll_clutter/base_models/nocoll_vanish.wl2?/nocoll_vanish.prim].pc_prim", StringComparison.OrdinalIgnoreCase ) )
				return true;
			if ( !visual.Name.Contains( "occluder", StringComparison.OrdinalIgnoreCase )
				&& !visual.Name.Contains( "onewayvisibility", StringComparison.OrdinalIgnoreCase ) )
				return false;
			if ( _visibilityHelpers.TryGetValue( visual, out bool helper ) )
				return helper;

			var materials = data.ReadReferences( visual ).Select( id => catalog.Resolve( visual, id ) )
				.Where( entry => entry?.Resource.Type is DawnAssetCatalog.MaterialInstance or DawnAssetCatalog.MaterialTemplate ).ToArray();
			// Portal and occlusion geometry is authored for Dawn's visibility system.
			return _visibilityHelpers[visual] = materials.Length > 0 && materials.All( entry =>
				entry.Name.Equals( "[assembly:/_glacier/collision.mi].pc_mi", StringComparison.OrdinalIgnoreCase )
				|| entry.Name.EndsWith( "/pb_umbraoccluder.mi].pc_mi", StringComparison.OrdinalIgnoreCase )
				|| entry.Name.EndsWith( "/lon_occluder_shell_a.mi].pc_mi", StringComparison.OrdinalIgnoreCase ) );
		}

		public IReadOnlyList<Instance> ExpandPlacement( DawnAssetCatalog.Entry owner, ulong[] references, DawnMapTemplate.Row row,
			DawnAssetCatalog.Entry factory, int depth )
		{
			var instances = Expand( factory, depth );
			if ( instances.Count == 0 || row.ModelProperties is null )
				return instances;

			Instance[] placed = null;
			foreach ( var (property, reference) in row.ModelProperties )
			{
				var paths = GeometryPaths( factory, property, depth );
				if ( paths.Length == 0 )
					continue;
				var visual = Find( owner, references, reference );
				for ( int i = 0; i < instances.Count; ++i )
				{
					var instance = placed is null ? instances[i] : placed[i];
					if ( instance.Visual is not null && paths.Contains( instance.Path ) )
					{
						placed ??= instances.ToArray();
						placed[i] = instance with { Visual = visual };
					}
				}
			}
			return placed ?? instances;
		}

		private IReadOnlyList<Instance> Expand( DawnAssetCatalog.Entry entry, int depth )
		{
			if ( entry is null )
				return [];
			if ( entry.Id == DawnSecurityCamera.AspectId && catalog.Find( DawnSecurityCamera.ModelId ) is { Resource.Type: DawnAssetCatalog.RenderPrimitive } camera )
				return [new( camera, Numerics.Matrix4x4.Identity )];
			if ( entry.Resource.Type == DawnAssetCatalog.RenderPrimitive )
				return [new( entry, Numerics.Matrix4x4.Identity )];
			if ( entry.Resource.Type == DawnMapTemplate.AspectType )
				entry = ResolveAspect( entry );
			if ( entry?.Resource.Type != DawnMapTemplate.Type )
				return [];
			if ( depth >= 16 || entry.Name.Contains( ".overlay]", StringComparison.OrdinalIgnoreCase ) )
			{
				_unsupported.Add( entry );
				return [];
			}
			if ( _factories.TryGetValue( entry, out var cached ) )
				return cached;
			if ( !_active.Add( entry ) )
			{
				_unsupported.Add( entry );
				return [];
			}

			try
			{
				var (table, references) = ReadTemplate( entry );
				var materials = ReadBindings( entry, table, references );
				var result = new List<Instance>();
				for ( int child = 0; child < table.Count; child++ )
				{
					var row = table[child];
					if ( row.Hidden || !table.TryRelativeToRoot( child, out var local, applyScale: true ) )
						continue;
					if ( child == table.Root && table.Count == 1 )
						local = row.GetTransform( true ) ?? Numerics.Matrix4x4.Identity;
					if ( !UsableTransform( local ) )
						continue;

					if ( Find( entry, references, row.Geometry ) is { Resource.Type: DawnAssetCatalog.RenderPrimitive } visual )
						result.Add( new( visual, local, Path: new( child ), MaterialOverride: materials.Find( child, null ) ) );
					else
					{
						var factory = Find( entry, references, row.Factory );
						if ( readLighting && DawnMapLight.IsLight( factory ) )
							result.Add( new( null, local, row.Light ) );
						else
							foreach ( var instance in ExpandPlacement( entry, references, row, factory, depth + 1 ) )
								result.Add( instance with
								{
									Transform = instance.Transform * local,
									Path = instance.Visual is null ? null : new( child, instance.Path ),
									MaterialOverride = materials.Find( child, instance.Path ) ?? instance.MaterialOverride
								} );
					}
				}
				return _factories[entry] = result;
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or EndOfStreamException or FileNotFoundException )
			{
				_unsupported.Add( entry );
				return _factories[entry] = [];
			}
			finally
			{
				_active.Remove( entry );
			}
		}

		private EntityPath[] GeometryPaths( DawnAssetCatalog.Entry entry, uint property, int depth )
		{
			if ( depth >= 16 )
				return [];
			if ( entry?.Resource.Type == DawnMapTemplate.AspectType )
				entry = ResolveAspect( entry );
			if ( entry?.Resource.Type == DawnAssetCatalog.RenderPrimitive )
				return property == DawnMapTemplate.GeometryProperty ? [null] : [];
			if ( entry?.Resource.Type != DawnMapTemplate.Type )
				return [];
			var key = (entry, property);
			if ( _geometryPaths.TryGetValue( key, out var cached ) )
				return cached;
			_geometryPaths.Add( key, [] );
			if ( ReadGeometryInterface( entry ) is not { } definition )
				return [];

			var routes = new List<EntityPath>();
			bool hasAlias = false;
			foreach ( var alias in definition.Aliases )
			{
				if ( alias.Name != property || (uint)alias.Row >= (uint)definition.Table.Count )
					continue;
				hasAlias = true;
				var row = definition.Table[alias.Row];
				if ( alias.Property == DawnMapTemplate.GeometryProperty && HasModel( entry, definition.References, row ) )
					routes.Add( new( alias.Row ) );
				else
				{
					var factory = Find( entry, definition.References, row.Factory );
					foreach ( var child in GeometryPaths( factory, alias.Property, depth + 1 ) )
						routes.Add( new( alias.Row, child ) );
				}
			}
			int root = definition.Table.Root;
			if ( !hasAlias && property == DawnMapTemplate.GeometryProperty && HasModel( entry, definition.References, definition.Table[root] ) )
				routes.Add( new( root ) );
			return _geometryPaths[key] = routes.ToArray();
		}

		private bool HasModel( DawnAssetCatalog.Entry entry, ulong[] references, DawnMapTemplate.Row row ) =>
			Find( entry, references, row.Geometry )?.Resource.Type == DawnAssetCatalog.RenderPrimitive;

		private GeometryInterface ReadGeometryInterface( DawnAssetCatalog.Entry entry )
		{
			if ( _geometryInterfaces.TryGetValue( entry, out var cached ) )
				return cached;
			try
			{
				var (table, references) = ReadTemplate( entry, readModelProperties: false );
				var blueprint = Find( entry, references, table.Blueprint );
				using var stream = DawnHeaderLibrary.OpenResource( blueprint.Archive, blueprint.Library, blueprint.Resource );
				var aliases = DawnMapBlueprint.ReadPropertyAliases( stream, table.Count, table.Root );
				return _geometryInterfaces[entry] = new( table, references, aliases );
			}
			catch ( Exception ex ) when ( ex is IOException or InvalidDataException )
			{
				return _geometryInterfaces[entry] = null;
			}
		}

		public MaterialBindings ReadBindings( DawnAssetCatalog.Entry entry, DawnMapTemplate table, ulong[] references )
		{
			var bindings = new MaterialBindings();
			for ( int row = 0; row < table.Count; row++ )
			{
				var entity = table[row];
				if ( entity.MaterialTargets is not { Length: > 0 }
					|| Find( entry, references, entity.Factory ) is not { Resource.Type: DawnAssetCatalog.MaterialTemplate or DawnAssetCatalog.MaterialInstance } material )
					continue;
				var binding = catalog.BindMaterial( material, entity.MaterialParameters );
				foreach ( var target in entity.MaterialTargets )
					if ( ResolvePath( entry, table, references, target ) is { } path )
						bindings.Add( path, binding );
			}
			return bindings;
		}

		private EntityPath ResolvePath( DawnAssetCatalog.Entry entry, DawnMapTemplate table, ulong[] references, DawnMapTemplate.EntityReference target )
		{
			if ( target.Row < 0 )
				return null;
			if ( target.ExposedName is null )
				return new( target.Row );

			var factory = Find( entry, references, table[target.Row].Factory );
			if ( factory?.Resource.Type == DawnMapTemplate.AspectType )
				factory = ResolveAspect( factory );
			if ( factory?.Resource.Type != DawnMapTemplate.Type )
				return null;
			var child = ExposedPaths( factory )?.GetValueOrDefault( target.ExposedName );
			return child is null ? null : new( target.Row, child );
		}

		private IReadOnlyDictionary<string, EntityPath> ExposedPaths( DawnAssetCatalog.Entry entry )
		{
			if ( _exposed.TryGetValue( entry, out var cached ) )
				return cached;
			// Also mark templates in progress, as exposed entities can refer back to them.
			_exposed.Add( entry, null );
			try
			{
				var (table, references) = ReadTemplate( entry );
				var blueprint = Find( entry, references, table.Blueprint );
				using var stream = DawnHeaderLibrary.OpenResource( blueprint.Archive, blueprint.Library, blueprint.Resource );
				var targets = DawnMapBlueprint.ReadExposed( stream, table.Count, table.Root );
				var paths = new Dictionary<string, EntityPath>( StringComparer.Ordinal );
				foreach ( var (name, target) in targets )
					if ( ResolvePath( entry, table, references, target ) is { } path )
						paths.Add( name, path );
				return _exposed[entry] = paths;
			}
			catch ( Exception ex ) when ( ex is IOException or InvalidDataException )
			{
				return null;
			}
		}

		private DawnAssetCatalog.Entry ResolveAspect( DawnAssetCatalog.Entry aspect, int depth = 0 )
		{
			if ( depth >= 16 )
				return null;
			if ( _aspects.TryGetValue( aspect, out var value ) )
				return value;

			// Streaming and activation aspects can wrap a second aspect instead of the template.
			_aspects.Add( aspect, null );
			var factories = data.ReadReferences( aspect ).Select( id => catalog.Resolve( aspect, id ) )
				.Where( item => item?.Resource.Type is DawnMapTemplate.Type or DawnMapTemplate.AspectType ).Distinct().ToArray();
			var templates = factories.Where( item => item.Resource.Type == DawnMapTemplate.Type ).Take( 2 ).ToArray();
			if ( templates.Length == 1 )
				return _aspects[aspect] = templates[0];
			if ( templates.Length == 0 && factories.Length == 1 )
				return _aspects[aspect] = ResolveAspect( factories[0], depth + 1 );
			if ( factories.Length > 1 )
				_unsupported.Add( aspect );
			return null;
		}

		public (DawnMapTemplate Table, ulong[] References) ReadTemplate( DawnAssetCatalog.Entry entry, bool readLogic = false, bool readModelProperties = true,
			bool readEnvironment = false )
		{
			var references = data.ReadReferences( entry );
			using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
			var table = DawnMapTemplate.Read( stream, references.Length, readLogic, readLighting, readModelProperties ? ResourceType : null, readEnvironment );
			if ( Find( entry, references, table.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType )
				throw new InvalidDataException( $"The entity blueprint for '{entry.Name}' could not be resolved." );
			return (table, references);

			uint ResourceType( int index ) => Find( entry, references, index )?.Resource.Type ?? 0;
		}

		public DawnAssetCatalog.Entry Find( DawnAssetCatalog.Entry owner, ulong[] refs, int index ) =>
			(uint)index < (uint)refs.Length ? catalog.Resolve( owner, refs[index] ) : null;
	}
}
