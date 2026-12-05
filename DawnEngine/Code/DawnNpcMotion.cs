using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Navigation;

namespace DawnEngine;

internal sealed class DawnNpcMotion( GameObject actor )
{
	public const float Height = 72f;
	public const float Radius = 12f;
	public const float StepHeight = 12f;
	private const float MinGroundNormal = 0.707107f;
	private const float ArrivalDistance = 1.5f;
	private const float FloorClearance = 0.1f;
	private const float PathRetryInterval = 0.75f;
	private float _fallSpeed;
	private float _pathRetry;
	private float _blockedTime;
	private Vector3? _goal;
	private IReadOnlyList<NavMeshPathPoint> _corners;
	private int _corner;

	// Both mounted humanoids face -Y in model space.
	internal static Rotation Face( Vector3 direction ) => Rotation.LookAt( direction, Vector3.Up ) * Rotation.FromYaw( 90 );

	internal static SceneTrace CapsuleTrace( Scene scene ) => scene.Trace.Capsule( new Capsule(
		Vector3.Up * (Radius + FloorClearance), Vector3.Up * (Height - Radius + FloorClearance), Radius ) ).WithoutTags( "trigger" );

	internal static bool Walkable( SceneTraceResult contact ) => contact.Hit && !contact.StartedSolid && contact.Normal.z >= MinGroundNormal;

	internal void ClearPath()
	{
		_corners = null;
		_pathRetry = 0;
		_blockedTime = 0;
	}

	public (Vector3 Travel, bool Arrived, bool Unreachable) Advance( float dt, Vector3? goal, float speed )
	{
		if ( _goal != goal )
		{
			_goal = goal;
			ClearPath();
		}

		var start = actor.WorldPosition;
		var trace = CapsuleTrace( actor.Scene ).IgnoreGameObjectHierarchy( actor );
		var ground = trace.FromTo( start, start + Vector3.Down * 4f ).Run();
		if ( ground.StartedSolid )
		{
			// A thin floor piece can stream in after the actor has reached the surface underneath it.
			var surface = trace.FromTo( start + Vector3.Up * StepHeight, start + Vector3.Down * 4f ).Run();
			if ( Walkable( surface ) && surface.EndPosition.z > start.z )
			{
				ground = surface;
				start = surface.EndPosition + Vector3.Up * FloorClearance;
			}
		}
		bool grounded = Walkable( ground );
		var (planar, arrived, unreachable) = grounded && goal is { } destination ? Steer( start, destination, speed, dt ) : (Vector3.Zero, false, false);
		var velocity = planar / dt;
		if ( grounded )
		{
			_fallSpeed = 0;
			start = ground.EndPosition + Vector3.Up * FloorClearance;
			velocity.z = -ground.Normal.Dot( velocity ) / ground.Normal.z;
		}
		else
		{
			_fallSpeed += MathF.Max( 0f, -actor.Scene.PhysicsWorld.Gravity.z ) * dt;
			velocity.z = -_fallSpeed;
		}

		var mover = new CharacterControllerHelper( trace, start, velocity ) { MaxStandableAngle = 45f };
		if ( grounded && planar.LengthSquared > 0 )
			mover.TryMoveWithStep( dt, StepHeight );
		else
			mover.TryMove( dt );

		if ( grounded && planar.LengthSquared > 0 )
		{
			var after = trace.FromTo( mover.Position, mover.Position + Vector3.Down * StepHeight ).Run();
			if ( Walkable( after ) )
				mover.Position = after.EndPosition + Vector3.Up * FloorClearance;
		}
		actor.WorldPosition = mover.Position;
		var travel = (mover.Position - start).WithZ( 0 );
		if ( planar.LengthSquared > 0 && travel.Dot( planar.Normal ) < planar.Length * 0.25f )
		{
			_blockedTime += dt;
			if ( _blockedTime >= 0.4f )
				RetryPath();
		}
		else
			_blockedTime = 0;

		return (grounded ? travel : Vector3.Zero, arrived, unreachable);
	}

	private (Vector3 Planar, bool Arrived, bool Unreachable) Steer( Vector3 start, Vector3 goal, float speed, float dt )
	{
		if ( _corners is null )
		{
			_pathRetry -= dt;
			var nav = actor.Scene.NavMesh;
			if ( _pathRetry > 0 || !nav.IsEnabled || nav.IsGenerating )
				return default;

			var path = nav.CalculatePath( new() { Start = start, Target = goal } );
			if ( path.Status != NavMeshPathStatus.Complete || path.Points.Count == 0
				|| (path.Points[^1].Position - goal).WithZ( 0 ).Length > Radius
				|| MathF.Abs( path.Points[^1].Position.z - goal.z ) > StepHeight )
			{
				RetryPath();
				return (Vector3.Zero, false, true);
			}
			_corners = path.Points;
			_corner = 0;
		}

		while ( _corner < _corners.Count )
		{
			var offset = _corners[_corner].Position - start;
			var planar = offset.WithZ( 0 );
			if ( planar.Length > ArrivalDistance )
				return (planar.Normal * MathF.Min( planar.Length, speed * dt ), false, false);
			if ( MathF.Abs( offset.z ) > StepHeight )
			{
				RetryPath();
				return default;
			}
			_corner++;
		}

		return (Vector3.Zero, true, false);
	}

	private void RetryPath()
	{
		_corners = null;
		_pathRetry = PathRetryInterval;
		_blockedTime = 0;
	}
}
