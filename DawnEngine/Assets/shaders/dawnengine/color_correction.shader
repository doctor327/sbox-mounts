HEADER
{
	Description = "Dawn Engine color correction";
}

MODES
{
	Forward();
}

COMMON
{
	#include "postprocess/shared.hlsl"
}

struct VertexInput
{
	float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
	float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
	float2 vTexCoord : TEXCOORD0;
	#if PROGRAM == VFX_PROGRAM_VS
		float4 vPositionPs : SV_Position;
	#else
		float4 vPositionSs : SV_Position;
	#endif
};

VS
{
	PixelInput MainVs( VertexInput i )
	{
		PixelInput o;
		o.vPositionPs = float4( i.vPositionOs.xy, 0, 1 );
		o.vTexCoord = i.vTexCoord;
		return o;
	}
}

PS
{
	#include "postprocess/common.hlsl"
	#include "postprocess/functions.hlsl"
	#include "common/classes/Depth.hlsl"

	Texture2D g_tColorBuffer < Attribute( "ColorBuffer" ); SrgbRead( true ); >;
	Texture3D g_tNear < Attribute( "DawnGradeNear" ); SrgbRead( false ); >;
	Texture3D g_tFar < Attribute( "DawnGradeFar" ); SrgbRead( false ); >;
	Texture3D g_tPreviousNear < Attribute( "DawnGradePreviousNear" ); SrgbRead( false ); >;
	Texture3D g_tPreviousFar < Attribute( "DawnGradePreviousFar" ); SrgbRead( false ); >;
	float4 g_vGradeRange < Attribute( "DawnGradeRange" ); >;
	float4 g_vPreviousRange < Attribute( "DawnGradePreviousRange" ); >;
	float g_flGradeMix < Attribute( "DawnGradeMix" ); Default( 1 ); >;

	float3 Lookup( Texture3D nearLut, Texture3D farLut, float3 uvw, float depth, float4 range )
	{
		float amount = range.z * saturate( (depth - range.x) / max( range.y - range.x, 0.01 ) );
		if ( amount >= 1 )
			return farLut.SampleLevel( g_sBilinearClamp, uvw, 0 ).rgb;
		float3 nearColor = nearLut.SampleLevel( g_sBilinearClamp, uvw, 0 ).rgb;
		if ( amount <= 0 )
			return nearColor;
		return lerp( nearColor, farLut.SampleLevel( g_sBilinearClamp, uvw, 0 ).rgb, amount );
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float4 color = g_tColorBuffer.SampleLevel( g_sBilinearClamp, i.vTexCoord, 0 );
		float3 display = SrgbLinearToGamma( saturate( color.rgb ) );
		// The LUT lattice runs from 0 through 1, with samples centered in each texel.
		float3 uvw = (display * 31.0 + 0.5) / 32.0;
		float depth = Depth::GetLinear( i.vPositionSs.xy );
		float3 graded = Lookup( g_tNear, g_tFar, uvw, depth, g_vGradeRange );
		if ( g_flGradeMix < 1 )
			graded = lerp( Lookup( g_tPreviousNear, g_tPreviousFar, uvw, depth, g_vPreviousRange ), graded, g_flGradeMix );
		color.rgb = SrgbGammaToLinear( saturate( graded ) ) + max( color.rgb - 1.0, 0.0 );
		return color;
	}
}
