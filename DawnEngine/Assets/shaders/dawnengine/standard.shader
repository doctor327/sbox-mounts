HEADER
{
	Description = "Dawn Engine standard material";
}

FEATURES
{
	#include "common/features.hlsl"
	Feature( F_ALPHA_TEST, 0..1, "Transparency" );
	Feature( F_TRANSLUCENT, 0..1, "Transparency" );
	FeatureRule( Requires1( F_ADDITIVE_BLEND, F_TRANSLUCENT ), "Additive requires translucency" );
	Feature( F_MODULATE_BLEND, 0..1, "Transparency" );
	FeatureRule( Requires1( F_MODULATE_BLEND, F_TRANSLUCENT ), "Modulate requires translucency" );
	Feature( F_DAWN_GLASS, 0..1, "Transparency" );
	FeatureRule( Requires1( F_DAWN_GLASS, F_TRANSLUCENT ), "Glass requires translucency" );
	Feature( F_DAWN_REFRACTION, 0..1, "Transparency" );
	FeatureRule( Requires1( F_DAWN_REFRACTION, F_DAWN_GLASS ), "Refraction requires glass" );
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
	float4 vDawnMeshColor : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float4 vDawnMeshColor : COLOR0;
};

VS
{
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput i )
	{
		PixelInput o = ProcessVertex( i );
		o.vTextureCoords.zw = i.vTexCoord2;
		o.vDawnMeshColor = i.vDawnMeshColor;
		return FinalizeVertex( o );
	}
}

