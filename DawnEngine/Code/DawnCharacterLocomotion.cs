using System.IO;
using Sandbox.Animation;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnCharacterLocomotion( DawnGameData data, DawnAssetCatalog catalog,
	DawnAssetCatalog.Entry model, DawnAssetCatalog.Entry idle, DawnAssetCatalog.Entry walk ) : ResourceLoader<GameMount>
{
	internal const ulong ChikaneModelId = 0x003465B7BF4816A5;
	internal const ulong RelaxedIdle = 0x009289779A144294;
	internal const ulong RelaxedWalk = 0x00B7EA4C3BBCE165;
	private const string GraphPath = "characters/chikane/locomotion.ag";

	internal static void Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog )
	{
		if ( catalog.Find( ChikaneModelId ) is { Resource.Type: DawnAssetCatalog.RenderPrimitive } model
			&& catalog.Find( RelaxedIdle ) is { Resource.Type: DawnAssetCatalog.AnimationClip } idle
			&& catalog.Find( RelaxedWalk ) is { Resource.Type: DawnAssetCatalog.AnimationClip } walk )
			context.Add( ResourceType.AnimationGraph, GraphPath, new DawnCharacterLocomotion( data, catalog, model, idle, walk ) );
	}

	protected override object Load()
	{
		var primitive = data.ReadModel( model, catalog, data.ReadReferences( model ), out _ );
		return Build( Path, data, catalog, primitive, idle, walk );
	}

	internal static Graph Build( string path, DawnGameData data, DawnAssetCatalog catalog, DawnPrimitive.ModelData primitive,
		DawnAssetCatalog.Entry idle, DawnAssetCatalog.Entry walk, (DawnAssetCatalog.Entry Idle, DawnAssetCatalog.Entry Walk)? alert = null )
	{
		var rig = primitive.Rig ?? throw new InvalidDataException( "The Dawn character is missing its skinning rig." );
		var palette = DawnBonePalette.Create( primitive ) ?? throw new InvalidDataException( "The Dawn character exceeds the s&box skinning palette." );
		var skeletonBuilder = Skeleton.Builder;
		for ( int i = 0; i < palette.OriginalIndices.Length; i++ )
		{
			int original = palette.OriginalIndices[i];
			int parent = palette.OriginalParents[i];
			var (position, rotation) = DawnBonePalette.GetLocalBind( rig.Bones, original, parent );
			skeletonBuilder.AddBone( rig.Bones[original].Name, DawnAnimationSkeletonLoader.ToTransform( new( position, rotation ) ),
				parent >= 0 ? rig.Bones[parent].Name : null );
		}

		var skeleton = skeletonBuilder.Create( path + "/rig.skel" );
		var graph = new GraphBuilder().WithSkeleton( skeleton );
		var walking = graph.BoolParameter( "walking" );
		var alarmed = alert.HasValue ? graph.BoolParameter( "alarmed" ) : default;
		var settings = new GraphBuilder.ClipSettings { Looping = true, SampleRootMotion = false };
		var transition = new GraphBuilder.TransitionSettings { Duration = 0.2f };
		var relaxed = Movement( idle, walk, "" );
		if ( alert is not { } alertClips )
			return graph.Create( relaxed, path );

		var moods = graph.StateMachine();
		var relaxedState = moods.AddState( relaxed );
		var alarmedState = moods.AddState( Movement( alertClips.Idle, alertClips.Walk, "alert_" ) );
		moods.AddTransition( relaxedState, alarmedState, alarmed, transition );
		moods.AddTransition( alarmedState, relaxedState, graph.Not( alarmed ), transition );
		return graph.Create( moods, path );

		GraphBuilder.Node Movement( DawnAssetCatalog.Entry atRest, DawnAssetCatalog.Entry inMotion, string prefix )
		{
			var rigEntry = data.FindAnimationRig( atRest, catalog );
			var sourceRig = DawnAnimationSkeletonLoader.ReadRig( rigEntry );
			var idleClip = Bake( atRest, prefix + "idle", sourceRig );
			var walkRig = data.FindAnimationRig( inMotion, catalog );
			var walkClip = Bake( inMotion, prefix + "walk", walkRig.Id == rigEntry.Id ? sourceRig : DawnAnimationSkeletonLoader.ReadRig( walkRig ) );
			var machine = graph.StateMachine();
			var idleState = machine.AddState( graph.Clip( idleClip, settings ) );
			var walkingState = machine.AddState( graph.Clip( walkClip, settings ) );
			machine.AddTransition( idleState, walkingState, walking, transition );
			machine.AddTransition( walkingState, idleState, graph.Not( walking ), transition );
			return machine;
		}

		Clip Bake( DawnAssetCatalog.Entry entry, string name, DawnAnimationRig sourceRig )
		{
			using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
			var clip = DawnAnimationClip.Read( stream, sourceRig );
			var retarget = new DawnCharacterRetarget( sourceRig, rig, palette );
			var builder = Clip.Builder;
			builder.Skeleton = skeleton;
			builder.FrameRate = clip.Rate;
			var source = new DawnAnimationRig.Pose[sourceRig.Joints.Length];
			var target = new DawnAnimationRig.Pose[palette.OriginalIndices.Length];
			var frame = new Transform[target.Length];
			for ( int i = 0; i < clip.FrameCount; i++ )
			{
				clip.ReadFrame( i, sourceRig, source );
				retarget.Retarget( source, target );
				for ( int j = 0; j < target.Length; j++ )
					frame[j] = DawnAnimationSkeletonLoader.ToTransform( target[j] );
				builder.AddFrame( frame );
			}

			return builder.Create( $"{path}/{name}.anim" );
		}
	}
}
