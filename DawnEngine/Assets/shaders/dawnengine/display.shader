HEADER
{
	Description = "Dawn Engine layered displays";
}

FEATURES
{
	#include "common/features.hlsl"
	Feature( F_TRANSLUCENT, 0..1, "Transparency" );
	FeatureRule( Requires1( F_ADDITIVE_BLEND, F_TRANSLUCENT ), "Additive requires translucency" );
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}

COMMON
{
	StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

VS
{
	#include "common/vertex.hlsl"
	PixelInput MainVs( VertexInput i )
	{
		return FinalizeVertex( ProcessVertex( i ) );
	}
}

PS
{
	StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
	StaticCombo( S_ADDITIVE_BLEND, F_ADDITIVE_BLEND, Sys( ALL ) );
	#define BLEND_MODE_ALREADY_SET
	#include "common/pixel.hlsl"

	BoolAttribute( renderbackfaces, F_RENDER_BACKFACES != 0 );
	#if S_MODE_DEPTH
		RenderState( BlendEnable, false );
	#elif S_TRANSLUCENT
		RenderState( BlendEnable, true );
		RenderState( DepthWriteEnable, false );
		RenderState( SrcBlend, SRC_ALPHA );
		#if S_ADDITIVE_BLEND
			RenderState( DstBlend, ONE );
		#else
			RenderState( DstBlend, INV_SRC_ALPHA );
		#endif
	#endif

	CreateInputTexture2D( Artwork, Srgb, 8, "", "_color", "Display", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Overlay, Srgb, 8, "", "_color", "Display", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( Mask, Linear, 8, "", "_mask", "Display", Default( 0 ) );
	CreateInputTexture2D( Alpha, Linear, 8, "", "_mask", "Display", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( Pattern, Srgb, 8, "", "_color", "Display", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( Emission, Srgb, 8, "", "_emission", "Display", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( Distortion, Linear, 8, "", "_normal", "Display", Default3( 0.5, 0.5, 1 ) );
	Texture2D g_tDisplayArtwork < Channel( RGBA, Box( Artwork ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDisplayOverlay < Channel( RGBA, Box( Overlay ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDisplayMask < Channel( R, Box( Mask ), Linear ); OutputFormat( ATI1N ); SrgbRead( false ); >;
	Texture2D g_tDisplayAlpha < Channel( RGBA, Box( Alpha ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDisplayPattern < Channel( RGB, Box( Pattern ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDisplayEmission < Channel( RGB, Box( Emission ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDisplayDistortion < Channel( RGB, Box( Distortion ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

	float g_flDisplayKind < Default( 0 ); >;
	float g_flDisplayOpacity < Default( 1 ); >;
	float g_flDisplayAlphaGain < Default( 1 ); >;
	float g_flDisplayAlphaFromRed < Default( 0 ); >;
	float g_flDisplayOverlayMix < Default( 0 ); >;
	float g_flDisplayParallax < Default( 0 ); >;
	float g_flDisplayDistortion < Default( 0 ); >;
	float g_flDisplayHasOverlay < Default( 0 ); >;
	float g_flDisplayHasMask < Default( 0 ); >;
	float g_flDisplayHasAlpha < Default( 0 ); >;
	float g_flDisplayHasPattern < Default( 0 ); >;
	float g_flDisplayHasEmission < Default( 0 ); >;
	float g_flDisplayHasDistortion < Default( 0 ); >;
	float2 g_vDisplayScroll < Default2( 0, 0 ); >;
	float2 g_vDisplayArtworkScroll < Default2( 0, 0 ); >;
	float2 g_vDisplayAlphaScroll < Default2( 0, 0 ); >;
	float3 g_vDisplayArtworkTint < Default3( 1, 1, 1 ); >;
	float3 g_vDisplayOverlayTint < Default3( 1, 1, 1 ); >;
	float3 g_vDisplayPatternTint < Default3( 1, 1, 1 ); >;
	float3 g_vDisplayGlow < Default3( 0, 0, 0 ); >;
	float4 g_vDisplayArtworkUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayOverlayUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayMaskUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayAlphaUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayPatternUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayEmissionUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayDistortionUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayDetailUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDisplayAtlas < Default4( 1, 1, 0, 0 ); >;

	float2 TransformUv( float2 uv, float4 transform )
	{
		return uv * transform.xy + transform.zw;
	}

	float2 Distortion( float2 uv )
	{
		if ( g_flDisplayHasDistortion <= 0 || g_flDisplayDistortion <= 0 )
			return 0;
		uv = TransformUv( uv, g_vDisplayDistortionUv );
		float2 grid = max( g_vDisplayAtlas.xy, 1 );
		float frame = fmod( floor( max( 0, g_vDisplayAtlas.w + g_flTime * g_vDisplayAtlas.z ) ), grid.x * grid.y );
		float2 tile = float2( fmod( frame, grid.x ), floor( frame / grid.x ) );
		uint width, height;
		g_tDisplayDistortion.GetDimensions( width, height );
		float2 inset = 0.5 * grid / max( float2( width, height ), 1 );
		float2 atlasUv = (tile + clamp( frac( uv ), inset, 1 - inset )) / grid;
		float2 normal = g_tDisplayDistortion.SampleGrad( g_sBilinearClamp, atlasUv, ddx( uv ) / grid, ddy( uv ) / grid ).rg;
		return (normal * 2 - 1) * g_flDisplayDistortion / max( g_vViewportSize, 1 );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		#if S_MODE_DEPTH
			#if S_TRANSLUCENT
				clip( -1 );
			#endif
			return 0;
		#endif

		float2 uv = i.vTextureCoords.xy;
		float2 scroll = frac( g_vDisplayScroll * g_flTime );
		float2 artworkScroll = frac( g_vDisplayArtworkScroll * g_flTime );
		if ( g_flDisplayKind == 2 )
		{
			float3 wave = g_tDisplayArtwork.Sample( g_sAniso, TransformUv( uv, g_vDisplayArtworkUv ) + artworkScroll ).rgb;
			return float4( SrgbGammaToLinear( wave ) * g_vDisplayGlow, saturate( g_flDisplayOpacity ) );
		}

		float2 distorted = uv + Distortion( uv );
		float2 artworkUv = TransformUv( distorted, g_vDisplayArtworkUv ) + artworkScroll;
		if ( g_flDisplayParallax > 0 )
		{
			float3 view = normalize( g_vCameraPositionWs - i.vPositionWithOffsetWs.xyz );
			artworkUv += float2( dot( view, i.vTangentUWs ), dot( view, i.vTangentVWs ) ) * g_flDisplayParallax * 0.05;
		}
		float4 artwork = g_tDisplayArtwork.Sample( g_sAniso, artworkUv );
		float3 color = SrgbGammaToLinear( artwork.rgb ) * g_vDisplayArtworkTint;
		float opacity = artwork.a;

		if ( g_flDisplayKind == 0 && g_flDisplayHasOverlay > 0 && (g_flDisplayHasMask > 0 || g_flDisplayOverlayMix > 0) )
		{
			// The corridor mask selects the animated sky around the text and landscape.
			float blend = g_flDisplayHasMask > 0 ? g_tDisplayMask.Sample( g_sAniso, TransformUv( distorted, g_vDisplayMaskUv ) ).r : g_flDisplayOverlayMix;
			float3 sky = g_tDisplayOverlay.Sample( g_sAniso, TransformUv( distorted, g_vDisplayOverlayUv ) + scroll ).rgb;
			color = lerp( color, SrgbGammaToLinear( sky ) * g_vDisplayOverlayTint, blend );
		}
		else if ( g_flDisplayKind == 1 && g_flDisplayHasOverlay > 0 )
		{
			// The menu's foreground texture carries its own lettering coverage.
			float4 menu = g_tDisplayOverlay.Sample( g_sAniso, TransformUv( uv, g_vDisplayOverlayUv ) );
			color = lerp( color, SrgbGammaToLinear( menu.rgb ) * g_vDisplayOverlayTint, menu.a );
			if ( g_flDisplayHasMask > 0 )
			{
				float detail = g_tDisplayMask.Sample( g_sAniso, TransformUv( uv, g_vDisplayDetailUv ) + scroll ).r;
				color += detail * g_vDisplayPatternTint;
			}
		}
		if ( g_flDisplayHasAlpha > 0 )
		{
			float2 alphaUv = TransformUv( distorted, g_vDisplayAlphaUv ) + frac( g_vDisplayAlphaScroll * g_flTime );
			float4 alpha = g_tDisplayAlpha.Sample( g_sAniso, alphaUv );
			opacity = g_flDisplayAlphaFromRed > 0 ? alpha.r : alpha.a;
		}
		if ( g_flDisplayHasPattern > 0 )
		{
			float3 pattern = g_tDisplayPattern.Sample( g_sAniso, TransformUv( uv, g_vDisplayPatternUv ) ).rgb;
			color += SrgbGammaToLinear( pattern ) * g_vDisplayPatternTint * 0.025;
		}
		if ( g_flDisplayHasEmission > 0 )
		{
			float3 emission = g_tDisplayEmission.Sample( g_sAniso, TransformUv( uv, g_vDisplayEmissionUv ) ).rgb;
			color += SrgbGammaToLinear( emission ) * g_vDisplayGlow * (g_flDisplayKind == 3 ? 1 : 0.1);
		}
		return float4( color, saturate( opacity * g_flDisplayOpacity * g_flDisplayAlphaGain ) );
	}
}
