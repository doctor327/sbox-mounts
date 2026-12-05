
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DawnEngine;

internal sealed class DawnHeaderLibrary : IDisposable
{
	private const int ResourceHeaderSize = 24;
	private const int BinHeaderSize = 16;
	private const int LibraryRecordSize = 0xB0;
	private const int ArrayRecordSize = 16;
	private const uint HeaderLibraryMagic = 0x484C4942; // BILH
	private const uint ResourceLibraryMagic = 0x524C4942; // BILR
	private const uint BinMagic = 0x314E4942; // BIN1
	private const uint PcBinFormat = 0x00010800;
	private const uint StreamedSoundType = 0x53425346; // FSBS
	private const string LibraryExtension = ".pc_resourcelib";

	private readonly Stream _stream;
	private readonly long _bodyStart;
	private readonly long _bodyLength;

	internal sealed record Library( string Id, string ArchiveName, uint RuntimeKey, string[] Languages, uint PayloadSize, int ResourceCount, long ResourceTable );
	internal readonly record struct ResourceName( uint LibraryKey, int Index, ulong Id, string Name );
	internal readonly record struct Resource( int Index, uint Type, long Offset, long Size, long HeaderOffset, int HeaderLength )
	{
		public string TypeName
		{
			get
			{
				Span<byte> bytes = stackalloc byte[4];
				BinaryPrimitives.WriteUInt32LittleEndian( bytes, Type );
				return Encoding.ASCII.GetString( bytes );
			}
		}
	}

	public IReadOnlyList<Library> Libraries { get; }

	public DawnHeaderLibrary( Stream stream )
	{
		_stream = stream;
		try
		{
			using var reader = new BinaryReader( stream, Encoding.UTF8, leaveOpen: true );
			if ( stream.Length < ResourceHeaderSize + BinHeaderSize || reader.ReadUInt32() != HeaderLibraryMagic )
				throw new InvalidDataException( "Invalid BILH header." );

			var referenceSize = reader.ReadUInt32();
			var stateSize = reader.ReadUInt32();
			var dataSize = reader.ReadUInt32();
			var binStart = ResourceHeaderSize + (long)referenceSize + stateSize;
			if ( dataSize < BinHeaderSize || binStart + dataSize != stream.Length )
				throw new InvalidDataException( "Invalid BILH section sizes." );

			stream.Position = binStart;
			if ( reader.ReadUInt32() != BinMagic || reader.ReadUInt32() != PcBinFormat )
				throw new InvalidDataException( "Unsupported DXMD header library BIN1 format." );

			_bodyLength = BinaryPrimitives.ReverseEndianness( reader.ReadUInt32() );
			_bodyStart = binStart + BinHeaderSize;
			if ( _bodyLength > dataSize - BinHeaderSize )
				throw new InvalidDataException( "Invalid BIN1 body size." );

			Libraries = ReadLibraries( reader );
		}
		catch
		{
			stream.Dispose();
			throw;
		}
	}

	private Library[] ReadLibraries( BinaryReader reader )
	{
		// BIN1 offsets are relative to the body, after its 16-byte wrapper.
		SeekBody( 0x10, ArrayRecordSize );
		var (table, count) = ReadArray( reader, LibraryRecordSize );
		var libraries = new Library[count];
		for ( int i = 0; i < libraries.Length; i++ )
		{
			var record = table + i * (long)LibraryRecordSize;
			SeekBody( record, LibraryRecordSize );
			var id = ReadString( reader );
			if ( !id.EndsWith( LibraryExtension, StringComparison.Ordinal ) )
				throw new InvalidDataException( $"Invalid Dawn resource library identifier '{id}'." );

			// On disk the name is MD5 of the lowercase ID through its final period.
			var normalized = id.ToLowerInvariant();
			var stem = normalized[..(normalized.LastIndexOf( '.' ) + 1)];
			var hash = MD5.HashData( Encoding.UTF8.GetBytes( stem ) );
			var archiveName = Convert.ToHexString( hash ) + LibraryExtension;
			var runtimeHash = MD5.HashData( Encoding.UTF8.GetBytes( normalized ) );
			var runtimeKey = BinaryPrimitives.ReadUInt32BigEndian( runtimeHash.AsSpan( 4, 4 ) );

			SeekBody( record + 0x38, ArrayRecordSize );
			var (languagesOffset, languageCount) = ReadArray( reader, ArrayRecordSize );
			var languages = new string[languageCount];
			for ( int lang = 0; lang < languages.Length; lang++ )
			{
				SeekBody( languagesOffset + lang * (long)ArrayRecordSize, ArrayRecordSize );
				languages[lang] = ReadString( reader );
			}

			SeekBody( record + 0x70, ArrayRecordSize * 2 );
			var (libraryHeader, libraryHeaderSize) = ReadArray( reader, 1 );
			var (resourceTable, resourceCount) = ReadArray( reader, ArrayRecordSize );
			if ( libraryHeaderSize != ResourceHeaderSize )
				throw new InvalidDataException( $"Missing BILR metadata for '{id}'." );

			SeekBody( libraryHeader, libraryHeaderSize );
			var payloadSize = ReadResourceLibraryHeader( reader );
			libraries[i] = new( id, archiveName, runtimeKey, languages, payloadSize, resourceCount, resourceTable );
		}

		return libraries;
	}

