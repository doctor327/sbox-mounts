using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace DawnEngine;

internal sealed class DawnTexture
{
	public const uint ResourceType = 0x54584554; // TEXT

	internal enum PixelFormat : ushort
	{
		Rgba32Float = 0x02,
		Rgba16Float = 0x0A,
		Rgba8 = 0x1C,
		Rg16Unorm = 0x23,
		Scalar8 = 0x43,
		Bc1 = 0x4A,
		Bc3 = 0x50,
		Bc4 = 0x53,
		Bc5 = 0x56,
		Bc6H = 0x58,
		Bc7 = 0x5B
	}

	private const int SurfaceHeaderSize = 32;

	private readonly record struct Surface( int Width, int Height, PixelFormat Format, int MipCount, int Dimensions );

	private readonly Surface _surface;
	private readonly long[] _pixelOffsets;
	private readonly int[] _mipSizes;

	public int Width => _surface.Width;
	public int Height => _surface.Height;
	public int MipCount => _mipSizes.Length;
	public int SurfaceCount => _pixelOffsets.Length;
	public bool IsCube => _surface.Dimensions == 1;
	public PixelFormat Format => _surface.Format;
	public int PixelBytes { get; }

	private DawnTexture( Surface surface, long[] pixelOffsets, int[] mipSizes, int pixelBytes )
	{
		_surface = surface;
		_pixelOffsets = pixelOffsets;
		_mipSizes = mipSizes;
		PixelBytes = pixelBytes;
	}

	public static DawnTexture ReadLayout( Stream stream )
	{
		Span<byte> count = stackalloc byte[4];
		stream.ReadExactly( count );
		var surfaceCount = BinaryPrimitives.ReadUInt32LittleEndian( count );
		if ( surfaceCount is 0 or > 2048 )
			throw new NotSupportedException( $"Unsupported Dawn texture with {surfaceCount} surfaces." );

		var pixelOffsets = new long[surfaceCount];
		int[] mipSizes = [];
		Surface surface = default;
		var pixelSize = 0;
		Span<byte> header = stackalloc byte[SurfaceHeaderSize];
		for ( int i = 0; i < pixelOffsets.Length; i++ )
		{
			var start = stream.Position;
			stream.ReadExactly( header );
			var size = BinaryPrimitives.ReadUInt32LittleEndian( header );
			var atlasSize = BinaryPrimitives.ReadUInt32LittleEndian( header[24..] );
			var pixelEnd = BinaryPrimitives.ReadUInt32LittleEndian( header[28..] );
			if ( size > stream.Length - start || pixelEnd < SurfaceHeaderSize || pixelEnd > size || atlasSize != size - pixelEnd )
				throw new InvalidDataException( "Invalid Dawn texture surface ranges." );

			var current = new Surface(
				BinaryPrimitives.ReadUInt16LittleEndian( header[8..] ),
				BinaryPrimitives.ReadUInt16LittleEndian( header[10..] ),
				(PixelFormat)BinaryPrimitives.ReadUInt16LittleEndian( header[14..] ),
				header[16], header[19] );

			if ( i == 0 )
			{
				surface = current;
				if ( surface.Dimensions is not (0 or 1) || (surface.Dimensions == 1 && (surfaceCount != 6 || surface.Width != surface.Height)) )
					throw new NotSupportedException( "Unsupported Dawn texture dimensions." );

				mipSizes = GetMipSizes( surface );
				foreach ( var mipSize in mipSizes )
					pixelSize = checked(pixelSize + mipSize);
			}

			if ( surface != current || pixelSize != pixelEnd - SurfaceHeaderSize )
				throw new InvalidDataException( "Dawn texture surface does not match its mip layout." );

			pixelOffsets[i] = start + SurfaceHeaderSize;
			stream.Position = start + size;
		}

		if ( stream.Position != stream.Length )
			throw new InvalidDataException( "Unexpected bytes after the Dawn texture surfaces." );

		return new( surface, pixelOffsets, mipSizes, checked(pixelSize * pixelOffsets.Length) );
	}

	private static int[] GetMipSizes( Surface surface )
	{
		var (blockWidth, blockBytes) = surface.Format switch
		{
			PixelFormat.Bc1 or PixelFormat.Bc4 => (4, 8),
			PixelFormat.Bc3 or PixelFormat.Bc5 or PixelFormat.Bc6H or PixelFormat.Bc7 => (4, 16),
			PixelFormat.Rgba32Float => (1, 16),
			PixelFormat.Rgba16Float => (1, 8),
			PixelFormat.Rgba8 or PixelFormat.Rg16Unorm => (1, 4),
			PixelFormat.Scalar8 => (1, 1),
			_ => throw new NotSupportedException( $"Unsupported Dawn texture format 0x{(ushort)surface.Format:X}." )
		};

		var maxMips = BitOperations.Log2( (uint)Math.Max( surface.Width, surface.Height ) ) + 1;
		if ( surface.Width is 0 or > 16384 || surface.Height is 0 or > 16384 || surface.MipCount < 1 || surface.MipCount > maxMips )
			throw new InvalidDataException( "Invalid Dawn texture dimensions or mip count." );

		var mipSizes = new int[surface.MipCount];
		for ( int mip = 0; mip < mipSizes.Length; mip++ )
		{
			var width = Math.Max( surface.Width >> mip, 1 );
			var height = Math.Max( surface.Height >> mip, 1 );
			var blocksWide = (width + blockWidth - 1) / blockWidth;
			var blocksHigh = (height + blockWidth - 1) / blockWidth;
			mipSizes[mip] = checked(blocksWide * blocksHigh * blockBytes);
		}

		return mipSizes;
	}

	public DawnTexture LimitResolution( int maxDimension )
	{
		int firstMip = 0;
		int skippedBytes = 0;
		while ( firstMip < MipCount - 1 && (Math.Max( Width, Height ) >> firstMip) > maxDimension )
			skippedBytes += _mipSizes[firstMip++];
		if ( firstMip == 0 )
			return this;

		var surface = _surface with
		{
			Width = Math.Max( Width >> firstMip, 1 ),
			Height = Math.Max( Height >> firstMip, 1 ),
			MipCount = MipCount - firstMip
		};
		var offsets = new long[SurfaceCount];
		for ( int i = 0; i < offsets.Length; i++ )
			offsets[i] = _pixelOffsets[i] + skippedBytes;
		return new( surface, offsets, _mipSizes[firstMip..], PixelBytes - skippedBytes * SurfaceCount );
	}

	/// <summary>Copies native blocks in s&amp;box builder order, with the smallest mip first.</summary>
	public void ReadPixels( Stream stream, Span<byte> pixels )
	{
		if ( pixels.Length != PixelBytes )
			throw new ArgumentException( "Destination does not match the Dawn texture size.", nameof( pixels ) );

		for ( int surface = 0; surface < SurfaceCount; surface++ )
		{
			stream.Position = _pixelOffsets[surface];
			var destination = pixels.Length;
			foreach ( var size in _mipSizes )
			{
				destination -= size * SurfaceCount;
				stream.ReadExactly( pixels.Slice( destination + surface * size, size ) );
			}
		}
	}
}
