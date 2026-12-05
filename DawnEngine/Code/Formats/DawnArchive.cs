
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DawnEngine;

internal static class DawnArchive
{
	private const int HeaderSize = 24;
	private const uint Magic = 0x48435241; // ARCH
	private const int ChunkSize = 28;

	internal readonly record struct Location( string Path, long DirectoryOffset, uint EntryCount, uint LinkCount );
	internal readonly record struct Chunk( string Path, long Start, long Offset, long Length )
	{
		public long End => Start + Length;
	}

	internal sealed record Entry( Chunk[] Chunks, long Length );

	public static Location ReadLocation( string path, Stream stream )
	{
		using var reader = new BinaryReader( stream, Encoding.UTF8, leaveOpen: true );
		if ( stream.Length < HeaderSize || reader.ReadUInt32() != Magic )
			throw new InvalidDataException( $"Invalid ARCH header in '{path}'." );

		reader.ReadUInt32(); // Build tag
		var entryCount = reader.ReadUInt32();
		var linkCount = reader.ReadUInt32();
		var directoryOffset = reader.ReadInt64();

		if ( directoryOffset < HeaderSize || directoryOffset > stream.Length )
			throw new InvalidDataException( $"Invalid ARCH directory offset in '{path}'." );

		// A link requires a length and terminator. An entry also has 24 metadata bytes and a chunk count.
		if ( linkCount * 5L + entryCount * 33L > stream.Length - directoryOffset )
			throw new InvalidDataException( $"Invalid ARCH directory counts in '{path}'." );

		return new( path, directoryOffset, entryCount, linkCount );
	}

	public static Dictionary<string, Entry> ReadDirectory( Stream stream, Location archive, IReadOnlyDictionary<string, Location> locations )
	{
		using var reader = new BinaryReader( stream, Encoding.UTF8, leaveOpen: true );
		stream.Position = archive.DirectoryOffset;

		var links = new Location[archive.LinkCount];
		for ( int i = 0; i < links.Length; i++ )
		{
			var name = ReadName( reader );
			if ( !locations.TryGetValue( name, out links[i] ) )
				throw new InvalidDataException( $"Archive '{archive.Path}' links to missing archive '{name}'." );
		}

		var entries = new Dictionary<string, Entry>( StringComparer.OrdinalIgnoreCase );
		for ( uint i = 0; i < archive.EntryCount; i++ )
		{
			stream.Seek( 24, SeekOrigin.Current ); // Timestamp and 16 metadata bytes
			var name = ReadName( reader );
			var count = reader.ReadUInt32();
			if ( count * (long)ChunkSize > stream.Length - stream.Position )
				throw new InvalidDataException( $"Invalid chunk count for '{name}' in '{archive.Path}'." );

			var chunks = new Chunk[count];
			long length = 0;
			for ( int j = 0; j < chunks.Length; j++ )
			{
				var linkIndex = reader.ReadUInt32();
				var start = reader.ReadInt64();
				var offset = reader.ReadInt64();
				var size = reader.ReadInt64();
				if ( linkIndex >= links.Length || start != length || size <= 0 || size > long.MaxValue - length )
					throw new InvalidDataException( $"Invalid chunk mapping for '{name}' in '{archive.Path}'." );

				var source = links[linkIndex];
				if ( offset < HeaderSize || offset > source.DirectoryOffset || size > source.DirectoryOffset - offset )
					throw new InvalidDataException( $"Chunk for '{name}' extends outside the payload of '{source.Path}'." );

				chunks[j] = new( source.Path, start, offset, size );
				length += size;
			}

			if ( !entries.TryAdd( name, new( chunks, length ) ) )
				throw new InvalidDataException( $"Duplicate entry '{name}' in '{archive.Path}'." );
		}

		if ( stream.Position != stream.Length )
			throw new InvalidDataException( $"Unexpected data after the ARCH directory in '{archive.Path}'." );

		return entries;
	}

	private static string ReadName( BinaryReader reader )
	{
		var length = reader.ReadUInt32();
		if ( length is 0 or > 1024 )
			throw new InvalidDataException( "Invalid ARCH filename length." );

		Span<byte> bytes = stackalloc byte[(int)length];
		reader.BaseStream.ReadExactly( bytes );
		if ( reader.ReadByte() != 0 || bytes.Contains( (byte)0 ) )
			throw new InvalidDataException( "Invalid ARCH filename terminator." );

		return Encoding.UTF8.GetString( bytes );
	}
}
