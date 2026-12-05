using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static class DawnObjectAnimations
{
	public static void Add( ModelBuilder builder, DawnGameData data, DawnAssetCatalog catalog,
		DawnAssetCatalog.Entry boneRigEntry, DawnBoneRig rig, DawnBonePalette palette, bool reflected, Action<string> warn )
	{
		var entries = catalog.FindObjectClips( boneRigEntry );
		if ( entries.Count == 0 )
			return;
		for ( int i = 0; i < palette.OriginalIndices.Length; i++ )
		{
			if ( palette.OriginalParents[i] != rig.Bones[palette.OriginalIndices[i]].Parent )
				return;
		}

		var rigs = new Dictionary<ulong, DawnAnimationRig>();
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var camera = boneRigEntry?.Id == DawnSecurityCamera.RigId ? new Dictionary<string, DawnAnimationRig.Pose[]>() : null;
		foreach ( var entry in entries )
		{
			try
			{
				var source = data.FindAnimationRig( entry, catalog );
				if ( !rigs.TryGetValue( source.Id, out var animationRig ) )
				{
					var candidate = DawnAnimationSkeletonLoader.ReadRig( source );
					animationRig = candidate.Matches( rig ) ? candidate : null;
					rigs.Add( source.Id, animationRig );
				}
				if ( animationRig is null )
					continue;

				using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
				var clip = DawnAnimationClip.Read( stream, animationRig );
				if ( !names.Add( clip.Name ) )
					continue;

				var animation = builder.AddAnimation( clip.Name, clip.Rate ).WithLooping( clip.HasClosedLoop( animationRig ) );
				var poses = new DawnAnimationRig.Pose[animationRig.Joints.Length];
				var frame = new Transform[palette.OriginalIndices.Length];
				for ( int i = 0; i < clip.FrameCount; i++ )
				{
					clip.ReadFrame( i, animationRig, poses );
					if ( camera is not null && i == 0 && clip.Name is "tracking4" or "tracking5" or "tracking6" )
						camera.Add( clip.Name, poses.ToArray() );
					for ( int j = 0; j < frame.Length; j++ )
						frame[j] = ToTransform( poses[palette.OriginalIndices[j]], reflected );
					animation.AddFrame( frame.AsSpan() );
				}
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or EndOfStreamException or NotSupportedException )
			{
				warn( $"Unable to add Dawn animation '{entry.Name}': {ex.Message}" );
			}
		}
		if ( camera is { Count: 3 } )
			AddCameraSweep( builder, rig, palette, camera["tracking4"], camera["tracking5"], camera["tracking6"], reflected );
	}

	private static void AddCameraSweep( ModelBuilder builder, DawnBoneRig rig, DawnBonePalette palette, DawnAnimationRig.Pose[] left,
		DawnAnimationRig.Pose[] neutral, DawnAnimationRig.Pose[] right, bool reflected )
	{
		int yawJoint = Array.FindIndex( rig.Bones, bone => bone.Name == "yaw_joint" );
		if ( yawJoint < 0 || Array.IndexOf( palette.OriginalIndices, yawJoint ) < 0 )
			return;

		// Dawn's tracking clips are poses for the camera graph. Interpolate the original yaw poses
		// over a forward-facing sweep and keep the authored mount and pitch at their neutral pose.
		var center = neutral[yawJoint].Rotation;
		float yawA = RelativeYaw( left[yawJoint].Rotation, center );
		float yawB = RelativeYaw( right[yawJoint].Rotation, center );
		float min = MathF.Max( -MathF.PI / 2f, MathF.Min( yawA, yawB ) );
		float max = MathF.Min( MathF.PI / 2f, MathF.Max( yawA, yawB ) );
		if ( min >= 0f || max <= 0f )
			return;

		const int rate = 30;
		const int frames = 8 * rate;
		var animation = builder.AddAnimation( DawnSecurityCamera.Sweep, rate ).WithLooping( true );
		var transforms = new Transform[palette.OriginalIndices.Length];
		for ( int i = 0; i <= frames; ++i )
		{
			float phase = MathF.Sin( (i % frames) * MathF.Tau / frames );
			float angle = phase >= 0f ? phase * max : -phase * min;
			var rotation = Numerics.Quaternion.Normalize( center * Numerics.Quaternion.CreateFromAxisAngle( Numerics.Vector3.UnitZ, angle ) );
			for ( int j = 0; j < transforms.Length; ++j )
			{
				int joint = palette.OriginalIndices[j];
				var pose = joint == yawJoint ? neutral[joint] with { Rotation = rotation } : neutral[joint];
				transforms[j] = ToTransform( pose, reflected );
			}
			animation.AddFrame( transforms.AsSpan() );
		}

		static float RelativeYaw( Numerics.Quaternion pose, Numerics.Quaternion bind )
		{
			var q = Numerics.Quaternion.Inverse( bind ) * pose;
			return MathF.Atan2( 2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.Y * q.Y + q.Z * q.Z) );
		}
	}

	private static Transform ToTransform( DawnAnimationRig.Pose pose, bool reflected ) =>
		DawnAnimationSkeletonLoader.ToTransform( reflected ? pose.ReflectY() : pose );
}
