using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

/// <summary>Reads original triangle meshes, convex hulls and box compounds from Dawn ALOC.</summary>
internal static class DawnCollisionMesh
{
	internal const uint Type = 0x434F4C41; // ALOC
	private const int MaxPayload = 1024 * 1024;
	private const int MeshOffset = 43;
	private const int MaxMeshes = 24;
	private const int BoxesOffset = 31;
	private const int BoxSize = 56;
	private static ReadOnlySpan<byte> PhysXHeader => "PhysXTRI\0"u8;
	private static ReadOnlySpan<byte> PrimitiveHeader => "PhysXICP\0"u8;
	private static ReadOnlySpan<byte> ConvexHeader => "PhysXCVX\0"u8;
	private static ReadOnlySpan<byte> MeshHeader => "NXS\u0001MESH"u8;
	private static ReadOnlySpan<byte> HullHeader => "NXS\u0001CVXM"u8;
	private static ReadOnlySpan<int> BoxTriangles =>
	[
		0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
		0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
		2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7
	];

	internal static bool TryRead( Stream stream, out Numerics.Vector3[] vertices, out int[] indices )
	{
		vertices = [];
		indices = [];
		if ( stream.Length < BoxesOffset || stream.Length > MaxPayload )
			return false;

		var bytes = new byte[(int)stream.Length];
		stream.ReadExactly( bytes );
		var payload = bytes.AsSpan();
		int count = Word( payload[27..] );
		var header = payload.Slice( 18, 9 );
		if ( header.SequenceEqual( PrimitiveHeader ) )
			return TryBoxes( payload, count, out vertices, out indices );
		if ( header.SequenceEqual( ConvexHeader ) )
			return TryConvexes( payload, count, out vertices, out indices );

		if ( bytes.Length < MeshOffset + 28 || !header.SequenceEqual( PhysXHeader ) || count is < 1 or > MaxMeshes )
			return false;

		var mergedVertices = new List<Numerics.Vector3>();
		var mergedIndices = new List<int>();
		int offset = MeshOffset;
		for ( int i = 0; i < count; ++i )
		{
			// Each cooked mesh has an acceleration-data trailer after the indices. Do not
			// search within the preceding validated vertex/index block for a new header.
			if ( !TryMesh( payload[offset..], out var points, out var faces, out int extent ) )
				return false;

			foreach ( int index in faces )
				mergedIndices.Add( index + mergedVertices.Count );
			mergedVertices.AddRange( points );
			offset += extent;

			int next = payload[offset..].IndexOf( MeshHeader );
			if ( i == count - 1 ? next >= 0 : next < 0 )
				return false;
			if ( i < count - 1 )
				offset += next;
		}

		vertices = mergedVertices.ToArray();
		indices = mergedIndices.ToArray();
		return true;
	}

	private static bool TryConvexes( ReadOnlySpan<byte> payload, int count, out Numerics.Vector3[] vertices, out int[] indices )
	{
		vertices = [];
		indices = [];
		if ( payload.Length <= MeshOffset || count is < 1 or > MaxMeshes )
			return false;

		var points = new List<Numerics.Vector3>();
		var faces = new List<int>();
		int offset = MeshOffset;
		for ( int i = 0; i < count; i++ )
		{
			if ( !TryConvex( payload[offset..], points, faces, out int extent ) )
				return false;
			offset += extent;
			int next = payload[offset..].IndexOf( HullHeader );
			if ( i == count - 1 ? next >= 0 : next < 0 )
				return false;
			if ( i < count - 1 )
				offset += next;
		}

		vertices = points.ToArray();
		indices = faces.ToArray();
		return true;
	}

	private static bool TryConvex( ReadOnlySpan<byte> mesh, List<Numerics.Vector3> points, List<int> triangles, out int extent )
	{
		const int verticesOffset = 56;
		const int polygonSize = 20;
		extent = 0;
		if ( mesh.Length < verticesOffset || !mesh[..8].SequenceEqual( HullHeader ) || Word( mesh[8..] ) != 13
			|| !mesh.Slice( 16, 8 ).SequenceEqual( "ICE\u0001CLHL"u8 ) || Word( mesh[24..] ) != 7
			|| !mesh.Slice( 28, 8 ).SequenceEqual( "ICE\u0001CVHL"u8 ) || Word( mesh[36..] ) != 7 )
			return false;

		int vertexCount = Word( mesh[40..] );
		int edgeWord = Word( mesh[44..] );
		int polygonCount = Word( mesh[48..] );
		int indexCount = Word( mesh[52..] );
		if ( vertexCount is < 4 or > 255 || polygonCount is < 4 or > 255 || edgeWord is < 6 or > ushort.MaxValue
			|| indexCount < polygonCount * 3 || indexCount > polygonCount * vertexCount )
			return false;
		int polygonsOffset = verticesOffset + vertexCount * 12;
		int refsOffset = polygonsOffset + polygonCount * polygonSize;
		int geometryEnd = refsOffset + indexCount + (edgeWord & 0x7fff) * 2 + vertexCount * 3;
		const int boundsAndMass = 32;
		if ( geometryEnd + boundsAndMass > mesh.Length )
			return false;

		int first = points.Count;
		for ( int i = 0; i < vertexCount; i++ )
		{
			var point = Vector( mesh[(verticesOffset + i * 12)..] );
			if ( !float.IsFinite( point.LengthSquared() ) )
				return false;
			points.Add( point );
		}

		var refs = mesh.Slice( refsOffset, indexCount );
		int refsRead = 0;
		for ( int i = 0; i < polygonCount; i++ )
		{
			var polygon = mesh.Slice( polygonsOffset + i * polygonSize, polygonSize );
			var normal = Vector( polygon );
			int start = BinaryPrimitives.ReadUInt16LittleEndian( polygon[16..] );
			int count = polygon[18];
			if ( count < 3 || start > refs.Length - count || !float.IsFinite( normal.LengthSquared() ) || normal.LengthSquared() < 0.5f )
				return false;

			var face = refs.Slice( start, count );
			foreach ( int index in face )
				if ( index >= vertexCount )
					return false;
			refsRead += count;
			int a = first + face[0];
			for ( int j = 1; j + 1 < face.Length; j++ )
			{
				int b = first + face[j];
				int c = first + face[j + 1];
				float facing = Numerics.Vector3.Dot( Numerics.Vector3.Cross( points[b] - points[a], points[c] - points[a] ), normal );
				if ( !float.IsFinite( facing ) )
					return false;
				if ( MathF.Abs( facing ) <= 1e-12f )
					continue;
				triangles.Add( a );
				triangles.Add( facing > 0 ? b : c );
				triangles.Add( facing > 0 ? c : b );
			}
		}

		extent = geometryEnd + boundsAndMass;
		return refsRead == indexCount;
	}

