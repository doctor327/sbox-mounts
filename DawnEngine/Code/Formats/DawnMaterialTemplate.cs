using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MaterialVector = System.Numerics.Vector4;

namespace DawnEngine;

internal static class DawnMaterialTemplate
{
	private enum Property : byte
	{
		Texture = 1,
		Color = 2,
		Scalar = 4,
		Vector2 = 5,
		Curve = 8
	}

	internal static bool TryReadEntityParameter( uint hash, long value, ReadOnlySpan<byte> body, out string name, out MaterialVector parameter )
	{
		// MATT properties use the CRC32 of the shader parameter name in TEMP.
		(name, var components) = hash switch
		{
			0x462c2c2e => ("u_vDiffuseMap1TintValue", 3),
			0xad1b972d => ("u_vDiffuseMap2TintValue", 3),
			0x242915b7 => ("u_vNormalMap1TintValue", 1),
			0xcf1eaeb4 => ("u_vNormalMap2TintValue", 1),
			0x7ba76648 => ("u_vSpecular1TintValue", 3),
			0x9fa07123 => ("u_vSpecular1RoughnessTintValue", 1),
			0x3c2ba096 => ("u_vSpecularMap1RoughnessTintValue", 1),
			0x3cf6f78a => ("u_vSpecular2RoughnessTintValue", 1),
			0x6f6e800b => ("u_vMaskChannelGChannelMapTintValue", 1),
			0x7459423b => ("u_fAlphaMultiplier", 1),
			0xd9897d4f => ("u_vAlphaMap1TintValue", 1),
			0x51cddc87 => ("u_vOpacityTextureTintValue", 1),
			0x5e18d319 => ("u_fDiscard", 1),
			0x393e32a4 => ("u_fRefractionStrength", 1),
			0xb57c5985 => ("u_fEmissiveMapBoost", 1),
			0x9743249a => ("u_fEmissiveMap1BoostEmissiveMap1Boost", 1),
			0x5fca206d => ("u_vEmissiveMapTintValue", 3),
			0x0f671d6f => ("u_vEmissiveMap1TintValue", 3),
			_ => (null, 0)
		};
		parameter = default;
		if ( components == 1 && (ulong)value <= uint.MaxValue )
			parameter.X = BitConverter.UInt32BitsToSingle( (uint)value );
		else if ( components == 3 && value >= 0 && value <= body.Length - 12 )
		{
			var color = body[(int)value..];
			parameter = new( BinaryPrimitives.ReadSingleLittleEndian( color ), BinaryPrimitives.ReadSingleLittleEndian( color[4..] ),
				BinaryPrimitives.ReadSingleLittleEndian( color[8..] ), 0 );
		}
		else
			return false;
		return float.IsFinite( parameter.X ) && float.IsFinite( parameter.Y ) && float.IsFinite( parameter.Z );
	}

	public static void Apply( DawnMaterialInstance instance, Stream blueprint, Stream template, IReadOnlyList<ulong> references )
	{
		const string alphaMap = "mapAlphaMap1";
		const string alphaTint = "u_vAlphaMap1TintValue";
		const string discard = "u_fDiscard";
		var sourceMask = instance.Textures.GetValueOrDefault( alphaMap );
		var sourceOpacity = instance.Parameters.GetValueOrDefault( alphaTint );
		var sourceDiscard = instance.Parameters.GetValueOrDefault( discard );

		using var names = new BinaryReader( blueprint, Encoding.UTF8, leaveOpen: true );
		using var values = new BinaryReader( template, Encoding.UTF8, leaveOpen: true );
		while ( blueprint.Position < blueprint.Length )
		{
			var type = (Property)names.ReadByte();
			var length = names.ReadInt32();
			if ( length is < 1 or > 4096 || length > blueprint.Length - blueprint.Position )
				throw new InvalidDataException( "Invalid Dawn material blueprint property name." );

			var bytes = names.ReadBytes( length );
			if ( bytes[^1] != 0 || Array.IndexOf( bytes, (byte)0 ) != length - 1 )
				throw new InvalidDataException( "Unterminated Dawn material blueprint property name." );

			var name = Encoding.UTF8.GetString( bytes.AsSpan( 0, length - 1 ) );
			if ( values.ReadByte() != (byte)type )
				throw new InvalidDataException( $"Dawn material override type differs from blueprint for '{name}'." );

			switch ( type )
			{
				case Property.Texture:
					ApplyTexture( instance, name, values.ReadInt32(), references );
					break;
				case Property.Color:
					instance.Parameters[name] = new MaterialVector( values.ReadSingle(), values.ReadSingle(), values.ReadSingle(), 0f );
					break;
				case Property.Scalar:
					instance.Parameters[name] = new MaterialVector( values.ReadSingle(), 0f, 0f, 0f );
					break;
				case Property.Vector2:
					instance.Parameters[name] = new MaterialVector( values.ReadSingle(), values.ReadSingle(), 0f, 0f );
					break;
				case Property.Curve:
					values.ReadInt32();
					break;
				default:
					throw new NotSupportedException( $"Unsupported Dawn material override type {(byte)type} for '{name}'." );
			}
		}

		if ( template.Position != template.Length )
			throw new InvalidDataException( "Unexpected bytes after Dawn material overrides." );

		// Material entities can expose zeroed cutout controls while reusing the bound MATI mask.
		// Retain that graph's coverage until a placed entity supplies its own values.
		if ( instance.State.Blend == "OPAQUE" && sourceMask != 0 && sourceOpacity.X > 0f && sourceDiscard.X > 0f
			&& instance.Textures.GetValueOrDefault( alphaMap ) == sourceMask
			&& instance.Parameters.TryGetValue( alphaTint, out var templateOpacity ) && templateOpacity.X == 0f
			&& instance.Parameters.TryGetValue( discard, out var templateDiscard ) && templateDiscard.X == 0f )
		{
			instance.Parameters[alphaTint] = sourceOpacity;
			instance.Parameters[discard] = sourceDiscard;
		}
	}

	private static void ApplyTexture( DawnMaterialInstance instance, string property, int index, IReadOnlyList<ulong> references )
	{
		var slot = $"map{property}";
		if ( index == -1 )
		{
			instance.Textures.Remove( slot );
			return;
		}

		if ( index < 0 || index >= references.Count )
			throw new InvalidDataException( $"Invalid Dawn material override reference for '{property}'." );

		instance.Textures[slot] = references[index];
	}
}
