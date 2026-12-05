using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal enum DawnMaterialQuality { Full, Preview, Overview }

internal sealed class DawnMaterialLoader( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry entry,
	DawnMaterialQuality quality = DawnMaterialQuality.Full,
	IReadOnlyDictionary<string, Numerics.Vector4> placedParameters = null ) : ResourceLoader<GameMount>
{
	private const string EditorChild = "editor.vmat";
	private const string OverviewChild = "overview.vmat";
	private const string PlacedPrefix = "placed_";
	private static readonly (string Route, string Slot)[] RoughnessSources =
	[
		("specular1", "mapSpecular1"), ("specular2", "mapSpecular2"), ("specular3", "mapSpecular3"),
		("diffusemap1", "mapDiffuseMap1"), ("diffusemap2", "mapDiffuseMap2"), ("diffusemap3", "mapDiffuseMap3"),
		("normalmap1", "mapNormalMap1"), ("normalmap2", "mapNormalMap2"), ("normalmap3", "mapNormalMap3"),
		("masktexture", "mapMaskTexture")
	];

	internal static string ChildName( DawnMaterialQuality quality, string variant )
	{
		var child = quality switch
		{
			DawnMaterialQuality.Preview => EditorChild,
			DawnMaterialQuality.Overview => OverviewChild,
			_ => null
		};
		if ( variant is null )
			return child;
		var suffix = child is not null ? $"_{child}" : ".vmat";
		return $"{PlacedPrefix}{variant}{suffix}";
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = default;
		if ( quality != DawnMaterialQuality.Full || placedParameters is not null )
			return null;
		if ( name.Equals( EditorChild, StringComparison.OrdinalIgnoreCase ) || name.Equals( OverviewChild, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.Material;
			return new DawnMaterialLoader( data, catalog, entry, name.Equals( OverviewChild, StringComparison.OrdinalIgnoreCase )
				? DawnMaterialQuality.Overview : DawnMaterialQuality.Preview );
		}
		int end = PlacedPrefix.Length + DawnAssetCatalog.MaterialVariantLength;
		if ( name.Length <= end || !name.StartsWith( PlacedPrefix, StringComparison.OrdinalIgnoreCase ) )
			return null;
		var suffix = name[end..].ToLowerInvariant();
		DawnMaterialQuality? placedQuality = suffix switch
		{
			".vmat" => DawnMaterialQuality.Full,
			"_editor.vmat" => DawnMaterialQuality.Preview,
			"_overview.vmat" => DawnMaterialQuality.Overview,
			_ => null
		};
		if ( placedQuality is null )
			return null;
		var variant = name[PlacedPrefix.Length..end].ToLowerInvariant();
		if ( catalog.FindMaterialVariant( entry.Id, variant ) is not { } parameters )
			return null;
		type = ResourceType.Material;
		return new DawnMaterialLoader( data, catalog, entry, placedQuality.Value, parameters );
	}

	protected override object Load()
	{
		var instance = data.ReadMaterial( entry, catalog );
		if ( placedParameters is not null )
			foreach ( var (name, value) in placedParameters )
				if ( instance.Parameters.ContainsKey( name ) )
					instance.Parameters[name] = value;
		if ( instance.ShaderClass != "Standard" )
			throw new NotSupportedException( $"Unsupported Dawn material class '{instance.ShaderClass}' for '{entry.Name}'." );
		if ( instance.State.Blend is not ("OPAQUE" or "ALPHA" or "ADD" or "MODULATE") )
			throw new NotSupportedException( $"Unsupported Dawn blend mode '{instance.State.Blend}' for '{entry.Name}'." );
		if ( DawnDisplayMaterial.TryLoad( Path, entry.Name, instance, DisplayTexture ) is { } display )
			return display;

		var material = Material.Create( Path, "shaders/dawnengine/standard.shader", anonymous: false );
		if ( material is null || !material.IsValid || material.IsError || material.ShaderName == "shaders/error.shader" )
			throw new InvalidDataException( $"Unable to create Dawn material '{entry.Name}'." );

		var modulate = instance.State.Blend == "MODULATE";
		var translucent = modulate || instance.State.Blend is "ALPHA" or "ADD";
		var tint = ColorValue( "u_vDiffuseMap1TintValue" );
		var reflection = instance.State.Blend == "ALPHA" && !instance.State.AlphaTest && tint == Vector3.Zero
			&& !instance.Textures.ContainsKey( "mapDiffuseMap1" ) && !instance.Textures.ContainsKey( "mapDiffuseMap2" )
			&& !instance.Textures.ContainsKey( "mapAlphaMap1" ) && !instance.Textures.ContainsKey( "mapOpacityTexture" )
			? LoadReflection() : null;
		bool glass = reflection is not null;
		float refraction = glass ? Math.Clamp( Scalar( 0f, "u_fRefractionStrength" ), 0f, 1f ) : 0f;
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_MODULATE_BLEND", modulate ? 1 : 0 );
		material.SetFeature( "F_ADDITIVE_BLEND", instance.State.Blend == "ADD" ? 1 : 0 );
		material.SetFeature( "F_DAWN_GLASS", glass ? 1 : 0 );
		material.SetFeature( "F_DAWN_REFRACTION", refraction > 0f ? 1 : 0 );
		material.SetFeature( "F_RENDER_BACKFACES", instance.State.Cull == "TwoSided" ? 1 : 0 );
		if ( translucent && Application.IsDedicatedServer )
			material.Attributes.Set( "translucent", 1 );

		var color = Bind( "g_tColor", "mapDiffuseMap1" );
		// Tint-only Dawn surfaces intentionally have no color map. Bind neutral white so their
		// authored tint survives instead of sampling the missing-texture checkerboard.
		if ( color is null && !instance.Textures.ContainsKey( "mapDiffuseMap1" ) && instance.Parameters.ContainsKey( "u_vDiffuseMap1TintValue" ) )
			material.Set( "g_tColor", Texture.White );
		var graph = instance.Graph;
		var diffuseLayer = graph.GetLayer( "diffusemap2" );
		var diffuseLayer3 = graph.GetLayer( "diffusemap3" );
		var normalLayer = translucent ? null : graph.GetLayer( "normalmap2" );
		var normalLayer3 = graph.GetLayer( "normalmap3" );
		var specularLayer = graph.GetLayer( "specular2" );
		var specularLayer3 = graph.GetLayer( "specular3" );
		int metalMask = !translucent && graph.HasMetalLayer ? graph.GetLayer( "materialtype2" )?.Mask ?? specularLayer?.Mask ?? 0 : 0;
		int normalMask = normalLayer?.Mask ?? 0;
		int specularMask = specularLayer?.Mask ?? 0;
		int diffuseMask = diffuseLayer?.Mask ?? 0;
		bool hasSecondColor = !translucent && BindColorLayer( 2, diffuseLayer );
		bool hasThirdColor = !translucent && BindColorLayer( 3, diffuseLayer3 );
		var specular = translucent ? null : Bind( "g_tSpecular", "mapSpecular1" );
		bool specularOnly = specular is not null && tint == Vector3.One && !instance.Textures.ContainsKey( "mapDiffuseMap1" )
			&& !hasSecondColor && !hasThirdColor;
		bool hasSecondSpecular = !translucent && (specularLayer.HasValue || metalMask != 0);
		bool hasThirdSpecular = !translucent && specularLayer3.HasValue;
		var reflectanceTint = ColorValue( "u_vSpecular1TintValue" );
		var reflectanceTint2 = ColorValue( "u_vSpecular2TintValue" );
		var reflectanceTint3 = ColorValue( "u_vSpecular3TintValue" );
		var specular2 = hasSecondSpecular ? Bind( "g_tDawnSpecular2", "mapSpecular2" ) : null;
		var specular3 = hasThirdSpecular ? Bind( "g_tDawnSpecular3", "mapSpecular3" ) : null;
		float normalStrength = Scalar( 1f, "u_vNormalMap1TintValue" );
		float detailNormalStrength = Scalar( 1f, "u_vNormalMap2TintValue" );
		float thirdNormalStrength = Scalar( 1f, "u_vNormalMap3TintValue" );
		var normal = normalStrength != 0f ? Bind( "g_tNormal", "mapNormalMap1" ) : null;
		var detailNormal = detailNormalStrength != 0f ? Bind( "g_tDetailNormal", "mapNormalMap2" ) : null;
		var normal3 = !translucent && normalLayer3.HasValue && thirdNormalStrength != 0f ? Bind( "g_tDawnNormal3", "mapNormalMap3" ) : null;
		var roughness = BindRoughness( 1, "g_tRoughness" );
		var roughness2 = hasSecondSpecular ? BindRoughness( 2, "g_tDawnRoughness2" ) : default;
		var roughness3 = hasThirdSpecular ? BindRoughness( 3, "g_tDawnRoughness3" ) : default;
		bool masked = !translucent && (diffuseMask != 0 || normalMask != 0 || specularMask != 0 || metalMask != 0
			|| diffuseLayer3?.Mask is not (null or 0) || normalLayer3?.Mask is not (null or 0) || specularLayer3?.Mask is not (null or 0));
		var mask = masked && graph.Mask != DawnMaterialGraph.MaskSource.Vertex ? Bind( "g_tDawnLayerMask", "mapMaskTexture" ) : null;
		var emission = Bind( "g_tEmission", "mapEmissiveMap" );
		var firstLayerEmission = emission is null && Bind( "g_tEmission", "mapEmissiveMap1" ) is not null;
		// These two masks contain display artwork in different channels, verified from their BC1 pixels.
		int emissionChannel = instance.Textures.GetValueOrDefault( "mapMaskTexture" ) switch
		{
			0x000536cf2e6c6a38 => 1, // electrochromic switch, red
			0x00fd460617b60e50 => 2, // photocopier, blue
			_ => 0
		};
		if ( emission is not null || firstLayerEmission || emissionChannel == 0 || ColorValue( "u_vEmissiveMapTintValue" ) == Vector3.Zero
			|| Bind( "g_tEmission", "mapMaskTexture" ) is null )
			emissionChannel = 0;
		var alphaMap = Bind( "g_tOpacity", "mapAlphaMap1" );
		var opacity = alphaMap ?? Bind( "g_tOpacity", "mapOpacityTexture" );
		string opacityRoute = alphaMap is not null ? "alphamap1" : "opacitytexture";
		int opacityChannel = instance.Graph.Channel( opacityRoute, "ch~" );
		// A diffuse texture reused as an alpha mask carries coverage separately from its RGB color.
		bool opacityFromAlpha = opacity is not null && (opacity == color || (alphaMap is not null
			&& (alphaMap.Name.Contains( "_d.texture?/", StringComparison.OrdinalIgnoreCase )
				|| alphaMap.Name.Contains( "?/diffuse", StringComparison.OrdinalIgnoreCase ))));
		// Some opaque Dawn decals cut out their silhouette in the material graph.
		float discard = !translucent && opacity is not null ? Math.Clamp( Scalar( 0f, "u_fDiscard" ), 0f, 1f ) : 0f;
		material.SetFeature( "F_ALPHA_TEST", instance.State.AlphaTest || discard > 0f ? 1 : 0 );

		material.Set( "g_flDawnHasNormal", normal is null ? 0f : 1f );
		material.Set( "g_flDawnMaskSource", masked ? (float)graph.Mask : 0f );
		material.Set( "g_flDawnHasLayerMask", mask is null ? 0f : 1f );
		material.Set( "g_vDawnLayerOperations", new Vector4( Operation( diffuseLayer, hasSecondColor ), Operation( specularLayer, hasSecondSpecular ),
			Operation( normalLayer, detailNormal is not null, DawnMaterialGraph.Blend.Add ), Operation( diffuseLayer3, hasThirdColor ) ) );
		material.Set( "g_vDawnLayerOperations3", new Vector4( Operation( specularLayer3, hasThirdSpecular ), Operation( normalLayer3, normal3 is not null ),
			RoughnessOperation( 2, specularLayer, roughness2.HasTexture ), RoughnessOperation( 3, specularLayer3, roughness3.HasTexture ) ) );
		material.Set( "g_flDawnSecondLayerMetal", metalMask != 0 ? 1f : 0f );
		material.Set( "g_vDawnVertexMaskChannels", new Vector4( diffuseMask, specularMask, normalMask, metalMask ) );
		material.Set( "g_vDawnMaskChannels3", new Vector4( diffuseLayer3?.Mask ?? 0, specularLayer3?.Mask ?? 0, normalLayer3?.Mask ?? 0, 0f ) );
		material.Set( "g_flDawnVertexTint", instance.Graph.TintsWithVertexColor ? 1f : 0f );
		material.Set( "g_flDawnVertexAlpha", instance.Graph.UsesVertexAlpha ? 1f : 0f );
		material.Set( "g_flDawnHasEmission", emission is not null || firstLayerEmission || emissionChannel != 0 ? 1f : 0f );
		material.Set( "g_flDawnEmissionChannel", (float)emissionChannel );
		material.Set( "g_flDawnHasOpacity", opacity is null ? 0f : 1f );
		material.Set( "g_flDawnOpacityChannel", (float)(opacityChannel != 0 ? opacityChannel : opacityFromAlpha ? 4 : 1) );
		material.Set( "g_vDawnTint", tint );
		material.Set( "g_vDawnTint2", ColorValue( "u_vDiffuseMap2TintValue" ) );
		material.Set( "g_vDawnTint3", ColorValue( "u_vDiffuseMap3TintValue" ) );
		var maskTint = ColorValue( "u_vMaskTextureTintValue" );
		material.Set( "g_vDawnLayerMaskTint", new Vector4( maskTint.x, maskTint.y, maskTint.z, 1f ) );
		material.Set( "g_flDawnSpecularOnly", specularOnly ? 1f : 0f );
		material.Set( "g_flDawnUseReflectance", !translucent && (metalMask != 0 || (!specularOnly
			&& (specular is not null || reflectanceTint != Vector3.One || hasSecondSpecular || hasThirdSpecular))) ? 1f : 0f );
		material.Set( "g_vDawnSpecularTint", ReflectanceTint( reflectanceTint, specular ) );
		material.Set( "g_vDawnSpecularTint2", ReflectanceTint( reflectanceTint2, specular2 ) );
		material.Set( "g_vDawnSpecularTint3", ReflectanceTint( reflectanceTint3, specular3 ) );
		material.Set( "g_vDawnSpecularSources", new Vector4( SpecularSource( "g_tSpecular", specular ), SpecularSource( "g_tDawnSpecular2", specular2 ),
			SpecularSource( "g_tDawnSpecular3", specular3 ), 0f ) );
		if ( glass )
		{
			material.Set( "g_tDawnGlassReflection", reflection );
			material.Set( "g_vDawnGlassReflectionTint", ColorValue( "u_vReflectionTintValue" ) );
			material.Set( "g_flDawnGlassReflection", Scalar( 1f, "u_fReflectionIntensity" ) );
			if ( refraction > 0f )
				material.Set( "g_flDawnGlassRefraction", refraction );
		}
		material.Set( "g_vDawnEmissionTint", ColorValue( firstLayerEmission ? "u_vEmissiveMap1TintValue" : "u_vEmissiveMapTintValue" )
			* Scalar( 1f, firstLayerEmission ? "u_fEmissiveMap1BoostEmissiveMap1Boost" : "u_fEmissiveMapBoost" ) );
		material.Set( "g_flDawnNormalStrength", normalStrength );
		material.Set( "g_flDawnDetailNormalStrength", detailNormalStrength );
		material.Set( "g_flDawnThirdNormalStrength", thirdNormalStrength );
		SetRoughnessControls( 1, "g_vDawnRoughnessControls", roughness.HasTexture );
		SetRoughnessControls( 2, "g_vDawnRoughnessControls2", roughness2.HasTexture );
		SetRoughnessControls( 3, "g_vDawnRoughnessControls3", roughness3.HasTexture );
		material.Set( "g_vDawnRoughnessChannels", new Vector4( graph.Channel( "specular1/roughness", "ch~" ), graph.Channel( "specular2/roughness", "ch~" ),
			graph.Channel( "specular3/roughness", "ch~" ), 0f ) );
		material.Set( "g_flDawnOpacity", instance.State.Opacity * Scalar( 1f, "u_fAlphaMultiplier" )
			* Scalar( 1f, alphaMap is not null ? "u_vAlphaMap1TintValue" : "u_vOpacityTextureTintValue" ) );
		material.Set( "g_flDawnAlphaReference", MathF.Max( instance.State.AlphaReference, discard ) );
		var sharedScale = UvValue( "vUVTransform0UVTiling", Vector2.One );
		var sharedOffset = UvValue( "vUVTransform0UVOffset", Vector2.Zero );
		int secondaryUvs = 0;
		SetTextureUv( 0, "ColorUv", "vDiffuseMap1", "diffusemap1" );
		SetTextureUv( 1, "Color2Uv", "vDiffuseMap2", "diffusemap2" );
		SetTextureUv( 2, "LayerMaskUv", "vMaskTexture", "masktexture" );
		SetTextureUv( 3, "NormalUv", "vNormalMap1", "normalmap1" );
		SetTextureUv( 4, "DetailNormalUv", "vNormalMap2", "normalmap2", secondary: true );
		SetTextureUv( 5, "RoughnessUv", "vSpecular1Roughness", "specular1/roughness", alias: "vSpecularMap1Roughness", fallbackRoute: roughness.Source );
		SetTextureUv( 6, "RoughnessUv2", "vSpecular2Roughness", "specular2/roughness", secondary: true, fallbackRoute: roughness2.Source );
		SetTextureUv( 7, "SpecularUv", "vSpecular1", "specular1" );
		SetTextureUv( 8, "SpecularUv2", "vSpecular2", "specular2", secondary: true );
		SetTextureUv( 9, "OpacityUv", alphaMap is not null ? "vAlphaMap1" : "vOpacityTexture", opacityRoute );
		SetTextureUv( 10, "EmissionUv", emissionChannel != 0 ? "vMaskTexture" : firstLayerEmission ? "vEmissiveMap1" : "vEmissiveMap",
			emissionChannel != 0 ? "masktexture" : firstLayerEmission ? "emissivemap1" : "emissivemap" );
		SetTextureUv( 11, "Color3Uv", "vDiffuseMap3", "diffusemap3" );
		SetTextureUv( 12, "Normal3Uv", "vNormalMap3", "normalmap3" );
		SetTextureUv( 13, "RoughnessUv3", "vSpecular3Roughness", "specular3/roughness", fallbackRoute: roughness3.Source );
		SetTextureUv( 14, "SpecularUv3", "vSpecular3", "specular3" );
		if ( masked && graph.Mask != DawnMaterialGraph.MaskSource.Vertex )
		{
			var red = BindMaskChannel( "R", "maskchannelr", 15 );
			var green = BindMaskChannel( "G", "maskchannelg", 16 );
			var blue = BindMaskChannel( "B", "maskchannelb", 17 );
			var alpha = BindMaskChannel( "A", "maskchannela", 18 );
			material.Set( "g_vDawnChannelMapSources", new Vector4( red.Channel, green.Channel, blue.Channel, alpha.Channel ) );
			material.Set( "g_vDawnChannelMapTint", new Vector4( red.Tint, green.Tint, blue.Tint, alpha.Tint ) );
		}
		material.Set( "g_flDawnSecondaryUvs", (float)secondaryUvs );
		return material;

		bool BindColorLayer( int layer, DawnMaterialGraph.Layer? settings )
		{
			if ( settings is null )
				return false;
			string attribute = $"g_tDawnColor{layer}";
			if ( Bind( attribute, $"mapDiffuseMap{layer}" ) is not null )
				return true;
			if ( !instance.Parameters.ContainsKey( $"u_vDiffuseMap{layer}TintValue" ) )
				return false;
			material.Set( attribute, Texture.White );
			return true;
		}

		(float Channel, float Tint) BindMaskChannel( string channel, string route, int bit )
		{
			string slot = $"vMaskChannel{channel}ChannelMap";
			if ( Bind( $"g_tDawnMask{channel}", $"mapMaskChannel{channel}ChannelMap" ) is null )
				return default;
			SetTextureUv( bit, $"Mask{channel}Uv", slot, route );
			return (Math.Max( 1, graph.Channel( route, "ch~" ) ), Scalar( 1f, $"u_{slot}TintValue" ));
		}

		(bool HasTexture, string Source) BindRoughness( int layer, string attribute )
		{
			string slot = $"specular{layer}/roughness";
			string texture = $"mapSpecular{layer}Roughness";
			var bound = layer == 1 ? Bind( attribute, texture, "mapSpecularMap1Roughness" ) : Bind( attribute, texture );
			if ( bound is not null )
				return (true, null);
			foreach ( var (source, sourceTexture) in RoughnessSources )
				if ( graph.ReusesTexture( slot, source ) && Bind( attribute, sourceTexture ) is not null )
					return (true, source);
			return default;
		}

		void SetRoughnessControls( int layer, string attribute, bool hasTexture ) => material.Set( attribute, new Vector4(
			Scalar( hasTexture ? 1f : 0.5f, $"u_vSpecular{layer}RoughnessTintValue", $"u_vSpecularMap{layer}RoughnessTintValue" ),
			Scalar( 0f, $"fSpecular{layer}RoughnessBrightness" ), Scalar( 1f, $"fSpecular{layer}RoughnessContrast" ), hasTexture ? 1f : 0f ) );

		float RoughnessOperation( int layer, DawnMaterialGraph.Layer? settings, bool hasTexture ) => !translucent && settings.HasValue
			&& (hasTexture || instance.Parameters.ContainsKey( $"u_vSpecular{layer}RoughnessTintValue" )
				|| instance.Parameters.ContainsKey( $"fSpecular{layer}RoughnessBrightness" )) ? (float)graph.RoughnessBlend( layer, settings.Value.Operation ) : 0f;

		static float Operation( DawnMaterialGraph.Layer? settings, bool enabled, DawnMaterialGraph.Blend fallback = DawnMaterialGraph.Blend.Replace ) =>
			enabled ? (float)(settings?.Operation ?? fallback) : 0f;

		DawnAssetCatalog.Entry Bind( string attribute, params string[] slots )
		{
			string preview = quality == DawnMaterialQuality.Overview && attribute is "g_tColor" or "g_tDawnColor2" or "g_tDawnColor3" or "g_tDetailNormal" or "g_tDawnNormal3"
				? DawnTextureLoader.OverviewChild : DawnTextureLoader.EditorChild;
			foreach ( var slot in slots )
			{
				if ( !instance.Textures.TryGetValue( slot, out var id ) )
					continue;
				if ( catalog.Resolve( entry, id ) is not { Resource.Type: DawnTexture.ResourceType } target )
					continue;

				if ( LoadTexture( target, preview ) is not { } texture )
					continue;

				material.Set( attribute, texture );
				return target;
			}

			return null;
		}

		Texture LoadReflection() => instance.Textures.TryGetValue( "mapReflection", out var id )
			&& catalog.Resolve( entry, id ) is { Resource.Type: DawnTexture.ResourceType } target ? LoadTexture( target ) : null;

		Texture DisplayTexture( string slot ) => instance.Textures.TryGetValue( slot, out var id )
			&& catalog.Resolve( entry, id ) is { Resource.Type: DawnTexture.ResourceType } target
			? LoadTexture( target, DawnTextureLoader.DisplayEditorChild ) : null;

		Texture LoadTexture( DawnAssetCatalog.Entry target, string preview = DawnTextureLoader.EditorChild )
		{
			var path = $"mount://{Host.Ident}/{target.MountPath}";
			var texture = Texture.Load( quality == DawnMaterialQuality.Full ? path : $"{path}/{preview}" );
			return texture is { IsValid: true, IsError: false } ? texture : null;
		}

		float SpecularSource( string attribute, DawnAssetCatalog.Entry target ) => target is null ? 0f
			: material.GetTexture( attribute )?.ImageFormat is ImageFormat.ATI1N or ImageFormat.LINEAR_I8 ? 1f : 2f;

		// White with no reflectance map leaves the dielectric default in place.
		static Vector3 ReflectanceTint( Vector3 value, DawnAssetCatalog.Entry texture ) => texture is null && value == Vector3.One
			? new Vector3( 0.22091636f ) : value;

		float Scalar( float fallback, params string[] names )
		{
			foreach ( var name in names )
			{
				if ( instance.Parameters.TryGetValue( name, out var value ) && float.IsFinite( value.X ) )
					return value.X;
			}

			return fallback;
		}

		Vector3 ColorValue( string name ) => instance.Parameters.TryGetValue( name, out var value )
			? new Vector3( value.X, value.Y, value.Z )
			: Vector3.One;

		Vector2 UvValue( string name, Vector2 fallback ) => instance.Parameters.TryGetValue( name, out var value )
			? new Vector2( value.X, value.Y )
			: fallback;

		void SetTextureUv( int bit, string attribute, string slot, string route, bool secondary = false, string alias = null, string fallbackRoute = null )
		{
			var scale = sharedScale;
			var offset = sharedOffset;
			if ( (graph.GetCoordinates( route ) ?? (fallbackRoute is null ? null : graph.GetCoordinates( fallbackRoute ))) is { } coordinates )
			{
				secondary = coordinates.Secondary;
				int transform = coordinates.Transform;
				scale = transform < 0 ? Vector2.One : UvValue( $"vUVTransform{transform}UVTiling", Vector2.One );
				offset = transform < 0 ? Vector2.Zero : UvValue( $"vUVTransform{transform}UVOffset", Vector2.Zero );
			}
			if ( alias is not null )
			{
				scale = UvValue( $"{alias}UVTiling", scale );
				offset = UvValue( $"{alias}UVOffset", offset );
			}
			scale = UvValue( $"{slot}UVTiling", scale );
			offset = UvValue( $"{slot}UVOffset", offset );
			if ( secondary )
				secondaryUvs |= 1 << bit;
			material.Set( $"g_vDawn{attribute}", new Vector4( scale.x, scale.y, offset.x, offset.y ) );
		}
	}
}
