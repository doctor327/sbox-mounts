using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using ProbePosition = System.Numerics.Vector3;
using ProbeCoefficients = System.Numerics.Vector4;

namespace DawnEngine;

internal static class DawnIrradianceGrid
{
	internal const uint ResourceType = 0x56525249; // IRRV
	private const int ProbeStride = 120;
	private const int MaxVoxels = 262144;
	private const int MaxAxis = 192;
	private const float ProbeSpacing = 3.866f;
	private const int FaceCount = 6;

	internal readonly record struct Grid( ProbePosition Min, ProbePosition Max, int Width, int Height, int Depth );
	private readonly record struct Probe( ProbePosition Position, ProbeCoefficients Luminance, float ZSquared, float XSquaredMinusYSquared,
		ProbeCoefficients ChromaGreen, ProbeCoefficients ChromaOrange );

	internal static Grid Plan( ProbePosition min, ProbePosition max )
	{
		var margin = new ProbePosition( ProbeSpacing );
		min -= margin;
		max += margin;
		var size = max - min;
		float spacing = MathF.Max( ProbeSpacing, MathF.Max( size.X, MathF.Max( size.Y, size.Z ) ) / MaxAxis );
		while ( true )
		{
			int x = Math.Clamp( (int)MathF.Ceiling( size.X / spacing ), 1, MaxAxis );
			int y = Math.Clamp( (int)MathF.Ceiling( size.Y / spacing ), 1, MaxAxis );
			int z = Math.Clamp( (int)MathF.Ceiling( size.Z / spacing ), 1, MaxAxis );
			if ( x * y * z <= MaxVoxels )
				return new( min, max, x, y, z );
			spacing *= 1.25f;
		}
	}

	internal static byte[] Read( Stream stream, Grid grid, ProbePosition origin )
	{
		var probes = ReadProbes( stream );
		var index = new ProbeIndex( probes );
		int count = grid.Width * grid.Height * grid.Depth;
		var data = new byte[count * FaceCount * 8];
		var spacing = (grid.Max - grid.Min) / new ProbePosition( grid.Width, grid.Height, grid.Depth );
		var start = origin + grid.Min + spacing * 0.5f;
		Span<ProbePosition> faces = stackalloc ProbePosition[FaceCount];
		for ( int z = 0, voxel = 0; z < grid.Depth; ++z )
			for ( int y = 0; y < grid.Height; ++y )
				for ( int x = 0; x < grid.Width; ++x, ++voxel )
				{
					var source = index.Nearest( start + new ProbePosition( x, y, z ) * spacing );
					SampleFaces( source, faces );
					for ( int face = 0; face < FaceCount; ++face )
					{
						int offset = (face * count + voxel) * 8;
						var light = faces[face];
						WriteChannel( data.AsSpan( offset ), light.X );
						WriteChannel( data.AsSpan( offset + 2 ), light.Y );
						WriteChannel( data.AsSpan( offset + 4 ), light.Z );
						BinaryPrimitives.WriteHalfLittleEndian( data.AsSpan( offset + 6 ), (Half)1 );
					}
				}
		return data;
	}

	private static void SampleFaces( in Probe probe, Span<ProbePosition> faces )
	{
		// The native ambient cube samples the three positive axes, then the three negative axes.
		// Cross terms in the second-order luminance polynomial vanish on these axes.
		var harmonics = probe.Luminance;
		var dc = new ProbePosition( harmonics.W + probe.XSquaredMinusYSquared, harmonics.W - probe.XSquaredMinusYSquared, harmonics.W + probe.ZSquared );
		for ( int axis = 0; axis < 3; ++axis )
		{
			float luminance = dc[axis];
			var green = probe.ChromaGreen;
			var orange = probe.ChromaOrange;
			faces[axis] = ToRgb( luminance + harmonics[axis], green.W + green[axis], orange.W + orange[axis] );
			faces[axis + 3] = ToRgb( luminance - harmonics[axis], green.W - green[axis], orange.W - orange[axis] );
		}
	}

	private static ProbePosition ToRgb( float luminance, float greenChroma, float orangeChroma ) =>
		new( luminance - greenChroma + orangeChroma, luminance + greenChroma, luminance - greenChroma - orangeChroma );

	private static void WriteChannel( Span<byte> output, float value ) =>
		BinaryPrimitives.WriteHalfLittleEndian( output, (Half)Math.Clamp( value, 0f, (float)Half.MaxValue ) );

