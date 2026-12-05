using System.IO;
using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnAnimationSkeletonLoader( DawnAssetCatalog.Entry entry ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var rig = ReadRig( entry );
		var builder = Skeleton.Builder;
		foreach ( var joint in rig.Joints )
		{
			var parent = joint.Parent < 0 ? null : rig.Joints[joint.Parent].Name;
			builder.AddBone( joint.Name, ToTransform( joint.Bind ), parent );
		}

		return builder.Create( Path );
	}

	internal static DawnAnimationRig ReadRig( DawnAssetCatalog.Entry entry )
	{
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		return DawnAnimationRig.Read( stream );
	}

	internal static Transform ToTransform( DawnAnimationRig.Pose pose )
	{
		var p = pose.Position;
		var q = pose.Rotation;
		return new Transform( new Vector3( p.X, p.Y, p.Z ) * DawnModelLoader.UnitsPerMeter, new Rotation( q.X, q.Y, q.Z, q.W ) );
	}
}

internal sealed class DawnAnimationClipLoader( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry entry ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var rigEntry = data.FindAnimationRig( entry, catalog );
		var skeleton = Skeleton.Load( $"mount://{Host.Ident}/{rigEntry.MountPath}" );
		if ( !skeleton.IsValid() )
			throw new InvalidDataException( $"Unable to load Dawn animation skeleton '{rigEntry.Name}'." );

		var rig = DawnAnimationSkeletonLoader.ReadRig( rigEntry );
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		var clip = DawnAnimationClip.Read( stream, rig );
		var builder = Clip.Builder;
		builder.Skeleton = skeleton;
		builder.FrameRate = clip.Rate;
		var poses = new DawnAnimationRig.Pose[rig.Joints.Length];
		var frame = new Transform[poses.Length];
		for ( int i = 0; i < clip.FrameCount; i++ )
		{
			clip.ReadFrame( i, rig, poses );
			for ( int j = 0; j < poses.Length; j++ )
				frame[j] = DawnAnimationSkeletonLoader.ToTransform( poses[j] );
			builder.AddFrame( frame );
		}

		return builder.Create( Path );
	}
}