	private static bool TryBoxes( ReadOnlySpan<byte> payload, int count, out Numerics.Vector3[] vertices, out int[] indices )
	{
		vertices = [];
		indices = [];
		if ( count < 1 || BoxesOffset + count * (long)BoxSize != payload.Length )
			return false;

		var points = new Numerics.Vector3[count * 8];
		var faces = new int[count * BoxTriangles.Length];
		for ( int i = 0; i < count; i++ )
		{
			var box = payload.Slice( BoxesOffset + i * BoxSize, BoxSize );
			if ( !box[..4].SequenceEqual( "BOX\0"u8 ) )
				return false;

			var size = Vector( box[4..] );
			var offset = Vector( box[24..] );
			var rotation = new Numerics.Quaternion( Scalar( box[36..] ), Scalar( box[40..] ), Scalar( box[44..] ), Scalar( box[48..] ) );
			float rotationLength = rotation.LengthSquared();
			if ( !float.IsFinite( size.LengthSquared() ) || !float.IsFinite( offset.LengthSquared() )
				|| size.X <= 0 || size.Y <= 0 || size.Z <= 0 || !float.IsFinite( rotationLength )
				|| MathF.Abs( rotationLength - 1f ) > 0.002f )
				return false;
			rotation = Numerics.Quaternion.Normalize( rotation );

			Span<Numerics.Vector3> corners = points.AsSpan( i * 8, 8 );
			corners[0] = new( -size.X, -size.Y, -size.Z );
			corners[1] = new( size.X, -size.Y, -size.Z );
			corners[2] = new( size.X, size.Y, -size.Z );
			corners[3] = new( -size.X, size.Y, -size.Z );
			for ( int j = 0; j < 4; j++ )
				corners[j + 4] = corners[j] + new Numerics.Vector3( 0, 0, size.Z * 2 );

			for ( int j = 0; j < corners.Length; j++ )
				corners[j] = Numerics.Vector3.Transform( corners[j], rotation ) + offset;
			for ( int j = 0; j < BoxTriangles.Length; j++ )
				faces[i * BoxTriangles.Length + j] = i * 8 + BoxTriangles[j];
		}

		vertices = points;
		indices = faces;
		return true;
	}

	private static bool TryMesh( ReadOnlySpan<byte> mesh, out Numerics.Vector3[] vertices, out int[] indices, out int extent )
	{
		vertices = [];
		indices = [];
		extent = 0;
		if ( mesh.Length < 28 || !mesh[..8].SequenceEqual( MeshHeader ) || Word( mesh[8..] ) != 12 )
			return false;

		int width = Word( mesh[12..] ) switch { 4 => 1, 8 => 2, _ => 0 };
		int vertexCount = Word( mesh[20..] );
		int triangleCount = Word( mesh[24..] );
		if ( width == 0 || vertexCount is < 3 or > 65536 || triangleCount is < 1 or > 65536
			|| 28 + vertexCount * 12L + triangleCount * 3L * width > mesh.Length )
			return false;

		var readVertices = new Numerics.Vector3[vertexCount];
		for ( int i = 0; i < vertexCount; ++i )
		{
			var vertex = mesh[(28 + i * 12)..];
			float x = Scalar( vertex ), y = Scalar( vertex[4..] ), z = Scalar( vertex[8..] );
			if ( !float.IsFinite( x ) || !float.IsFinite( y ) || !float.IsFinite( z ) )
				return false;
			readVertices[i] = new Numerics.Vector3( x, y, z );
		}

		var readIndices = new int[triangleCount * 3];
		var faces = mesh[(28 + vertexCount * 12)..];
		for ( int i = 0; i < readIndices.Length; ++i )
		{
			int index = width == 1 ? faces[i] : BinaryPrimitives.ReadUInt16LittleEndian( faces[(i * 2)..] );
			if ( index >= vertexCount )
				return false;
			readIndices[i] = index;
		}

		vertices = readVertices;
		indices = readIndices;
		extent = 28 + vertexCount * 12 + readIndices.Length * width;
		return true;
	}

	private static int Word( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadInt32LittleEndian( bytes );
	private static float Scalar( ReadOnlySpan<byte> bytes ) => BitConverter.Int32BitsToSingle( Word( bytes ) );
	private static Numerics.Vector3 Vector( ReadOnlySpan<byte> bytes ) => new( Scalar( bytes ), Scalar( bytes[4..] ), Scalar( bytes[8..] ) );
}