	public IEnumerable<ResourceName> ReadNames( Func<uint, int, bool> include )
	{
		using var reader = new BinaryReader( _stream, Encoding.UTF8, leaveOpen: true );
		SeekBody( 0x40, ArrayRecordSize );
		var (offset, size) = ReadArray( reader, 1 );
		if ( size == 0 )
			yield break;

		const int paddingSize = 6;
		const int entrySize = 20 + paddingSize;
		if ( size < sizeof( uint ) )
			throw new InvalidDataException( "Truncated Dawn resource name table." );

		SeekBody( offset, size );
		var count = reader.ReadUInt32();
		var end = _stream.Position + size - sizeof( uint );
		if ( count * (long)entrySize > end - _stream.Position )
			throw new InvalidDataException( "Invalid Dawn resource name count." );

		for ( uint i = 0; i < count; i++ )
		{
			if ( end - _stream.Position < entrySize )
				throw new InvalidDataException( "Truncated Dawn resource name entry." );

			var key = reader.ReadUInt32();
			var index = (int)(reader.ReadUInt32() & 0x3FFFFFFF);
			var id = reader.ReadUInt64();
			var length = reader.ReadInt32();
			if ( length < 0 || length > end - _stream.Position - paddingSize )
				throw new InvalidDataException( "Invalid Dawn resource name length." );

			if ( !include( key, index ) )
			{
				_stream.Seek( length + paddingSize, SeekOrigin.Current );
				continue;
			}

			var name = Encoding.UTF8.GetString( reader.ReadBytes( length ) );
			if ( reader.ReadByte() != 0 )
				throw new InvalidDataException( "Invalid Dawn resource name terminator." );

			_stream.Seek( paddingSize - 1, SeekOrigin.Current );
			yield return new( key, index, id, name );
		}

		if ( _stream.Position != end )
			throw new InvalidDataException( "Unexpected bytes in the Dawn resource name table." );
	}

	public static ulong[] ReadReferences( Stream stream, Resource resource )
	{
		using var reader = new BinaryReader( stream, Encoding.UTF8, leaveOpen: true );
		if ( resource.HeaderOffset < ResourceHeaderSize || resource.HeaderLength < ResourceHeaderSize
			|| resource.HeaderOffset > stream.Length || resource.HeaderLength > stream.Length - resource.HeaderOffset )
			throw new InvalidDataException( "Truncated Dawn resource header." );

		stream.Position = resource.HeaderOffset;
		if ( BinaryPrimitives.ReverseEndianness( reader.ReadUInt32() ) != resource.Type )
			throw new InvalidDataException( "Dawn resource header does not match its catalog entry." );

		var size = reader.ReadInt32();
		if ( size == 0 )
			return [];
		if ( size < sizeof( uint ) || size > resource.HeaderLength - ResourceHeaderSize )
			throw new InvalidDataException( "Invalid Dawn resource reference table size." );

		stream.Position = resource.HeaderOffset + ResourceHeaderSize;
		var count = reader.ReadUInt32() & 0x3FFFFFFF;
		if ( sizeof( uint ) + count * 14L != size )
			throw new InvalidDataException( "Unsupported Dawn resource reference table layout." );

		var references = new ulong[count];
		for ( int i = 0; i < references.Length; i++ )
			references[i] = reader.ReadUInt64();

		return references;
	}

