using System;
using System.Collections.Generic;
using System.IO;
using Pose = DawnEngine.DawnAnimationRig.Pose;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnCharacterRetarget
{
	private readonly DawnAnimationRig.Joint[] _joints;
	private readonly DawnBoneRig.Bone[] _bones;
	private readonly DawnBonePalette _palette;
	private readonly int[] _sourceByTarget;
	private readonly Pose[] _sourceModelPose;
	private readonly Pose[] _targetModelPose;
	private readonly int _sourceGround;
	private readonly int _targetPelvis;
	private readonly Pose _sourceGroundBind;
	private readonly Numerics.Vector3 _sourcePelvisBindPosition;
	private readonly Numerics.Quaternion _modelAlignment;
	private readonly float _pelvisScale;

	public DawnCharacterRetarget( DawnAnimationRig source, DawnBoneRig target, DawnBonePalette palette )
	{
		_joints = source.Joints;
		_bones = target.Bones;
		_palette = palette;
		_sourceByTarget = new int[_bones.Length];
		_sourceModelPose = new Pose[_joints.Length];
		_targetModelPose = new Pose[_bones.Length];

		var sourceNames = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		var sourceBind = new Pose[_joints.Length];
		for ( int i = 0; i < _joints.Length; i++ )
		{
			var joint = _joints[i];
			sourceNames.Add( joint.Name, i );
			sourceBind[i] = Compose( ParentPose( sourceBind, joint.Parent ), joint.Bind );
		}

		var targetNames = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < _bones.Length; i++ )
		{
			var bone = _bones[i];
			targetNames.Add( bone.Name, i );
			_sourceByTarget[i] = sourceNames.GetValueOrDefault( bone.Name, -1 );
		}

		foreach ( var name in new[] { "Ground", "Bip01_Pelvis", "Bip01_Head", "Bip01_L_Hand", "Bip01_R_Hand",
			"Bip01_L_Thigh", "Bip01_R_Thigh", "Bip01_L_Calf", "Bip01_R_Calf", "Bip01_L_Foot", "Bip01_R_Foot" } )
		{
			if ( !sourceNames.ContainsKey( name ) || !targetNames.ContainsKey( name ) )
				throw new InvalidDataException( $"Dawn locomotion rig is missing '{name}'." );
		}

		_sourceGround = sourceNames["Ground"];
		int targetGround = targetNames["Ground"];
		_targetPelvis = targetNames["Bip01_Pelvis"];
		_sourceGroundBind = sourceBind[_sourceGround];
		_sourcePelvisBindPosition = sourceBind[_sourceByTarget[_targetPelvis]].Position;
		float sourceHeight = Numerics.Vector3.Distance( _sourcePelvisBindPosition, _sourceGroundBind.Position );
		if ( _joints[_sourceGround].Parent != -1 || _bones[targetGround].Parent != -1
			|| _bones[_targetPelvis].Parent != targetGround || sourceHeight < 0.01f )
			throw new InvalidDataException( "Unsupported Dawn locomotion root or pelvis hierarchy." );

		_modelAlignment = _bones[targetGround].Rotation * Numerics.Quaternion.Inverse( _sourceGroundBind.Rotation );
		_pelvisScale = _bones[_targetPelvis].Position.Length() / sourceHeight;
	}

	public void Retarget( ReadOnlySpan<Pose> sourcePose, Span<Pose> frame )
	{
		for ( int i = 0; i < _joints.Length; i++ )
		{
			// Strip trajectory on Ground before evaluating its descendants, including the source-only Bip01 carrier.
			_sourceModelPose[i] = i == _sourceGround ? _sourceGroundBind
				: Compose( ParentPose( _sourceModelPose, _joints[i].Parent ), sourcePose[i] );
		}

		for ( int i = 0; i < _bones.Length; i++ )
		{
			var bone = _bones[i];
			var parent = ParentPose( _targetModelPose, bone.Parent );
			var position = bone.Position;
			int source = _sourceByTarget[i];
			if ( i == _targetPelvis )
			{
				var offset = (_sourceModelPose[source].Position - _sourcePelvisBindPosition) * _pelvisScale;
				position += Numerics.Vector3.Transform( offset, Numerics.Quaternion.Inverse( parent.Rotation ) * _modelAlignment );
			}

			var rotation = parent.Rotation * bone.Rotation;
			if ( source >= 0 )
			{
				// These rigs share joint axes and use different reference poses. Carry the authored orientation across.
				rotation = _modelAlignment * _sourceModelPose[source].Rotation;
			}

			_targetModelPose[i] = new( parent.Position + Numerics.Vector3.Transform( position, parent.Rotation ), Numerics.Quaternion.Normalize( rotation ) );
		}

		for ( int i = 0; i < _palette.OriginalIndices.Length; i++ )
		{
			var pose = _targetModelPose[_palette.OriginalIndices[i]];
			var parent = ParentPose( _targetModelPose, _palette.OriginalParents[i] );
			var inverse = Numerics.Quaternion.Inverse( parent.Rotation );
			frame[i] = new( Numerics.Vector3.Transform( pose.Position - parent.Position, inverse ), Numerics.Quaternion.Normalize( inverse * pose.Rotation ) );
		}
	}

	private static Pose ParentPose( Pose[] poses, int parent ) => parent < 0 ? new( Numerics.Vector3.Zero, Numerics.Quaternion.Identity ) : poses[parent];

	private static Pose Compose( Pose parent, Pose local ) => new(
		parent.Position + Numerics.Vector3.Transform( local.Position, parent.Rotation ),
		Numerics.Quaternion.Normalize( parent.Rotation * local.Rotation ) );
}
