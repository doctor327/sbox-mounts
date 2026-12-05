using System;
using System.Buffers.Binary;
using System.IO;

namespace DawnEngine;

// Vorbis I setup and Ogg framing: https://xiph.org/vorbis/doc/Vorbis_I_spec.html
// and https://xiph.org/ogg/doc/framing.html. FSB5 packets use a 16-bit length prefix.
internal static class DawnVorbis
{
	public readonly record struct Result( byte[] Ogg, int Packets, long RawFrames, long LastPageFrames, int Padding );
	private const int ShortBlock = 256;
	private const int LongBlock = 2048;

	public static Result ReadOgg( Stream bankStream, DawnSoundBank.Sample sample )
	{
		if ( sample.SetupId is not uint setupId )
			throw new InvalidDataException( "Missing Dawn Vorbis setup." );

		if ( sample.Offset < 0 || sample.Offset > bankStream.Length || sample.Length < 3
			|| sample.Length > bankStream.Length - sample.Offset || sample.Length > 128 * 1024 * 1024 )
			throw new InvalidDataException( "Invalid Dawn Vorbis sample bounds." );

		var setup = DawnVorbisSetup.Get( setupId );
		using var writer = new OggWriter();
		writer.Add( Identification( sample ), 0 );
		writer.Flush();
		writer.Add( Comment(), 0 );
		writer.Add( setup, 0 );
		writer.Flush();
		bankStream.Position = sample.Offset;

		long remaining = sample.Length;
		int packets = 0;
		int previousBlock = 0;
		long frames = 0;
		Span<byte> size = stackalloc byte[sizeof( ushort )];
		var packet = new byte[ushort.MaxValue];
		int padding = 0;
		while ( remaining >= size.Length )
		{
			bankStream.ReadExactly( size );
			remaining -= size.Length;
			int length = BinaryPrimitives.ReadUInt16LittleEndian( size );
			if ( length == 0 )
			{
				padding = checked((int)(remaining + size.Length));
				CheckZeroPadding( bankStream, remaining );
				remaining = 0;
				break;
			}
			if ( length > remaining )
				throw new InvalidDataException( "Dawn Vorbis packet extends past its sample." );

			var data = packet.AsSpan( 0, length );
			bankStream.ReadExactly( data );
			remaining -= length;
			if ( (data[0] & 1) != 0 )
				throw new InvalidDataException( "Unexpected non-audio packet in Dawn Vorbis data." );

			// All four supported, checksum-verified setup packets have two modes, short then long.
			int block = (data[0] & 2) == 0 ? ShortBlock : LongBlock;
			if ( previousBlock != 0 )
				frames += (previousBlock + block) / 4;
			writer.Add( data, frames );
			previousBlock = block;
			++packets;
		}
		if ( remaining > 0 )
		{
			padding = (int)remaining;
			CheckZeroPadding( bankStream, remaining );
		}

		if ( packets < 2 || sample.Frames > frames || frames - sample.Frames > LongBlock )
			throw new InvalidDataException( $"Invalid Dawn Vorbis duration: {sample.Frames} stated samples, {frames} from {packets} packets." );
		writer.Flush( sample.Frames );
		return new( writer.ToArray(), packets, frames, sample.Frames, padding );
	}

	private static void CheckZeroPadding( Stream stream, long count )
	{
		if ( count > 31 )
			throw new InvalidDataException( "Invalid Dawn Vorbis alignment padding length." );
		Span<byte> padding = stackalloc byte[(int)count];
		stream.ReadExactly( padding );
		foreach ( byte value in padding )
			if ( value != 0 )
				throw new InvalidDataException( "Nonzero Dawn Vorbis alignment padding." );
	}

	private static byte[] Identification( DawnSoundBank.Sample sample )
	{
		var header = new byte[30];
		header[0] = 1;
		"vorbis"u8.CopyTo( header.AsSpan( 1 ) );
		header[11] = checked((byte)sample.Channels);
		BinaryPrimitives.WriteInt32LittleEndian( header.AsSpan( 12 ), sample.Rate );
		header[28] = (11 << 4) | 8; // 2^11 long, 2^8 short.
		header[29] = 1;
		return header;
	}

