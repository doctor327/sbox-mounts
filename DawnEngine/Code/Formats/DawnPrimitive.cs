using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static partial class DawnPrimitive
{
	private const ushort PrimitiveHeader = 1;
	private const ushort MeshHeader = 2;
	private const uint RiggedFlags = 0x0D;
	private const uint FloatPositions = 0x200;
	private const int MeshRecordSize = 112;
	private const int SubmeshRecordSize = 84;
	private const byte LinkedMesh = 2;
	private const byte WeightedMesh = 3;

	public readonly record struct Vertex( Numerics.Vector3 Position, Numerics.Vector3 Normal, Numerics.Vector3 Tangent,
		float TangentSign, Numerics.Vector2 Uv, uint Color, Numerics.Vector2 DetailUv );

	public sealed record Section( int MaterialIndex, Vertex[] Vertices, int[] Indices, Skin[] Skinning, int LodMask = 0 );
	public sealed record ModelData( IReadOnlyList<Section> Sections, DawnBoneRig Rig );
	internal readonly record struct Bounds( Numerics.Vector3 Min, Numerics.Vector3 Max );

	internal static Bounds? ReadBounds( Stream input )
	{
		Span<byte> header = stackalloc byte[44];
		if ( input.Length < header.Length + sizeof( int ) )
			return null;
		input.ReadExactly( header[..sizeof( int )] );
		int start = ReadInt32( header );
		if ( start < sizeof( int ) || start > input.Length - header.Length )
			return null;
		input.Position = start;
		input.ReadExactly( header );
		if ( BinaryPrimitives.ReadUInt16LittleEndian( header[2..] ) != PrimitiveHeader )
			return null;
		var min = ReadVector( header[20..] );
		var max = ReadVector( header[32..] );
		return float.IsFinite( min.LengthSquared() ) && float.IsFinite( max.LengthSquared() )
			&& min.X <= max.X && min.Y <= max.Y && min.Z <= max.Z ? new( min, max ) : null;
	}

	public static ModelData Read( Stream stream, Func<int, DawnBoneRig> resolveRig, bool vistaLod = false, bool includePropLods = false )
	{
		var length = checked((int)stream.Length);
		var buffer = ArrayPool<byte>.Shared.Rent( length );
		try
		{
			var bytes = buffer.AsSpan( 0, length );
			stream.ReadExactly( bytes );
			return Read( bytes, resolveRig, vistaLod, includePropLods );
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
	}

	private static ModelData Read( ReadOnlySpan<byte> bytes, Func<int, DawnBoneRig> resolveRig, bool vistaLod, bool includePropLods )
	{
		var header = SectionAt( bytes, ReadInt32( SectionAt( bytes, 0, 4 ) ), 44 );
		if ( BinaryPrimitives.ReadUInt16LittleEndian( header[2..] ) != PrimitiveHeader )
			throw new InvalidDataException( "Invalid Dawn primitive header." );

		var flags = BinaryPrimitives.ReadUInt32LittleEndian( header[4..] );
		var rig = (flags & RiggedFlags) != 0 ? resolveRig( ReadInt32( header[8..] ) ) : null;

		var count = ReadInt32( header[12..] );
		if ( count <= 0 )
			throw new InvalidDataException( "Dawn primitive has no mesh records." );

		var meshes = SectionAt( bytes, ReadInt32( header[16..] ), (long)count * sizeof( int ) );
		int lods = 0;
		for ( int i = 0; i < count; i++ )
		{
			var mesh = SectionAt( bytes, ReadInt32( meshes[(i * sizeof( int ))..] ), MeshRecordSize );
			lods |= mesh[6];
		}

		int selectedLod = vistaLod && rig is null && lods != 0 ? 1 << Numerics.BitOperations.Log2( (uint)lods ) : lods & -lods;
		var extent = ReadVector( header[32..] ) - ReadVector( header[20..] );
		bool allLods = includePropLods && rig is null && Numerics.BitOperations.PopCount( (uint)lods ) > 1
			&& extent.X is >= 0 and <= 5f && extent.Y is >= 0 and <= 5f && extent.Z is >= 0 and <= 5f;
		var sections = new List<Section>();
		for ( int i = 0; i < count; i++ )
		{
			var offset = ReadInt32( meshes[(i * sizeof( int ))..] );
			var mesh = SectionAt( bytes, offset, MeshRecordSize );
			if ( !allLods && mesh[6] != 0 && (mesh[6] & selectedLod) == 0 )
				continue;

			var type = BinaryPrimitives.ReadUInt16LittleEndian( mesh[2..] );
			if ( type != MeshHeader || mesh[4] is not (0 or LinkedMesh or WeightedMesh) || (rig is null && mesh[4] != 0) )
				throw new NotSupportedException( $"Unsupported Dawn mesh type {type}/{mesh[4]}." );

			var material = BinaryPrimitives.ReadUInt16LittleEndian( mesh[10..] );
			var submeshCount = ReadInt32( mesh[56..] );
			if ( mesh[4] == WeightedMesh && submeshCount == 0 )
				submeshCount = 1;
			if ( submeshCount <= 0 )
				throw new InvalidDataException( "Dawn mesh has no submesh records." );

			var skinData = mesh[4] is LinkedMesh or WeightedMesh ? SectionAt( bytes, checked(offset + MeshRecordSize), 16 ) : default;
			var submeshTable = SectionAt( bytes, ReadInt32( mesh[52..] ), (long)submeshCount * sizeof( int ) );
			for ( int j = 0; j < submeshCount; j++ )
			{
				var record = SectionAt( bytes, ReadInt32( submeshTable[(j * sizeof( int ))..] ), SubmeshRecordSize );
				// A linked locator can have a skeleton but no render indices.
				if ( mesh[4] == LinkedMesh && ReadInt32( record[60..] ) == 0 && ReadInt32( record[64..] ) == 0 )
					continue;

				bool floatPositions = (flags & FloatPositions) != 0 || (rig is not null && (mesh[5] & 0x10) != 0);
				var section = ReadSubmesh( bytes, mesh, record, skinData, material, floatPositions, rig?.Bones.Length ?? 0 );
				sections.Add( allLods ? section with { LodMask = mesh[6] } : section );
			}
		}

		return new( sections, rig );
	}

	private static Section ReadSubmesh( ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> mesh, ReadOnlySpan<byte> record,
		ReadOnlySpan<byte> skinData, int material, bool floatPositions, int boneCount )
	{
		int vertexCount = ReadInt32( record[52..] );
		int indexCount = ReadInt32( record[60..] );
		int uvCount = BinaryPrimitives.ReadUInt16LittleEndian( record[78..] );
		if ( vertexCount is <= 0 or > 65536 || indexCount <= 0 || indexCount % 3 != 0 || uvCount is < 1 or > 4 )
			throw new InvalidDataException( $"Invalid Dawn submesh dimensions ({vertexCount} vertices, {indexCount} indices, {uvCount} UV sets)." );

		bool linked = mesh[4] == LinkedMesh;
		bool weighted = mesh[4] == WeightedMesh;
		int positionStride = floatPositions ? (linked ? 16 : 12) : 8;
		int attributeStride = 16 + uvCount * 4;
		int weightStride = weighted ? 8 : 0;
		int attributeStep = floatPositions ? attributeStride + weightStride : attributeStride;
		var vertexData = SectionAt( bytes, ReadInt32( record[56..] ), (long)vertexCount * (positionStride + weightStride + attributeStride) );
		var indexData = SectionAt( bytes, ReadInt32( record[64..] ), (long)indexCount * sizeof( ushort ) );
		var positions = vertexData[..(vertexCount * positionStride)];
		var weights = vertexData[(vertexCount * positionStride)..];
		var attributes = weights[(floatPositions ? weightStride : vertexCount * weightStride)..];
		var uvScale = new Numerics.Vector2( ReadSingle( mesh[96..] ), ReadSingle( mesh[100..] ) );
		var uvBias = new Numerics.Vector2( ReadSingle( mesh[104..] ), ReadSingle( mesh[108..] ) );
		var skinning = boneCount > 0 ? new Skin[vertexCount] : null;
		var palette = weighted ? ReadPalette( bytes, ReadInt32( skinData[12..] ), boneCount ) : null;
		// Rigged buffers use separate layouts for half and float positions.
		int uvOffset = (weighted || linked) ? (floatPositions ? 8 : 12) : 16;
		int colorOffset = (weighted || linked) && !floatPositions ? uvOffset + uvCount * 4 : 4;
		int tangentOffset = (weighted || linked) ? (floatPositions ? uvOffset + uvCount * 4 : 4) : 8;

		var vertices = new Vertex[vertexCount];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var positionBytes = positions[(i * positionStride)..];
			var attrib = attributes[(i * attributeStep)..];
			var position = floatPositions ? ReadVector( positionBytes ) : new Numerics.Vector3(
				ReadHalf( positionBytes ), ReadHalf( positionBytes[2..] ), ReadHalf( positionBytes[4..] ) );
			var normal = ReadDirection( attrib );
			var tangent = ReadDirection( attrib[tangentOffset..] );
			var bitangent = ReadDirection( attrib[(tangentOffset + 4)..] );
			var uv = ReadUv( attrib[uvOffset..] ) * uvScale + uvBias;
			var detailUv = uvCount > 1 ? ReadUv( attrib[(uvOffset + 4)..] ) * uvScale + uvBias : uv;
			var sign = Numerics.Vector3.Dot( Numerics.Vector3.Cross( normal, tangent ), bitangent ) < 0 ? -1f : 1f;
			if ( !float.IsFinite( position.X ) || !float.IsFinite( position.Y ) || !float.IsFinite( position.Z )
				|| !float.IsFinite( uv.X ) || !float.IsFinite( uv.Y ) || !float.IsFinite( detailUv.X ) || !float.IsFinite( detailUv.Y ) )
				throw new InvalidDataException( "Non-finite Dawn vertex position or UV." );

			vertices[i] = new( position, normal, tangent, sign, uv, BinaryPrimitives.ReadUInt32LittleEndian( attrib[colorOffset..] ), detailUv );
			if ( weighted )
				skinning[i] = ReadWeights( weights[(i * (floatPositions ? attributeStep : weightStride))..], palette );
		}

		var indices = new int[indexCount];
		for ( int i = 0; i < indices.Length; i++ )
		{
			var index = BinaryPrimitives.ReadUInt16LittleEndian( indexData[(i * sizeof( ushort ))..] );
			if ( index >= vertexCount )
				throw new InvalidDataException( "Dawn primitive index is outside its vertex buffer." );

			indices[i] = index;
		}

		if ( linked )
			AssignLinkedBones( bytes, skinData, indices, skinning, boneCount );
		else if ( skinning is not null && !weighted )
			Array.Fill( skinning, Skin.Rigid( 0 ) );

		return new( material, vertices, indices, skinning );
	}

	private static ReadOnlySpan<byte> SectionAt( ReadOnlySpan<byte> bytes, int offset, long size )
	{
		if ( offset < 0 || offset > bytes.Length || size < 0 || size > bytes.Length - offset )
			throw new InvalidDataException( "Dawn primitive points outside its resource." );

		return bytes.Slice( offset, (int)size );
	}

	private static int ReadInt32( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadInt32LittleEndian( bytes );
	private static float ReadHalf( ReadOnlySpan<byte> bytes ) => (float)BinaryPrimitives.ReadHalfLittleEndian( bytes );
	private static float ReadSingle( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadSingleLittleEndian( bytes );
	private static float UnpackShort( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadInt16LittleEndian( bytes ) / (float)short.MaxValue;
	private static Numerics.Vector2 ReadUv( ReadOnlySpan<byte> bytes ) => new( UnpackShort( bytes ), UnpackShort( bytes[2..] ) );

	private static Numerics.Vector3 ReadVector( ReadOnlySpan<byte> bytes ) => new( ReadSingle( bytes ), ReadSingle( bytes[4..] ), ReadSingle( bytes[8..] ) );

	private static Numerics.Vector3 ReadDirection( ReadOnlySpan<byte> bytes ) => Numerics.Vector3.Normalize( new Numerics.Vector3(
		bytes[0] * (2f / 255f) - 1f, bytes[1] * (2f / 255f) - 1f, bytes[2] * (2f / 255f) - 1f ) );
}
