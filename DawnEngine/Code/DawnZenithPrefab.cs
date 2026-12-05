using System;
using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnZenithPrefab( DawnZenithPrefab.Kind kind ) : ResourceLoader<GameMount>
{
	internal enum Kind { Pickup, View, World }

	private const string Title = "Zenith 10mm";
	private const string PickupPath = "entities/weapons/zenith.prefab";
	private const string ViewPath = "entities/parts/zenith_vm.prefab";
	private const string WorldPath = "entities/parts/zenith_wm.prefab";
	private PrefabFile _prefab;

	internal static void Register( MountContext context )
	{
		context.Add( ResourceType.PrefabFile, ViewPath, new DawnZenithPrefab( Kind.View ) );
		context.Add( ResourceType.PrefabFile, WorldPath, new DawnZenithPrefab( Kind.World ) );
		context.Add( ResourceType.PrefabFile, PickupPath, new DawnZenithPrefab( Kind.Pickup ) );
	}

	protected override object Load()
	{
		string jensenPath = $"mount://{Host.Ident}/{DawnZenithModel.JensenViewPath}";
		bool withJensen = Host.GetByPath( jensenPath ) is not null;
		string modelPath = kind == Kind.View && withJensen ? jensenPath
			: $"mount://{Host.Ident}/{(kind == Kind.View ? DawnZenithModel.ViewPath : DawnZenithModel.WorldPath)}";
		if ( Model.Load( modelPath ) is not { IsValid: true, IsError: false } model )
			throw new InvalidDataException( $"Missing Zenith model '{modelPath}'." );

		var builder = new PrefabBuilder().WithName( Path );
		if ( kind == Kind.Pickup )
			builder.WithMetadata( "Title", Title ).WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( true, Title );
			root.Scene.Enabled = false;
			root.NetworkMode = kind == Kind.Pickup ? NetworkMode.Object : NetworkMode.Never;
			if ( kind == Kind.Pickup )
				BuildPickup( root, model, withJensen );
			else
				BuildHeld( root, model, withJensen );
		}

		return _prefab = builder.Create() ?? throw new InvalidOperationException( $"Unable to create '{Path}'." );
	}

	private void BuildPickup( GameObject root, Model model, bool withJensen )
	{
		var weapon = root.AddComponent<DawnZenith>();
		weapon.DisplayName = Title;
		weapon.HoldType = WeaponHolds.Pistol;
		weapon.ViewModelPrefab = GameObject.GetPrefab( $"mount://{Host.Ident}/{ViewPath}" );
		weapon.WorldModelPrefab = GameObject.GetPrefab( $"mount://{Host.Ident}/{WorldPath}" );
		weapon.UsesAmmo = true;
		weapon.UsesClips = true;
		weapon.ClipMaxSize = 10;
		weapon.PrimaryDelay = 0.22f;
		weapon.SecondaryDelay = 0.62f;
		weapon.ReloadTime = 2.33f;
		weapon.DeployTime = withJensen ? 20f / 30f : 0.2f;
		weapon.Ballistics = weapon.Ballistics with { Damage = 24, Pellets = 1, Range = 4096, SpreadBase = new( 1.2f, 1.2f ) };
		var collider = root.AddComponent<BoxCollider>();
		collider.Center = model.Bounds.Center;
		collider.Scale = model.Bounds.Size;
		root.AddComponent<Rigidbody>();
		var dropped = new GameObject( root, true, "Dropped Zenith" );
		dropped.AddComponent<ModelRenderer>().Model = model;
		weapon.DroppedModel = dropped;
	}

	private void BuildHeld( GameObject root, Model model, bool withJensen )
	{
		var presentation = root.AddComponent<DawnZenithPresentation>();
		presentation.FirstPerson = kind == Kind.View;
		presentation.CameraRelative = presentation.FirstPerson && withJensen;
		presentation.EjectBrass = null;
		presentation.MuzzleEffect = null;
		presentation.TracerEffect = null;
		var obj = new GameObject( root, true, "Zenith model" );
		var renderer = obj.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.CreateAttachments = true;
		renderer.UseAnimGraph = false;
		renderer.Sequence.Blending = true;
		if ( kind == Kind.View )
		{
			renderer.RenderOptions.Game = false;
			renderer.RenderOptions.Overlay = true;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			renderer.Sequence.Name = "idle";
			renderer.Sequence.Looping = true;
		}
		else
			obj.LocalRotation = Rotation.FromYaw( 90 );
		presentation.Renderer = renderer;
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		_prefab = null;
		base.Shutdown();
	}
}
