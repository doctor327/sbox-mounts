using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DawnEngine;

internal sealed class DawnMapBlueprint( string[] names, DawnMapBlueprint.Connection[] connections )
{
	internal readonly record struct Connection( int From, int To, uint Output, uint Input );
	internal readonly record struct PropertyAlias( uint Name, int Row, uint Property );
	internal string this[int index] => names[index];
	internal Connection[] Connections => connections;

	internal static DawnMapBlueprint Read( DawnAssetCatalog catalog, DawnAssetCatalog.Entry owner, DawnMapTemplate table, ulong[] references )
	{
		var blueprint = catalog.Resolve( owner, references[table.Blueprint] );
		if ( blueprint?.Resource.Type != DawnMapTemplate.BlueprintType )
			throw new InvalidDataException( $"The authored blueprint for '{owner.Name}' could not be resolved." );
		using var stream = DawnHeaderLibrary.OpenResource( blueprint.Archive, blueprint.Library, blueprint.Resource );
		return Read( stream, table.Count );
	}

	internal static DawnMapBlueprint Read( Stream input, int expectedRows )
	{
		var body = ReadBody( input );
		var rows = ReadTable( body, 8, 128, expectedRows );
		var names = new string[expectedRows];
		for ( int i = 0; i < names.Length; ++i )
			names[i] = Name( body, rows[(i * 128 + 8)..] );

		var pins = ReadTable( body, 24, 16 );
		var connections = new Connection[pins.Length / 16];
		for ( int i = 0; i < connections.Length; ++i )
		{
			var pin = pins[(i * 16)..];
			connections[i] = new( BinaryPrimitives.ReadInt32LittleEndian( pin ), BinaryPrimitives.ReadInt32LittleEndian( pin[4..] ),
				BinaryPrimitives.ReadUInt32LittleEndian( pin[8..] ), BinaryPrimitives.ReadUInt32LittleEndian( pin[12..] ) );
		}
		return new( names, connections );
	}

	internal static IReadOnlyDictionary<string, DawnMapTemplate.EntityReference> ReadExposed( Stream input, int count, int root )
	{
		var body = ReadBody( input );
		var rows = ReadTable( body, 8, 128, count );
		var exposed = ReadArray( body, rows[(root * 128 + 40)..], 40 );
		var names = new Dictionary<string, DawnMapTemplate.EntityReference>( StringComparer.Ordinal );
		for ( int offset = 0; offset < exposed.Length; offset += 40 )
		{
			var entry = exposed[offset..];
			var name = Name( body, entry );
			var reference = DawnMapTemplate.ReadEntityReference( body, entry[16..], count );
			if ( name is not null && reference.Row >= 0 )
				names.TryAdd( name, reference );
		}
		return names;
	}

	internal static PropertyAlias[] ReadPropertyAliases( Stream input, int count, int root )
	{
		var body = ReadBody( input );
		var rows = ReadTable( body, 8, 128, count );
		var aliases = ReadArray( body, rows[(root * 128 + 24)..], 12 );
		var properties = new PropertyAlias[aliases.Length / 12];
		for ( int i = 0; i < properties.Length; i++ )
		{
			var alias = aliases[(i * 12)..];
			properties[i] = new( BinaryPrimitives.ReadUInt32LittleEndian( alias[8..] ),
				BinaryPrimitives.ReadInt32LittleEndian( alias[4..] ), BinaryPrimitives.ReadUInt32LittleEndian( alias ) );
		}
		return properties;
	}

	private static ReadOnlySpan<byte> ReadBody( Stream input )
	{
		if ( input.Length is < 96 or > 64 * 1024 * 1024 )
			throw new InvalidDataException( "Unsupported Dawn blueprint size." );
		var buffer = new byte[(int)input.Length];
		input.ReadExactly( buffer );
		var bytes = buffer.AsSpan();
		uint length = BinaryPrimitives.ReadUInt32BigEndian( bytes[8..] );
		if ( !bytes[..4].SequenceEqual( "BIN1"u8 ) || length < 80 || length > bytes.Length - 16 )
			throw new InvalidDataException( "Invalid Dawn blueprint BIN1 header." );
		return bytes.Slice( 16, (int)length );
	}

	private static string Name( ReadOnlySpan<byte> body, ReadOnlySpan<byte> value )
	{
		long start = BinaryPrimitives.ReadInt64LittleEndian( value );
		int size = BinaryPrimitives.ReadInt32LittleEndian( value[8..] ) & 0x3fff_ffff;
		return size is > 0 and <= 4096 && Fits( start, size, body.Length ) ? Encoding.UTF8.GetString( body.Slice( (int)start, size ) ) : null;
	}

	private static ReadOnlySpan<byte> ReadTable( ReadOnlySpan<byte> body, int field, int stride, int? expectedCount = null )
		=> ReadArray( body, body[field..], stride, expectedCount );

	private static ReadOnlySpan<byte> ReadArray( ReadOnlySpan<byte> body, ReadOnlySpan<byte> array, int stride, int? expectedCount = null )
	{
		long offset = BinaryPrimitives.ReadInt64LittleEndian( array );
		int count = BinaryPrimitives.ReadInt32LittleEndian( array[8..] );
		if ( count < 0 || (expectedCount.HasValue && expectedCount.Value != count)
			|| count != BinaryPrimitives.ReadInt32LittleEndian( array[12..] ) )
			throw new InvalidDataException( "Invalid Dawn blueprint table count." );
		if ( count == 0 )
			return [];
		if ( !Fits( offset, count * (long)stride, body.Length ) )
			throw new InvalidDataException( "Invalid Dawn blueprint table bounds." );
		return body.Slice( (int)offset, count * stride );
	}

	private static bool Fits( long offset, long size, int bound ) => offset >= 0 && offset <= bound && size <= bound - offset;
}
