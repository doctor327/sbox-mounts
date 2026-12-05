using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnAnimationClip
{
	private enum Channel : uint
	{
		BindRotation,
		BindPosition,
		ConstantRotation,
		ConstantPosition,
		Rotation64,
		Rotation32,
		AxisRotation,
		Position
	}

	private sealed record Track( Channel Channel, ushort[] Joints, int Offset );

	private readonly byte[] _bytes;
	private readonly Track[] _tracks;
	public string Name { get; }
	public float Rate { get; }
	public int FrameCount { get; }

	private DawnAnimationClip( byte[] bytes, Track[] tracks, string name, float rate, int frameCount )
	{
		_bytes = bytes;
		_tracks = tracks;
		Name = name;
		Rate = rate;
		FrameCount = frameCount;
	}

	public static DawnAnimationClip Read( Stream stream, DawnAnimationRig rig )
	{
		var bytes = DawnAnimationBinary.ReadBody( stream );
		var header = DawnAnimationBinary.Slice( bytes, 0, 80 );
		var name = DawnAnimationBinary.String( bytes, header );
		int jointCount = BinaryPrimitives.ReadUInt16LittleEndian( header[18..] );
		float rate = DawnAnimationBinary.Float( header[20..] );
		int frames = BinaryPrimitives.ReadInt32LittleEndian( header[24..] );
		if ( frames <= 0 || !float.IsFinite( rate ) || rate <= 0 || jointCount > rig.Joints.Length )
			throw new InvalidDataException( "Invalid Dawn clip dimensions." );

		var groups = DawnAnimationBinary.Array( bytes, header[64..], 40 );
		var tracks = new List<Track>();
		var channelsByJoint = new byte[rig.Joints.Length];
		int positions = 0;
		int rotations = 0;
		for ( int offset = 0; offset < groups.Length; offset += 40 )
		{
			var group = groups[offset..];
			var channel = (Channel)BinaryPrimitives.ReadUInt32LittleEndian( group );
			var indices = DawnAnimationBinary.Array( bytes, group[8..], 2 );
			var payload = DawnAnimationBinary.Array( bytes, group[24..], 1 );
			int count = indices.Length / 2;
			long expected = channel switch
			{
				Channel.BindRotation or Channel.BindPosition => 0,
				Channel.ConstantRotation => count * 8L,
				Channel.ConstantPosition => count * 12L,
				Channel.Rotation64 => count * 8L * frames,
				Channel.Rotation32 => count * 4L * frames,
				Channel.AxisRotation => count * (12L + 2L * frames),
				Channel.Position => count * 12L * frames,
				_ => throw new NotSupportedException( $"Unsupported Dawn animation channel {(uint)channel}." )
			};
			if ( expected != payload.Length )
				throw new InvalidDataException( $"Invalid Dawn {channel} payload size." );

			bool position = channel is Channel.BindPosition or Channel.ConstantPosition or Channel.Position;
			byte channelMask = position ? (byte)1 : (byte)2;
			var joints = new ushort[count];
			for ( int i = 0; i < joints.Length; i++ )
			{
				int joint = BinaryPrimitives.ReadUInt16LittleEndian( indices[(i * 2)..] );
				if ( joint >= channelsByJoint.Length || (channelsByJoint[joint] & channelMask) != 0 )
					throw new InvalidDataException( "Invalid or repeated Dawn clip joint channel." );

				channelsByJoint[joint] |= channelMask;
				joints[i] = (ushort)joint;
			}

			if ( position ) positions += count;
			else rotations += count;
			if ( !payload.IsEmpty )
				tracks.Add( new( channel, joints, DawnAnimationBinary.Pointer( group[24..] ) ) );
		}

		if ( positions != jointCount || rotations != jointCount )
			throw new InvalidDataException( "Inconsistent Dawn position and rotation channel counts." );

		return new( bytes, tracks.ToArray(), name, rate, frames );
	}

	public void ReadFrame( int frame, DawnAnimationRig rig, Span<DawnAnimationRig.Pose> pose )
	{
		if ( (uint)frame >= FrameCount || pose.Length != rig.Joints.Length )
			throw new ArgumentOutOfRangeException( nameof( frame ) );

		for ( int i = 0; i < pose.Length; i++ )
			pose[i] = rig.Joints[i].Bind;

		foreach ( var track in _tracks )
		{
			var data = _bytes.AsSpan( track.Offset );
			var count = track.Joints.Length;
			var firstSample = track.Channel is Channel.ConstantRotation or Channel.ConstantPosition ? 0 : frame * count;
			for ( int i = 0; i < count; i++ )
			{
				ref var joint = ref pose[track.Joints[i]];
				int sample = firstSample + i;
				switch ( track.Channel )
				{
					case Channel.ConstantPosition:
					case Channel.Position:
						var position = DawnAnimationBinary.Vector( data[(sample * 12)..] );
						if ( !float.IsFinite( position.LengthSquared() ) )
							throw new InvalidDataException( "Non-finite Dawn animation position." );
						joint = joint with { Position = position };
						break;
					case Channel.ConstantRotation:
					case Channel.Rotation64:
						joint = joint with { Rotation = ReadRotation( BinaryPrimitives.ReadUInt64LittleEndian( data[(sample * 8)..] ), 20 ) };
						break;
					case Channel.Rotation32:
						joint = joint with { Rotation = ReadRotation( BinaryPrimitives.ReadUInt32LittleEndian( data[(sample * 4)..] ), 10 ) };
						break;
					case Channel.AxisRotation:
						var axis = DawnAnimationBinary.Vector( data[(i * 12)..] );
						var length = axis.LengthSquared();
						if ( !float.IsFinite( length ) || length < 1e-8f )
							throw new InvalidDataException( "Invalid Dawn fixed-axis animation rotation." );
						int index = count * 12 + sample * 2;
						var angle = BinaryPrimitives.ReadInt16LittleEndian( data[index..] ) * (-MathF.PI / 32768f);
						joint = joint with { Rotation = Numerics.Quaternion.CreateFromAxisAngle( Numerics.Vector3.Normalize( axis ), angle ) };
						break;
				}
			}
		}
	}

	public bool HasClosedLoop( DawnAnimationRig rig )
	{
		if ( FrameCount < 2 || !Name.Contains( "loop", StringComparison.OrdinalIgnoreCase ) )
			return false;

		var first = new DawnAnimationRig.Pose[rig.Joints.Length];
		var last = new DawnAnimationRig.Pose[first.Length];
		ReadFrame( 0, rig, first );
		ReadFrame( FrameCount - 1, rig, last );
		for ( int i = 0; i < first.Length; i++ )
		{
			if ( Numerics.Vector3.DistanceSquared( first[i].Position, last[i].Position ) > 0.000004f
				|| MathF.Abs( Numerics.Quaternion.Dot( first[i].Rotation, last[i].Rotation ) ) < 0.99995f )
				return false;
		}

		return true;
	}

	private static Numerics.Quaternion ReadRotation( ulong packed, int bits )
	{
		ulong mask = (1UL << bits) - 1;
		float step = MathF.Sqrt( 2 ) / mask;
		float halfRange = 1 / MathF.Sqrt( 2 );
		float a = (packed & mask) * step - halfRange;
		float b = ((packed >> bits) & mask) * step - halfRange;
		float c = ((packed >> (2 * bits)) & mask) * step - halfRange;
		float d = MathF.Sqrt( Math.Max( 0, 1 - a * a - b * b - c * c ) );
		return (packed >> (3 * bits)) switch
		{
			0 => new( -d, -a, -b, c ),
			1 => new( -a, -d, -b, c ),
			2 => new( -a, -b, -d, c ),
			3 => new( -a, -b, -c, d ),
			_ => throw new InvalidDataException( "Invalid Dawn packed quaternion index." )
		};
	}
}
