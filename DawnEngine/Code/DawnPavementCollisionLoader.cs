using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

/// <summary>Provides a stable mount path that a serialized ModelCollider can reopen.</summary>
internal sealed class DawnPavementCollisionLoader( DawnGameData data, DawnAssetCatalog catalog,
	DawnAssetCatalog.Entry visual, DawnAssetCatalog.Entry original, bool reflectY = false ) : ResourceLoader<GameMount>
{
	internal static bool IsPavement( DawnAssetCatalog.Entry entry ) =>
		entry.Id != 0 && entry.Resource.Type == DawnAssetCatalog.RenderPrimitive
		&& entry.Name.Contains( "/20_structure/pra_road/", StringComparison.OrdinalIgnoreCase )
		&& entry.Name.EndsWith( ".pc_prim", StringComparison.OrdinalIgnoreCase );

	// This preview accepts only buildings/props with an independently verified ALOC.
	internal static bool IsArchitecture( DawnAssetCatalog.Entry entry ) =>
		entry.Resource.Type == DawnAssetCatalog.RenderPrimitive
		&& (entry.Id is 0x00c45c5448badd8b or 0x0092743df47772ac or 0x00404b7c77cd882f or 0x00be9f42c492a3ec or 0x0032014c8708ef9a or 0x004e49bf37f5d3f7
			or 0x00e103b94c8befa0 or 0x0017e6524b6af3b6 or 0x003561c964fa2195 or 0x00b5080d38bd5888
			|| DawnPraguePreviewLoader.IsMetroCollider( entry.Id ));

	internal static string PathFor( ulong id, bool reflected = false ) => reflected
		? FormattableString.Invariant( $"collision/prague/reflected_y/{id:x16}.vmdl" )
		: FormattableString.Invariant( $"collision/prague/{id:x16}.vmdl" );

	internal static void Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog,
		IReadOnlyList<DawnAssetCatalog.Entry> assets )
	{
		var originals = assets.Where( a => a.Id != 0 && a.Resource.Type == DawnCollisionMesh.Type
			&& (a.Name.Contains( "/20_structure/", StringComparison.OrdinalIgnoreCase ) || a.Name.Contains( "/pra_metrostation/", StringComparison.OrdinalIgnoreCase )) )
			.DistinctBy( a => a.Id ).ToLookup( a => a.Name, StringComparer.OrdinalIgnoreCase );
		foreach ( var visual in assets.Where( a => a.Resource.Type == DawnAssetCatalog.RenderPrimitive
			&& (IsPavement( a ) || IsArchitecture( a ) || DawnPraguePreviewLoader.IsMetroVisual( a.Id )) ).DistinctBy( a => a.Id ) )
		{
			bool metro = DawnPraguePreviewLoader.IsMetroVisual( visual.Id );
			if ( metro )
				context.Add( ResourceType.Model, DawnModelLoader.ReflectedPath( visual.Id ), new DawnModelLoader( data, catalog, visual, reflectY: true ) );

			var name = visual.Name[..^8];
			var original = Unique( name + ".pc_coll" );
			if ( IsPavement( visual ) || (IsArchitecture( visual ) && original is not null) )
				context.Add( ResourceType.Model, PathFor( visual.Id ), new DawnPavementCollisionLoader( data, catalog, visual, original ) );

			if ( metro && IsArchitecture( visual ) )
			{
				var reflected = Unique( name + "(swapy).pc_coll" );
				if ( reflected is not null || original is not null )
					context.Add( ResourceType.Model, PathFor( visual.Id, reflected: true ),
						new DawnPavementCollisionLoader( data, catalog, visual, reflected ?? original, reflectY: reflected is null ) );
			}
		}

		DawnAssetCatalog.Entry Unique( string name )
		{
			var matches = originals[name].Take( 2 ).ToArray();
			return matches.Length == 1 ? matches[0] : null;
		}
	}

	protected override object Load()
	{
		if ( original is not null )
		{
			using var stream = DawnHeaderLibrary.OpenResource( original.Archive, original.Library, original.Resource );
			if ( DawnCollisionMesh.TryRead( stream, out var points, out var triangles ) )
			{
				if ( reflectY )
				{
					for ( int i = 0; i < points.Length; i++ )
						points[i] = DawnModelLoader.ReflectY( points[i] );
					DawnModelLoader.ReverseWinding( triangles );
				}
				return Build( points.Select( Units ).ToList(), triangles.ToList() );
			}
		}

		if ( IsArchitecture( visual ) )
			throw new InvalidDataException( "The original Prague architecture collider is not a supported triangle mesh." );

		var raw = data.ReadModel( visual, catalog, data.ReadReferences( visual ), out _ );
		if ( raw.Rig is not null )
			throw new InvalidDataException( "Preview pavement must be static geometry." );

		var vertices = new List<Vector3>();
		var indices = new List<int>();
		foreach ( var mesh in raw.Sections )
		{
			foreach ( int index in mesh.Indices )
				indices.Add( vertices.Count + index );
			vertices.AddRange( mesh.Vertices.Select( v => Units( v.Position ) ) );
		}

		return Build( vertices, indices );
	}

	private Model Build( List<Vector3> vertices, List<int> indices )
	{
		var builder = Model.Builder.WithName( Path );
		builder.AddCollisionMesh( vertices, indices );
		return builder.Create();
	}

	private static Vector3 Units( Numerics.Vector3 point ) =>
		new Vector3( point.X, point.Y, point.Z ) * DawnModelLoader.UnitsPerMeter;
}