	public IEnumerable<Resource> ReadResources( Library library )
	{
		using var reader = new BinaryReader( _stream, Encoding.UTF8, leaveOpen: true );
		var offset = (long)ResourceHeaderSize;
		var end = offset + library.PayloadSize;
		var batchLimit = Math.Min( library.ResourceCount, 256 );
		var table = new byte[batchLimit * ArrayRecordSize];
		for ( int first = 0; first < library.ResourceCount; first += batchLimit )
		{
			var count = Math.Min( batchLimit, library.ResourceCount - first );
			var length = count * ArrayRecordSize;
			SeekBody( library.ResourceTable + first * (long)ArrayRecordSize, length );
			_stream.ReadExactly( table.AsSpan( 0, length ) );

			for ( int i = 0; i < count; i++ )
			{
				var position = i * ArrayRecordSize;
				var header = BinaryPrimitives.ReadInt64LittleEndian( table.AsSpan( position, 8 ) );
				var headerLength = BinaryPrimitives.ReadInt32LittleEndian( table.AsSpan( position + 8, 4 ) );
				if ( headerLength < ResourceHeaderSize )
					throw new InvalidDataException( $"Truncated resource header in '{library.Id}'." );

				SeekBody( header, headerLength );
				var type = BinaryPrimitives.ReverseEndianness( reader.ReadUInt32() );
				_stream.Seek( 8, SeekOrigin.Current ); // Reference and state section lengths
				var size = (long)reader.ReadUInt32();
				if ( type == StreamedSoundType )
					size += ResourceHeaderSize; // FSBS payloads carry their own 24-byte resource header.
				if ( size > end - offset )
					throw new InvalidDataException( $"Resource payload extends past '{library.Id}'." );

				yield return new( first + i, type, offset, size, _bodyStart + header, headerLength );
				offset += size;
			}
		}

		if ( offset != end )
			throw new InvalidDataException( $"Resource sizes do not match BILR metadata for '{library.Id}'." );
	}

	public static Stream OpenResource( DawnArchiveSet archives, Library library, Resource resource )
	{
		using ( var stream = archives.OpenRead( library.ArchiveName ) )
		using ( var reader = new BinaryReader( stream ) )
		{
			if ( stream.Length != ResourceHeaderSize + (long)library.PayloadSize || ReadResourceLibraryHeader( reader ) != library.PayloadSize )
				throw new InvalidDataException( $"BILR payload for '{library.Id}' does not match its header library." );
		}

		if ( resource.Offset < ResourceHeaderSize )
			throw new InvalidDataException( $"Resource overlaps the BILR header of '{library.Id}'." );

		return archives.OpenRead( library.ArchiveName, resource.Offset, resource.Size );
	}

	private static uint ReadResourceLibraryHeader( BinaryReader reader )
	{
		if ( reader.ReadUInt32() != ResourceLibraryMagic || reader.ReadUInt64() != 0 )
			throw new InvalidDataException( "Unsupported BILR header." );

		return reader.ReadUInt32();
	}

	private (long Offset, int Count) ReadArray( BinaryReader reader, int stride )
	{
		var offset = reader.ReadInt64();
		var count = reader.ReadInt32();
		reader.ReadUInt32(); // Serialized capacity
		if ( count < 0 || (count > 0 && !IsInBody( offset, count * (long)stride )) )
			throw new InvalidDataException( "Invalid BIN1 array range." );

		return (offset, count);
	}

	private string ReadString( BinaryReader reader )
	{
		var offset = reader.ReadInt64();
		var length = reader.ReadUInt32() & 0x3FFFFFFF;
		if ( length > 4096 )
			throw new InvalidDataException( "Invalid BIN1 string length." );

		SeekBody( offset, length + 1 );
		Span<byte> bytes = stackalloc byte[(int)length];
		_stream.ReadExactly( bytes );
		if ( reader.ReadByte() != 0 || bytes.Contains( (byte)0 ) )
			throw new InvalidDataException( "Invalid BIN1 string terminator." );

		return Encoding.UTF8.GetString( bytes );
	}

	private bool IsInBody( long offset, long length ) => offset >= 0 && offset <= _bodyLength && length <= _bodyLength - offset;

	private void SeekBody( long offset, long length )
	{
		if ( !IsInBody( offset, length ) )
			throw new InvalidDataException( "BIN1 offset extends outside the body." );

		_stream.Position = _bodyStart + offset;
	}

	public void Dispose() => _stream.Dispose();
}
