using System;
using System.Buffers.Binary;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnColorGrade
{
	internal const ulong ClassId = 0x00cf1e551506aa07;
	internal const int LutSize = 32;
	private static readonly Numerics.Vector3 Luminance = new( 0.2126f, 0.7152f, 0.0722f );
	private static readonly DawnColorGrade Identity = new();

	private float _brightness, _contrast;
	private Tone _shadows, _midtones, _highlights;
	private Numerics.Vector2[] _shadowsCurve = [new( 0f, 1f ), new( 0.25f, 0f )];
	private Numerics.Vector2[] _highlightsCurve = [new( 0.75f, 0f ), new( 1f, 1f )];
	private Numerics.Vector4 _levelMin, _levelMax = Numerics.Vector4.One, _levelExponent = Numerics.Vector4.One;
	private Numerics.Vector4 _outputMin, _outputMax = Numerics.Vector4.One;

	private readonly record struct Tone( float Hue, float Saturation, float Luminosity, Numerics.Vector3 Balance );

	internal static byte[] Bake( DawnColorGrade grade )
	{
		grade ??= Identity;
		var data = new byte[LutSize * LutSize * LutSize * 8];
		const float step = 1f / (LutSize - 1);
		for ( int b = 0, offset = 0; b < LutSize; b++ )
			for ( int g = 0; g < LutSize; g++ )
				for ( int r = 0; r < LutSize; r++, offset += 8 )
				{
					var color = grade.Apply( new Numerics.Vector3( r, g, b ) * step );
					var texel = data.AsSpan( offset, 8 );
					BinaryPrimitives.WriteHalfLittleEndian( texel, (Half)color.X );
					BinaryPrimitives.WriteHalfLittleEndian( texel[2..], (Half)color.Y );
					BinaryPrimitives.WriteHalfLittleEndian( texel[4..], (Half)color.Z );
					BinaryPrimitives.WriteHalfLittleEndian( texel[6..], (Half)1f );
				}
		return data;
	}

	private Numerics.Vector3 Apply( Numerics.Vector3 color )
	{
		color = Levels( color, new( _levelMin.W ), new( _levelMax.W ), new( _levelExponent.W ) );
		color = Levels( color, Rgb( _levelMin ), Rgb( _levelMax ), Rgb( _levelExponent ) );
		color = Clamp( (color - new Numerics.Vector3( 0.5f )) * MathF.Max( 0f, 1f + _contrast ) + new Numerics.Vector3( 0.5f + _brightness ) );

		float luma = Numerics.Vector3.Dot( color, Luminance );
		float shadows = Weight( _shadowsCurve, luma );
		float highlights = Weight( _highlightsCurve, luma );
		float midtones = MathF.Max( 0f, 1f - shadows - highlights );
		float saturation = _shadows.Saturation * shadows + _midtones.Saturation * midtones + _highlights.Saturation * highlights;
		float hue = _shadows.Hue * shadows + _midtones.Hue * midtones + _highlights.Hue * highlights;
		float luminosity = _shadows.Luminosity * shadows + _midtones.Luminosity * midtones + _highlights.Luminosity * highlights;
		var balance = _shadows.Balance * shadows + _midtones.Balance * midtones + _highlights.Balance * highlights;
		color = Numerics.Vector3.Lerp( new( luma ), color, MathF.Max( 0f, 1f + saturation * 0.01f ) );
		if ( hue != 0f )
		{
			// Rotate hue around the neutral axis and preserve the original luminance.
			var axis = new Numerics.Vector3( 1f / MathF.Sqrt( 3f ) );
			var chroma = color - new Numerics.Vector3( luma );
			var (sin, cos) = MathF.SinCos( hue * (MathF.PI / 180f) );
			var rotated = chroma * cos + Numerics.Vector3.Cross( axis, chroma ) * sin + axis * Numerics.Vector3.Dot( axis, chroma ) * (1f - cos);
			color = rotated + new Numerics.Vector3( luma - Numerics.Vector3.Dot( rotated, Luminance ) );
		}
		color = Clamp( color + balance + new Numerics.Vector3( luminosity * 0.01f ) );
		color = Rgb( _outputMin ) + color * (Rgb( _outputMax ) - Rgb( _outputMin ));
		return Clamp( new Numerics.Vector3( _outputMin.W ) + color * (_outputMax.W - _outputMin.W) );
	}

	private static Numerics.Vector3 Levels( Numerics.Vector3 color, Numerics.Vector3 min, Numerics.Vector3 max, Numerics.Vector3 exponent )
	{
		color = Clamp( (color - min) / Numerics.Vector3.Max( max - min, new( 0.0001f ) ) );
		exponent = Numerics.Vector3.Clamp( exponent, new( 0.01f ), new( 10f ) );
		return new( MathF.Pow( color.X, exponent.X ), MathF.Pow( color.Y, exponent.Y ), MathF.Pow( color.Z, exponent.Z ) );
	}

	private static Numerics.Vector3 Rgb( Numerics.Vector4 value ) => new( value.X, value.Y, value.Z );
	private static Numerics.Vector3 Clamp( Numerics.Vector3 value ) => Numerics.Vector3.Clamp( value, Numerics.Vector3.Zero, Numerics.Vector3.One );

	private static float Weight( Numerics.Vector2[] curve, float value )
	{
		for ( int i = 1; i < curve.Length; ++i )
		{
			var a = curve[i - 1];
			var b = curve[i];
			if ( value > b.X )
				continue;
			// The source keys give the luma and weight. Interpolate between them for the LUT.
			float t = Math.Clamp( (value - a.X) / (b.X - a.X), 0f, 1f );
			return a.Y + (b.Y - a.Y) * t * t * (3f - 2f * t);
		}
		return curve[^1].Y;
	}

	internal static void ReadProperty( uint key, long value, ReadOnlySpan<byte> body, ref DawnColorGrade grade )
	{
		switch ( key )
		{
			case 0xc584d8e1: (grade ??= new())._brightness = Scalar( value ); break; // m_fBrightness
			case 0xa8b8c80f: (grade ??= new())._contrast = Scalar( value ); break; // m_fContrast
			case 0xbcc6f9be: (grade ??= new())._shadows = grade._shadows with { Hue = Scalar( value ) }; break;
			case 0xc7e5e634: (grade ??= new())._shadows = grade._shadows with { Saturation = Scalar( value ) }; break;
			case 0x5ff0f9f3: (grade ??= new())._shadows = grade._shadows with { Luminosity = Scalar( value ) }; break;
			case 0x95859aaa: (grade ??= new())._midtones = grade._midtones with { Hue = Scalar( value ) }; break;
			case 0x187de130: (grade ??= new())._midtones = grade._midtones with { Saturation = Scalar( value ) }; break;
			case 0x8068fef7: (grade ??= new())._midtones = grade._midtones with { Luminosity = Scalar( value ) }; break;
			case 0x20900fc6: (grade ??= new())._highlights = grade._highlights with { Hue = Scalar( value ) }; break;
			case 0x9b6ce60b: (grade ??= new())._highlights = grade._highlights with { Saturation = Scalar( value ) }; break;
			case 0x0379f9cc: (grade ??= new())._highlights = grade._highlights with { Luminosity = Scalar( value ) }; break;
			case 0x75427f4c: (grade ??= new())._shadows = grade._shadows with { Balance = Rgb( ReadVector( body, value, 3, default ) ) }; break;
			case 0xc31ee0fc: (grade ??= new())._midtones = grade._midtones with { Balance = Rgb( ReadVector( body, value, 3, default ) ) }; break;
			case 0xbd2f0b63: (grade ??= new())._highlights = grade._highlights with { Balance = Rgb( ReadVector( body, value, 3, default ) ) }; break;
			case 0x56ea0189: (grade ??= new())._levelMin = ReadVector( body, value, 4, default ); break; // m_LevelMin
			case 0x6ae73ed0: (grade ??= new())._levelMax = ReadVector( body, value, 4, Numerics.Vector4.One ); break; // m_LevelMax
			case 0x83fd9870: (grade ??= new())._levelExponent = ReadVector( body, value, 4, Numerics.Vector4.One ); break; // m_LevelExponent
			case 0xee847351: (grade ??= new())._outputMin = ReadVector( body, value, 4, default ); break; // m_OutputLevelMin
			case 0xd2894c08: (grade ??= new())._outputMax = ReadVector( body, value, 4, Numerics.Vector4.One ); break; // m_OutputLevelMax
			case 0xa7f682e5 when ReadCurve( body, value ) is { } curve: (grade ??= new())._shadowsCurve = curve; break;
			case 0x1dfbd943 when ReadCurve( body, value ) is { } curve: (grade ??= new())._highlightsCurve = curve; break;
		}
	}

	private static float Scalar( long value )
	{
		float result = BitConverter.Int32BitsToSingle( (int)value );
		return float.IsFinite( result ) ? result : 0f;
	}

	private static Numerics.Vector4 ReadVector( ReadOnlySpan<byte> body, long offset, int count, Numerics.Vector4 fallback )
	{
		if ( offset < 0 || offset > body.Length - count * sizeof( float ) )
			return fallback;
		var data = body[(int)offset..];
		var result = new Numerics.Vector4( BinaryPrimitives.ReadSingleLittleEndian( data ), BinaryPrimitives.ReadSingleLittleEndian( data[4..] ),
			BinaryPrimitives.ReadSingleLittleEndian( data[8..] ), count == 4 ? BinaryPrimitives.ReadSingleLittleEndian( data[12..] ) : 0f );
		return float.IsFinite( result.LengthSquared() ) ? result : fallback;
	}

	private static Numerics.Vector2[] ReadCurve( ReadOnlySpan<byte> body, long offset )
	{
		const int stride = 32;
		if ( offset < 0 || offset > body.Length - 16 )
			return null;
		var array = body[(int)offset..];
		long start = BinaryPrimitives.ReadInt64LittleEndian( array );
		int count = BinaryPrimitives.ReadInt32LittleEndian( array[8..] );
		if ( count is < 2 or > 64 || count != BinaryPrimitives.ReadInt32LittleEndian( array[12..] )
			|| start < 0 || start > body.Length - count * stride )
			return null;
		var keys = new Numerics.Vector2[count];
		for ( int i = 0; i < count; ++i )
		{
			var key = body[((int)start + i * stride)..];
			float luma = BinaryPrimitives.ReadSingleLittleEndian( key );
			float weight = BinaryPrimitives.ReadSingleLittleEndian( key[4..] );
			if ( !float.IsFinite( luma ) || !float.IsFinite( weight ) || (i > 0 && luma <= keys[i - 1].X) )
				return null;
			keys[i] = new( luma, Math.Clamp( weight, 0f, 1f ) );
		}
		return keys;
	}
}
