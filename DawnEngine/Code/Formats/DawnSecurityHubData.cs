using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DawnEngine;

internal static class DawnSecurityHubData
{
	internal const uint TextListType = 0x494c4554; // TELI
	internal const ulong LondonPasswords = 0x00fc22c43f10f201;
	internal const ulong LaptopId = 0x008cee9c60254524;

	internal sealed record Binding( uint Password, string[] Cameras, string[] AlarmGroups );

	// The London code entities point into the localized password list through external references.
	// Use the verified text keys for the installed placements until external code references are supported.
	public static uint PasswordKey( ulong layer, int row ) => (layer, row) switch
	{
		(0x00c94b358d1a7e77, 12602 ) => 0xd8f9f765, // Reception hall
		(0x00c94b358d1a7e77, 12603 ) => 0x637b8441, // CSO lobby
		(0x00c94b358d1a7e77, 13558 ) => 0xcc85901e, // CSO control room
		(0x00e920c67dc05f3d, 9550 ) => 0x5d723051, // Exhibition hall
		_ => 0
	};

	public static Dictionary<uint, string> ReadPasswords( Stream input )
	{
		using var reader = new BinaryReader( input, Encoding.UTF8, leaveOpen: true );
		int count = reader.ReadInt32();
		if ( count is < 1 or > 128 )
			throw new InvalidDataException( "Invalid Dawn password text list." );

		var values = new Dictionary<uint, string>( count );
		for ( int i = 0; i < count; i++ )
		{
			uint key = reader.ReadUInt32();
			int length = reader.ReadInt32();
			if ( length is < 1 or > 128 || length >= input.Length - input.Position )
				throw new InvalidDataException( "Invalid Dawn password text entry." );
			var bytes = reader.ReadBytes( length );
			if ( reader.ReadByte() != 0 || !values.TryAdd( key, Encoding.UTF8.GetString( bytes ) ) )
				throw new InvalidDataException( "Invalid Dawn password text key or terminator." );
		}
		return values;
	}
}
