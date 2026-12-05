using System;
using Sandbox;
using Sandbox.Npcs;

namespace DawnEngine;

/// <summary>Patrols between two waypoints using the original Chikane locomotion graph.</summary>
public sealed class DawnSidewalkPatrol : BaseNpc
{
	[Property] public Vector3 StartPoint { get; set; }
	[Property] public Vector3 EndPoint { get; set; }
	[Property] public float FootstepVolume { get; set; } = 0.22f;

	private const float WalkingSpeed = 0.85f * DawnModelLoader.UnitsPerMeter;
	private const float StepSpacing = 0.68f * DawnModelLoader.UnitsPerMeter;
	private static readonly string[] Footsteps =
	[
		"mount://dxmd/sounds/archive/0010ec8289e28b85/0002-fst_cb_pl_walk_concrete_03.vsnd",
		"mount://dxmd/sounds/archive/0010ec8289e28b85/0004-fst_cb_pl_walk_concrete_05.vsnd",
		"mount://dxmd/sounds/archive/0010ec8289e28b85/0006-fst_cb_pl_walk_concrete_07.vsnd",
		"mount://dxmd/sounds/archive/0010ec8289e28b85/0007-fst_cb_pl_walk_concrete_08.vsnd"
	];

	private float _stepDistance;
	private int _footstepIndex;
	private bool _forward = true;
	private float _wait = 1;
	private DawnNpcMotion _motion;
	private bool _lastWalking;
	[Sync] internal bool IsWalking { get; private set; }

	internal static SoundHandle PlayFootstep( string path, Vector3 position, float volume )
	{
		if ( SoundFile.Load( path ) is not { IsValid: true } sample )
			return null;

		var step = new SoundEvent
		{
			Volume = Math.Clamp( volume, 0, 1 ),
			Sounds = [sample],
			DistanceAttenuation = true,
			MinDistance = 30,
			Distance = 500
		};
		return Sound.Play( step, position );
	}

	protected override void OnUpdate()
	{
		if ( IsWalking != _lastWalking && Renderer.IsValid() )
		{
			Renderer.Animation.Parameters.Set( "walking", IsWalking );
			_lastWalking = IsWalking;
		}

		base.OnUpdate();
	}

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost && Health >= 1 )
			Advance( Time.Delta );
	}

	internal void Advance( float seconds )
	{
		if ( !float.IsFinite( seconds ) || seconds <= 0 )
			return;

		float dt = MathF.Min( seconds, 0.1f );
		_motion ??= new( GameObject );
		Vector3? goal = _wait > 0 ? null : _forward ? EndPoint : StartPoint;
		var (travel, arrived, _) = _motion.Advance( dt, goal, WalkingSpeed );
		if ( goal is null )
			_wait -= dt;
		if ( arrived )
		{
			_forward = !_forward;
			_wait = 1.25f;
		}
		IsWalking = travel.Length > 0.01f;
		if ( IsWalking )
		{
			WorldRotation = Rotation.Slerp( WorldRotation, DawnNpcMotion.Face( travel.Normal ), MathF.Min( 1f, 12f * dt ) );
			_stepDistance += travel.Length;
			if ( _stepDistance >= StepSpacing )
			{
				_stepDistance -= StepSpacing;
				int index = _footstepIndex;
				_footstepIndex = (_footstepIndex + 1) % Footsteps.Length;
				if ( FootstepVolume > 0 )
					PlayPatrolFootstep( index );
			}
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	private void PlayPatrolFootstep( int index ) => PlayFootstep( Footsteps[index], WorldPosition, FootstepVolume );
}
