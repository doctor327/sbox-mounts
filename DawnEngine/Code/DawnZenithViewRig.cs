using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;

namespace DawnEngine;

internal sealed class DawnZenithViewRig
{
	internal const ulong PlayerModelId = 0x00eaeac3fd774ab9;
	internal const ulong DrawClipId = 0x00233e7f75f15f54;

	private static readonly (int Section, string Material)[] ArmParts =
	[
		(4, "jensen_arm_mat"), (5, "jensen_arm_mat"), (7, "jensen_arm_mat"),
		(15, "jensen_hand_mat"), (16, "jensen_hand_mat"),
		(25, "jensen_remote_off_mat"), (33, "jensen_spinner_mat"), (47, "jensen_tesla_off_mat")
	];

	public DawnAssetCatalog.Entry PlayerModel { get; }
	public ulong[] PlayerReferences { get; }
	public DawnBoneRig CombinedRig { get; }
	public IReadOnlyList<DawnPrimitive.Section> Sections { get; }

	private readonly DawnGameData _data;
	private readonly DawnAssetCatalog _catalog;
	private readonly DawnBoneRig.Bone[] _playerBones;
	private readonly DawnBoneRig.Bone[] _weaponBones;
	private readonly DawnAssetCatalog.Entry _animationRigEntry;
	private readonly DawnAnimationRig _animationRig;
	private readonly Transform[] _sourceWorld;
	private readonly Transform[] _playerWorld;
	private readonly Transform[] _weaponWorld;
	private readonly Transform[] _playerLocalBind;
	private readonly DawnAnimationRig.Pose[] _playerFrame;
	private readonly int[] _playerToSource;
	private readonly ArmHelper[] _armHelpers;
	private readonly int _camera;
	private readonly int _weaponSocket;

	private readonly record struct ArmHelper( int Index, int Driver, Transform Local, int BendDriver, Transform BendLocal );

	public DawnZenithViewRig( DawnGameData data, DawnAssetCatalog catalog, DawnBoneRig weaponRig )
	{
		_data = data;
		_catalog = catalog;
		PlayerModel = catalog.Find( PlayerModelId );
		PlayerReferences = data.ReadReferences( PlayerModel );
		var model = data.ReadModel( PlayerModel, catalog, PlayerReferences, out _ );
		_playerBones = model.Rig?.Bones ?? throw new InvalidDataException( "Jensen's model is missing its Dawn skinning rig." );
		var playerNames = _playerBones.Select( ( bone, index ) => (bone.Name, index) )
			.ToDictionary( item => item.Name, item => item.index, StringComparer.OrdinalIgnoreCase );
		_weaponBones = weaponRig.Bones;
		if ( _playerBones.Length > ushort.MaxValue - _weaponBones.Length )
			throw new InvalidDataException( "The Zenith view rig exceeds the Dawn bone index range." );

		var bones = new DawnBoneRig.Bone[_weaponBones.Length + _playerBones.Length];
		_weaponBones.CopyTo( bones, 0 );
		for ( int i = 0; i < _playerBones.Length; i++ )
		{
			var bone = _playerBones[i];
			bones[_weaponBones.Length + i] = bone with
			{
				Name = i == 0 ? "jensen_ground" : bone.Name,
				Parent = bone.Parent < 0 ? -1 : _weaponBones.Length + bone.Parent
			};
		}
		CombinedRig = new DawnBoneRig( bones );

		int torso = RequireBone( "bip01_spine3" );
		int leftShoulder = RequireBone( "bip01_l_clavicle" );
		int rightShoulder = RequireBone( "bip01_r_clavicle" );
		var parts = new List<DawnPrimitive.Section>( ArmParts.Length );
		foreach ( var (index, materialName) in ArmParts )
		{
			if ( index >= model.Sections.Count )
				throw new InvalidDataException( "Jensen's original arm sections are missing." );
			var section = model.Sections[index];
			if ( (uint)section.MaterialIndex >= PlayerReferences.Length || section.Skinning is null )
				throw new InvalidDataException( $"Jensen's arm section {index} is missing its material or skin weights." );
			var material = catalog.Resolve( PlayerModel, PlayerReferences[section.MaterialIndex] );
			if ( material is null || !material.Name.EndsWith( $"/{materialName}.mi].pc_mi", StringComparison.OrdinalIgnoreCase ) )
				throw new InvalidDataException( $"Jensen's arm section {index} has an unexpected material." );

			var skinning = new DawnPrimitive.Skin[section.Skinning.Length];
			for ( int i = 0; i < skinning.Length; i++ )
			{
				// The isolated sleeves follow their own clavicles at the shoulder seams.
				int shoulder = section.Vertices[i].Position.X > 0 ? leftShoulder : rightShoulder;
				skinning[i] = RemapSkin( section.Skinning[i], torso, shoulder );
			}
			parts.Add( section with { Skinning = skinning } );
		}
		Sections = parts;

		_animationRigEntry = data.FindAnimationRig( catalog.Find( DrawClipId ), catalog );
		_animationRig = DawnAnimationSkeletonLoader.ReadRig( _animationRigEntry );
		var names = _animationRig.Joints.Select( ( joint, index ) => (joint.Name, index) )
			.ToDictionary( item => item.Name, item => item.index, StringComparer.OrdinalIgnoreCase );
		if ( !names.TryGetValue( "cam_export", out _camera ) || !names.TryGetValue( "Bone_R_HandAttach", out _weaponSocket ) )
			throw new InvalidDataException( "Jensen's view animation rig is missing its camera or weapon attachment." );
		_sourceWorld = new Transform[_animationRig.Joints.Length];
		_playerFrame = new DawnAnimationRig.Pose[_animationRig.Joints.Length];
		_playerWorld = new Transform[_playerBones.Length];
		_weaponWorld = new Transform[_weaponBones.Length];
		_playerToSource = new int[_playerBones.Length];
		_playerLocalBind = new Transform[_playerBones.Length];
		for ( int i = 0; i < _playerBones.Length; i++ )
		{
			var bone = _playerBones[i];
			_playerToSource[i] = names.GetValueOrDefault( bone.Name, -1 );
			_playerLocalBind[i] = DawnAnimationSkeletonLoader.ToTransform( new( bone.Position, bone.Rotation ) );
		}

		_armHelpers =
		[
			Helper( "bip01_luparmtwist", "bip01_l_upperarm" ),
			Helper( "bip01_ruparmtwist", "bip01_r_upperarm" ),
			Helper( "bip01_l_foretwist1", "bip01_l_hand" ),
			Helper( "bip01_r_foretwist1", "bip01_r_hand" ),
			Helper( "bone_l_elbow", "bip01_l_upperarm", "bip01_l_forearm" ),
			Helper( "bone_r_elbow", "bip01_r_upperarm", "bip01_r_forearm" )
		];

		ArmHelper Helper( string name, string driver, string bendDriver = null )
		{
			int index = RequireBone( name );
			int driverIndex = RequireBone( driver );
			int bendIndex = bendDriver is null ? -1 : RequireBone( bendDriver );
			var bind = ModelBind( index );
			return new( index, driverIndex, ModelBind( driverIndex ).ToLocal( bind ),
				bendIndex, bendIndex < 0 ? default : ModelBind( bendIndex ).ToLocal( bind ) );
		}

		Transform ModelBind( int i )
		{
			var (position, rotation) = DawnBonePalette.GetLocalBind( _playerBones, i, -1 );
			return DawnAnimationSkeletonLoader.ToTransform( new( position, rotation ) );
		}

		int RequireBone( string name ) => playerNames.TryGetValue( name, out int index ) ? index
			: throw new InvalidDataException( $"Jensen's model is missing the skinning bone '{name}'." );
	}