	private static Probe[] ReadProbes( Stream stream )
	{
		Span<byte> header = stackalloc byte[32];
		stream.ReadExactly( header );
		uint length = BinaryPrimitives.ReadUInt32BigEndian( header[8..] );
		long offset = BinaryPrimitives.ReadInt64LittleEndian( header[16..] );
		int count = BinaryPrimitives.ReadInt32LittleEndian( header[24..] );
		if ( !header[..4].SequenceEqual( "BIN1"u8 ) || BinaryPrimitives.ReadUInt32LittleEndian( header[4..] ) != 0x00020800
			|| length > stream.Length - 16 || offset < 116 || offset > length || count is < 1 or > 262144
			|| count != BinaryPrimitives.ReadInt32LittleEndian( header[28..] ) || count * ProbeStride > length - offset )
			throw new InvalidDataException( "Invalid Dawn irradiance probe table." );

		stream.Position = 16 + offset;
		var probes = new Probe[count];
		const int batchSize = 512;
		var buffer = ArrayPool<byte>.Shared.Rent( batchSize * ProbeStride );
		try
		{
			for ( int start = 0; start < count; start += batchSize )
			{
				int batch = Math.Min( batchSize, count - start );
				stream.ReadExactly( buffer.AsSpan( 0, batch * ProbeStride ) );
				for ( int i = 0; i < batch; ++i )
					probes[start + i] = ReadProbe( buffer.AsSpan( i * ProbeStride, ProbeStride ) );
			}
		}
		finally
		{
			ArrayPool<byte>.Shared.Return( buffer );
		}
		return probes;
	}

	private static Probe ReadProbe( ReadOnlySpan<byte> record )
	{
		var position = new ProbePosition( ReadFloat( record ), ReadFloat( record[4..] ), ReadFloat( record[8..] ) );
		var luminance = ReadCoefficients( record[80..] );
		float zSquared = ReadHalf( record[92..] );
		float difference = ReadHalf( record[96..] );
		var green = ReadCoefficients( record[104..] );
		var orange = ReadCoefficients( record[112..] );
		if ( !float.IsFinite( position.LengthSquared() ) || !float.IsFinite( luminance.LengthSquared() )
			|| !float.IsFinite( zSquared ) || !float.IsFinite( difference ) || !float.IsFinite( green.LengthSquared() ) || !float.IsFinite( orange.LengthSquared() ) )
			throw new InvalidDataException( "Invalid Dawn irradiance sample." );
		return new( position, luminance, zSquared, difference, green, orange );
	}

	private static ProbeCoefficients ReadCoefficients( ReadOnlySpan<byte> value ) =>
		new( ReadHalf( value ), ReadHalf( value[2..] ), ReadHalf( value[4..] ), ReadHalf( value[6..] ) );

	private static float ReadFloat( ReadOnlySpan<byte> value ) => BinaryPrimitives.ReadSingleLittleEndian( value );
	private static float ReadHalf( ReadOnlySpan<byte> value ) => (float)BinaryPrimitives.ReadHalfLittleEndian( value );

	private sealed class ProbeIndex
	{
		private static readonly IComparer<Probe>[] Comparers =
		[
			Comparer<Probe>.Create( ( a, b ) => a.Position.X.CompareTo( b.Position.X ) ),
			Comparer<Probe>.Create( ( a, b ) => a.Position.Y.CompareTo( b.Position.Y ) ),
			Comparer<Probe>.Create( ( a, b ) => a.Position.Z.CompareTo( b.Position.Z ) )
		];
		private readonly Probe[] probes;

		internal ProbeIndex( Probe[] points )
		{
			probes = points;
			Build( 0, points.Length, 0 );
		}

		internal Probe Nearest( ProbePosition point )
		{
			float distance = float.PositiveInfinity;
			int nearest = 0;
			Search( point, 0, probes.Length, 0, ref distance, ref nearest );
			return probes[nearest];
		}

		private void Build( int start, int end, int axis )
		{
			if ( end - start <= 1 )
				return;
			Array.Sort( probes, start, end - start, Comparers[axis] );
			int middle = (start + end) / 2;
			int nextAxis = (axis + 1) % 3;
			Build( start, middle, nextAxis );
			Build( middle + 1, end, nextAxis );
		}

		private void Search( ProbePosition point, int start, int end, int axis, ref float distance, ref int nearest )
		{
			if ( start >= end )
				return;
			int middle = (start + end) / 2;
			var delta = point - probes[middle].Position;
			float squared = delta.LengthSquared();
			if ( squared < distance )
			{
				distance = squared;
				nearest = middle;
			}
			float split = delta[axis];
			int nextAxis = (axis + 1) % 3;
			bool lower = split <= 0;
			Search( point, lower ? start : middle + 1, lower ? middle : end, nextAxis, ref distance, ref nearest );
			if ( split * split < distance )
				Search( point, lower ? middle + 1 : start, lower ? end : middle, nextAxis, ref distance, ref nearest );
		}
	}
}
