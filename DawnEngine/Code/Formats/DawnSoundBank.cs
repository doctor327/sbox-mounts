using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace DawnEngine;

internal static class DawnSoundBank
{
	internal const uint ArchiveType = 0x46425346; // FSBF
	public const uint Pcm16 = 2;
	public const uint Vorbis = 15;

	private static readonly int[] Rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
	private static readonly int[] Channels = [1, 2, 6, 8];

	public sealed record Sample( string Name, int Channels, int Rate, int Frames, long Offset, long Length,
		uint? SetupId, int LoopStart, int LoopEnd );

	public sealed record Bank( uint Codec, Sample[] Samples );

	public static Bank Read( Stream stream )
	{
		Span<byte> wrapper = stackalloc byte[24];
		stream.ReadExactly( wrapper );
		int wrapperSize = wrapper[..4].SequenceEqual( "MBSF"u8 ) ? 24 : wrapper[..4].SequenceEqual( "SBSF"u8 ) ? 40 : 0;
		if ( wrapperSize == 0 )
			throw new InvalidDataException( "Invalid Dawn sound bank wrapper." );
		long payloadSize = ReadU32( wrapper[12..] ) - (wrapperSize - 24);
		if ( payloadSize < 60 || wrapperSize + payloadSize > stream.Length )
			throw new InvalidDataException( "Dawn sound bank extends beyond its file." );

		return ReadFsb( stream, wrapperSize, payloadSize );
	}

	// Packed FSBF resources begin with a 16-byte metadata prefix and end at the FSB table's data boundary.
	internal static Bank ReadArchive( Stream stream ) => ReadFsb( stream, 16, stream.Length - 16 );

	private static Bank ReadFsb( Stream stream, int offsetFromStart, long payloadSize )
	{
		if ( payloadSize < 60 || offsetFromStart + payloadSize > stream.Length )
			throw new InvalidDataException( "Dawn FSB exceeds its declared resource." );
		stream.Position = offsetFromStart;
		Span<byte> header = stackalloc byte[60];
		stream.ReadExactly( header );
		if ( !header[..4].SequenceEqual( "FSB5"u8 ) || ReadU32( header[4..] ) != 1 )
			throw new NotSupportedException( "Unsupported Dawn FSB bank version." );
		int count = ReadInt32( header[8..] );
		int headerSize = ReadInt32( header[12..] );
		int namesSize = ReadInt32( header[16..] );
		long dataSize = ReadU32( header[20..] );
		uint codec = ReadU32( header[24..] );
		if ( count is < 1 or > 65535 || headerSize < count * 8 || headerSize > 16 * 1024 * 1024
			|| namesSize < count * 4 || namesSize > 8 * 1024 * 1024 || 60L + headerSize + namesSize + dataSize != payloadSize )
			throw new InvalidDataException( "Invalid Dawn FSB table sizes." );

		var table = new byte[headerSize];
		var names = new byte[namesSize];
		stream.ReadExactly( table );
		stream.ReadExactly( names );
		long dataStart = stream.Position;
		var samples = new Sample[count];
		var cursor = table.AsSpan();
		for ( int i = 0; i < count; ++i )
		{
			ulong mode = BinaryPrimitives.ReadUInt64LittleEndian( Take( ref cursor, 8 ) );
			long offset = (long)((mode >> 7) & 0x07ffffff) * 32;
			int frames = (int)(mode >> 34);
			int channels = Channels[(int)(mode >> 5) & 3];
			int rateIndex = (int)(mode >> 1) & 15;
			int rate = rateIndex < Rates.Length ? Rates[rateIndex] : 0;
			uint? setupId = null;
			int loopStart = -1;
			int loopEnd = -1;

			bool more = (mode & 1) != 0;
			while ( more )
			{
				uint flag = ReadU32( Take( ref cursor, 4 ) );
				more = (flag & 1) != 0;
				var field = Take( ref cursor, (int)((flag >> 1) & 0xffffff) );
				switch ( flag >> 25 )
				{
					case 1 when field.Length >= 1: channels = field[0]; break;
					case 2 when field.Length >= 4: rate = ReadInt32( field ); break;
					case 3 when field.Length >= 8:
						loopStart = ReadInt32( field );
						loopEnd = ReadInt32( field[4..], 1 );
						break;
					case 11 when field.Length >= 4: setupId = ReadU32( field ); break;
					case 14 when field.Length >= 4:
						uint streams = ReadU32( field );
						if ( streams > 32 || channels > 32 )
							throw new InvalidDataException( "Invalid Dawn FSB interleave count." );
						channels *= (int)streams;
						break;
				}
			}

			int nameAt = ReadInt32( names.AsSpan( i * 4 ) );
			if ( offset >= dataSize || frames <= 0 || channels is < 1 or > 32 || rate is < 1000 or > 384000
				|| nameAt < count * 4 || nameAt >= names.Length )
				throw new InvalidDataException( "Invalid Dawn FSB sample metadata." );
			var nameBytes = names.AsSpan( nameAt );
			int end = nameBytes.IndexOf( (byte)0 );
			if ( end < 0 )
				throw new InvalidDataException( "Unterminated Dawn FSB sample name." );
			if ( i > 0 )
			{
				var previous = samples[i - 1];
				long sampleLength = dataStart + offset - previous.Offset;
				if ( sampleLength <= 0 )
					throw new InvalidDataException( "Dawn FSB sample offsets are not strictly increasing." );
				samples[i - 1] = previous with { Length = sampleLength };
			}
			samples[i] = new( Encoding.UTF8.GetString( nameBytes[..end] ), channels, rate, frames, dataStart + offset,
				dataSize - offset, setupId, loopStart, loopEnd );
		}
		return new( codec, samples );
	}

	public static byte[] ReadPcm16( Stream stream, Sample sample )
	{
		long length = (long)sample.Frames * sample.Channels * sizeof( short );
		if ( length <= 0 || length > sample.Length || length > 128 * 1024 * 1024 )
			throw new InvalidDataException( "Invalid or oversized Dawn PCM data." );
		var pcm = new byte[(int)length];
		stream.Position = sample.Offset;
		stream.ReadExactly( pcm );
		return pcm;
	}

	private static ReadOnlySpan<byte> Take( ref Span<byte> cursor, int length )
	{
		if ( length > cursor.Length )
			throw new InvalidDataException( "Dawn FSB sample table ends early." );
		var result = cursor[..length];
		cursor = cursor[length..];
		return result;
	}

	private static int ReadInt32( ReadOnlySpan<byte> bytes, int increment = 0 )
	{
		uint value = ReadU32( bytes );
		if ( value > int.MaxValue - increment )
			throw new InvalidDataException( "Dawn FSB metadata exceeds the supported range." );
		return (int)value + increment;
	}

	private static uint ReadU32( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadUInt32LittleEndian( bytes );
}
