using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal enum DawnPragueExtension
{
	None,
	Promenade,
	Connected,
	Metro,
	WaterfrontLink
}

/// <summary>An opt-in Modern District sidewalk test. Uses only a bounded set of verified authored placements.</summary>
internal sealed class DawnPraguePreviewLoader( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry source, bool extendedRoute = false, bool patrol = false, bool architecture = false, bool southTurn = false, DawnPragueExtension extension = DawnPragueExtension.None ) : SceneLoader<GameMount>
{
	private const ulong ModernDistrict = 0x0096e1c53b6e7d3a;
	private const int SpawnSidewalkRow = 24524;
	private static readonly int[] PreviewRows = [24524, 24353, 24295, 24382, 24381, 24357, 25363, 25362, 22835, 22837, 23028, 23025, 22836, 23871];

	private static readonly int[] RouteRows = [24523, 24419, 24402, 24421, 24288, 24292, 24429, 24427, 24363, 24354, 25172, 23687, 23690, 23688];

	private static readonly int[] ArchitectureRows = [16527, 23865, 16532, 16530, 16531, 29052, 16534, 29047, 21168, 29060, 29055];

	private static readonly (int Row, ulong Visual, (ulong Factory, int Child)[] Path)[] MetroPieces =
	[
		(11069, 0x002d001b55d4c2a1, [(0x005cdf39b57ee481, 18), (0x0003ee42a6bbe799, 0)]),
		(21708, 0x00f4566e284634fc, [(0x00d326de9e001c05, 7), (0x0016ffc23d7e9e23, 0)]),
		(21710, 0x00f4566e284634fc, [(0x00d326de9e001c05, 7), (0x0016ffc23d7e9e23, 0)]),
		(21711, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21713, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21716, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21718, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21720, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21721, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21722, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21724, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21726, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21727, 0x007851afb164fb0e, [(0x005978a4ac3648b3, 1), (0x00a5e1138947329c, 0)]),
		(21887, 0x001cc29c0b339a6e, [(0x00d60dbee5dfb2fa, 0), (0x0038da72e58469e0, 0)]),
		(21761, 0x00351ba7045d4698, [(0x00d8c949de2ecc58, 56), (0x00739c37aea60026, 0)]),
		(21762, 0x00b726f064d4c858, [(0x00124e0641cfa05b, 8), (0x00984153bda39aaf, 0)]),
		(21766, 0x00b726f064d4c858, [(0x00124e0641cfa05b, 8), (0x00984153bda39aaf, 0)]),
		(21767, 0x005b78b9fe4b98d8, [(0x0096c6797781afaf, 6), (0x009399248c11817c, 0)]),
		(21768, 0x00b726f064d4c858, [(0x00124e0641cfa05b, 8), (0x00984153bda39aaf, 0)]),
		(21774, 0x00cbcf86b83c03a6, [(0x00fb249be4933f60, 2), (0x0020f2328ce55b6d, 0)]),
		(21776, 0x00cbcf86b83c03a6, [(0x00fb249be4933f60, 2), (0x0020f2328ce55b6d, 0)]),
		(21777, 0x00cbcf86b83c03a6, [(0x00fb249be4933f60, 2), (0x0020f2328ce55b6d, 0)]),
		(21779, 0x00cbcf86b83c03a6, [(0x00fb249be4933f60, 2), (0x0020f2328ce55b6d, 0)]),
		(21796, 0x000c5a1564408a59, [(0x0088d1e3db5c7370, 4), (0x008e688dc34b9b24, 0)]),
		(21804, 0x0069d0dea49ed600, [(0x0011ff3bdf5e1dee, 17), (0x0050c6742abd6925, 0)]),
		(21805, 0x005c7d4a405a3091, [(0x00920208b61032de, 7), (0x006f91038e1de87e, 0)]),
		(21806, 0x005c7d4a405a3091, [(0x00920208b61032de, 7), (0x006f91038e1de87e, 0)]),
		(21816, 0x00c8647b71ac1ccf, [(0x0070741c7a80ec1d, 7), (0x00f262e58dd95cb8, 0)]),
		(21817, 0x00c8647b71ac1ccf, [(0x0070741c7a80ec1d, 7), (0x00f262e58dd95cb8, 0)]),
		(21832, 0x00a8f902973cff94, [(0x0038a6038fdcc0ae, 21), (0x00e7af84ae2692a4, 0)]),
		(21847, 0x00426fb36a520526, [(0x00a32ed9399e4219, 1), (0x0059f052fdffc8c8, 0)]),
		(21850, 0x000396d85a82708f, [(0x009e7b350d6ab6b4, 49), (0x0056c9366dcb0042, 0)]),
		(21852, 0x000ee38ae9efdfa4, [(0x00910521a3d86bd6, 7), (0x00e7f9b31376effd, 0)])
	];
	private static readonly HashSet<ulong> MetroVisuals = MetroPieces.Select( p => p.Visual ).ToHashSet();
	internal static bool IsMetroVisual( ulong id ) => MetroVisuals.Contains( id );
	internal static bool IsMetroCollider( ulong id ) => IsMetroVisual( id ) && id is not (0x00f4566e284634fc or 0x007851afb164fb0e);

