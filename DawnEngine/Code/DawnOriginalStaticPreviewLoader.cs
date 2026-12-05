using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

/// <summary>A bounded preview of a verified part of an original overlay.</summary>
internal sealed class DawnOriginalStaticPreviewLoader : SceneLoader<GameMount>
{
	private readonly DawnGameData data;
	private readonly DawnAssetCatalog catalog;
	private readonly DawnAssetCatalog.Entry map;
	private readonly Recipe recipe;

	private DawnOriginalStaticPreviewLoader( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry map, Recipe recipe )
	{
		this.data = data;
		this.catalog = catalog;
		this.map = map;
		this.recipe = recipe;
	}
	private readonly record struct Piece( int Row, ulong Root, int Child, ulong Leaf, ulong Visual );
	private sealed record Recipe( string ScenePath, string Region, string SpawnName, string Title, string ColliderRoot,
		ulong Overlay, int Anchor, Numerics.Vector3 Origin, Numerics.Vector3 Spawn, float Yaw, Piece[] Pieces, bool WaveAmbience = false );

	private static readonly Recipe Dubai = new( "maps/dubai_terrace_preview.scene", "Dubai", "Dubai Terrace Spawn",
		"Dubai Penthouse - Terrace Preview", "/10_dubai/", 0x0097db060cf8db36, 3075,
		new( 225.1099f, -27.1791f, 346.9179f ), new( 233, -12, 346.9179f ), 0,
	[
		new( 3075, 0x0029dcdfea515206, 0, 0x0002f20db058cb2b, 0x00af4c6c0a74112a ),
		new( 2645, 0x00d1d14170504335, 0, 0x00d10cced96ef043, 0x007672ee992ce509 ),
		new( 2505, 0x00d7ce7984f04f53, 0, 0x001c86a2d5139ba9, 0x0070a807ade77a19 ),
		new( 3264, 0x00d8183b3762371e, 0, 0x00cdc6787dc32493, 0x009a816da036e736 ),
		new( 4746, 0x00e501bb1a6ee909, 13, 0x00fea70339fa85f4, 0x006d8c81d6503879 ),
		new( 4744, 0x0036be6280f17c5f, 0, 0x00063477ba062e1f, 0x000fac754e8f3fa2 ),
		new( 2405, 0x00c0b61ea449de96, 0, 0x000d449da8a5806a, 0x000e796e2642f959 ),
		new( 2405, 0x00c0b61ea449de96, 1, 0x0071740a44bb3872, 0x003fcb2bbe8ae843 ),
		new( 2407, 0x00c0b61ea449de96, 0, 0x000d449da8a5806a, 0x000e796e2642f959 ),
		new( 2407, 0x00c0b61ea449de96, 1, 0x0071740a44bb3872, 0x003fcb2bbe8ae843 )
	] );

	private static readonly Recipe Palisade = new( "maps/palisade_plaza_preview.scene", "Palisade", "Palisade Plaza Spawn",
		"System Rift - Palisade Plaza Preview", "/40_dlc/30_dlc01/10_palisade_plaza/", 0x00a4e49b7d21b8e1, 6966,
		new( 300, 4, -32.61f ), new( 300, 4, -32.61f ), 90,
	[
		new( 6966, 0x0078c4ec24c777ee, 0, 0x007b11b75b2246fc, 0x00f7508e22329470 ),
		new( 6967, 0x003481610d02f62c, 0, 0x00687a869b63078c, 0x00cf12a66fa50b28 ),
		new( 6968, 0x004c50a58c3a01c0, 47, 0x00361ed6d7553019, 0x00d10d42d0d684ea ),
		new( 6969, 0x005575c8b6f20c91, 0, 0x00ed61beb129567e, 0x00c02f96252398a0 ),
		new( 6970, 0x003bc15f9a477ed0, 0, 0x00dff74c393b8ee4, 0x00ea12a2a45e4ac5 ),
		new( 6971, 0x00c4114f062d5d22, 7, 0x00f1b585d500c23b, 0x0034b084a2176697 ),
		new( 6972, 0x0028d23c6c090b5a, 0, 0x008b438c0d8be209, 0x00adb18ed55a10fe ),
		new( 6976, 0x00f7e3630d0679c7, 0, 0x00f198be7b34db57, 0x00ab5d3c7dd6ae94 ),
		new( 6894, 0x002fffc16fdb6a55, 0, 0x000ff1b9a6913729, 0x006e7054beb67a12 ),
		new( 6907, 0x00f0d8e9f03de2eb, 0, 0x0096cee362321de7, 0x00d4d176ce291fc5 ),
		new( 6851, 0x0024aba7b4edd1a8, 11, 0x0044b9e7a7908bc6, 0x004f7ef6b1cd5532 ),
		new( 6674, 0x00018dec7bb49166, 11, 0x000d777900aec1d2, 0x00d74c5b681024c0 ),
		new( 7373, 0x00c90e4021f0e490, 0, 0x0046be545e153ad5, 0x001e3946a1de4ba3 )
	] );

