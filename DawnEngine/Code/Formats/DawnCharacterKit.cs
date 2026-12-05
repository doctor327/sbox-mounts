using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static class DawnCharacterKit
{
	internal const uint Type = 0x4552534b; // KSRE
	internal sealed record Appearance( DawnPrimitive.ModelData Geometry, DawnAssetCatalog.Entry[] Materials );

	internal static Appearance Read( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry kit, ulong inactiveOverlay )
	{
		using var stream = DawnHeaderLibrary.OpenResource( kit.Archive, kit.Library, kit.Resource );
		if ( stream.Length is < 64 or > 1048576 )
			throw new InvalidDataException( "Invalid Dawn character kit size." );
		var bytes = new byte[stream.Length];
		stream.ReadExactly( bytes );
		uint length = BinaryPrimitives.ReadUInt32BigEndian( bytes.AsSpan( 8 ) );
		if ( !bytes.AsSpan( 0, 4 ).SequenceEqual( "BIN1"u8 ) || length < 48 || length > bytes.Length - 16 )
			throw new InvalidDataException( "Invalid Dawn character kit header." );
		var body = bytes.AsSpan( 16, (int)length );
		var meshTable = Table( body, 8, 8 );
		var materialTable = Table( body, 24, 24 );
		var references = data.ReadReferences( kit );
		var replacements = new Dictionary<ulong, DawnAssetCatalog.Entry>();
		for ( int offset = 0; offset < materialTable.Length; offset += 24 )
		{
			var row = materialTable[offset..];
			if ( Asset( Int( row ) ) is not { Resource.Type: DawnAssetCatalog.MaterialInstance } original
				|| Asset( Int( row[4..] ) ) is not { Resource.Type: DawnAssetCatalog.MaterialTemplate or DawnAssetCatalog.MaterialInstance } replacement )
				throw new InvalidDataException( "Invalid Dawn character kit material replacement." );
			replacements.Add( original.Id, replacement );
		}

		var sections = new List<DawnPrimitive.Section>();
		var materials = new List<DawnAssetCatalog.Entry>();
		var bones = new List<DawnBoneRig.Bone>();
		var boneIndices = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		for ( int offset = 0; offset < meshTable.Length; offset += 8 )
		{
			if ( Asset( Int( meshTable[offset..] ) ) is not { Resource.Type: DawnAssetCatalog.RenderPrimitive } entry )
				throw new InvalidDataException( "Invalid Dawn character kit mesh reference." );
			if ( entry.Id == inactiveOverlay )
				continue;
			var meshReferences = data.ReadReferences( entry );
			var part = data.ReadModel( entry, catalog, meshReferences, out _ );
			if ( part.Rig is not { } rig )
				throw new InvalidDataException( $"Dawn character kit part '{entry.Name}' has no skinning rig." );
			var (remap, bindChanges) = MergeBones( rig, bones, boneIndices );
			foreach ( var section in part.Sections )
			{
				var source = (uint)section.MaterialIndex < (uint)meshReferences.Length ? catalog.Resolve( entry, meshReferences[section.MaterialIndex] ) : null;
				if ( source is null )
					throw new InvalidDataException( $"Dawn character kit part '{entry.Name}' has an unresolved material." );
				sections.Add( Rebind( section, remap, bindChanges ) with { MaterialIndex = materials.Count } );
				materials.Add( replacements.GetValueOrDefault( source.Id, source ) );
			}
		}
		if ( sections.Count == 0 )
			throw new InvalidDataException( "Dawn character kit has no wearable mesh sections." );
		return new( new( sections, new( bones.ToArray() ) ), materials.ToArray() );

		DawnAssetCatalog.Entry Asset( int index ) => (uint)index < (uint)references.Length ? catalog.Resolve( kit, references[index] ) : null;
	}

	private static (ushort[] Remap, Numerics.Matrix4x4[] BindChanges) MergeBones( DawnBoneRig rig,
		List<DawnBoneRig.Bone> bones, Dictionary<string, int> indices )
	{
		var remap = new ushort[rig.Bones.Length];
		var changes = new Numerics.Matrix4x4[rig.Bones.Length];
		for ( int i = 0; i < remap.Length; i++ )
		{
			var bone = rig.Bones[i];
			if ( !indices.TryGetValue( bone.Name, out int shared ) )
			{
				shared = bones.Count;
				indices.Add( bone.Name, shared );
				int parent = bone.Parent < 0 ? -1 : remap[bone.Parent];
				Numerics.Matrix4x4.Invert( bone.InverseBind, out var global );
				var local = parent < 0 ? global : global * bones[parent].InverseBind;
				if ( !Numerics.Matrix4x4.Decompose( local, out _, out var orientation, out var position ) )
					throw new InvalidDataException( $"Invalid Dawn kit bind pose for '{bone.Name}'." );
				bones.Add( bone with { Parent = parent, Position = position, Rotation = Numerics.Quaternion.Normalize( orientation ) } );
				changes[i] = Numerics.Matrix4x4.Identity;
			}
			else
			{
				Numerics.Matrix4x4.Invert( bones[shared].InverseBind, out var canonical );
				changes[i] = bone.InverseBind * canonical;
			}
			remap[i] = checked((ushort)shared);
		}
		return (remap, changes);
	}

	private static DawnPrimitive.Section Rebind( DawnPrimitive.Section section, ushort[] remap, Numerics.Matrix4x4[] changes )
	{
		for ( int i = 0; i < section.Vertices.Length; i++ )
		{
			var vertex = section.Vertices[i];
			var skin = section.Skinning[i];
			var position = Numerics.Vector3.Zero;
			var normal = Numerics.Vector3.Zero;
			var tangent = Numerics.Vector3.Zero;
			for ( int influence = 0; influence < 4; influence++ )
			{
				float weight = skin.WeightAt( influence ) / 255f;
				if ( weight == 0 )
					continue;
				var change = changes[skin.BoneAt( influence )];
				position += Numerics.Vector3.Transform( vertex.Position, change ) * weight;
				normal += Numerics.Vector3.TransformNormal( vertex.Normal, change ) * weight;
				tangent += Numerics.Vector3.TransformNormal( vertex.Tangent, change ) * weight;
			}
			section.Vertices[i] = vertex with { Position = position, Normal = Numerics.Vector3.Normalize( normal ), Tangent = Numerics.Vector3.Normalize( tangent ) };
			section.Skinning[i] = new( remap[skin.Bone0], remap[skin.Bone1], remap[skin.Bone2], remap[skin.Bone3], skin.Weights );
		}
		return section;
	}

	private static ReadOnlySpan<byte> Table( ReadOnlySpan<byte> body, int field, int stride )
	{
		var header = body[field..];
		long offset = BinaryPrimitives.ReadInt64LittleEndian( header );
		int count = Int( header[8..] );
		if ( count == 0 )
			return [];
		if ( count is < 0 or > 256 || count != Int( header[12..] ) || offset < 0 || offset > body.Length - count * stride )
			throw new InvalidDataException( "Invalid Dawn character kit table." );
		return body.Slice( (int)offset, count * stride );
	}

	private static int Int( ReadOnlySpan<byte> value ) => BinaryPrimitives.ReadInt32LittleEndian( value );
}