	private static readonly (int Row, ulong Visual, (ulong Factory, int Child)[] Path)[] PlazaPieces =
	[
		(21975, 0x003561c964fa2195, [(0x000500347c10796d, 101), (0x00039f5e1a227f75, 0)]),
		(22560, 0x00b5080d38bd5888, [(0x0020499aa479822b, 13), (0x0051b149180fe184, 0)])
	];

	private static readonly (int Row, ulong Visual, (ulong Factory, int Child)[] Path)[] WaterfrontRoad =
	[
		(22693061, 0x00bce4e666b85893, [(0x00eb8ce280b321a1, 61), (0x00a862854f2283f3, 0)]),
		(22693067, 0x0081a211638ea32e, [(0x00eb8ce280b321a1, 67), (0x00e258e9aa1cb126, 0)])
	];

	private static readonly (int Row, ulong Factory, int Child, ulong Visual)[] ShopFacade =
	[
		(24229, 0x00d6a1e9dc3e054a, 35, 0x004e49bf37f5d3f7),
		(24229, 0x00d6a1e9dc3e054a, 40, 0x0032014c8708ef9a),
		(24229, 0x00d6a1e9dc3e054a, 41, 0x00e4bd54d566fda6)
	];

	public override string Title => extension == DawnPragueExtension.WaterfrontLink ? "Prague Modern District - Waterfront to Promenade" : extension == DawnPragueExtension.Metro ? "Prague Modern District - Metro Station" : extension == DawnPragueExtension.Connected ? "Prague Modern District - Connected Preview" : extension == DawnPragueExtension.Promenade ? "Prague Modern District - Promenade Preview" : southTurn ? "Prague Modern District - South Turn" : architecture ? "Prague Modern District - Architecture Preview" : patrol ? "Prague Modern District - Chikane Patrol" : extendedRoute ? "Prague Modern District - Sidewalk Route" : "Prague Modern District - Sidewalk Preview";