	private static readonly Recipe CriminalPast = new( "maps/criminal_past_courtyard_preview.scene", "CriminalPast", "Admin Courtyard Spawn",
		"A Criminal Past - Admin Courtyard Preview", "/40_dlc/40_dlc02/45_admin_ext/", 0x00c77a4735a4a8bf, 4463,
		new( 94, 46, -1.6f ), new( 94, 46, -1.6f ), 135,
	[
		new( 4463, 0x00619aa9a4e69d1e, 0, 0x00321f0782f21496, 0x00d442c12277bc03 ),
		new( 5372, 0x000056833a665837, 0, 0x00d2f4dced3d63d0, 0x00a90c72d22c71ed ),
		new( 4461, 0x00ba1dcb57c80e14, 0, 0x009492cc943023af, 0x009b178e396910cd ),
		new( 5362, 0x0087b8a42ad5411b, 20, 0x00bc22978115adc9, 0x00b04d0db106c65a ),
		new( 722, 0x0023f151cf7d93f2, 0, 0x00d449ff27ccd503, 0x00f16caa91735754 ),
		new( 730, 0x0059650504d122a2, 0, 0x00610ddf590c66ab, 0x005e568ebb2fcc77 ),
		new( 713, 0x002daa8dc0663237, 0, 0x007d2503c0a7b24d, 0x008dc8a83fe0a0f0 ),
		new( 714, 0x0086dfdc366c5c3d, 0, 0x0070bb7573ecf608, 0x00d290aed18e282b ),
		new( 725, 0x00c95819bc408df5, 0, 0x000673b3e2be2643, 0x00ee30182ab067a3 ),
		new( 728, 0x00c95819bc408df5, 0, 0x000673b3e2be2643, 0x00ee30182ab067a3 )
	] );

	private static readonly Recipe Golem = new( "maps/golem_city_catwalk_preview.scene", "GolemCity", "Social Hub Catwalk Spawn",
		"Golem City - Social Hub Catwalk Preview", "/30_golemcity/20_structure/", 0x00f73f24996fc63f, 15167,
		new( -88, 23, -7.92f ), new( -88, 23, -7.92f ), 90,
	[
		new( 15167, 0x009fa9caaa89cbf8, 4, 0x0077bda5a50ac499, 0x00dae267a2e3d0ee ),
		new( 15141, 0x003c635df5753610, 3, 0x00231e4e16254e7e, 0x000f0c3284dd8caf ),
		new( 15141, 0x003c635df5753610, 0, 0x00e1554be4229e3e, 0x007fc909c1269bfc ),
		new( 15141, 0x003c635df5753610, 1, 0x00e1554be4229e3e, 0x007fc909c1269bfc ),
		new( 15151, 0x005589b10516ec88, 0, 0x00e54fe1e3258daa, 0x009691eac077fe85 ),
		new( 15184, 0x00573912444f545b, 5, 0x004dd31d42907ef8, 0x007e25a161a81c43 ),
		new( 15198, 0x0091db39f6486dae, 4, 0x002ff97988e36ea8, 0x001bdc2d8451fb0a ),
		new( 15319, 0x0054abcfa18c6bb6, 4, 0x00a05097cc455662, 0x00a3b8eca1af5553 ),
		new( 15320, 0x0054abcfa18c6bb6, 4, 0x00a05097cc455662, 0x00a3b8eca1af5553 )
	] );

	private static readonly Recipe DubaiStairs = new( "maps/dubai_stairwell_preview.scene", "DubaiStairs", "Dubai Stairwell Spawn",
		"Dubai Penthouse - Stairwell Preview", "/10_dubai/", 0x0097db060cf8db36, 5313,
		new( 258.6f, -36, 345.96f ), new( 258.6f, -36, 345.96f ), 90,
	[
		new( 5313, 0x0081a8263d38af80, 0, 0x00aeac0076b0f626, 0x00184a549777b05d ),
		new( 4746, 0x00e501bb1a6ee909, 13, 0x00fea70339fa85f4, 0x006d8c81d6503879 ),
		new( 6501, 0x00ec117ab4d7d9ee, 0, 0x00f900d02e5af159, 0x00b69bc61a3fbc25 ),
		new( 4653, 0x00ec117ab4d7d9ee, 0, 0x00f900d02e5af159, 0x00b69bc61a3fbc25 ),
		new( 6502, 0x00bdbd7d82250a76, 0, 0x0081b5d9dd1dcdbc, 0x00e6b3fc4e1b4a3f ),
		new( 6502, 0x00bdbd7d82250a76, 1, 0x0007185b54564f51, 0x00e8fae14e32dca0 ),
		new( 4671, 0x009534b7585446db, 0, 0x00f900d02e5af159, 0x00b69bc61a3fbc25 ),
		new( 4696, 0x00f9ed69484cab9c, 0, 0x00a7e5fc97587824, 0x00c3664eb1105e2d )
	] );