PS
{
	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
	StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
	StaticCombo( S_ADDITIVE_BLEND, F_ADDITIVE_BLEND, Sys( ALL ) );
	StaticCombo( S_MODULATE_BLEND, F_MODULATE_BLEND, Sys( ALL ) );
	StaticCombo( S_DAWN_GLASS, F_DAWN_GLASS, Sys( ALL ) );
	StaticCombo( S_DAWN_REFRACTION, F_DAWN_REFRACTION, Sys( ALL ) );
	#define BLEND_MODE_ALREADY_SET
	#include "common/pixel.hlsl"

	BoolAttribute( renderbackfaces, F_RENDER_BACKFACES != 0 );
	BoolAttribute( bWantsFBCopyTexture, F_DAWN_REFRACTION != 0 );
	#if S_MODE_DEPTH
		RenderState( BlendEnable, false );
	#elif S_TRANSLUCENT
		RenderState( BlendEnable, true );
		RenderState( SrcBlend, SRC_ALPHA );
		#if S_DAWN_GLASS
			RenderState( DstBlend, INV_SRC_ALPHA );
			RenderState( DepthWriteEnable, false );
		#elif S_MODULATE_BLEND
			RenderState( SrcBlend, DEST_COLOR );
			RenderState( DstBlend, ZERO );
			RenderState( DepthWriteEnable, false );
		#elif S_ADDITIVE_BLEND
			RenderState( DstBlend, ONE );
		#else
			RenderState( DstBlend, INV_SRC_ALPHA );
		#endif
	#endif

	CreateInputTexture2D( ColorMap, Srgb, 8, "", "_color", "Material", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( ColorMap2, Srgb, 8, "", "_color", "Material", Default3( 1, 1, 1 ) );
	CreateInputTexture2D( ColorMap3, Srgb, 8, "", "_color", "Material", Default3( 1, 1, 1 ) );
	CreateInputTexture2D( LayerMask, Linear, 8, "", "_mask", "Material", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( MaskR, Linear, 8, "", "_mask", "Material", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( MaskG, Linear, 8, "", "_mask", "Material", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( MaskB, Linear, 8, "", "_mask", "Material", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( MaskA, Linear, 8, "", "_mask", "Material", Default4( 0, 0, 0, 0 ) );
	CreateInputTexture2D( NormalMap, Linear, 8, "", "_normal", "Material", Default3( 0.5, 0.5, 1 ) );
	CreateInputTexture2D( DetailNormalMap, Linear, 8, "", "_detailnormal", "Material", Default3( 0.5, 0.5, 1 ) );
	CreateInputTexture2D( NormalMap3, Linear, 8, "", "_detailnormal", "Material", Default3( 0.5, 0.5, 1 ) );
	CreateInputTexture2D( RoughnessMap, Linear, 8, "", "_roughness", "Material", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( RoughnessMap2, Linear, 8, "", "_roughness", "Material", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( RoughnessMap3, Linear, 8, "", "_roughness", "Material", Default4( 1, 1, 1, 1 ) );
	CreateInputTexture2D( SpecularMap, Srgb, 8, "", "_specular", "Material", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( SpecularMap2, Srgb, 8, "", "_specular", "Material", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( SpecularMap3, Srgb, 8, "", "_specular", "Material", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( EmissionMap, Srgb, 8, "", "_emission", "Material", Default3( 0, 0, 0 ) );
	CreateInputTexture2D( OpacityMap, Linear, 8, "", "_opacity", "Material", Default4( 1, 1, 1, 1 ) );
	Texture2D g_tColor < Channel( RGBA, Box( ColorMap ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnColor2 < Channel( RGB, Box( ColorMap2 ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnColor3 < Channel( RGB, Box( ColorMap3 ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnLayerMask < Channel( RGBA, Box( LayerMask ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnMaskR < Channel( RGBA, Box( MaskR ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnMaskG < Channel( RGBA, Box( MaskG ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnMaskB < Channel( RGBA, Box( MaskB ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnMaskA < Channel( RGBA, Box( MaskA ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tNormal < Channel( RGBA, Box( NormalMap ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDetailNormal < Channel( RGBA, Box( DetailNormalMap ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnNormal3 < Channel( RGBA, Box( NormalMap3 ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tRoughness < Channel( RGBA, Box( RoughnessMap ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnRoughness2 < Channel( RGBA, Box( RoughnessMap2 ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnRoughness3 < Channel( RGBA, Box( RoughnessMap3 ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tSpecular < Channel( RGB, Box( SpecularMap ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnSpecular2 < Channel( RGB, Box( SpecularMap2 ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tDawnSpecular3 < Channel( RGB, Box( SpecularMap3 ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tEmission < Channel( RGB, Box( EmissionMap ), Srgb ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tOpacity < Channel( RGBA, Box( OpacityMap ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	#if S_DAWN_GLASS
		CreateInputTextureCube( GlassReflection, Linear, 16, "", "", "Material", Default3( 0, 0, 0 ) );
		TextureCube g_tDawnGlassReflection < Channel( RGB, Box( GlassReflection ), Linear ); OutputFormat( BC6H ); SrgbRead( false ); >;
		float3 g_vDawnGlassReflectionTint < Default3( 1, 1, 1 ); >;
		float g_flDawnGlassReflection < Default( 1 ); >;
	#endif
	#if S_DAWN_REFRACTION && !S_MODE_DEPTH
		#include "common/classes/Depth.hlsl"
		Texture2D g_tDawnSceneColor < Attribute( "FrameBufferCopyTexture" ); SrgbRead( false ); >;
		float g_flDawnGlassRefraction < Default( 0 ); >;
	#endif

	float g_flDawnHasNormal < Default( 0 ); >;
	float g_flDawnSpecularOnly < Default( 0 ); >;
	float g_flDawnUseReflectance < Default( 0 ); >;
	float g_flDawnHasEmission < Default( 0 ); >;
	float g_flDawnEmissionChannel < Default( 0 ); >;
	float g_flDawnHasLayerMask < Default( 0 ); >;
	float g_flDawnMaskSource < Default( 0 ); >;
	float g_flDawnSecondLayerMetal < Default( 0 ); >;
	float4 g_vDawnVertexMaskChannels < Default4( 0, 0, 0, 0 ); >;
	float4 g_vDawnMaskChannels3 < Default4( 0, 0, 0, 0 ); >;
	float4 g_vDawnLayerOperations < Default4( 0, 0, 0, 0 ); >;
	float4 g_vDawnLayerOperations3 < Default4( 0, 0, 0, 0 ); >;
	float4 g_vDawnChannelMapSources < Default4( 0, 0, 0, 0 ); >;
	float4 g_vDawnChannelMapTint < Default4( 1, 1, 1, 1 ); >;
	float g_flDawnVertexTint < Default( 0 ); >;
	float g_flDawnVertexAlpha < Default( 0 ); >;
	float4 g_vDawnLayerMaskTint < Default4( 1, 1, 1, 1 ); >;
	float g_flDawnHasOpacity < Default( 0 ); >;
	float g_flDawnOpacityChannel < Default( 1 ); >;
	float3 g_vDawnTint < Default3( 1, 1, 1 ); >;
	float3 g_vDawnTint2 < Default3( 1, 1, 1 ); >;
	float3 g_vDawnTint3 < Default3( 1, 1, 1 ); >;
	float3 g_vDawnSpecularTint < Default3( 1, 1, 1 ); >;
	float3 g_vDawnSpecularTint2 < Default3( 1, 1, 1 ); >;
	float3 g_vDawnSpecularTint3 < Default3( 1, 1, 1 ); >;
	float4 g_vDawnSpecularSources < Default4( 0, 0, 0, 0 ); >;
	float3 g_vDawnEmissionTint < Default3( 1, 1, 1 ); >;
	float g_flDawnNormalStrength < Default( 1 ); >;
	float g_flDawnDetailNormalStrength < Default( 1 ); >;
	float g_flDawnThirdNormalStrength < Default( 1 ); >;
	float4 g_vDawnRoughnessControls < Default4( 0.5, 0, 1, 0 ); >;
	float4 g_vDawnRoughnessControls2 < Default4( 0.5, 0, 1, 0 ); >;
	float4 g_vDawnRoughnessControls3 < Default4( 0.5, 0, 1, 0 ); >;
	float4 g_vDawnRoughnessChannels < Default4( 0, 0, 0, 0 ); >;
	float g_flDawnOpacity < Default( 1 ); >;
	float g_flDawnAlphaReference < Default( 0.5 ); >;
	float4 g_vDawnColorUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnColor2Uv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnLayerMaskUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnNormalUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnDetailNormalUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnRoughnessUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnRoughnessUv2 < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnSpecularUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnSpecularUv2 < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnOpacityUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnEmissionUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnColor3Uv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnNormal3Uv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnRoughnessUv3 < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnSpecularUv3 < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnMaskRUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnMaskGUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnMaskBUv < Default4( 1, 1, 0, 0 ); >;
	float4 g_vDawnMaskAUv < Default4( 1, 1, 0, 0 ); >;
	float g_flDawnSecondaryUvs < Default( 336 ); >;
	#if !S_MODE_DEPTH
		float g_flDawnEnvironmentEnabled < Attribute( "DawnEnvironmentEnabled" ); Default( 0 ); >;
		float g_flDawnEnvironmentIrradiance < Attribute( "DawnEnvironmentIrradiance" ); Default( 1 ); >;
		float4 g_vDawnEnvironmentDiffuseTint < Attribute( "DawnEnvironmentDiffuseTint" ); Default4( 0, 0, 0, 0 ); >;
		TextureCube g_tDawnEnvironmentDiffuse < Attribute( "DawnEnvironmentDiffuse" ); SrgbRead( false ); >;
	#endif

	// Bits follow the material loader's texture slots.
	float2 DawnUv( float4 coords, uint slot, float4 transform )
	{
		float2 uv = ((uint)g_flDawnSecondaryUvs & (1u << slot)) != 0 ? coords.zw : coords.xy;
		return uv * transform.xy + transform.zw;
	}

	float ReadChannel( float4 value, float channel )
	{
		return value[clamp( (int)channel - 1, 0, 3 )];
	}

	float4 ReadLayerMask( float4 uv, float4 vertexColor )
	{
		if ( g_flDawnMaskSource == 1 )
			return saturate( vertexColor );

		float4 mask = g_flDawnMaskSource == 2 ? 1.0 : 0.0;
		if ( g_flDawnHasLayerMask > 0 )
			mask = g_tDawnLayerMask.Sample( g_sAniso, DawnUv( uv, 2, g_vDawnLayerMaskUv ) );
		mask *= g_vDawnLayerMaskTint;
		if ( g_vDawnChannelMapSources.r > 0 )
			mask.r = ReadChannel( g_tDawnMaskR.Sample( g_sAniso, DawnUv( uv, 15, g_vDawnMaskRUv ) ), g_vDawnChannelMapSources.r ) * g_vDawnChannelMapTint.r;
		if ( g_vDawnChannelMapSources.g > 0 )
			mask.g = ReadChannel( g_tDawnMaskG.Sample( g_sAniso, DawnUv( uv, 16, g_vDawnMaskGUv ) ), g_vDawnChannelMapSources.g ) * g_vDawnChannelMapTint.g;
		if ( g_vDawnChannelMapSources.b > 0 )
			mask.b = ReadChannel( g_tDawnMaskB.Sample( g_sAniso, DawnUv( uv, 17, g_vDawnMaskBUv ) ), g_vDawnChannelMapSources.b ) * g_vDawnChannelMapTint.b;
		if ( g_vDawnChannelMapSources.a > 0 )
			mask.a = ReadChannel( g_tDawnMaskA.Sample( g_sAniso, DawnUv( uv, 18, g_vDawnMaskAUv ) ), g_vDawnChannelMapSources.a ) * g_vDawnChannelMapTint.a;
		return saturate( g_flDawnMaskSource == 2 ? mask * vertexColor : mask );
	}

	float LayerWeight( float4 mask, float channel )
	{
		float weight = ReadChannel( mask, abs( channel ) );
		return channel == 0 ? 1.0 : channel < 0 ? 1.0 - weight : weight;
	}

	// Operation codes match DawnMaterialGraph.Blend.
	float3 BlendLayer( float3 basis, float3 layer, float weight, float operation )
	{
		if ( operation == 2 )
			layer = basis + layer;
		else if ( operation == 3 )
			layer = basis * layer;
		else if ( operation == 4 )
			layer = 2.0 * basis * layer;
		return lerp( basis, layer, weight );
	}

	float3 DecodeDawnNormal( float2 encoded, float strength )
	{
		float2 xy = encoded * 2.0 - 1.0;
		float z = max( 0.001, sqrt( saturate( 1.0 - dot( xy, xy ) ) ) );
		return normalize( float3( xy * strength, z ) );
	}

	float3 BlendNormal( float3 basis, float3 layer, float weight, float operation )
	{
		if ( operation != 2 )
			return normalize( lerp( basis, layer, weight ) );
		return normalize( float3( basis.xy + layer.xy * weight, basis.z * lerp( 1.0, layer.z, weight ) ) );
	}

	float ReadRoughness( Texture2D map, float2 uv, float4 controls, float channel )
	{
		float value = controls.w > 0 ? ReadChannel( map.Sample( g_sAniso, uv ), channel ) : 1.0;
		return saturate( (value * controls.x - 0.5) * controls.z + 0.5 + controls.y );
	}

	float3 ReadReflectance( Texture2D map, float2 uv, float source, float3 tint )
	{
		float3 value = source > 0 ? map.Sample( g_sAniso, uv ).rgb : 1.0.xxx;
		if ( source == 1 )
			value = value.rrr;
		return SrgbGammaToLinear( value ) * SrgbGammaToLinear( tint );
	}

	float4 FinishLighting( CombinerInput input )
	{
		#if !S_MODE_DEPTH
			if ( g_flDawnEnvironmentEnabled > 0 )
			{
				LightingTerms_t lighting = InitLightingTerms();
				PS_OUTPUT result = PS_FinalCombinerDoLighting( input, lighting );
				float3 diffuse = lighting.vIndirectDiffuse;
				if ( ProbeLight::UsesProbes() )
					diffuse *= g_flDawnEnvironmentIrradiance;
				else if ( g_vDawnEnvironmentDiffuseTint.a > 0 )
				{
					float3 cube = g_tDawnEnvironmentDiffuse.SampleLevel( g_sTrilinearClamp, input.vNormalWs, 0 ).rgb;
					diffuse = cube * g_vDawnEnvironmentDiffuseTint.rgb * CalculateDiffuseAmbientOcclusion( input, lighting );
				}
				result.vColor.rgb += (diffuse - lighting.vIndirectDiffuse) * input.vDiffuseColor;
				lighting.vIndirectDiffuse = diffuse;
				return PS_FinalCombinerDoPostProcessing( input, lighting, result ).vColor;
			}
		#endif
		return PS_FinalCombiner( input ).vColor;
	}

	#if S_DAWN_REFRACTION && !S_MODE_DEPTH
		bool SampleTransmission( PixelInput i, float3 incident, float3 normal, out float3 transmitted )
		{
			transmitted = 0;
			if ( g_matViewToProjection[3].w != 0 )
				return false;

			float2 pixel = i.vPositionSs.xy;
			float planeDepth = dot( i.vPositionWithOffsetWs.xyz, g_vCameraDirWs );
			float gap = Depth::GetLinear( pixel ) - planeDepth;
			if ( gap < 0.5 )
				return false;

			float distanceAlongRay = min( gap / max( 0.05, dot( incident, g_vCameraDirWs ) ), 1024.0 );
			float3 ray = refract( incident, normal, rcp( 1.0 + g_flDawnGlassRefraction ) );
			float3 samplePosition = i.vPositionWithOffsetWs.xyz + ray * distanceAlongRay;
			float4 projected = Position4WsToPs( float4( samplePosition, 0 ) );
			float2 uv = projected.xy / projected.w * float2( 0.5, -0.5 ) + 0.5;
			if ( projected.w <= 0 || any( uv <= 0 ) || any( uv >= 1 ) )
				return false;

			// A refracted sample may cross an opaque object in front of the glass.
			if ( Depth::GetLinear( uv * g_vViewportSize ) <= planeDepth )
				return false;

			transmitted = g_tDawnSceneColor.SampleLevel( g_sBilinearClamp, uv * g_vFrameBufferCopyInvSizeAndUvScale.zw, 0 ).rgb;
			return true;
		}
	#endif

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		Material material = Material::Init( i );
		float4 uv = i.vTextureCoords;
		float4 color = g_tColor.Sample( g_sAniso, DawnUv( uv, 0, g_vDawnColorUv ) );
		float alpha = color.a;
		if ( g_flDawnHasOpacity > 0 )
		{
			float4 opacity = g_tOpacity.Sample( g_sAniso, DawnUv( uv, 9, g_vDawnOpacityUv ) );
			alpha = ReadChannel( opacity, g_flDawnOpacityChannel );
		}
		if ( g_flDawnVertexAlpha > 0 )
			alpha *= i.vDawnMeshColor.a;
		material.Opacity = saturate( alpha * g_flDawnOpacity );
		#if S_ALPHA_TEST
			clip( material.Opacity - g_flDawnAlphaReference );
		#endif

		material.Albedo = SrgbGammaToLinear( color.rgb ) * g_vDawnTint;
		float4 mask = ReadLayerMask( uv, i.vDawnMeshColor );
		if ( g_vDawnLayerOperations.x > 0 )
		{
			float3 second = g_tDawnColor2.Sample( g_sAniso, DawnUv( uv, 1, g_vDawnColor2Uv ) ).rgb;
			material.Albedo = BlendLayer( material.Albedo, SrgbGammaToLinear( second ) * g_vDawnTint2,
				LayerWeight( mask, g_vDawnVertexMaskChannels.x ), g_vDawnLayerOperations.x );
		}
		if ( g_vDawnLayerOperations.w > 0 )
		{
			float3 third = g_tDawnColor3.Sample( g_sAniso, DawnUv( uv, 11, g_vDawnColor3Uv ) ).rgb;
			material.Albedo = BlendLayer( material.Albedo, SrgbGammaToLinear( third ) * g_vDawnTint3,
				LayerWeight( mask, g_vDawnMaskChannels3.x ), g_vDawnLayerOperations.w );
		}
		if ( g_flDawnVertexTint > 0 )
			material.Albedo *= SrgbGammaToLinear( i.vDawnMeshColor.rgb );
		#if S_MODULATE_BLEND
			// Decals multiply the underlying lit surface, not lighting on the decal mesh itself.
			return float4( lerp( 1.0.xxx, saturate( material.Albedo ), material.Opacity ), 1.0 );
		#endif
		if ( g_flDawnSpecularOnly > 0 && g_flDawnSecondLayerMetal == 0 )
		{
			material.Albedo = ReadReflectance( g_tSpecular, DawnUv( uv, 7, g_vDawnSpecularUv ), g_vDawnSpecularSources.x, g_vDawnSpecularTint );
			material.Metalness = 1.0;
		}
		if ( g_flDawnHasNormal > 0 || g_vDawnLayerOperations.z > 0 || g_vDawnLayerOperations3.y > 0 )
		{
			float3 normalTs = float3( 0, 0, 1 );
			if ( g_flDawnHasNormal > 0 )
				normalTs = DecodeDawnNormal( g_tNormal.Sample( g_sAniso, DawnUv( uv, 3, g_vDawnNormalUv ) ).rg, g_flDawnNormalStrength );
			if ( g_vDawnLayerOperations.z > 0 )
			{
				float3 detail = DecodeDawnNormal( g_tDetailNormal.Sample( g_sAniso, DawnUv( uv, 4, g_vDawnDetailNormalUv ) ).rg, g_flDawnDetailNormalStrength );
				normalTs = BlendNormal( normalTs, detail, LayerWeight( mask, g_vDawnVertexMaskChannels.z ), g_vDawnLayerOperations.z );
			}
			if ( g_vDawnLayerOperations3.y > 0 )
			{
				float3 detail = DecodeDawnNormal( g_tDawnNormal3.Sample( g_sAniso, DawnUv( uv, 12, g_vDawnNormal3Uv ) ).rg, g_flDawnThirdNormalStrength );
				normalTs = BlendNormal( normalTs, detail, LayerWeight( mask, g_vDawnMaskChannels3.z ), g_vDawnLayerOperations3.y );
			}
			material.TangentNormal = normalTs;
			// Dawn's imported bitangent already follows increasing V.
			material.Normal = Vec3TsToWsNormalized( normalTs, i.vNormalWs, normalize( i.vTangentUWs ), normalize( i.vTangentVWs ) );
		}

		material.Roughness = ReadRoughness( g_tRoughness, DawnUv( uv, 5, g_vDawnRoughnessUv ), g_vDawnRoughnessControls, g_vDawnRoughnessChannels.x );
		if ( g_vDawnLayerOperations3.z > 0 )
		{
			float second = ReadRoughness( g_tDawnRoughness2, DawnUv( uv, 6, g_vDawnRoughnessUv2 ), g_vDawnRoughnessControls2, g_vDawnRoughnessChannels.y );
			material.Roughness = BlendLayer( material.Roughness.xxx, second.xxx,
				LayerWeight( mask, g_vDawnVertexMaskChannels.y ), g_vDawnLayerOperations3.z ).x;
		}
		if ( g_vDawnLayerOperations3.w > 0 )
		{
			float third = ReadRoughness( g_tDawnRoughness3, DawnUv( uv, 13, g_vDawnRoughnessUv3 ), g_vDawnRoughnessControls3, g_vDawnRoughnessChannels.z );
			material.Roughness = BlendLayer( material.Roughness.xxx, third.xxx,
				LayerWeight( mask, g_vDawnMaskChannels3.y ), g_vDawnLayerOperations3.w ).x;
		}
		material.Roughness = saturate( material.Roughness );
		#if S_DAWN_GLASS
			#if S_MODE_DEPTH
				clip( -1.0 );
			#endif
			float3 view = normalize( g_vCameraPositionWs - material.WorldPosition );
			float3 normal = normalize( material.Normal );
			normal *= dot( normal, view ) >= 0 ? 1.0 : -1.0;
			float grazing = 1.0 - saturate( abs( dot( normal, view ) ) );
			float fresnel = saturate( (0.04 + 0.96 * pow( grazing, 5.0 )) * g_flDawnGlassReflection );
			float3 reflection = g_tDawnGlassReflection.SampleLevel( g_sTrilinearClamp, reflect( -view, normal ), material.Roughness * 6.0 ).rgb
				* g_vDawnGlassReflectionTint;
			#if S_DAWN_REFRACTION && !S_MODE_DEPTH
				float3 transmitted;
				if ( SampleTransmission( i, -view, normal, transmitted ) )
					return float4( lerp( transmitted, reflection, fresnel ), 1 );
			#endif
			return float4( reflection, fresnel );
		#endif
		if ( g_flDawnHasEmission > 0 )
		{
			float3 emission = g_tEmission.Sample( g_sAniso, DawnUv( uv, 10, g_vDawnEmissionUv ) ).rgb;
			if ( g_flDawnEmissionChannel > 0 )
				emission = g_flDawnEmissionChannel == 1 ? emission.rrr : emission.bbb;
			else
				emission = SrgbGammaToLinear( emission );
			material.Emission = emission * g_vDawnEmissionTint;
		}

		#if !S_TRANSLUCENT
			if ( g_flDawnUseReflectance > 0 )
			{
				float3 reflectance = ReadReflectance( g_tSpecular, DawnUv( uv, 7, g_vDawnSpecularUv ), g_vDawnSpecularSources.x, g_vDawnSpecularTint );
				if ( g_vDawnLayerOperations.y > 0 )
				{
					float3 second = ReadReflectance( g_tDawnSpecular2, DawnUv( uv, 8, g_vDawnSpecularUv2 ), g_vDawnSpecularSources.y, g_vDawnSpecularTint2 );
					reflectance = BlendLayer( reflectance, second, LayerWeight( mask, g_vDawnVertexMaskChannels.y ), g_vDawnLayerOperations.y );
				}
				if ( g_vDawnLayerOperations3.x > 0 )
				{
					float3 third = ReadReflectance( g_tDawnSpecular3, DawnUv( uv, 14, g_vDawnSpecularUv3 ), g_vDawnSpecularSources.z, g_vDawnSpecularTint3 );
					reflectance = BlendLayer( reflectance, third, LayerWeight( mask, g_vDawnMaskChannels3.y ), g_vDawnLayerOperations3.x );
				}
				Decals::Apply( material.WorldPosition, material );
				AdjustAlphaToCoverage( material );
				CombinerInput lighting = ShadingModelStandard::MaterialToCombinerInput( material );
				lighting.vRoughness = material.Roughness.xx;
				lighting.vSpecularColor = lerp( saturate( reflectance ), lighting.vSpecularColor, material.Metalness );
				lighting.vDiffuseColor *= 1.0 - LayerWeight( mask, g_vDawnVertexMaskChannels.w ) * g_flDawnSecondLayerMetal;
				return FinishLighting( lighting );
			}
		#endif
		#if !S_MODE_DEPTH
			if ( g_flDawnEnvironmentEnabled > 0 )
			{
				Decals::Apply( material.WorldPosition, material );
				AdjustAlphaToCoverage( material );
				return FinishLighting( ShadingModelStandard::MaterialToCombinerInput( material ) );
			}
		#endif
		return ShadingModelStandard::Shade( i, material );
	}
}
