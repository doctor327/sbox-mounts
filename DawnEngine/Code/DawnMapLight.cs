using System;
using System.Buffers.Binary;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static class DawnMapLight
{
	internal const uint ClassType = 0x54505043; // CPPT
	internal const ulong ClassId = 0x00e97464e708aa1d;
	private const string ClassPath = "[modules:/runtime.render.moduleinfo?zlightentity.class]";

	internal enum Kind { Directional, Omni, Spot, SquareSpot, Capsule }

	internal record struct Properties
	{
		public Numerics.Vector3? Color;
		public Numerics.Vector2? NearAttenuation;
		public Numerics.Vector2? FarAttenuation;
		public Numerics.Vector2? AngularAttenuation;
		public float? Power;
		public float? CapsuleHeight;
		public int? Type;
		public bool? Shadows;
	}

	internal readonly record struct Placement( Numerics.Vector3 Position, Numerics.Vector3 Direction, Numerics.Vector3 Color,
		float Power, float Radius, Numerics.Vector2 Angles, Kind Type, bool Shadows, float CapsuleHeight, float NearRadius );

	internal static bool IsLight( DawnAssetCatalog.Entry entry ) => entry?.Id == ClassId
		|| (entry?.Resource.Type == DawnMapTemplate.AspectType
			&& entry.Name.StartsWith( $"[assembly:/_g2_assets/templates/aspectdummy.aspect]({ClassPath}.entitytype,", StringComparison.OrdinalIgnoreCase )
			&& !entry.Name.Contains( "?zboneattachentity.class]", StringComparison.OrdinalIgnoreCase ));

	internal static Properties ReadDefaults( DawnAssetCatalog.Entry entry )
	{
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		if ( stream.Length is < 56 or > 16384 )
			throw new InvalidDataException( "Unsupported Dawn light class size." );
		var bytes = new byte[(int)stream.Length];
		stream.ReadExactly( bytes );
		uint length = BinaryPrimitives.ReadUInt32BigEndian( bytes.AsSpan( 8 ) );
		if ( !bytes.AsSpan( 0, 4 ).SequenceEqual( "BIN1"u8 ) || length < 40 || length > bytes.Length - 16 )
			throw new InvalidDataException( "Invalid Dawn light class." );

		var body = bytes.AsSpan( 16, (int)length );
		long offset = BinaryPrimitives.ReadInt64LittleEndian( body[16..] );
		int count = BinaryPrimitives.ReadInt32LittleEndian( body[24..] );
		if ( count < 0 || offset < 40 || offset > body.Length || count * 24L > body.Length - offset )
			throw new InvalidDataException( "Invalid Dawn light class property table." );

		Properties defaults = default;
		for ( int i = 0; i < count; i++ )
		{
			var property = body.Slice( (int)offset + i * 24, 24 );
			ReadProperty( BinaryPrimitives.ReadUInt32LittleEndian( property ), BinaryPrimitives.ReadInt64LittleEndian( property[16..] ), body, ref defaults );
		}
		return defaults;
	}

	internal static void ReadProperty( uint key, long value, ReadOnlySpan<byte> body, ref Properties properties )
	{
		switch ( key )
		{
			case 0x37974c79 when value >= 0 && value <= body.Length - 12: // m_diffuseColor
				var color = body[(int)value..];
				properties.Color = new( BinaryPrimitives.ReadSingleLittleEndian( color ), BinaryPrimitives.ReadSingleLittleEndian( color[4..] ), BinaryPrimitives.ReadSingleLittleEndian( color[8..] ) );
				break;
			case 0x9076f4d9: // m_fDiffusePower
				properties.Power = BitConverter.Int32BitsToSingle( unchecked((int)value) );
				break;
			case 0x4dee9884: // m_eLightType
				properties.Type = unchecked((int)value);
				break;
			case 0x7aeed2f9: // m_vFarAttenuation
				properties.FarAttenuation = InlineVector( value );
				break;
			case 0x55db9504: // m_vNearAttenuation
				properties.NearAttenuation = InlineVector( value );
				break;
			case 0x858fc767: // m_fCapsuleHeight
				properties.CapsuleHeight = BitConverter.Int32BitsToSingle( unchecked((int)value) );
				break;
			case 0xff2e5e11: // m_vAngularAttenuation
				properties.AngularAttenuation = InlineVector( value );
				break;
			case 0x9cc1e5a2 when value is 0 or 1: // m_bCastShadows
				properties.Shadows = value == 1;
				break;
		}
	}

	internal static Placement? Place( Properties values, Properties defaults, in Numerics.Matrix4x4 world, bool allowUnlit = false )
	{
		int? type = values.Type ?? defaults.Type;
		if ( type is not ((int)Kind.Omni or (int)Kind.Spot or (int)Kind.SquareSpot or (int)Kind.Capsule)
			|| (values.Color ?? defaults.Color) is not { } color || !float.IsFinite( color.LengthSquared() )
			|| (values.Power ?? defaults.Power) is not { } power || !float.IsFinite( power ) || (!allowUnlit && power <= 0f)
			|| (values.FarAttenuation ?? defaults.FarAttenuation) is not { } far || !float.IsFinite( far.Y ) || far.Y <= 0
			|| (values.AngularAttenuation ?? defaults.AngularAttenuation) is not { } angles || !float.IsFinite( angles.LengthSquared() ) )
			return null;

		var direction = new Numerics.Vector3( world.M31, world.M32, world.M33 );
		float length = direction.LengthSquared();
		if ( !float.IsFinite( length ) || length <= 0 )
			return null;
		float height = type == (int)Kind.Capsule ? values.CapsuleHeight ?? defaults.CapsuleHeight ?? 0f : 0f;
		float near = (values.NearAttenuation ?? defaults.NearAttenuation)?.Y ?? 0f;
		return new( world.Translation, Numerics.Vector3.Normalize( direction ), color, Math.Max( 0f, power ), far.Y, angles,
			(Kind)type.Value, values.Shadows ?? defaults.Shadows ?? false, float.IsFinite( height ) ? Math.Max( 0f, height ) : 0f,
			float.IsFinite( near ) ? Math.Clamp( near, 0f, far.Y ) : 0f );
	}

	private static Numerics.Vector2 InlineVector( long value ) => new( BitConverter.Int32BitsToSingle( unchecked((int)value) ), BitConverter.Int32BitsToSingle( (int)(value >> 32) ) );
}
