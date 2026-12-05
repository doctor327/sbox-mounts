using System;
using System.Linq;
using Sandbox;

namespace DawnEngine;

[Library( "dxmd_zenith" )]
public sealed class DawnZenith : BaseCombatWeapon
{
	[Property] public GameObject DroppedModel { get; set; }

	private const int BurstLength = 3;
	private const float BurstInterval = 0.14f;
	[Sync] private int BurstRemaining { get; set; }
	[Sync] private TimeUntil NextBurstRound { get; set; }
	[Sync] private GameObject BurstHolder { get; set; }

	protected override void OnStart()
	{
		base.OnStart();
		AttackSound = DawnZenithAudio.Event( 0x0029da482d0b3f53, "pistol_semi_auto", 4, 0.8f );
		DryFireSound = DawnZenithAudio.Event( 0x00f990a8b8fa1e8a, "zpistol_dry_fire", 1, 0.65f );
	}

	public override bool CanPrimaryAttack() => BurstRemaining == 0 && base.CanPrimaryAttack();
	public override bool HasSecondaryAmmo() => HasPrimaryAmmo();
	public override bool CanSecondaryAttack() => NextSecondaryFire <= 0 && CanPrimaryAttack();
	public override bool CanReload() => BurstRemaining == 0 && base.CanReload();

	public override void SecondaryAttack()
	{
		BurstHolder = Holder?.GameObject;
		BurstRemaining = Math.Min( Clip1, BurstLength ) - 1;
		NextBurstRound = BurstInterval;
		base.PrimaryAttack();
		SetNextFire( SecondaryDelay );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( DroppedModel.IsValid() )
			DroppedModel.Enabled = !IsHeld;

		if ( IsProxy || BurstRemaining <= 0 || NextBurstRound > 0 )
			return;

		if ( Holder?.GameObject != BurstHolder || IsReloading || !HasPrimaryAmmo() || (BurstHolder.IsValid() && !IsActive) )
		{
			BurstRemaining = 0;
			return;
		}

		BurstRemaining--;
		NextBurstRound = BurstInterval;
		base.PrimaryAttack();
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		if ( WeaponModel is DawnZenithPresentation model )
			model.IsMagazineEmpty = Clip1 == 0;
		base.OnShootEffects( shot );
		if ( (shot.Hit || shot.HitPosition != default) && WeaponModel is DawnZenithPresentation presentation )
			presentation.DrawTracer( shot.HitPosition );
	}

	protected override void OnReloadStarted()
	{
		if ( WeaponModel is DawnZenithPresentation presentation )
			presentation.IsMagazineEmpty = Clip1 == 0;
		base.OnReloadStarted();
	}

	protected override void OnHolstered()
	{
		BurstRemaining = 0;
		base.OnHolstered();
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		base.PlaceViewModel( camera, view );
		if ( !ViewModel.IsValid() )
			return;

		if ( ViewModel.GetComponent<DawnZenithPresentation>() is not { CameraRelative: true } )
			ViewModel.WorldPosition += ViewModel.WorldRotation * new Vector3( 17f, -5.5f, -4f );
		ViewModel.WorldRotation *= Rotation.FromYaw( 90 );
	}
}

internal static class DawnZenithAudio
{
	public static bool IsBank( ulong id ) => id is 0x0029da482d0b3f53 or 0x00f990a8b8fa1e8a or 0x00f367365c6dc4f8
		or 0x003ed97acec17e0c or 0x00651f82e5b0dfdf or 0x003ca8dd5bc254e8;

	public static SoundEvent Event( ulong bank, string name, int variants, float volume, bool numbered = true )
	{
		var sounds = Enumerable.Range( 0, variants ).Select( i =>
		{
			var sample = numbered ? $"{name}_{i + 1:D2}" : name;
			return SoundFile.Load( FormattableString.Invariant( $"mount://dxmd/sounds/archive/{bank:x16}/{i:D4}-{sample}.vsnd" ) );
		} ).Where( sample => sample.IsValid() ).ToArray();
		foreach ( var sound in sounds )
			sound.Preload();
		return sounds.Length == 0 ? null : new SoundEvent { Sounds = [.. sounds], Volume = volume };
	}
}
