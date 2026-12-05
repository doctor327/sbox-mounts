using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnBoneRig
{
	private const int BoneRecordSize = 64;
	private const int InverseBindSize = 48;

	public readonly record struct Bone( string Name, int Parent, Numerics.Vector3 Position,
		Numerics.Quaternion Rotation, Numerics.Matrix4x4 InverseBind );

	public Bone[] Bones { get; }

	internal DawnBoneRig( Bone[] bones ) => Bones = bones;

	internal DawnBoneRig ReflectY()
	{
		var reflection = Numerics.Matrix4x4.CreateScale( 1, -1, 1 );
		var bones = new Bone[Bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
		{
			var bone = Bones[i];
			var pose = new DawnAnimationRig.Pose( bone.Position, bone.Rotation ).ReflectY();
			bones[i] = bone with { Position = pose.Position, Rotation = pose.Rotation, InverseBind = reflection * bone.InverseBind * reflection };
		}
		return new( bones );
	}

	public static DawnBoneRig Read( Stream stream )
	{
		var bytes = new byte[checked((int)stream.Length)];
		stream.ReadExactly( bytes );
		var header = Slice( bytes, ReadInt32( Slice( bytes, 0, 4 ) ), 20 );
		int count = ReadInt32( header );
		if ( count is < 1 or > ushort.MaxValue )
			throw new InvalidDataException( "Invalid Dawn bone count." );

		var definitions = Slice( bytes, ReadInt32( header[8..] ), count * BoneRecordSize );
		var inverseBinds = Slice( bytes, ReadInt32( header[16..] ), count * InverseBindSize );
		var bones = new Bone[count];
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < count; i++ )
		{
			var definition = definitions.Slice( i * BoneRecordSize, BoneRecordSize );
			int parent = ReadInt32( definition[12..] );
			if ( parent < -1 || parent >= i )
				throw new InvalidDataException( "Invalid Dawn bone hierarchy." );

			var nameBytes = definition.Slice( 28, 34 );
			int nameLength = nameBytes.IndexOf( (byte)0 );
			if ( nameLength == -1 )
				nameLength = nameBytes.Length;
			var name = Encoding.UTF8.GetString( nameBytes[..nameLength] );
			if ( string.IsNullOrWhiteSpace( name ) )
				name = $"bone_{i}";
			if ( !names.Add( name ) )
			{
				name += $"_{i}";
				while ( !names.Add( name ) )
					name += "_";
			}

			var inverse = ReadAffine( inverseBinds.Slice( i * InverseBindSize, InverseBindSize ) );
			if ( !Numerics.Matrix4x4.Invert( inverse, out var bind ) )
				throw new InvalidDataException( $"Singular Dawn bind transform for '{name}'." );

			var local = parent >= 0 ? bind * bones[parent].InverseBind : bind;
			if ( !Numerics.Matrix4x4.Decompose( local, out var scale, out var rotation, out var position )
				|| !float.IsFinite( rotation.LengthSquared() ) || !float.IsFinite( position.LengthSquared() )
				|| Numerics.Vector3.DistanceSquared( scale, Numerics.Vector3.One ) > 1e-6f )
				throw new InvalidDataException( $"Invalid rigid Dawn bind transform for '{name}'." );

			bones[i] = new( name, parent, position, Numerics.Quaternion.Normalize( rotation ), inverse );
		}

		return new( bones );
	}

	private static ReadOnlySpan<byte> Slice( byte[] bytes, int offset, int length )
	{
		if ( offset < 0 || offset > bytes.Length || length > bytes.Length - offset )
			throw new InvalidDataException( "Dawn bone rig points outside its resource." );

		return bytes.AsSpan( offset, length );
	}

	private static int ReadInt32( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadInt32LittleEndian( bytes );
	private static float ReadSingle( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadSingleLittleEndian( bytes );

	private static Numerics.Matrix4x4 ReadAffine( ReadOnlySpan<byte> bytes ) => new(
		ReadSingle( bytes ), ReadSingle( bytes[4..] ), ReadSingle( bytes[8..] ), 0,
		ReadSingle( bytes[12..] ), ReadSingle( bytes[16..] ), ReadSingle( bytes[20..] ), 0,
		ReadSingle( bytes[24..] ), ReadSingle( bytes[28..] ), ReadSingle( bytes[32..] ), 0,
		ReadSingle( bytes[36..] ), ReadSingle( bytes[40..] ), ReadSingle( bytes[44..] ), 1 );
}
