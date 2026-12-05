using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnEnvironmentLayout( DawnEnvironmentLayout.Profile fallback, IReadOnlyList<DawnEnvironmentLayout.Area> areas )
{
	private const ulong RenderingAreaClass = 0x0004898ad070cb2d;
	private const ulong RenderGlobalClass = 0x00f395ef2c42e882;
	private const ulong CubemapParametersClass = 0x00689d8c28579f90;
	private const ulong CubemapControllerClass = 0x00699e2fb47be6b5;
	private const ulong PostfilterControllerClass = 0x0011af7df14d39f7;

	internal sealed class Properties
	{
		public Numerics.Vector3? BoundsMin, BoundsMax, DiffuseTint, SpecularTint;
		public int? GlobalCubemap, Parameters, SpawnPostfilter, DiffuseCube, SpecularCube, NearGrade, FarGrade;
		public int[] AreaCubemaps, AreaPostfilters;
		public bool? IrradianceEnabled, ColorCorrectionEnabled;
		public float? IrradiancePower, DiffusePower, SpecularPower, GradingStart, GradingEnd;
		public DawnColorGrade Grade;
	}

	internal readonly record struct Cubemap( DawnAssetCatalog.Entry Source, Numerics.Vector3 Tint, float Power );
	internal readonly record struct Grading( DawnColorGrade Near, DawnColorGrade Far, float Start, float End )
	{
		public bool IsActive => Near is not null || Far is not null;
	}
	internal readonly record struct Profile( string Name, Cubemap Diffuse, Cubemap Specular, float IrradiancePower, Grading ColorGrading );
	internal readonly record struct Area( Profile Lighting, Numerics.Matrix4x4 Inverse, Numerics.Vector3 Min, Numerics.Vector3 Max, float Volume )
	{
		public bool Contains( Numerics.Vector3 position )
		{
			var local = Numerics.Vector3.Transform( position, Inverse );
			return local.X >= Min.X && local.Y >= Min.Y && local.Z >= Min.Z && local.X <= Max.X && local.Y <= Max.Y && local.Z <= Max.Z;
		}
	}

	internal Profile At( Numerics.Vector3 position )
	{
		foreach ( var area in areas )
			if ( area.Contains( position ) )
				return area.Lighting;
		return fallback;
	}

	internal static DawnEnvironmentLayout Read( DawnAssetCatalog catalog, DawnAssetCatalog.Entry owner, DawnMapTemplate table,
		ulong[] references, DawnMapBlueprint names, int spawn )
	{
		var global = Enumerable.Range( 0, table.Count ).FirstOrDefault( row => Factory( row ) == RenderGlobalClass, -1 );
		if ( global < 0 || Follow( table[global].Environment?.GlobalCubemap, CubemapControllerClass ) is not { } globalCube
			|| Follow( table[spawn].Environment?.SpawnPostfilter, PostfilterControllerClass ) is not { } globalPost )
			return null;
		var fallback = Compose( globalCube, globalPost, names[global] );
		var areas = new List<Area>();
		for ( int row = 0; row < table.Count; ++row )
		{
			var item = table[row];
			if ( Factory( row ) != RenderingAreaClass || item.Hidden || item.Local is null
				|| item.Environment is not { BoundsMin: { } min, BoundsMax: { } max }
				|| !table.TryWorld( row, out var transform, applyScale: true ) || !Numerics.Matrix4x4.Invert( transform, out var inverse ) )
				continue;

			var size = max - min;
			float volume = size.X * size.Y * size.Z * MathF.Abs( transform.GetDeterminant() );
			if ( size.X <= 0f || size.Y <= 0f || size.Z <= 0f || !float.IsFinite( volume ) )
				continue;
			var profile = Compose( AreaParameter( row, cubemap: true ) ?? globalCube, AreaParameter( row, cubemap: false ) ?? globalPost, names[row] );
			areas.Add( new( profile, inverse, min, max, volume ) );
		}
		return new( fallback, areas.OrderBy( area => area.Volume ).ToArray() );

		ulong Factory( int row )
		{
			int index = table[row].Factory;
			return index >= 0 ? references[index] : 0;
		}

		int? Follow( int? row, ulong expected ) => row is { } target && Factory( target ) == expected ? table[target].Environment?.Parameters : null;

		int? AreaParameter( int row, bool cubemap )
		{
			for ( int depth = 0; row >= 0 && depth < 48 && Factory( row ) == RenderingAreaClass; depth++ )
			{
				var item = table[row];
				var ids = cubemap ? item.Environment?.AreaCubemaps : item.Environment?.AreaPostfilters;
				if ( ids is not null )
					foreach ( int id in ids )
						if ( id >= 0 && (!cubemap || Factory( id ) == CubemapParametersClass) )
							return id;
				row = item.Parent;
			}
			return null;
		}

		Profile Compose( int cubemap, int postfilter, string name )
		{
			var light = table[cubemap].Environment;
			var post = table[postfilter].Environment;
			var grading = post.ColorCorrectionEnabled == false ? default
				: new Grading( Grade( post.NearGrade ), Grade( post.FarGrade ), post.GradingStart ?? 0.05f, post.GradingEnd ?? 1000f );
			return new( name, Cube( light.DiffuseCube, light.DiffuseTint, light.DiffusePower ), Cube( light.SpecularCube, light.SpecularTint, light.SpecularPower ),
				post.IrradianceEnabled == false ? 0f : post.IrradiancePower ?? 1f, grading );
		}

		DawnColorGrade Grade( int? row ) => row is { } target && Factory( target ) == DawnColorGrade.ClassId ? table[target].Environment?.Grade : null;

		Cubemap Cube( int? reference, Numerics.Vector3? tint, float? power ) =>
			new( reference is { } index && catalog.Resolve( owner, references[index] ) is { Resource.Type: DawnTexture.ResourceType } cube ? cube : null,
				tint ?? Numerics.Vector3.One, power ?? 1f );
	}

	internal static void ReadProperty( uint key, long value, ReadOnlySpan<byte> body, int rowCount, int references, Properties settings )
	{
		switch ( key )
		{
			case 0xdb772359:
				settings.BoundsMin = Vector( value, body );
				break;
			case 0xe77a1c00:
				settings.BoundsMax = Vector( value, body );
				break;
			case 0x646e17c3 when value >= 0 && value <= body.Length - 16:
				settings.AreaCubemaps = DawnMapTemplate.ReadLocalReferences( body, body[(int)value..], rowCount );
				break;
			case 0x1c5fcbcb when value >= 0 && value <= body.Length - 16:
				settings.AreaPostfilters = DawnMapTemplate.ReadLocalReferences( body, body[(int)value..], rowCount );
				break;
			case 0xcdf87fa5: // m_rCubemapLightingController
				settings.GlobalCubemap = Local( value, body, rowCount );
				break;
			case 0x4d43187f: // Cubemap controller's parameter entity
			case 0x6a3c3303: // Postfilter controller's parameter entity
				settings.Parameters = Local( value, body, rowCount );
				break;
			case 0x603a8625: // The player spawn's initial postfilter controller
				settings.SpawnPostfilter = Local( value, body, rowCount );
				break;
			case 0xaa89f1ac:
				settings.DiffuseCube = (ulong)value < (uint)references ? (int)value : null;
				break;
			case 0x553ae46e:
				settings.SpecularCube = (ulong)value < (uint)references ? (int)value : null;
				break;
			case 0x310447e0:
				settings.DiffuseTint = Vector( value, body );
				break;
			case 0xc23cc5c8:
				settings.SpecularTint = Vector( value, body );
				break;
			case 0x3faf6f6d:
				settings.DiffusePower = Power( value );
				break;
			case 0x46bdef9a:
				settings.SpecularPower = Power( value );
				break;
			case 0x48bc2ca7 when value is 0 or 1: // m_bGIProbeEnabled
				settings.IrradianceEnabled = value == 1;
				break;
			case 0x77ddd8c3:
				settings.IrradiancePower = Power( value );
				break;
			case 0x735b3d5b when value is 0 or 1: // m_bColorCorrectionEnabled
				settings.ColorCorrectionEnabled = value == 1;
				break;
			case 0x2f0fd4cf: // m_ColorGradingEntityA
				settings.NearGrade = Local( value, body, rowCount );
				break;
			case 0xb6068575: // m_ColorGradingEntityB
				settings.FarGrade = Local( value, body, rowCount );
				break;
			case 0x70434451:
				settings.GradingStart = Power( value );
				break;
			case 0x93fd04c6:
				settings.GradingEnd = Power( value );
				break;
			default:
				DawnColorGrade.ReadProperty( key, value, body, ref settings.Grade );
				break;
		}
	}

	private static int? Local( long offset, ReadOnlySpan<byte> body, int count ) => offset >= 0 && offset <= body.Length - 24
		&& DawnMapTemplate.ReadEntityReference( body, body[(int)offset..], count ) is { Row: >= 0, ExposedName: null } reference ? reference.Row : null;

	private static Numerics.Vector3? Vector( long offset, ReadOnlySpan<byte> body )
	{
		if ( offset < 0 || offset > body.Length - 12 )
			return null;
		var data = body[(int)offset..];
		var value = new Numerics.Vector3( BinaryPrimitives.ReadSingleLittleEndian( data ), BinaryPrimitives.ReadSingleLittleEndian( data[4..] ), BinaryPrimitives.ReadSingleLittleEndian( data[8..] ) );
		return float.IsFinite( value.LengthSquared() ) ? value : null;
	}

	private static float? Power( long value )
	{
		float power = BitConverter.Int32BitsToSingle( (int)value );
		return float.IsFinite( power ) && power >= 0f ? power : null;
	}
}
