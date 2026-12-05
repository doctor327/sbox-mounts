using System;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static class DawnMapProbe
{
	internal const ulong CubemapClass = 0x0076ca2570c8300a;
	internal const ulong StreamingCubemapClass = 0x00c3b7fecf4174ed;
	internal const ulong IrradianceClass = 0x007882c2a3e3b92b;

	internal record struct Properties( int? Cubemap, float? Radius, int? Irradiance );
	internal readonly record struct Reflection( DawnAssetCatalog.Entry Image, Numerics.Vector3 Position, float Radius );
	internal sealed record Irradiance( DawnAssetCatalog.Entry Source, DawnIrradianceGrid.Grid Grid );

	internal static void ReadProperty( uint key, long value, int referenceCount, ref Properties properties )
	{
		switch ( key )
		{
			case 0x5e84a99a when (ulong)value < (uint)referenceCount: // Primary probe capture
				properties.Cubemap = (int)value;
				break;
			case 0x99a3d78c when (ulong)value < (uint)referenceCount: // Irradiance volume resource
				properties.Irradiance = (int)value;
				break;
			case 0xa2572027: // Cubemap influence radius in meters
				float radius = BitConverter.Int32BitsToSingle( (int)value );
				if ( float.IsFinite( radius ) && radius > 0 )
					properties.Radius = radius;
				break;
		}
	}
}
