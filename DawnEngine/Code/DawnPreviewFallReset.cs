using Sandbox;

namespace DawnEngine;

/// <summary>Returns the local test controller to the preview when it walks off the loaded area.</summary>
public sealed class DawnPreviewFallReset : Component
{
	[Property] public Vector3 SpawnPosition { get; set; }

	[Property] public Angles SpawnAngles { get; set; }

	protected override void OnStart()
	{
		if ( Components.Get<PlayerController>() is { } controller )
			controller.EyeAngles = SpawnAngles;
	}

	protected override void OnFixedUpdate()
	{
		if ( WorldPosition.z >= SpawnPosition.z - 192 )
			return;

		WorldPosition = SpawnPosition;
		if ( Components.Get<PlayerController>()?.Body is { IsValid: true } body )
		{
			body.Velocity = Vector3.Zero;
			body.AngularVelocity = Vector3.Zero;
		}
	}
}