	private static readonly Recipe Waterfront = new( "maps/prague_waterfront_preview.scene", "PragueWaterfront", "Waterfront Road Spawn",
		"Prague Modern District - Waterfront Road Preview", "/20_prague/pra_cityhub/", 0x0096e1c53b6e7d3a, 22693,
		new( 202, -46, -1.24f ), new( 202, -46, -1.24f ), 90,
	[
		new( 22693, 0x00eb8ce280b321a1, 61, 0x00a862854f2283f3, 0x00bce4e666b85893 ),
		new( 22693, 0x00eb8ce280b321a1, 67, 0x00e258e9aa1cb126, 0x0081a211638ea32e ),
		new( 22699, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed ),
		new( 22726, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed ),
		new( 22731, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed ),
		new( 22744, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed ),
		new( 22745, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed ),
		new( 22750, 0x00d65ee813b7d77e, 10, 0x0028bc49a83baa37, 0x00d658c0a47f1aed )
	], WaveAmbience: true );

	public override string Title => recipe.Title;

	internal static void Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog,
		IReadOnlyList<DawnAssetCatalog.Entry> assets )
	{
		RegisterRecipe( context, data, catalog, assets, Dubai );
		RegisterRecipe( context, data, catalog, assets, DubaiStairs );
		RegisterRecipe( context, data, catalog, assets, Palisade );
		RegisterRecipe( context, data, catalog, assets, CriminalPast );
		RegisterRecipe( context, data, catalog, assets, Golem );
		RegisterRecipe( context, data, catalog, assets, Waterfront );
	}

	private static void RegisterRecipe( MountContext context, DawnGameData data, DawnAssetCatalog catalog,
		IReadOnlyList<DawnAssetCatalog.Entry> assets, Recipe recipe )
	{
		if ( catalog.Find( recipe.Overlay ) is not { Resource.Type: DawnMapTemplate.Type } map )
			return;

		var unique = assets.Where( x => x.Resource.Type == DawnCollisionMesh.Type && x.Name.Contains( recipe.ColliderRoot, StringComparison.OrdinalIgnoreCase ) )
			.DistinctBy( x => x.Id ).ToLookup( x => x.Name, StringComparer.OrdinalIgnoreCase );
		foreach ( ulong id in recipe.Pieces.Select( p => p.Visual ).Distinct() )
		{
			if ( catalog.Find( id ) is not { Resource.Type: DawnAssetCatalog.RenderPrimitive } visual
				|| !visual.Name.EndsWith( ".pc_prim", StringComparison.OrdinalIgnoreCase ) )
				continue;

			var matches = unique[visual.Name[..^8] + ".pc_coll"].Take( 2 ).ToArray();
			if ( matches.Length == 1 )
				context.Add( ResourceType.Model, ShapePath( recipe.Region, id ), new OriginalShape( matches[0] ) );
		}
		context.Add( ResourceType.Scene, recipe.ScenePath, new DawnOriginalStaticPreviewLoader( data, catalog, map, recipe ) );
	}

	protected override void BuildScene()
	{
		var (overlay, refs) = Read( map );
		if ( Resolve( map, refs, overlay.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType )
			throw new InvalidDataException( $"{Title} requires its original entity blueprint." );

		var root = new GameObject( true, Title );
		if ( recipe.WaveAmbience )
			DawnPragueWaveEmitter.AddOriginalWaterfrontEmitter( root, overlay, map, refs, catalog, recipe.Origin );
		bool hasFloor = false;
		foreach ( var p in recipe.Pieces )
		{
			if ( !TryRead( overlay, refs, p, out var visual, out var world )
				|| !Numerics.Matrix4x4.Decompose( world, out var scale, out var q, out var position )
				|| scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0 )
				continue;

			var mesh = Model.Load( $"mount://{Host.Ident}/{visual.MountPath}" );
			var shape = Model.Load( $"mount://{Host.Ident}/{ShapePath( recipe.Region, visual.Id )}" );
			if ( mesh is not { IsValid: true, IsError: false } || shape is not { IsValid: true, IsError: false } )
				continue;

			var obj = new GameObject( true, $"{recipe.Region} {p.Row}:{p.Child}" ) { Parent = root };
			obj.WorldTransform = new Transform( Units( position - recipe.Origin ), new Rotation( q.X, q.Y, q.Z, q.W ), new Vector3( scale.X, scale.Y, scale.Z ) );
			obj.AddComponent<ModelRenderer>().Model = mesh;
			obj.AddComponent<ModelCollider>().Model = shape;
			hasFloor |= p.Row == recipe.Anchor;
		}
		if ( !hasFloor )
			throw new InvalidDataException( $"{Title} requires its original floor." );

		var spawn = new GameObject( true, recipe.SpawnName )
		{
			Parent = root,
			WorldPosition = Units( recipe.Spawn - recipe.Origin ) + Vector3.Up * 40,
			WorldRotation = Rotation.From( 0, recipe.Yaw, 0 )
		};
		spawn.AddComponent<SpawnPoint>().Priority = 10;
		var ambient = new GameObject( true, "Preview Ambient Light" ) { Parent = root };
		ambient.AddComponent<AmbientLight>().Color = Color.White * 0.48f;
		var sun = new GameObject( true, "Preview Sun" ) { Parent = root };
		sun.WorldRotation = Rotation.From( 45, 120, 0 );
		sun.AddComponent<DirectionalLight>().SkyColor = Color.White * 0.65f;
	}

	private bool TryRead( DawnMapTemplate mapTable, ulong[] mapRefs, Piece p, out DawnAssetCatalog.Entry visual, out Numerics.Matrix4x4 world )
	{
		visual = null;
		world = default;
		if ( (uint)p.Row >= (uint)mapTable.Count || mapTable[p.Row].Hidden || !mapTable.TryWorld( p.Row, out var placed )
			|| AsTemplate( Resolve( map, mapRefs, mapTable[p.Row].Factory ) ) is not { } root || root.Id != p.Root )
			return false;

		var (group, refs) = Read( root );
		if ( Resolve( root, refs, group.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType
			|| group[group.Root].Hidden || (uint)p.Child >= (uint)group.Count || group[p.Child].Hidden
			|| !group.TryRelativeToRoot( p.Child, out var child )
			|| AsTemplate( Resolve( root, refs, group[p.Child].Factory ) ) is not { } leaf || leaf.Id != p.Leaf )
			return false;

		if ( group.Count == 1 && p.Child == group.Root )
			child = group[p.Child].Local ?? Numerics.Matrix4x4.Identity;

		var (detail, detailRefs) = Read( leaf );
		if ( detail.Count != 1 || detail[0].Hidden
			|| Resolve( leaf, detailRefs, detail.Blueprint )?.Resource.Type != DawnMapTemplate.BlueprintType )
			return false;

		visual = Resolve( leaf, detailRefs, detail[0].Geometry );
		world = (detail[0].Local ?? Numerics.Matrix4x4.Identity) * child * placed;
		return visual?.Resource.Type == DawnAssetCatalog.RenderPrimitive && visual.Id == p.Visual;
	}

	private DawnAssetCatalog.Entry AsTemplate( DawnAssetCatalog.Entry e )
	{
		if ( e?.Resource.Type == DawnMapTemplate.Type )
			return e;
		if ( e?.Resource.Type != DawnMapTemplate.AspectType )
			return null;
		var matches = data.ReadReferences( e ).Select( id => catalog.Resolve( e, id ) )
			.Where( x => x?.Resource.Type == DawnMapTemplate.Type ).DistinctBy( x => x.Id ).Take( 2 ).ToArray();
		return matches.Length == 1 ? matches[0] : null;
	}

	private (DawnMapTemplate, ulong[]) Read( DawnAssetCatalog.Entry e )
	{
		var refs = data.ReadReferences( e );
		using var f = DawnHeaderLibrary.OpenResource( e.Archive, e.Library, e.Resource );
		return (DawnMapTemplate.Read( f, refs.Length ), refs);
	}

	private DawnAssetCatalog.Entry Resolve( DawnAssetCatalog.Entry owner, ulong[] refs, int index ) =>
		(uint)index < (uint)refs.Length ? catalog.Resolve( owner, refs[index] ) : null;

	private static Vector3 Units( Numerics.Vector3 p ) => new Vector3( p.X, p.Y, p.Z ) * DawnModelLoader.UnitsPerMeter;
	private static string ShapePath( string region, ulong id ) => FormattableString.Invariant( $"collision/{region.ToLowerInvariant()}/{id:x16}.vmdl" );

	private sealed class OriginalShape( DawnAssetCatalog.Entry e ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			using var f = DawnHeaderLibrary.OpenResource( e.Archive, e.Library, e.Resource );
			if ( !DawnCollisionMesh.TryRead( f, out var points, out var faces ) )
				throw new InvalidDataException( "Unsupported original preview collision shape." );
			var model = Model.Builder.WithName( Path );
			model.AddCollisionMesh( points.Select( Units ).ToList(), faces.ToList() );
			return model.Create();
		}
	}
}