	private static byte[] Comment()
	{
		ReadOnlySpan<byte> vendor = "s&box DawnEngine FSB5"u8;
		var packet = new byte[7 + 4 + vendor.Length + 4 + 1];
		packet[0] = 3;
		"vorbis"u8.CopyTo( packet.AsSpan( 1 ) );
		BinaryPrimitives.WriteInt32LittleEndian( packet.AsSpan( 7 ), vendor.Length );
		vendor.CopyTo( packet.AsSpan( 11 ) );
		packet[^1] = 1;
		return packet;
	}

	private sealed class OggWriter : IDisposable
	{
		private const int MaxSegments = 255;
		private const int HeaderLength = 27;
		private static readonly uint[] CrcTable = MakeCrcTable();

		private readonly MemoryStream _output = new();
		private readonly byte[] _body = new byte[MaxSegments * 255];
		private readonly byte[] _segments = new byte[MaxSegments];
		private readonly byte[] _header = new byte[HeaderLength + MaxSegments];
		private int _segmentCount;
		private int _bodyLength;
		private int _sequence;
		private long _granule;
		private long _previousAudioPage;

		public void Add( ReadOnlySpan<byte> packet, long granule )
		{
			int segmentCount = packet.Length / 255 + 1;
			if ( segmentCount > MaxSegments )
				throw new InvalidDataException( "Dawn Vorbis packet requires an Ogg continuation page." );
			if ( _segmentCount + segmentCount > MaxSegments || (_bodyLength >= 4096 && _sequence >= 2) )
				Flush();
			for ( int i = 1; i < segmentCount; ++i )
				_segments[_segmentCount++] = 255;
			_segments[_segmentCount++] = (byte)(packet.Length % 255);
			packet.CopyTo( _body.AsSpan( _bodyLength ) );
			_bodyLength += packet.Length;
			_granule = granule;
		}

		public void Flush( long? finalGranule = null )
		{
			if ( _segmentCount == 0 )
				return;
			if ( finalGranule.HasValue && finalGranule.Value < _previousAudioPage )
				throw new InvalidDataException( "Dawn Vorbis trim falls before the final Ogg page." );
			var head = _header.AsSpan( 0, HeaderLength + _segmentCount );
			var body = _body.AsSpan( 0, _bodyLength );
			head.Clear();
			"OggS"u8.CopyTo( head );
			head[5] = _sequence == 0 ? (byte)2 : finalGranule.HasValue ? (byte)4 : (byte)0;
			BinaryPrimitives.WriteInt64LittleEndian( head[6..], finalGranule ?? _granule );
			BinaryPrimitives.WriteInt32LittleEndian( head[14..], 1 );
			BinaryPrimitives.WriteInt32LittleEndian( head[18..], _sequence );
			head[26] = (byte)_segmentCount;
			_segments.AsSpan( 0, _segmentCount ).CopyTo( head[HeaderLength..] );
			uint crc = AppendCrc( AppendCrc( 0, head ), body );
			BinaryPrimitives.WriteUInt32LittleEndian( head[22..], crc );
			_output.Write( head );
			_output.Write( body );
			if ( _sequence >= 2 )
				_previousAudioPage = finalGranule ?? _granule;
			++_sequence;
			_segmentCount = 0;
			_bodyLength = 0;
		}

		public byte[] ToArray() => _output.ToArray();
		public void Dispose() => _output.Dispose();

		private static uint AppendCrc( uint crc, ReadOnlySpan<byte> data )
		{
			foreach ( byte b in data )
				crc = (crc << 8) ^ CrcTable[((crc >> 24) ^ b) & 255];
			return crc;
		}

		private static uint[] MakeCrcTable()
		{
			var table = new uint[256];
			for ( int i = 0; i < table.Length; ++i )
			{
				uint crc = (uint)i << 24;
				for ( int bit = 0; bit < 8; ++bit )
					crc = (crc << 1) ^ ((crc >> 31) != 0 ? 0x04c11db7u : 0u);
				table[i] = crc;
			}
			return table;
		}
	}
}
