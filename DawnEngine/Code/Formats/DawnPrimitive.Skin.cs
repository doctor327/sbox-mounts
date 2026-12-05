using System;
using System.Buffers.Binary;
using System.IO;

namespace DawnEngine;

internal static partial class DawnPrimitive
{
	public readonly record struct Skin( ushort Bone0, ushort Bone1, ushort Bone2, ushort Bone3, uint Weights )
	{
		public static Skin Rigid( ushort bone ) => new( bone, 0, 0, 0, 255 );

		public ushort BoneAt( int slot ) => slot switch { 0 => Bone0, 1 => Bone1, 2 => Bone2, _ => Bone3 };
		public byte WeightAt( int slot ) => unchecked((byte)(Weights >> (8 * slot)));
	}

	private static int[] ReadPalette( ReadOnlySpan<byte> bytes, int offset, int boneCount )
	{
		var table = SectionAt( bytes, offset, 4L + boneCount );
		int size = BinaryPrimitives.ReadUInt16LittleEndian( table );
		int count = BinaryPrimitives.ReadUInt16LittleEndian( table[2..] );
		if ( size < boneCount || count is < 1 or > 86 || count > boneCount )
			throw new InvalidDataException( "Invalid Dawn mesh bone palette size." );

		var bones = new int[count];
		Array.Fill( bones, -1 );
		for ( int i = 0; i < boneCount; i++ )
		{
			int slot = table[4 + i];
			if ( slot == 255 )
				continue;
			if ( slot >= bones.Length || bones[slot] != -1 )
				throw new InvalidDataException( "Invalid Dawn mesh bone palette entry." );

			bones[slot] = i;
		}

		return bones;
	}

	private static Skin ReadWeights( ReadOnlySpan<byte> data, int[] palette )
	{
		Span<ushort> bones = stackalloc ushort[4];
		bones.Clear();
		int influenceCount = 0;
		uint weights = 0;
		int sum = 0;
		for ( int i = 0; i < 4; i++ )
		{
			uint weight = data[i];
			if ( weight == 0 )
				continue;
			int row = data[i + 4];
			int slot = row / 3;
			if ( row % 3 != 0 || slot >= palette.Length || palette[slot] == -1 )
				throw new InvalidDataException( "Dawn mesh weight references an invalid palette entry." );

			weights |= weight << (8 * influenceCount);
			bones[influenceCount++] = (ushort)palette[slot];
			sum += (int)weight;
		}

		if ( sum != 255 )
			throw new InvalidDataException( "Dawn vertex skin weights do not sum to 255." );

		return new( bones[0], bones[1], bones[2], bones[3], weights );
	}

	private static void AssignLinkedBones( ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> skinData, int[] indices, Skin[] skinning, int boneCount )
	{
		int count = ReadInt32( skinData );
		if ( count <= 0 || count > boneCount )
			throw new InvalidDataException( "Invalid linked Dawn mesh bone count." );

		var ranges = SectionAt( bytes, ReadInt32( skinData[4..] ), 8L * count );
		int start = 0;
		for ( int i = 0; i < count; i++ )
		{
			int bone = ReadInt32( ranges[(4 * i)..] );
			int end = ReadInt32( ranges[(4 * (i + count))..] );
			if ( bone < 0 || bone >= boneCount || end < start || end > indices.Length || end % 3 != 0 )
				throw new InvalidDataException( "Invalid linked Dawn mesh triangle range." );

			var link = Skin.Rigid( (ushort)bone );
			for ( int j = start; j < end; j++ )
			{
				int index = indices[j];
				if ( skinning[index].Weights != 0 && skinning[index].Bone0 != bone )
					throw new InvalidDataException( "A linked Dawn vertex belongs to more than one bone." );

				skinning[index] = link;
			}

			start = end;
		}

		if ( start != indices.Length )
			throw new InvalidDataException( "Linked Dawn mesh triangles are missing bone links." );
	}
}
