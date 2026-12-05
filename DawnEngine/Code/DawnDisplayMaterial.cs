using System;
using Sandbox;

namespace DawnEngine;

internal static class DawnDisplayMaterial
{
	internal const string ShaderPath = "shaders/dawnengine/display.shader";
	private enum Kind { Corridor, Menu, Wave, Glass }

	internal static Material TryLoad( string path, string source, DawnMaterialInstance instance, Func<string, Texture> load )
	{
		if ( DisplayKind( source, instance ) is not { } kind )
			return null;
		string artworkSlot = kind switch
		{
			Kind.Wave => "EmissiveMap",
			Kind.Glass => "DiffuseMap2",
			_ => "DiffuseMap1"
		};
		if ( load( $"map{artworkSlot}" ) is not { } artwork )
			return null;
		var material = Material.Create( path, ShaderPath, anonymous: false );
		if ( material is not { IsValid: true, IsError: false } || material.ShaderName != ShaderPath )
			return null;

		bool translucent = instance.State.Blend is "ALPHA" or "ADD";
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_ADDITIVE_BLEND", instance.State.Blend == "ADD" ? 1 : 0 );
		material.SetFeature( "F_RENDER_BACKFACES", instance.State.Cull == "TwoSided" ? 1 : 0 );
		if ( translucent && Application.IsDedicatedServer )
			material.Attributes.Set( "translucent", 1 );

		material.Set( "g_flDisplayKind", (float)kind );
		material.Set( "g_tDisplayArtwork", artwork );
		material.Set( "g_vDisplayArtworkUv", Uv( $"v{artworkSlot}", kind == Kind.Glass ? "vUVTransform3" : "vUVTransform0" ) );
		var artworkScroll = Pair( "vUVTransform0UVScrollingSpeed", Vector2.Zero );
		material.Set( "g_vDisplayArtworkScroll", kind == Kind.Glass ? Vector2.Zero : artworkScroll );
		material.Set( "g_vDisplayArtworkTint", Tint( $"u_v{artworkSlot}TintValue" ) );
		material.Set( "g_flDisplayOpacity", instance.State.Opacity * Scalar( "u_fAlphaMultiplier", 1f ) );
		material.Set( "g_vDisplayGlow", Tint( "u_vEmissiveMapTintValue" ) * Scalar( "u_fEmissiveMapBoost", 1f ) );

		if ( kind == Kind.Wave )
			return material;

		var overlay = kind is Kind.Corridor or Kind.Menu ? load( "mapDiffuseMap2" ) : null;
		var mask = kind is Kind.Corridor or Kind.Menu ? load( "mapMaskTexture" ) : null;
		bool artworkAlpha = kind == Kind.Corridor && instance.Textures.ContainsKey( "mapAlphaMap2" );
		var alpha = kind is Kind.Corridor or Kind.Glass ? load( artworkAlpha ? "mapAlphaMap2" : "mapAlphaMap1" ) : null;
		var pattern = kind == Kind.Corridor ? load( "mapDiffuseMap3" ) : null;
		var emissive = load( "mapEmissiveMap" );
		var distortion = kind == Kind.Glass ? load( "mapDisplacementMap0" ) : kind == Kind.Corridor ? load( "mapNormalMap1" ) : null;
		Bind( "Overlay", overlay );
		Bind( "Mask", mask );
		Bind( "Alpha", alpha );
		Bind( "Pattern", pattern );
		Bind( "Emission", emissive );
		Bind( "Distortion", distortion );

		material.Set( "g_vDisplayOverlayUv", Uv( "vDiffuseMap2", kind == Kind.Corridor ? "vUVTransform2" : "vUVTransform1" ) );
		material.Set( "g_vDisplayOverlayTint", Tint( "u_vDiffuseMap2TintValue" ) );
		material.Set( "g_vDisplayMaskUv", Uv( "vMaskTexture", "", Vector2.One ) );
		material.Set( "g_flDisplayAlphaFromRed", artworkAlpha ? 0f : 1f );
		material.Set( "g_vDisplayAlphaUv", artworkAlpha ? Uv( "vAlphaMap2", "vUVTransform0" )
			: Uv( "vAlphaMap1", kind == Kind.Glass ? "vUVTransform0" : "vUVTransform3" ) );
		material.Set( "g_vDisplayAlphaScroll", kind == Kind.Glass ? artworkScroll : Vector2.Zero );
		material.Set( "g_flDisplayAlphaGain", Scalar( artworkAlpha ? "u_vAlphaMap2TintValue" : "u_vAlphaMap1TintValue", 1f ) );
		if ( kind == Kind.Corridor && overlay == artwork && mask is null )
			material.Set( "g_flDisplayOverlayMix", 0.5f );
		material.Set( "g_vDisplayPatternUv", Uv( "vDiffuseMap3", "vUVTransform3" ) );
		material.Set( "g_vDisplayPatternTint", Tint( "u_vDiffuseMap3TintValue" ) );
		material.Set( "g_vDisplayEmissionUv", Uv( "vEmissiveMap", kind is Kind.Corridor or Kind.Glass ? "vUVTransform3" : "vUVTransform0" ) );
		material.Set( "g_vDisplayScroll", Pair( "vUVTransform2UVScrollingSpeed", Vector2.Zero ) );
		material.Set( "g_vDisplayDetailUv", Uv( "", "vUVTransform2" ) );
		material.Set( "g_flDisplayParallax", Math.Clamp( Scalar( "u_vParallaxMapTintValue", 0f ), 0f, 1f ) );

		if ( distortion is not null )
		{
			int transform = kind == Kind.Glass ? 0 : 1;
			var atlas = Pair( $"vUVTransform{transform}UVFlipBookSize", Vector2.One );
			float fps = Math.Clamp( Scalar( $"fUVTransform{transform}FlipBookFPS", 0f ), 0f, 120f );
			float frame = Scalar( $"fUVTransform{transform}FlipBookFrame", 0f );
			material.Set( "g_vDisplayAtlas", new Vector4( Math.Clamp( MathF.Round( atlas.x ), 1f, 16f ),
				Math.Clamp( MathF.Round( atlas.y ), 1f, 16f ), fps, frame ) );
			material.Set( "g_vDisplayDistortionUv", Uv( "vNormalMap1", $"vUVTransform{transform}" ) );
			float strength = Scalar( kind == Kind.Glass ? "u_vDisplacementMap0TintValue" : "u_vNormalMap1TintValue", 0f );
			material.Set( "g_flDisplayDistortion", Math.Clamp( Scalar( "u_fRefractionStrength", 0f ) * strength, 0f, 50f ) );
		}
		return material;

		void Bind( string slot, Texture texture )
		{
			material.Set( $"g_flDisplayHas{slot}", texture is null ? 0f : 1f );
			if ( texture is not null )
				material.Set( $"g_tDisplay{slot}", texture );
		}

		float Scalar( string name, float fallback ) => instance.Parameters.TryGetValue( name, out var value ) && float.IsFinite( value.X )
			? value.X : fallback;

		Vector3 Tint( string name ) => instance.Parameters.TryGetValue( name, out var value )
			? new( value.X, value.Y, value.Z ) : Vector3.One;

		Vector2 Pair( string name, Vector2 fallback ) => instance.Parameters.TryGetValue( name, out var value )
			? new( value.X, value.Y ) : fallback;

		Vector4 Uv( string slot, string transform, Vector2? defaults = null )
		{
			var tile = Pair( $"{slot}UVTiling", Pair( $"{transform}UVTiling", defaults ?? Vector2.One ) );
			var offset = Pair( $"{slot}UVOffset", Pair( $"{transform}UVOffset", Vector2.Zero ) );
			return new( tile.x, tile.y, offset.x, offset.y );
		}
	}

	private static Kind? DisplayKind( string name, DawnMaterialInstance instance )
	{
		if ( (name.Contains( "/lon_reception_hall/_materials/lond_display_", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "/lon_reception_hall/_materials/lon_display_", StringComparison.OrdinalIgnoreCase ))
			&& instance.Textures.ContainsKey( "mapDiffuseMap3" ) && instance.Parameters.ContainsKey( "vUVTransform1UVFlipBookSize" ) )
			return Kind.Corridor;
		if ( name.Contains( "/lon_exhibit_cafe_screen_a.mi]", StringComparison.OrdinalIgnoreCase ) )
			return Kind.Menu;
		if ( name.Contains( "/lond_display_wave_01.mi]", StringComparison.OrdinalIgnoreCase ) )
			return Kind.Wave;
		return name.Contains( "/lond_glass_screen_a.mi]", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "/lond_organic_pattern_d.mi]", StringComparison.OrdinalIgnoreCase ) ? Kind.Glass : null;
	}
}
