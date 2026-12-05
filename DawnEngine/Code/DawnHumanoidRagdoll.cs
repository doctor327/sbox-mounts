using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;

namespace DawnEngine;

internal static class DawnHumanoidRagdoll
{
	private readonly record struct Part( string Bone, int Parent, string Start, string End, float Radius, float Mass, float Swing, float Twist );

	private static readonly Part[] Parts =
	[
		new( "pelvis", -1, "l_thigh", "r_thigh", 6f, 15f, 0, 0 ),
		new( "spine2", 0, "spine1", "neck", 7.5f, 26f, 36f, 30f ),
		new( "head", 1, "neck", "head", 4.8f, 5f, 48f, 55f ),
		new( "l_upperarm", 1, "l_upperarm", "l_forearm", 3.5f, 3f, 115f, 65f ),
		new( "l_forearm", 3, "l_forearm", "l_hand", 2.8f, 2f, 125f, 30f ),
		new( "r_upperarm", 1, "r_upperarm", "r_forearm", 3.5f, 3f, 115f, 65f ),
		new( "r_forearm", 5, "r_forearm", "r_hand", 2.8f, 2f, 125f, 30f ),
		new( "l_thigh", 0, "l_thigh", "l_calf", 4.6f, 8f, 72f, 42f ),
		new( "l_calf", 7, "l_calf", "l_foot", 3.5f, 4f, 110f, 18f ),
		new( "l_foot", 8, "l_foot", "l_toe0", 2.8f, 1f, 50f, 25f ),
		new( "r_thigh", 0, "r_thigh", "r_calf", 4.6f, 8f, 72f, 42f ),
		new( "r_calf", 10, "r_calf", "r_foot", 3.5f, 4f, 110f, 18f ),
		new( "r_foot", 11, "r_foot", "r_toe0", 2.8f, 1f, 50f, 25f )
	];

	public static void Add( ModelBuilder builder, ModelBuilder.Bone[] bones )
	{
		var poses = new Dictionary<string, Transform>( StringComparer.OrdinalIgnoreCase );
		foreach ( var bone in bones )
			poses.Add( bone.Name, new Transform( bone.Position, bone.Rotation ) );

		var bind = new Transform[Parts.Length];
		for ( int i = 0; i < Parts.Length; i++ )
		{
			var part = Parts[i];
			string name = "bip01_" + part.Bone;
			var pose = bind[i] = GetPose( part.Bone );
			var start = pose.PointToLocal( GetPose( part.Start ).Position );
			var end = pose.PointToLocal( GetPose( part.End ).Position );
			var segment = end - start;
			float inset = MathF.Min( part.Radius * 0.65f, segment.Length * 0.45f );
			var axis = segment.Normal;
			builder.AddBody( part.Mass, boneName: name ).SetBindPose( pose ).SetDamping( 0.18f, 0.6f )
				.AddCapsule( new Capsule( start + axis * inset, end - axis * inset, part.Radius ) );

			if ( part.Parent < 0 )
				continue;

			// Express the same joint pivot in each body's frame. The capsule's axis defines twist.
			var frame = new Transform( Vector3.Zero, Rotation.LookAt( axis ) );
			var parentFrame = bind[part.Parent].ToLocal( pose.ToWorld( frame ) );
			builder.AddBallJoint( i, part.Parent, frame, parentFrame, collision: false )
				.WithSwingLimit( part.Swing ).WithTwistLimit( -part.Twist, part.Twist );
		}

		Transform GetPose( string suffix ) => poses.TryGetValue( "bip01_" + suffix, out var pose )
			? pose : throw new InvalidDataException( $"The Dawn humanoid ragdoll requires the '{suffix}' bone." );
	}
}
