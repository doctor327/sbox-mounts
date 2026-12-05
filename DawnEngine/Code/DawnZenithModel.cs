using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnZenithModel( DawnGameData data, DawnAssetCatalog catalog, bool firstPerson, bool withJensen = false ) : ResourceLoader<GameMount>
{
	internal const string ViewPath = "models/weapons/zenith/first_person.vmdl";
	internal const string JensenViewPath = "models/weapons/zenith/first_person_jensen.vmdl";
	internal const string WorldPath = "models/weapons/zenith/world.vmdl";

	private readonly record struct Part( ulong Id, string Bone = null );

	// The original equipment templates bind the slide, magazine and trap to the named skeleton nodes.
	private static readonly Part[] ViewParts =
	[
		new( 0x00f791acd23078b0 ),
		new( 0x007646f387f273e4, "bone_slidegroup" ),
		new( 0x0033e235a6cb58e5, "bone_magazines" ),
		new( 0x00dcbfc1f7d29244, "t" ),
		new( 0x002f113adf4e0db4, "bone_pistol_evac_trap" )
	];

	private static readonly Part[] WorldParts =
	[
		new( 0x00d4b8734a24c436 ),
		new( 0x0067d16e3d607848, "bone_slidegroup" ),
		new( 0x001948e745a5cccb, "bone_magazines" ),
		new( 0x00f9ed5e075cca2f, "t" )
	];

	private static readonly (string Name, ulong Id, ulong PlayerClip, bool Loop)[] Clips =
	[
		("idle", 0x0036f5a002f214d3, 0x00f64d5044493880, true),
		("fire", 0x00ec4af4d76a01cb, 0x00b27c32af531e81, false),
		("reload", 0x0068ba28f92e78b5, 0x008870da7fdf989c, false),
		("reload_partial", 0x00ea0692f167ca36, 0x0047f899065b18d4, false),
		("empty", 0x00eea52257226ac1, 0x00f64d5044493880, true),
		("dryfire", 0x0001b1157c56e369, 0x002abc3435fa773f, false)
	];

	internal static bool Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog )
	{
		if ( ViewParts.Concat( WorldParts ).Any( part => catalog.Find( part.Id )?.Resource.Type != DawnAssetCatalog.RenderPrimitive )
			|| Clips.Any( clip => catalog.Find( clip.Id )?.Resource.Type != DawnAssetCatalog.AnimationClip ) )
			return false;

		context.Add( ResourceType.Model, ViewPath, new DawnZenithModel( data, catalog, true ) );
		context.Add( ResourceType.Model, WorldPath, new DawnZenithModel( data, catalog, false ) );
		if ( catalog.Find( DawnZenithViewRig.PlayerModelId )?.Resource.Type == DawnAssetCatalog.RenderPrimitive
			&& catalog.Find( DawnZenithViewRig.DrawClipId )?.Resource.Type == DawnAssetCatalog.AnimationClip
			&& Clips.All( clip => catalog.Find( clip.PlayerClip )?.Resource.Type == DawnAssetCatalog.AnimationClip ) )
			context.Add( ResourceType.Model, JensenViewPath, new DawnZenithModel( data, catalog, true, true ) );
		return true;
	}

	protected override object Load()
	{
		var parts = firstPerson ? ViewParts : WorldParts;
		var sections = new List<DawnPrimitive.Section>();
		var materials = new List<(DawnAssetCatalog.Entry Entry, ulong[] References, int Index)>();
		DawnBoneRig rig = null;
		foreach ( var part in parts )
		{
			var entry = catalog.Find( part.Id );
			var references = data.ReadReferences( entry );
			var model = data.ReadModel( entry, catalog, references, out _ );
			if ( part.Bone is null )
				rig = model.Rig ?? throw new InvalidDataException( "The Zenith frame has no bone rig." );
			else if ( model.Rig is not null )
				throw new InvalidDataException( $"The Zenith part '{entry.Name}' is already skinned." );

			foreach ( var section in model.Sections )
			{
				int slot = materials.Count;
				materials.Add( (entry, references, section.MaterialIndex) );
				var mounted = part.Bone is null ? section : BindPart( section, rig, part.Bone );
				sections.Add( mounted with { MaterialIndex = slot } );
			}
		}

		var jensen = withJensen ? new DawnZenithViewRig( data, catalog, rig ) : null;
		if ( jensen is not null )
		{
			foreach ( var section in jensen.Sections )
			{
				int slot = materials.Count;
				materials.Add( (jensen.PlayerModel, jensen.PlayerReferences, section.MaterialIndex) );
				sections.Add( section with { MaterialIndex = slot } );
			}
		}

		return DawnModelLoader.Build( Path, new( sections, jensen?.CombinedRig ?? rig ), ResolveMaterial, ConfigureRig );

		Material ResolveMaterial( int slot )
		{
			var material = materials[slot];
			return DawnModelLoader.TryLoadMaterial( Host.Ident, catalog, material.Entry, material.References, material.Index )
				?? throw new InvalidDataException( $"Unable to load the Zenith material at index {material.Index} in '{material.Entry.Name}'." );
		}

		void ConfigureRig( ModelBuilder builder, DawnBonePalette palette, ModelBuilder.Bone[] bones )
		{
			var muzzle = rig.Bones.Single( bone => bone.Name == "bone_silencer_upgrade00_attach" );
			var position = DawnAnimationSkeletonLoader.ToTransform( new( muzzle.Position, muzzle.Rotation ) ).Position;
			builder.AddAttachment( "muzzle", position, Rotation.FromYaw( -90 ), "t" );
			if ( firstPerson )
				AddSequences( builder, rig, palette, jensen );
		}
	}

	private static DawnPrimitive.Section BindPart( DawnPrimitive.Section section, DawnBoneRig rig, string boneName )
	{
		int bone = Array.FindIndex( rig.Bones, bone => bone.Name == boneName );
		if ( bone < 0 )
			throw new InvalidDataException( $"The Zenith rig is missing attachment bone '{boneName}'." );

		var (position, rotation) = DawnBonePalette.GetLocalBind( rig.Bones, bone, -1 );
		var vertices = new DawnPrimitive.Vertex[section.Vertices.Length];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var vertex = section.Vertices[i];
			vertices[i] = vertex with
			{
				Position = Numerics.Vector3.Transform( vertex.Position, rotation ) + position,
				Normal = Numerics.Vector3.Transform( vertex.Normal, rotation ),
				Tangent = Numerics.Vector3.Transform( vertex.Tangent, rotation )
			};
		}

		var skinning = new DawnPrimitive.Skin[vertices.Length];
		Array.Fill( skinning, DawnPrimitive.Skin.Rigid( (ushort)bone ) );
		return section with { Vertices = vertices, Skinning = skinning };
	}

	private void AddSequences( ModelBuilder builder, DawnBoneRig target, DawnBonePalette palette, DawnZenithViewRig jensen )
	{
		var rigEntry = data.FindAnimationRig( catalog.Find( Clips[0].Id ), catalog );
		var source = DawnAnimationSkeletonLoader.ReadRig( rigEntry );
		if ( !source.Matches( target ) )
			throw new InvalidDataException( "The Zenith animation rig differs from the high-detail model." );

		var poses = new DawnAnimationRig.Pose[source.Joints.Length];
		var frame = new Transform[palette.OriginalIndices.Length];
		foreach ( var (name, id, playerClipId, loop) in Clips )
		{
			var entry = catalog.Find( id );
			if ( data.FindAnimationRig( entry, catalog ).Id != rigEntry.Id )
				throw new InvalidDataException( $"The Zenith sequence '{entry.Name}' uses a different rig." );

			using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
			var clip = DawnAnimationClip.Read( stream, source );
			var playerClip = jensen?.ReadClip( playerClipId );
			if ( playerClip is not null && (playerClip.FrameCount != clip.FrameCount || playerClip.Rate != clip.Rate) )
				throw new InvalidDataException( $"The Zenith sequence '{name}' differs from Jensen's matching animation." );

			var sequence = builder.AddAnimation( name, clip.Rate ).WithLooping( loop );
			for ( int i = 0; i < clip.FrameCount; i++ )
			{
				clip.ReadFrame( i, source, poses );
				if ( jensen is null )
				{
					for ( int j = 0; j < frame.Length; j++ )
						frame[j] = DawnAnimationSkeletonLoader.ToTransform( poses[palette.OriginalIndices[j]] );
				}
				else
					jensen.Sample( playerClip, i, poses, palette, frame );

				sequence.AddFrame( frame.AsSpan() );
			}
		}

		if ( jensen is null )
			return;

		var draw = jensen.ReadClip( DawnZenithViewRig.DrawClipId );
		var deploy = builder.AddAnimation( "draw", draw.Rate );
		for ( int i = 0; i < poses.Length; i++ )
			poses[i] = source.Joints[i].Bind;
		for ( int i = 0; i < draw.FrameCount; i++ )
		{
			jensen.Sample( draw, i, poses, palette, frame );
			deploy.AddFrame( frame.AsSpan() );
		}
	}
}
