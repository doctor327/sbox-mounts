using System;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnStaticColliderLoader( DawnAssetCatalog.Entry entry, bool reflectY ) : ResourceLoader<GameMount>
{
	protected override object Load() => Build( Path, entry, reflectY ? Numerics.Matrix4x4.CreateScale( 1, -1, 1 ) : Numerics.Matrix4x4.Identity );

	internal static Model Build( string path, DawnAssetCatalog.Entry entry, Numerics.Matrix4x4 basis )
	{
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		if ( !DawnCollisionMesh.TryRead( stream, out var points, out var indices ) )
			return null;

		var vertices = new Vector3[points.Length];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var point = Numerics.Vector3.TransformNormal( points[i], basis );
			vertices[i] = new Vector3( point.X, point.Y, point.Z ) * DawnModelLoader.UnitsPerMeter;
		}
		if ( basis.GetDeterminant() < 0 )
			DawnModelLoader.ReverseWinding( indices );

		var builder = Model.Builder.WithName( path );
		builder.AddCollisionMesh( vertices.AsSpan(), indices.AsSpan() );
		return builder.Create();
	}
}
