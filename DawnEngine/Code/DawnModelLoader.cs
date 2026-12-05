using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnModelLoader( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry entry,
	bool reflectY = false, bool vistaLod = false, bool includePropLods = false, DawnAssetCatalog.MaterialBinding materialOverride = null ) : ResourceLoader<GameMount>
{
	internal const float UnitsPerMeter = 1f / 0.0254f;
	internal const string ReflectedChild = "reflected_y.vmdl";
	internal const string VistaChild = "vista.vmdl";
	internal const string ReflectedVistaChild = "vista_y.vmdl";
	internal const string PropLodChild = "props_lod.vmdl";
	internal const string CollisionChild = "collision.vmdl";
	internal const string ReflectedCollisionChild = "collision_y.vmdl";
	private const string MaterialChildPrefix = "material_";
	internal static string ReflectedPath( ulong id ) => FormattableString.Invariant( $"models/reflected_y/{id:x16}.vmdl" );
	internal static string MaterialChild( DawnAssetCatalog.MaterialBinding material, bool reflected, bool vista )
	{
		string variant = material.Variant is { } value ? $"_p{value}" : "";
		return FormattableString.Invariant( $"{MaterialChildPrefix}{material.Id:x16}{variant}{(vista ? "_vista" : "")}{(reflected ? "_y" : "")}.vmdl" );
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = default;
		if ( name.StartsWith( MaterialChildPrefix, StringComparison.OrdinalIgnoreCase ) )
		{
			int suffix = MaterialChildPrefix.Length + 16;
			if ( name.Length <= suffix || !ulong.TryParse( name.AsSpan( MaterialChildPrefix.Length, 16 ), NumberStyles.AllowHexSpecifier,
				CultureInfo.InvariantCulture, out ulong id ) || catalog.Find( id ) is not { Resource.Type: DawnAssetCatalog.MaterialInstance or DawnAssetCatalog.MaterialTemplate } replacement )
				return null;
			var mode = name[suffix..].ToLowerInvariant();
			string variant = null;
			if ( mode.StartsWith( "_p", StringComparison.Ordinal ) )
			{
				int length = 2 + DawnAssetCatalog.MaterialVariantLength;
				if ( mode.Length <= length )
					return null;
				variant = mode[2..length];
				if ( catalog.FindMaterialVariant( replacement.Id, variant ) is null )
					return null;
				mode = mode[length..];
			}
			if ( mode is not (".vmdl" or "_y.vmdl" or "_vista.vmdl" or "_vista_y.vmdl") )
				return null;
			type = ResourceType.Model;
			return new DawnModelLoader( data, catalog, entry, reflectY: mode is "_y.vmdl" or "_vista_y.vmdl", vistaLod: mode is "_vista.vmdl" or "_vista_y.vmdl",
				materialOverride: new( replacement, variant ) );
		}
		if ( name.Equals( PropLodChild, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.Model;
			return new DawnModelLoader( data, catalog, entry, includePropLods: true );
		}
		if ( name.Equals( ReflectedChild, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.Model;
			return new DawnModelLoader( data, catalog, entry, reflectY: true );
		}
		bool reflectedVista = name.Equals( ReflectedVistaChild, StringComparison.OrdinalIgnoreCase );
		if ( reflectedVista || name.Equals( VistaChild, StringComparison.OrdinalIgnoreCase ) )
		{
			type = ResourceType.Model;
			return new DawnModelLoader( data, catalog, entry, reflectedVista, vistaLod: true );
		}

		bool reflected = name.Equals( ReflectedCollisionChild, StringComparison.OrdinalIgnoreCase );
		if ( !reflected && !name.Equals( CollisionChild, StringComparison.OrdinalIgnoreCase ) )
			return null;

		var shape = catalog.FindCollision( entry, reflected, out bool reflectGeometry );
		if ( shape is null )
			return null;

		type = ResourceType.Model;
		return new DawnStaticColliderLoader( shape, reflectGeometry );
	}

	protected override object Load()
	{
		var references = data.ReadReferences( entry );
		var primitive = data.ReadModel( entry, catalog, references, out var boneRigEntry, vistaLod, includePropLods );
		var sourceRig = primitive.Rig;
		bool reflectedRig = reflectY && sourceRig is not null && entry.Id is DawnSecurityCamera.ModelId or DawnAlarmPanel.PlateId;
		if ( reflectY )
		{
			// The camera head and sliding alarm cover keep their animated joints when mirrored.
			ReflectSections( primitive );
			primitive = new( primitive.Sections, reflectedRig ? sourceRig.ReflectY() : null );
		}

		var quality = vistaLod ? DawnMaterialQuality.Preview : DawnMaterialQuality.Full;
		return Build( Path, primitive, index => TryLoadMaterial( Host.Ident, catalog, entry, references, index, quality, materialOverride ), ( builder, palette, bones ) =>
		{
			if ( entry.Id == DawnCharacterLocomotion.ChikaneModelId )
				DawnHumanoidRagdoll.Add( builder, bones );
			DawnObjectAnimations.Add( builder, data, catalog, boneRigEntry, sourceRig, palette, reflectedRig, message => Log.Warning( message ) );
		} );
	}

	internal static void ReflectSections( DawnPrimitive.ModelData primitive )
	{
		foreach ( var section in primitive.Sections )
		{
			for ( int i = 0; i < section.Vertices.Length; i++ )
			{
				var vertex = section.Vertices[i];
				section.Vertices[i] = vertex with
				{
					Position = ReflectY( vertex.Position ),
					Normal = ReflectY( vertex.Normal ),
					Tangent = ReflectY( vertex.Tangent ),
					TangentSign = -vertex.TangentSign
				};
			}
			ReverseWinding( section.Indices );
		}
	}

	internal static void BakePlacement( DawnPrimitive.ModelData primitive, Numerics.Matrix4x4 basis )
	{
		if ( !Numerics.Matrix4x4.Invert( basis, out var inverse ) )
			throw new InvalidDataException( "Dawn placement has a singular transform." );
		var normalBasis = Numerics.Matrix4x4.Transpose( inverse );
		bool reverse = basis.GetDeterminant() < 0;
		foreach ( var section in primitive.Sections )
		{
			for ( int i = 0; i < section.Vertices.Length; ++i )
			{
				var vertex = section.Vertices[i];
				section.Vertices[i] = vertex with
				{
					Position = Numerics.Vector3.TransformNormal( vertex.Position, basis ),
					Normal = Numerics.Vector3.Normalize( Numerics.Vector3.TransformNormal( vertex.Normal, normalBasis ) ),
					Tangent = Numerics.Vector3.Normalize( Numerics.Vector3.TransformNormal( vertex.Tangent, basis ) ),
					TangentSign = reverse ? -vertex.TangentSign : vertex.TangentSign
				};
			}
			if ( reverse )
				ReverseWinding( section.Indices );
		}
	}

	internal static Numerics.Vector3 ReflectY( Numerics.Vector3 point ) => new( point.X, -point.Y, point.Z );

	internal static void ReverseWinding( Span<int> indices )
	{
		for ( int i = 0; i < indices.Length; i += 3 )
			(indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
	}

	internal static Material TryLoadMaterial( string ident, DawnAssetCatalog catalog, DawnAssetCatalog.Entry entry, ulong[] references, int index,
		DawnMaterialQuality quality = DawnMaterialQuality.Full, DawnAssetCatalog.MaterialBinding materialOverride = null )
	{
		var target = (uint)index < (uint)references.Length ? catalog.Resolve( entry, references[index] ) : null;
		if ( target?.Resource.Type is not (DawnAssetCatalog.MaterialInstance or DawnAssetCatalog.MaterialTemplate) )
			return null;

		if ( materialOverride is { Entry: var replacement, Variant: var variant } && (replacement != target || variant is not null)
			&& IsOverrideSlot( target.Name, replacement.Name ) && LoadMaterial( ident, replacement, quality, variant ) is { } material )
			return material;
		return LoadMaterial( ident, target, quality );
	}

	internal static Material LoadMaterial( string ident, DawnAssetCatalog.Entry source, DawnMaterialQuality quality = DawnMaterialQuality.Full, string variant = null )
	{
		var path = $"mount://{ident}/{source.MountPath}";
		var child = DawnMaterialLoader.ChildName( quality, variant );
		var result = Material.Load( child is not null ? $"{path}/{child}" : path );
		return result is { IsValid: true, IsError: false } ? result : null;
	}

	private static bool IsOverrideSlot( string original, string replacement )
	{
		const string shared = "[assembly:/objects/base/_shared/materials/";
		if ( original.Equals( shared + "base_prim_color.mi].pc_mi", StringComparison.OrdinalIgnoreCase )
			|| original.Equals( shared + "colored_by_vertex.mi].pc_mi", StringComparison.OrdinalIgnoreCase ) )
			return true;
		int end = original.IndexOf( ']' );
		return end >= 0 && replacement.AsSpan().StartsWith( original.AsSpan( 0, end + 1 ), StringComparison.OrdinalIgnoreCase );
	}

	internal static Model Build( string path, DawnPrimitive.ModelData primitive, Func<int, Material> loadMaterial,
		Action<ModelBuilder, DawnBonePalette, ModelBuilder.Bone[]> configureRig )
	{
		var materials = new Dictionary<int, Material>();
		foreach ( var section in primitive.Sections )
		{
			var index = section.MaterialIndex;
			if ( !materials.ContainsKey( index ) )
				materials.Add( index, loadMaterial( index ) );
		}
		if ( materials.Count > 0 && !materials.Values.Any( material => material is not null ) )
			throw new InvalidDataException( $"No supported Dawn materials for '{path}'." );

		var builder = Model.Builder.WithName( path );
		int lodMask = 0;
		foreach ( var section in primitive.Sections )
			if ( materials[section.MaterialIndex] is not null )
				lodMask |= section.LodMask;
		int lodCount = Numerics.BitOperations.PopCount( (uint)lodMask );
		for ( int lod = 1; lod < lodCount; ++lod )
			builder.WithLodDistance( lod, (8f + lod * 12f) * UnitsPerMeter );

		var palette = primitive.Rig is null ? null : DawnBonePalette.Create( primitive );
		var rig = palette is null ? null : primitive.Rig;
		if ( primitive.Rig is not null && palette is null )
			Log.Warning( $"Dawn model '{path}' uses more than 256 weighted bones; displaying the original bind pose without skinning." );
		var boneBounds = rig is null ? null : new BBox?[rig.Bones.Length];
		var skinnedLayout = rig is null ? null : SkinnedVertex.CreateLayout();
		foreach ( var section in primitive.Sections )
		{
			if ( materials[section.MaterialIndex] is not { } material )
				continue;

			int vertexCount = section.Vertices.Length;
			var vertices = rig is null ? new RenderVertex[vertexCount] : null;
			var skinned = rig is not null ? new SkinnedVertex[vertexCount] : null;
			var bounds = BBox.FromPositionAndSize( ToPosition( section.Vertices[0].Position ), 0 );
			for ( int i = 0; i < vertexCount; i++ )
			{
				var vertex = section.Vertices[i];
				var position = ToPosition( vertex.Position );
				bounds = bounds.AddPoint( position );
				var color = vertex.Color;
				var renderVertex = new RenderVertex( position, new( vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z ),
					new( vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z, vertex.TangentSign ),
					new( vertex.Uv.X, vertex.Uv.Y ), new( vertex.DetailUv.X, vertex.DetailUv.Y ),
					new( unchecked((byte)color), unchecked((byte)(color >> 8)), unchecked((byte)(color >> 16)), (byte)(color >> 24) ) );
				if ( rig is null )
				{
					vertices[i] = renderVertex;
					continue;
				}

				var skin = section.Skinning[i];
				skinned[i] = new( renderVertex, skin.Weights, palette.GetIndex( skin, 0 ), palette.GetIndex( skin, 1 ),
					palette.GetIndex( skin, 2 ), palette.GetIndex( skin, 3 ) );
				for ( int influence = 0; influence < 4; influence++ )
				{
					if ( skin.WeightAt( influence ) == 0 )
						continue;
					int bone = skin.BoneAt( influence );
					var local = ToPosition( Numerics.Vector3.Transform( vertex.Position, rig.Bones[bone].InverseBind ) );
					boneBounds[bone] = boneBounds[bone]?.AddPoint( local ) ?? BBox.FromPositionAndSize( local, 0 );
				}
			}

			var mesh = new Mesh( material );
			if ( rig is null )
				mesh.CreateVertexBuffer( vertexCount, vertices );
			else
			{
				// Match the engine's native 8-bit unsigned index and normalized weight layout.
#pragma warning disable CS0618
				mesh.CreateVertexBuffer( vertexCount, skinnedLayout, skinned.AsSpan() );
#pragma warning restore CS0618
			}
			mesh.CreateIndexBuffer( section.Indices.Length, section.Indices );
			mesh.Bounds = bounds;
			if ( lodCount <= 1 || section.LodMask == 0 || (section.LodMask & lodMask) == lodMask )
				builder.AddMesh( mesh );
			else
			{
				int lod = 0;
				for ( int levels = lodMask; levels != 0; levels &= levels - 1, lod++ )
					if ( (section.LodMask & (levels & -levels)) != 0 )
						builder.AddMesh( mesh, lod );
			}
		}

		if ( rig is not null )
		{
			var bones = new ModelBuilder.Bone[palette.OriginalIndices.Length];
			for ( int i = 0; i < bones.Length; i++ )
			{
				int original = palette.OriginalIndices[i];
				int parent = palette.OriginalParents[i];
				var bone = rig.Bones[original];
				// ModelBuilder uses model-space bind poses for procedural meshes, while animation frames are parent-relative.
				int bindParent = primitive.Sections.Count == 0 ? parent : -1;
				var (position, q) = DawnBonePalette.GetLocalBind( rig.Bones, original, bindParent );
				bones[i] = new( bone.Name, parent >= 0 ? rig.Bones[parent].Name : null, ToPosition( position ), new( q.X, q.Y, q.Z, q.W ) )
				{
					Bounds = boneBounds[original]
				};
			}

			builder.AddBones( bones );
			configureRig( builder, palette, bones );
		}

		var model = builder.Create();
		if ( model is null || !model.IsValid || model.IsError || (palette is not null && model.BoneCount != palette.OriginalIndices.Length) )
			throw new InvalidDataException( $"Unable to create Dawn model '{path}'." );

		return model;
	}

	private static Vector3 ToPosition( Numerics.Vector3 value ) => new Vector3( value.X, value.Y, value.Z ) * UnitsPerMeter;

	[StructLayout( LayoutKind.Sequential, Pack = 1 )]
	private struct RenderVertex( Vector3 position, Vector3 normal, Vector4 tangent, Vector2 uv, Vector2 detailUv, Color32 color )
	{
		[VertexLayout.Position] public Vector3 Position = position;
		[VertexLayout.Normal] public Vector3 Normal = normal;
		[VertexLayout.Tangent] public Vector4 Tangent = tangent;
		[VertexLayout.TexCoord] public Vector2 Uv = uv;
		[VertexLayout.TexCoord( 1 )] public Vector2 DetailUv = detailUv;
		[VertexLayout.Color] public Color32 Color = color;
	}

	[StructLayout( LayoutKind.Sequential, Pack = 1 )]
	private struct SkinnedVertex( RenderVertex vertex, uint weights, byte bone0, byte bone1, byte bone2, byte bone3 )
	{
		public Vector3 Position = vertex.Position;
		public Vector3 Normal = vertex.Normal;
		public Vector4 Tangent = vertex.Tangent;
		public Vector2 Uv = vertex.Uv;
		public Vector2 DetailUv = vertex.DetailUv;
		public Vector4 Color = new Vector4( vertex.Color.r, vertex.Color.g, vertex.Color.b, vertex.Color.a ) / 255f;
		public byte Bone0 = bone0;
		public byte Bone1 = bone1;
		public byte Bone2 = bone2;
		public byte Bone3 = bone3;
		public uint Weights = weights;

		public static VertexAttribute[] CreateLayout() =>
		[
			new( VertexAttributeType.Position, VertexAttributeFormat.Float32, 3 ),
			new( VertexAttributeType.Normal, VertexAttributeFormat.Float32, 3 ),
			new( VertexAttributeType.Tangent, VertexAttributeFormat.Float32, 4 ),
			new( VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2 ),
			new( VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2, 1 ),
			new( VertexAttributeType.Color, VertexAttributeFormat.Float32, 4 ),
			new( VertexAttributeType.BlendIndices, VertexAttributeFormat.UInt8, 4 ),
			new( VertexAttributeType.BlendWeights, VertexAttributeFormat.UInt8, 4 )
		];
	}
}
