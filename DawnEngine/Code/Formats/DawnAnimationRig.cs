using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnAnimationRig
{
	public readonly record struct Pose( Numerics.Vector3 Position, Numerics.Quaternion Rotation )
	{
		public Pose ReflectY() => new( new( Position.X, -Position.Y, Position.Z ),
			new( -Rotation.X, Rotation.Y, -Rotation.Z, Rotation.W ) );
	}
	public readonly record struct Joint( string Name, int Parent, Pose Bind );

	public Joint[] Joints { get; }

	private DawnAnimationRig( Joint[] joints ) => Joints = joints;

	public bool Matches( DawnBoneRig target )
	{
		if ( Joints.Length != target.Bones.Length )
			return false;

		for ( int i = 0; i < Joints.Length; i++ )
		{
			var joint = Joints[i];
			var bone = target.Bones[i];
			// The FBX labels the first root after the object. The corresponding PRIM rig calls it GROUND.
			bool sameName = string.Equals( joint.Name, bone.Name, StringComparison.OrdinalIgnoreCase )
				|| (i == 0 && bone.Parent == -1 && string.Equals( bone.Name, "GROUND", StringComparison.OrdinalIgnoreCase ));
			if ( !sameName || joint.Parent != bone.Parent || Numerics.Vector3.DistanceSquared( joint.Bind.Position, bone.Position ) > 0.000025f
				|| MathF.Abs( Numerics.Quaternion.Dot( joint.Bind.Rotation, bone.Rotation ) ) < 0.99995f )
				return false;
		}

		return true;
	}

	public static DawnAnimationRig Read( Stream stream )
	{
		var payload = DawnAnimationBinary.ReadBody( stream );
		var bytes = payload.AsSpan();
		var header = DawnAnimationBinary.Slice( bytes, 0, 88 );
		var parents = DawnAnimationBinary.Array( bytes, header[24..], 2 );
		var names = DawnAnimationBinary.Array( bytes, header[72..], 16 );
		var transforms = DawnAnimationBinary.Array( bytes, header[56..], 32 );
		int count = parents.Length / 2;
		if ( count == 0 || names.Length / 16 != count || transforms.Length / 32 != count )
			throw new InvalidDataException( "Inconsistent Dawn animation rig joint counts." );

		var joints = new Joint[count];
		var usedNames = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < joints.Length; i++ )
		{
			var parent = BinaryPrimitives.ReadInt16LittleEndian( parents[(i * 2)..] );
			if ( parent < -1 || parent >= i )
				throw new InvalidDataException( "Invalid Dawn animation rig parent." );

			var name = DawnAnimationBinary.String( bytes, names[(i * 16)..] );
			if ( string.IsNullOrWhiteSpace( name ) )
				name = $"bone_{i}";
			if ( !usedNames.Add( name ) )
			{
				name += $"_{i}";
				while ( !usedNames.Add( name ) )
					name += "_";
			}

			var pose = transforms[(i * 32)..];
			var rotation = new Numerics.Quaternion( -DawnAnimationBinary.Float( pose ), -DawnAnimationBinary.Float( pose[4..] ),
				-DawnAnimationBinary.Float( pose[8..] ), DawnAnimationBinary.Float( pose[12..] ) );
			var position = DawnAnimationBinary.Vector( pose[16..] );
			var length = rotation.LengthSquared();
			if ( !float.IsFinite( length ) || length < 1e-8f || !float.IsFinite( position.LengthSquared() ) )
				throw new InvalidDataException( $"Invalid Dawn bind pose for animation joint '{name}'." );

			joints[i] = new( name, parent, new( position, Numerics.Quaternion.Normalize( rotation ) ) );
		}

		return new( joints );
	}
}

internal static class DawnAnimationBinary
{
	private const uint BinMagic = 0x314E4942;
	private const uint Format = 0x00021000;

	public static byte[] ReadBody( Stream stream )
	{
		Span<byte> header = stackalloc byte[16];
		stream.ReadExactly( header );
		if ( BinaryPrimitives.ReadUInt32LittleEndian( header ) != BinMagic
			|| BinaryPrimitives.ReadUInt32LittleEndian( header[4..] ) != Format )
			throw new InvalidDataException( "Unsupported Dawn animation BIN1 format." );

		int length = BinaryPrimitives.ReadInt32BigEndian( header[8..] );
		if ( length < 0 || length > stream.Length - header.Length )
			throw new InvalidDataException( "Invalid Dawn animation BIN1 body size." );

		var bytes = new byte[length];
		stream.ReadExactly( bytes );
		return bytes;
	}

	public static ReadOnlySpan<byte> Array( ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> header, int stride )
	{
		int count = BinaryPrimitives.ReadInt32LittleEndian( header[8..] );
		if ( count < 0 )
			throw new InvalidDataException( "Invalid Dawn animation array length." );

		return count == 0 ? default : Slice( bytes, Pointer( header ), (long)stride * count );
	}

	public static string String( ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> header )
	{
		int length = BinaryPrimitives.ReadInt32LittleEndian( header[8..] ) & 0x3FFFFFFF;
		var data = Slice( bytes, Pointer( header ), (long)length + 1 );
		if ( data[^1] != 0 || data[..^1].Contains( (byte)0 ) )
			throw new InvalidDataException( "Unterminated Dawn animation name." );

		return Encoding.UTF8.GetString( data[..^1] );
	}

	public static int Pointer( ReadOnlySpan<byte> bytes ) => checked((int)BinaryPrimitives.ReadUInt64LittleEndian( bytes ));

	public static ReadOnlySpan<byte> Slice( ReadOnlySpan<byte> bytes, int offset, long length )
	{
		if ( offset < 0 || offset > bytes.Length || length < 0 || length > bytes.Length - offset )
			throw new InvalidDataException( "Dawn animation pointer is outside its resource." );

		return bytes.Slice( offset, (int)length );
	}

	public static float Float( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadSingleLittleEndian( bytes );

	public static Numerics.Vector3 Vector( ReadOnlySpan<byte> bytes ) => new( Float( bytes ), Float( bytes[4..] ), Float( bytes[8..] ) );
}