	internal static void Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog )
	{
		if ( catalog.Find( ModernDistrict ) is not { Resource.Type: DawnMapTemplate.Type } map )
			return;

		context.Add( ResourceType.Scene, "maps/prague_waterfront_link.scene", new DawnPraguePreviewLoader( data, catalog, map, extendedRoute: true, patrol: true, architecture: true, southTurn: true, extension: DawnPragueExtension.WaterfrontLink ) );
		context.Add( ResourceType.Scene, "maps/prague_metro_preview.scene", new DawnPraguePreviewLoader( data, catalog, map, extendedRoute: true, architecture: true, southTurn: true, extension: DawnPragueExtension.Metro ) );
		context.Add( ResourceType.Scene, "maps/prague_connected_preview.scene", new DawnPraguePreviewLoader( data, catalog, map, extendedRoute: true, patrol: true, architecture: true, southTurn: true, extension: DawnPragueExtension.Connected ) );
		context.Add( ResourceType.Scene, "maps/prague_promenade_preview.scene", new DawnPraguePreviewLoader( data, catalog, map, extendedRoute: true, patrol: true, architecture: true, southTurn: true, extension: DawnPragueExtension.Promenade ) );
		context.Add( ResourceType.Scene, "maps/prague_south_turn.scene", new DawnPraguePreviewLoader( data, catalog, map, true, true, true, true ) );
		context.Add( ResourceType.Scene, "maps/prague_architecture_preview.scene", new DawnPraguePreviewLoader( data, catalog, map, true, true, true ) );
		context.Add( ResourceType.Scene, "maps/prague_sidewalk_route.scene", new DawnPraguePreviewLoader( data, catalog, map, true ) );
		context.Add( ResourceType.Scene, "maps/prague_chikane_patrol.scene", new DawnPraguePreviewLoader( data, catalog, map, true, true ) );
		context.Add( ResourceType.Scene, "maps/prague_sidewalk_preview.scene", new DawnPraguePreviewLoader( data, catalog, map ) );
	}

	protected override void BuildScene()
	{
		var (table, references) = Read( source );
		IEnumerable<int> rows = extendedRoute ? PreviewRows.Concat( RouteRows ) : PreviewRows;
		if ( architecture )
			rows = rows.Concat( ArchitectureRows );
		if ( southTurn )
			rows = rows.Append( 24433 );
		if ( extension != DawnPragueExtension.None )
			rows = rows.Concat( new[] { 24438, 24274, 24348, 24378, 24301 } );
		if ( table.Count <= rows.Max() || Resolve( source, references, table.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType )
			throw new InvalidDataException( "Prague preview requires the original Modern District entity table." );

		var placements = new List<(int Row, DawnAssetCatalog.Entry Model, Numerics.Matrix4x4 World)>();
		foreach ( int index in rows )
		{
			var row = table[index];
			if ( row.Hidden || row.Local is null || !table.TryWorld( index, out var world ) )
				continue;

			var model = Resolve( source, references, row.Geometry );
			if ( model?.Resource.Type != DawnAssetCatalog.RenderPrimitive )
			{
				var aspect = Resolve( source, references, row.Factory );
				var leaf = ReadLeaf( aspect );
				if ( leaf is null )
					continue;
				(model, var offset) = leaf.Value;
				world = offset * world;
			}

			if ( model.Name.Contains( "/meta_objects/", StringComparison.OrdinalIgnoreCase ) )
				continue;
			placements.Add( (index, model, world) );
		}

		if ( architecture )
			foreach ( var part in ShopFacade )
			{
				if ( TryReadFacadePart( table, references, part, out var visual, out var world ) )
					placements.Add( (part.Row * 1000 + part.Child, visual, world) );
			}

		if ( extension != DawnPragueExtension.None )
			foreach ( var part in PlazaPieces )
			{
				if ( TryReadStaticPath( table, references, part, out var visual, out var world ) )
					placements.Add( (part.Row, visual, world) );
			}
		bool startOnMetro = extension == DawnPragueExtension.Metro;
		if ( startOnMetro )
			foreach ( var part in MetroPieces )
			{
				if ( TryReadStaticPath( table, references, part, out var visual, out var world, applyScale: true ) )
					placements.Add( (part.Row, visual, world) );
			}

		if ( extension == DawnPragueExtension.WaterfrontLink )
		{
			foreach ( var part in WaterfrontRoad )
			{
				if ( TryReadStaticPath( table, references, (22693, part.Visual, part.Path), out var visual, out var world ) )
					placements.Add( (part.Row, visual, world) );
			}
		}

		var anchor = placements.Find( p => p.Row == SpawnSidewalkRow );
		if ( anchor.Model?.Id != 0x00fc0e8c81540a97 )
			throw new InvalidDataException( "The original Prague preview sidewalk could not be resolved." );

		var origin = anchor.World.Translation;
		var root = new GameObject( true, extendedRoute ? "Prague Sidewalk Route" : "Prague Sidewalk Preview" );
		var spawn = (Vector3?)null;
		bool promenadeFloor = false;
		int metroRoutePieces = 0;
		int waterfrontFloors = 0;

		foreach ( var placed in placements )
		{
			var matrix = placed.World;
			matrix.Translation -= origin;
			bool reflected = startOnMetro && IsMetroVisual( placed.Model.Id ) && matrix.GetDeterminant() < 0f;
			if ( reflected )
				matrix = Numerics.Matrix4x4.CreateScale( 1f, -1f, 1f ) * matrix;
			if ( !Numerics.Matrix4x4.Decompose( matrix, out var scale, out var q, out var position )
				|| scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0 )
				continue;
			string path = reflected ? DawnModelLoader.ReflectedPath( placed.Model.Id ) : placed.Model.MountPath;
			var mountPath = $"mount://{Host.Ident}/{path}";
			if ( Model.Load( mountPath ) is not { IsValid: true, IsError: false } model )
				continue;

			var obj = new GameObject( true, $"Prague {placed.Row}" ) { Parent = root };
			var placement = new Transform( Units( position ), new Rotation( q.X, q.Y, q.Z, q.W ), new Vector3( scale.X, scale.Y, scale.Z ) );
			obj.WorldTransform = placement;
			obj.AddComponent<ModelRenderer>().Model = model;

			bool waterfrontRoad = placed.Row is 22693061 or 22693067;
			if ( !waterfrontRoad && !DawnPavementCollisionLoader.IsPavement( placed.Model ) && !(architecture && DawnPavementCollisionLoader.IsArchitecture( placed.Model )) )
				continue;
			var shapePath = waterfrontRoad ? FormattableString.Invariant( $"collision/praguewaterfront/{placed.Model.Id:x16}.vmdl" ) : DawnPavementCollisionLoader.PathFor( placed.Model.Id, reflected );
			if ( Model.Load( $"mount://{Host.Ident}/{shapePath}" ) is { IsValid: true, IsError: false } shape )
			{
				obj.AddComponent<ModelCollider>().Model = shape;
				if ( waterfrontRoad )
					waterfrontFloors++;
				if ( placed.Row == 22560 )
					promenadeFloor = true;
				if ( placed.Row is 11069 or 21804 or 21850 )
					metroRoutePieces++;
			}
			else if ( placed.Row == SpawnSidewalkRow )
				throw new InvalidDataException( "The sidewalk spawn is missing its mounted collider." );
			if ( placed.Row == SpawnSidewalkRow && FindSpawnSurface( data, catalog, placed.Model ) is { } point )
				spawn = placement.PointToWorld( point ) + Vector3.Up * 40;
		}

		if ( spawn is not { } spawnPosition )
			throw new InvalidDataException( "Prague preview has no safe pavement spawn." );

		if ( extension != DawnPragueExtension.None && !promenadeFloor )
			throw new InvalidDataException( "The original promenade floor is required for this spawn." );

		if ( startOnMetro && metroRoutePieces != 3 )
			throw new InvalidDataException( "The original metro hall, stairs and platform colliders are required." );

		bool startOnWaterfront = extension == DawnPragueExtension.WaterfrontLink;
		if ( startOnWaterfront && waterfrontFloors != WaterfrontRoad.Length )
			throw new InvalidDataException( "The original waterfront approach and road are required." );
		var (name, positionAtSpawn, yaw) = extension switch
		{
			DawnPragueExtension.Metro => ("Metro Hall Spawn", Units( new Numerics.Vector3( 184.0022f, -128.3052f, -10.28275f ) - origin ) + Vector3.Up * 40, 180f),
			DawnPragueExtension.WaterfrontLink => ("Waterfront to Promenade Spawn", Units( new Numerics.Vector3( 204.31f, -18.98f, -0.974f ) - origin ) + Vector3.Up * 40, -90f),
			DawnPragueExtension.Promenade => ("Promenade Spawn", new Vector3( 1254.331f, -2423.858f, -7.9527f ), 0f),
			_ => ("Sidewalk Spawn", spawnPosition, extendedRoute ? -80f : 0f)
		};
		var entry = new GameObject( true, name )
		{
			Parent = root,
			WorldPosition = positionAtSpawn,
			WorldRotation = Rotation.From( 0, yaw, 0 )
		};
		// The parent Sandbox game owns player creation, cameras and respawning.
		entry.AddComponent<SpawnPoint>().Priority = 10;

		if ( extension is DawnPragueExtension.Connected or DawnPragueExtension.WaterfrontLink )
			DawnPragueWaveEmitter.AddOriginalWaterfrontEmitter( root, table, source, references, catalog, origin );


		if ( patrol )
		{
			var nav = root.Scene.NavMesh;
			nav.IsEnabled = true;
			nav.AgentHeight = DawnNpcMotion.Height;
			nav.AgentRadius = DawnNpcMotion.Radius;
			nav.AgentStepSize = DawnNpcMotion.StepHeight;
			nav.GenerateLinks = false;
			nav.ExcludedBodies.Add( "npc" );
			AddPatrol( root, spawnPosition );
		}

		var ambient = new GameObject( true, "Preview Ambient Light" ) { Parent = root };
		ambient.AddComponent<AmbientLight>().Color = Color.White * 0.45f;
		var sun = new GameObject( true, "Preview Sun" ) { Parent = root };
		sun.WorldRotation = Rotation.From( 48, 40, 0 );
		sun.AddComponent<DirectionalLight>().SkyColor = Color.White * 0.55f;
	}

	private void AddPatrol( GameObject root, Vector3 spawn )
	{
		var direction = Rotation.From( 0, -80, 0 ).Forward;
		var side = Vector3.Cross( Vector3.Up, direction ) * 28;
		// Heights measured on the original serialized sidewalk, 4 m and 8 m from spawn.
		var from = (spawn + direction * (4 * DawnModelLoader.UnitsPerMeter) + side).WithZ( spawn.z - 43.5854f );
		var to = (spawn + direction * (8 * DawnModelLoader.UnitsPerMeter) + side).WithZ( spawn.z - 51.4116f );

		if ( catalog.Find( DawnCharacterLocomotion.ChikaneModelId ) is not { Resource.Type: DawnAssetCatalog.RenderPrimitive } character
			|| Model.Load( $"mount://{Host.Ident}/{character.MountPath}" ) is not { IsValid: true, IsError: false } model
			|| Sandbox.Animation.Graph.Load( $"mount://{Host.Ident}/characters/chikane/locomotion.ag" ) is not { } graph )
			throw new InvalidDataException( "The original Chikane model or locomotion graph is missing." );

		var actor = new GameObject( true, "Chikane - Sidewalk Patrol" ) { Parent = root, WorldPosition = from + Vector3.Up * 3f };
		actor.WorldRotation = DawnNpcMotion.Face( direction );
		actor.Tags.Add( "npc" );
		var capsule = actor.AddComponent<CapsuleCollider>();
		capsule.Radius = DawnNpcMotion.Radius;
		capsule.Start = Vector3.Up * DawnNpcMotion.Radius;
		capsule.End = Vector3.Up * (DawnNpcMotion.Height - DawnNpcMotion.Radius);
		var renderer = actor.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = true;
		renderer.Animation.Graph = graph;
		var behavior = actor.AddComponent<DawnSidewalkPatrol>();
		behavior.Renderer = renderer;
		behavior.DisplayName = "Chikane";
		behavior.StartPoint = from;
		behavior.EndPoint = to;
	}

	internal static Vector3? FindSpawnSurface( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry entry )
	{
		var raw = data.ReadModel( entry, catalog, data.ReadReferences( entry ), out _ );
		if ( raw.Rig is not null )
			throw new InvalidDataException( "Preview pavement must be static geometry." );
		Vector3? surface = null;
		float area = 1;
		foreach ( var mesh in raw.Sections )
		{
			var local = mesh.Vertices.Select( v => Units( v.Position ) ).ToArray();

			for ( int i = 0; i + 2 < mesh.Indices.Length; i += 3 )
			{
				var a = local[mesh.Indices[i]];
				var b = local[mesh.Indices[i + 1]];
				var c = local[mesh.Indices[i + 2]];
				var normal = Vector3.Cross( b - a, c - a );
				float z = MathF.Abs( normal.z );
				if ( z <= area || z <= normal.Length * 0.98f )
					continue;
				area = z;
				surface = (a + b + c) / 3;
			}
		}

		return surface;
	}

	private bool TryReadFacadePart( DawnMapTemplate overlay, ulong[] overlayReferences,
		(int Row, ulong Factory, int Child, ulong Visual) part, out DawnAssetCatalog.Entry model, out Numerics.Matrix4x4 world )
	{
		model = null;
		world = default;
		if ( (uint)part.Row >= (uint)overlay.Count || overlay[part.Row].Hidden
			|| overlay[part.Row].Local is null || !overlay.TryWorld( part.Row, out var placement )
			|| ResolveTemplate( Resolve( source, overlayReferences, overlay[part.Row].Factory ) ) is not { } factory
			|| factory.Id != part.Factory )
			return false;

		var (table, references) = Read( factory );
		if ( (uint)part.Child >= (uint)table.Count || part.Child == table.Root || table[part.Child].Local is null
			|| Resolve( factory, references, table.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType
			|| !table.TryRelativeToRoot( part.Child, out var relative ) )
			return false;

		var row = table[part.Child];
		model = Resolve( factory, references, row.Geometry );
		if ( model?.Resource.Type != DawnAssetCatalog.RenderPrimitive )
		{
			if ( ReadLeaf( Resolve( factory, references, row.Factory ) ) is not { } leaf )
				return false;
			(model, var offset) = leaf;
			relative = offset * relative;
		}
		world = relative * placement;
		return model.Id == part.Visual;
	}

	private bool TryReadStaticPath( DawnMapTemplate overlay, ulong[] overlayReferences,
		(int Row, ulong Visual, (ulong Factory, int Child)[] Path) part, out DawnAssetCatalog.Entry model, out Numerics.Matrix4x4 world, bool applyScale = false )
	{
		model = null;
		world = default;
		if ( part.Path.Length is < 1 or > 5 || (uint)part.Row >= (uint)overlay.Count
			|| overlay[part.Row].Hidden || overlay[part.Row].Local is null || !overlay.TryWorld( part.Row, out world, applyScale ) )
			return false;

		var next = Resolve( source, overlayReferences, overlay[part.Row].Factory );
		foreach ( var hop in part.Path )
		{
			if ( ResolveTemplate( next ) is not { } factory || factory.Id != hop.Factory )
				return false;

			var (table, references) = Read( factory );
			if ( (uint)hop.Child >= (uint)table.Count || table[hop.Child].Hidden
				|| Resolve( factory, references, table.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType
				|| !table.TryRelativeToRoot( hop.Child, out var relative, applyScale ) )
				return false;

			var row = table[hop.Child];
			if ( hop.Child == table.Root && table.Count == 1 )
				relative = row.GetTransform( applyScale ) ?? Numerics.Matrix4x4.Identity;
			world = relative * world;
			model = Resolve( factory, references, row.Geometry );
			next = Resolve( factory, references, row.Factory );
		}
		return model?.Resource.Type == DawnAssetCatalog.RenderPrimitive && model.Id == part.Visual;
	}

	private DawnAssetCatalog.Entry ResolveTemplate( DawnAssetCatalog.Entry factory )
	{
		if ( factory?.Resource.Type == DawnMapTemplate.AspectType )
		{
			var aspect = factory;
			var templates = data.ReadReferences( aspect ).Select( id => catalog.Resolve( aspect, id ) )
				.Where( resource => resource?.Resource.Type == DawnMapTemplate.Type ).DistinctBy( resource => resource.Id ).Take( 2 ).ToArray();
			factory = templates.Length == 1 ? templates[0] : null;
		}
		return factory?.Resource.Type == DawnMapTemplate.Type ? factory : null;
	}

	private (DawnAssetCatalog.Entry, Numerics.Matrix4x4)? ReadLeaf( DawnAssetCatalog.Entry factory )
	{
		factory = ResolveTemplate( factory );
		if ( factory is null )
			return null;

		var (map, references) = Read( factory );
		if ( map.Count != 1 || map[0].Hidden || map[0].Parent != -1 )
			return null;
		var model = Resolve( factory, references, map[0].Geometry );
		return model?.Resource.Type == DawnAssetCatalog.RenderPrimitive ? (model, map[0].Local ?? Numerics.Matrix4x4.Identity) : null;
	}

	private (DawnMapTemplate, ulong[]) Read( DawnAssetCatalog.Entry entry )
	{
		var references = data.ReadReferences( entry );
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		return (DawnMapTemplate.Read( stream, references.Length ), references);
	}

	private DawnAssetCatalog.Entry Resolve( DawnAssetCatalog.Entry owner, ulong[] references, int index ) =>
		(uint)index < (uint)references.Length ? catalog.Resolve( owner, references[index] ) : null;

	private static Vector3 Units( Numerics.Vector3 p ) => new Vector3( p.X, p.Y, p.Z ) * DawnModelLoader.UnitsPerMeter;
}