	private DawnPrimitive.Skin RemapSkin( DawnPrimitive.Skin skin, int torso, int shoulder )
	{
		return new( Remap( 0 ), Remap( 1 ), Remap( 2 ), Remap( 3 ), skin.Weights );

		ushort Remap( int i )
		{
			if ( skin.WeightAt( i ) == 0 )
				return 0;

			int bone = skin.BoneAt( i );
			return (ushort)(_weaponBones.Length + (bone == torso ? shoulder : bone));
		}
	}

	public DawnAnimationClip ReadClip( ulong id )
	{
		var entry = _catalog.Find( id );
		if ( _data.FindAnimationRig( entry, _catalog ).Id != _animationRigEntry.Id )
			throw new InvalidDataException( $"Jensen's Zenith sequence '{entry.Name}' uses a different rig." );
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		return DawnAnimationClip.Read( stream, _animationRig );
	}

	public void Sample( DawnAnimationClip clip, int sample, DawnAnimationRig.Pose[] weaponFrame, DawnBonePalette palette, Transform[] frame )
	{
		clip.ReadFrame( sample, _animationRig, _playerFrame );
		for ( int i = 0; i < _playerFrame.Length; i++ )
		{
			var local = DawnAnimationSkeletonLoader.ToTransform( _playerFrame[i] );
			int parent = _animationRig.Joints[i].Parent;
			_sourceWorld[i] = parent < 0 ? local : _sourceWorld[parent].ToWorld( local );
		}

		for ( int i = 0; i < _playerBones.Length; i++ )
		{
			int parent = _playerBones[i].Parent;
			int source = _playerToSource[i];
			if ( source >= 0 )
				_playerWorld[i] = _sourceWorld[source];
			else
				_playerWorld[i] = parent < 0 ? _playerLocalBind[i] : _playerWorld[parent].ToWorld( _playerLocalBind[i] );
		}

		// The authored view clips omit the skin rig's wrist, shoulder and elbow helpers.
		foreach ( var helper in _armHelpers )
		{
			var transform = _playerWorld[helper.Driver].ToWorld( helper.Local );
			if ( helper.BendDriver >= 0 )
			{
				var bend = _playerWorld[helper.BendDriver].ToWorld( helper.BendLocal );
				transform = new( Vector3.Lerp( transform.Position, bend.Position, 0.5f ), Rotation.Slerp( transform.Rotation, bend.Rotation, 0.5f ) );
			}
			_playerWorld[helper.Index] = transform;
		}

		var socket = _sourceWorld[_weaponSocket];
		for ( int i = 0; i < _weaponBones.Length; i++ )
		{
			int parent = _weaponBones[i].Parent;
			var local = DawnAnimationSkeletonLoader.ToTransform( weaponFrame[i] );
			_weaponWorld[i] = (parent < 0 ? socket : _weaponWorld[parent]).ToWorld( local );
		}

		// Only roots are expressed in camera space. The other samples stay relative to their retained parent.
		var camera = _sourceWorld[_camera];
		for ( int i = 0; i < frame.Length; i++ )
		{
			int parent = palette.OriginalParents[i];
			frame[i] = (parent < 0 ? camera : World( parent )).ToLocal( World( palette.OriginalIndices[i] ) );
		}
	}

	private Transform World( int bone ) => bone < _weaponBones.Length ? _weaponWorld[bone] : _playerWorld[bone - _weaponBones.Length];
}
