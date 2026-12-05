using Sandbox;

namespace DawnEngine;

[Hide]
public sealed class DawnZenithPresentation : BaseWeaponModel
{
	[Property] public bool FirstPerson { get; set; }
	[Property] public bool CameraRelative { get; set; }

	internal bool IsMagazineEmpty { get; set; }
	private int _reloadEvent;
	private SoundEvent _magOut;
	private SoundEvent _magIn;
	private SoundEvent _slide;

	public override void OnDeploy()
	{
		MuzzleGameObject = Renderer?.GetAttachmentObject( "muzzle" );
		DeploySound = DawnZenithAudio.Event( 0x00f367365c6dc4f8, "pistol_draw", 1, 0.55f );
		base.OnDeploy();
		if ( FirstPerson )
			Play( CameraRelative ? "draw" : "idle", loop: !CameraRelative );
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		base.OnAttack( hitPoint, origin );
		_reloadEvent = 0;
		if ( FirstPerson )
			Play( "fire" );
		if ( Application.IsDedicatedServer || !FindMuzzle().IsValid() )
			return;

		var flash = new GameObject( false, "Zenith muzzle light" ) { NetworkMode = NetworkMode.Never };
		flash.WorldPosition = MuzzleGameObject.WorldPosition;
		var light = flash.AddComponent<PointLight>();
		light.LightColor = new Color( 1f, 0.58f, 0.25f ) * 2.5f;
		light.Radius = 70f;
		flash.AddComponent<TemporaryEffect>().DestroyAfterSeconds = 0.055f;
		flash.Enabled = true;
	}

	internal void DrawTracer( Vector3 hitPoint )
	{
		if ( Application.IsDedicatedServer || !FindMuzzle().IsValid() )
			return;

		var from = MuzzleGameObject.WorldPosition;
		if ( from.DistanceSquared( hitPoint ) < 4f )
			return;

		var tracer = new GameObject( false, "Zenith tracer" ) { NetworkMode = NetworkMode.Never, WorldPosition = from };
		var beam = tracer.AddComponent<BeamEffect>();
		beam.TargetPosition = hitPoint;
		beam.Material = Material.Load( "materials/default/line.vmat" );
		beam.BeamColor = new Color( 1f, 0.73f, 0.42f, 0.65f );
		beam.Scale = 0.32f;
		beam.Additive = true;
		beam.BeamLifetime = 0.04f;
		tracer.AddComponent<TemporaryEffect>().DestroyAfterSeconds = 0.05f;
		tracer.Enabled = true;
	}

	public override void OnDryFire()
	{
		IsMagazineEmpty = true;
		if ( FirstPerson )
			Play( "dryfire" );
	}

	public override void OnReloadStart()
	{
		if ( !FirstPerson )
			return;

		_magOut ??= DawnZenithAudio.Event( 0x00651f82e5b0dfdf, "pistol_reload_mag_out", 1, 0.65f, false );
		_magIn ??= DawnZenithAudio.Event( 0x003ed97acec17e0c, "pistol_reload_mag_in", 1, 0.65f, false );
		_slide ??= DawnZenithAudio.Event( 0x003ca8dd5bc254e8, "pistol_reload_slide", 1, 0.65f, false );
		_reloadEvent = 1;
		Play( IsMagazineEmpty ? "reload" : "reload_partial" );
	}

	public override void OnReloadFinish()
	{
		IsMagazineEmpty = false;
	}

	public override void OnReloadCancel()
	{
		_reloadEvent = 0;
		if ( FirstPerson )
			Play( IsMagazineEmpty ? "empty" : "idle", loop: true );
	}

	protected override void OnUpdate()
	{
		if ( !FirstPerson || !Renderer.IsValid() )
			return;

		float time = Renderer.Sequence.TimeNormalized;
		if ( _reloadEvent == 1 && time >= 0.16f )
		{
			PlayReloadSound( _magOut );
			_reloadEvent = 2;
		}
		if ( _reloadEvent == 2 && time >= 0.63f )
		{
			PlayReloadSound( _magIn );
			_reloadEvent = Renderer.Sequence.Name == "reload" ? 3 : 0;
		}
		if ( _reloadEvent == 3 && time >= 0.84f )
		{
			PlayReloadSound( _slide );
			_reloadEvent = 0;
		}

		if ( Renderer.Sequence.IsFinished )
		{
			_reloadEvent = 0;
			Play( IsMagazineEmpty ? "empty" : "idle", loop: true );
		}
	}

	private void Play( string name, bool loop = false )
	{
		if ( !Renderer.IsValid() )
			return;
		Renderer.Sequence.Name = name;
		Renderer.Sequence.Looping = loop;
		Renderer.Sequence.Time = 0;
	}

	private static void PlayReloadSound( SoundEvent sound )
	{
		if ( sound is not null )
			Sound.Play( sound );
	}

	private GameObject FindMuzzle()
	{
		if ( !MuzzleGameObject.IsValid() )
			MuzzleGameObject = Renderer?.GetAttachmentObject( "muzzle" );
		return MuzzleGameObject;
	}
}
