using System.Collections.Generic;
using Sandbox;

namespace DawnEngine;

[Hide]
public sealed class DawnSecurityCameraController : Component
{
	[Property] public string AlarmGroup { get; set; }

	internal const float SightRange = 20f * DawnModelLoader.UnitsPerMeter;
	internal const float FieldOfView = 70f;
	private const float SightConeCosine = 0.819152f; // 35 degrees from the optical axis.
	private const float ConfirmSeconds = 1.1f;
	private SkinnedModelRenderer _renderer;
	private PlayerController _contact;
	private float _contactSince;
	private bool _disabled;

	internal void Detect( IReadOnlyList<PlayerController> players, DawnDistrictStreamer district )
	{
		if ( !Active )
			return;
		_renderer ??= GetComponent<SkinnedModelRenderer>();
		if ( !_renderer.IsValid() )
			return;

		bool disabled = district.IsCameraDisabled( GameObject.Name );
		if ( disabled != _disabled )
		{
			_renderer.PlaybackRate = disabled ? 0f : 1f;
			_contact = null;
			_disabled = disabled;
		}
		if ( disabled || !TryGetLens( out var lens, out var axis ) )
			return;

		var visible = FindContact();
		if ( visible != _contact )
		{
			_contact = visible;
			_contactSince = Time.Now;
			_renderer.PlaybackRate = visible is null ? 1f : 0f;
		}
		if ( visible is not null && Time.Now - _contactSince >= ConfirmSeconds )
			district.RaiseSecurityAlarm( AlarmGroup ?? GameObject.Name, lens );

		PlayerController FindContact()
		{
			if ( Sees( _contact ) )
				return _contact;
			foreach ( var player in players )
				if ( player != _contact && Sees( player ) )
					return player;
			return null;
		}

		bool Sees( PlayerController player )
		{
			if ( !player.IsValid() )
				return false;

			var eye = player.EyeTransform.Position;
			var direction = eye - lens;
			float distanceSquared = direction.LengthSquared;
			if ( distanceSquared > SightRange * SightRange || Vector3.Dot( direction.Normal, axis ) < SightConeCosine
				|| !district.IsSightReady( lens, eye ) )
				return false;

			var sight = Scene.Trace.Ray( lens, eye )
				.IgnoreGameObjectHierarchy( GameObject )
				.IgnoreGameObjectHierarchy( player.GameObject )
				.Run();
			return !sight.Hit && !sight.StartedSolid;
		}
	}

	internal bool TryGetLens( out Vector3 position, out Vector3 direction )
	{
		position = default;
		direction = default;
		_renderer ??= GetComponent<SkinnedModelRenderer>();
		if ( !_renderer.IsValid() || !_renderer.TryGetBoneTransform( "pitch_joint", out var pivot )
			|| !_renderer.TryGetBoneTransform( "cone_joint_export", out var lens ) )
			return false;

		// The authored aperture and pitch joint give the optical axis, also on mirrored mounts.
		position = lens.Position;
		direction = (position - pivot.Position).Normal;
		return direction.LengthSquared > 0f;
	}
}
