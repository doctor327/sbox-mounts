using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MaterialVector = System.Numerics.Vector4;

namespace DawnEngine;

internal sealed class DawnMaterialInstance
{
	private const int NodeSize = 16;

	private enum Tag : uint
	{
		Instance = 0x494E5354, // INST
		Bindings = 0x42494E44, // BIND
		RenderState = 0x52535441, // RSTA
		Texture = 0x54455854, // TEXT
		Name = 0x4E414D45, // NAME
		Enabled = 0x454E4142, // ENAB
		TextureIndex = 0x54584944, // TXID
		Value = 0x56414C55, // VALU
		DeferredBlend = 0x44424D44, // DBMD
		Cull = 0x43554C4C, // CULL
		Opacity = 0x4F504143, // OPAC
		AlphaTest = 0x41545354, // ATST
		AlphaReference = 0x41524546 // AREF
	}

	private enum Kind
	{
		Float,
		String,
		Integer,
		Group
	}

	private readonly record struct Node( Tag Tag, int Data, int Count, Kind Kind );

	internal sealed record RenderState( string Blend, string Cull, float Opacity, bool AlphaTest, float AlphaReference );

	public string Name { get; private init; }
	public string ShaderClass { get; private init; }
	public DawnMaterialGraph Graph { get; set; }
	public RenderState State { get; private set; } = new( "OPAQUE", string.Empty, 1f, false, 0f );
	public Dictionary<string, ulong> Textures { get; } = new( StringComparer.Ordinal );
	public Dictionary<string, MaterialVector> Parameters { get; } = new( StringComparer.Ordinal );

	public static DawnMaterialInstance Read( Stream stream, IReadOnlyList<ulong> references )
	{
		var bytes = new byte[checked((int)stream.Length)];
		stream.ReadExactly( bytes );
		var data = new MaterialData( bytes );
		var header = data.ReadInt32( 0 );
		var instance = data.ReadNode( data.ReadInt32( checked(header + 28) ) );
		if ( instance.Tag != Tag.Instance || instance.Kind != Kind.Group )
			throw new InvalidDataException( "Invalid Dawn material instance root." );

		var material = new DawnMaterialInstance
		{
			Name = data.FindString( instance, Tag.Name ),
			ShaderClass = data.ReadString( data.ReadInt32( header ) )
		};

		var bindings = data.Find( instance, Tag.Bindings );
		if ( bindings is not { Kind: Kind.Group } group )
			return material;

		foreach ( var item in data.GetChildren( group ) )
		{
			if ( item.Kind != Kind.Group || data.FindInteger( item, Tag.Enabled ) == 0 )
				continue;

			if ( item.Tag == Tag.RenderState )
			{
				material.State = new(
					data.FindString( item, Tag.DeferredBlend ) ?? "OPAQUE",
					data.FindString( item, Tag.Cull ) ?? string.Empty,
					data.FindVector( item, Tag.Opacity )?.X ?? 1f,
					data.FindInteger( item, Tag.AlphaTest ) is > 0,
					(data.FindInteger( item, Tag.AlphaReference ) ?? 0) / 255f );
				continue;
			}

			var name = data.FindString( item, Tag.Name );
			if ( string.IsNullOrEmpty( name ) )
				continue;

			if ( item.Tag == Tag.Texture && data.FindInteger( item, Tag.TextureIndex ) is >= 0 and var texture )
			{
				if ( texture >= references.Count )
					throw new InvalidDataException( $"Invalid reference for Dawn material texture '{name}'." );

				material.Textures[name] = references[texture];
			}
			else if ( data.FindVector( item, Tag.Value ) is { } value )
				material.Parameters[name] = value;
		}

		return material;
	}

	private sealed class MaterialData( byte[] bytes )
	{
		private ReadOnlySpan<byte> Slice( int offset, long length )
		{
			if ( offset < 0 || offset > bytes.Length || length < 0 || length > bytes.Length - offset )
				throw new InvalidDataException( "Dawn material property points outside the resource." );

			return bytes.AsSpan( offset, (int)length );
		}

		public int ReadInt32( int offset ) => BinaryPrimitives.ReadInt32LittleEndian( Slice( offset, sizeof( int ) ) );

		public Node ReadNode( int offset )
		{
			var span = Slice( offset, NodeSize );
			return new( (Tag)BinaryPrimitives.ReadUInt32LittleEndian( span ),
				BinaryPrimitives.ReadInt32LittleEndian( span[4..] ),
				BinaryPrimitives.ReadInt32LittleEndian( span[8..] ),
				(Kind)BinaryPrimitives.ReadInt32LittleEndian( span[12..] ) );
		}

		public IEnumerable<Node> GetChildren( Node node )
		{
			Slice( node.Data, node.Count * (long)NodeSize );
			for ( int i = 0; i < node.Count; i++ )
				yield return ReadNode( node.Data + i * NodeSize );
		}

		public Node? Find( Node node, Tag tag )
		{
			foreach ( var child in GetChildren( node ) )
			{
				if ( child.Tag == tag )
					return child;
			}

			return null;
		}

		public string ReadString( int offset, int? length = null )
		{
			var span = Slice( offset, length ?? (long)bytes.Length - offset );
			var terminator = span.IndexOf( (byte)0 );
			if ( terminator < 0 )
				throw new InvalidDataException( "Unterminated Dawn material string." );

			return Encoding.UTF8.GetString( span[..terminator] );
		}

		public string FindString( Node node, Tag tag ) => Find( node, tag ) is { Kind: Kind.String } value
			? ReadString( value.Data, value.Count )
			: null;

		public int? FindInteger( Node node, Tag tag ) => Find( node, tag ) is { Kind: Kind.Integer } value ? value.Data : null;

		public MaterialVector? FindVector( Node node, Tag tag )
		{
			if ( Find( node, tag ) is not { Kind: Kind.Float, Count: >= 1 and <= 4 } value )
				return null;

			if ( value.Count == 1 )
				return new MaterialVector( BitConverter.Int32BitsToSingle( value.Data ), 0f, 0f, 0f );

			var span = Slice( value.Data, value.Count * sizeof( float ) );
			return new MaterialVector(
				BinaryPrimitives.ReadSingleLittleEndian( span ),
				BinaryPrimitives.ReadSingleLittleEndian( span[4..] ),
				value.Count >= 3 ? BinaryPrimitives.ReadSingleLittleEndian( span[8..] ) : 0f,
				value.Count >= 4 ? BinaryPrimitives.ReadSingleLittleEndian( span[12..] ) : 0f );
		}
	}
}
