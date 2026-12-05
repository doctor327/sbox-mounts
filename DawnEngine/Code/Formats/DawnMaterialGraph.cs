using System;

namespace DawnEngine;

internal readonly struct DawnMaterialGraph( string name )
{
	internal readonly record struct Coordinates( bool Secondary, int Transform = -1 );
	internal readonly record struct Layer( int Mask, Blend Operation );
	internal enum MaskSource { Texture, Vertex, VertexAndTexture }
	internal enum Blend { Replace = 1, Add, Multiply, Modulate }

	internal MaskSource Mask => Setting( Slot( "masktypesettings", includeChildren: true ), "mask~" ) switch
	{
		"vc" => MaskSource.Vertex,
		"vcmt" => MaskSource.VertexAndTexture,
		_ => MaskSource.Texture
	};
	internal bool TintsWithVertexColor => Setting( Slot( "blendwithvertexcolor" ), "~" ) is "1";
	internal bool UsesVertexAlpha => Setting( Slot( "blendwithvertexalpha" ), "~" ) is "1";
	internal bool HasMetalLayer => Setting( Slot( "materialtype2" ), "mt~" ) is "metal";

	internal Layer? GetLayer( string slot )
	{
		var data = Slot( slot );
		if ( data.IsEmpty )
			return null;

		int channel = ReadChannel( Setting( data, "bc~" ) );
		if ( Setting( data, "im~" ) is "1" )
			channel = -channel;
		var operation = Setting( data, "bo~" ) switch
		{
			"add" or "maskadditive" => Blend.Add,
			"multiply" or "maskmultiply" => Blend.Multiply,
			"modulate" or "maskmodulate" => Blend.Modulate,
			_ when channel == 0 && slot.StartsWith( "normalmap", StringComparison.Ordinal ) => Blend.Add,
			_ => Blend.Replace
		};
		return new( channel, operation );
	}

	internal bool ReusesTexture( string slot, string source )
	{
		var index = Setting( Slot( slot ), "uf~" );
		return !index.IsEmpty && index.SequenceEqual( Setting( Slot( source ), "df~" ) );
	}

	internal Blend RoughnessBlend( int layer, Blend fallback ) => Slot( $"specular{layer}/roughness" ).StartsWith( "repl,", StringComparison.Ordinal )
		? Blend.Replace : fallback;

	internal Coordinates? GetCoordinates( string slot )
	{
		var source = Setting( Slot( slot ), "uv~" );
		if ( source is "uv0" or "uv1" )
			return new( source is "uv1" );
		if ( source.Length != 2 || source[0] != 't' || source[1] is < '0' or > '9' )
			return null;

		var basis = Setting( Slot( $"uvt{source[1]}" ), "s~" );
		return basis is "uvset0" or "uvset1" ? new( basis is "uvset1", source[1] - '0' ) : null;
	}

	internal int Channel( string slot, string setting ) => ReadChannel( Setting( Slot( slot ), setting ) );

	private static int ReadChannel( ReadOnlySpan<char> value ) => value switch
	{
		"r" => 1,
		"g" => 2,
		"b" => 3,
		"a" => 4,
		_ => 0
	};

	private ReadOnlySpan<char> Slot( string slot, bool includeChildren = false )
	{
		if ( name is null )
			return default;

		int child = slot.IndexOf( '/' );
		ReadOnlySpan<char> data = name;
		if ( child >= 0 )
		{
			int start = data.IndexOf( $"{slot[..child]}#", StringComparison.Ordinal );
			if ( start < 0 )
				return default;
			data = data[(start + child + 1)..];
			int end = data.IndexOf( "!!", StringComparison.Ordinal );
			if ( end >= 0 )
				data = data[..end];
			slot = slot[(child + 1)..];
		}

		var token = $"{slot}#";
		int index = data.IndexOf( token, StringComparison.Ordinal );
		if ( index < 0 || (index > 0 && data[index - 1] is not ('!' or ',' or '?')) )
			return default;
		data = data[(index + token.Length)..];
		if ( includeChildren && data.Length >= 2 && data[0] == '!' && data[1] != '!' )
			data = data[1..];
		int next = includeChildren ? data.IndexOf( "!!", StringComparison.Ordinal ) : data.IndexOf( '!' );
		return next < 0 ? data : data[..next];
	}

	private static ReadOnlySpan<char> Setting( ReadOnlySpan<char> slot, string key )
	{
		int start = slot.IndexOf( key, StringComparison.Ordinal );
		if ( start < 0 || (start > 0 && slot[start - 1] is not (',' or '#')) )
			return default;
		var value = slot[(start + key.Length)..];
		int end = value.IndexOfAny( ',', '#' );
		return end < 0 ? value : value[..end];
	}
}
