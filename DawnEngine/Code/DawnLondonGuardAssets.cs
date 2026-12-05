using System;
using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

internal static class DawnLondonGuardAssets
{
	private const ulong TitanArmor = 0x00f556239dffe93f;
	private const ulong AlarmedIdle = 0x00e176217927d288;
	private const ulong AlarmedWalk = 0x002c7d36059b0ab2;

	internal static void Register( MountContext context, DawnGameData data, DawnAssetCatalog catalog )
	{
		if ( catalog.Find( DawnCharacterLocomotion.RelaxedIdle ) is not { Resource.Type: DawnAssetCatalog.AnimationClip } idle
			|| catalog.Find( DawnCharacterLocomotion.RelaxedWalk ) is not { Resource.Type: DawnAssetCatalog.AnimationClip } walk
			|| catalog.Find( AlarmedIdle ) is not { Resource.Type: DawnAssetCatalog.AnimationClip } alarmedIdle
			|| catalog.Find( AlarmedWalk ) is not { Resource.Type: DawnAssetCatalog.AnimationClip } alarmedWalk )
			return;

		foreach ( var actor in DawnLondonGuardData.Actors )
		{
			if ( catalog.Find( actor.Kit ) is not { Resource.Type: DawnCharacterKit.Type } kit )
				continue;
			// The wearable kit also references the overlay used by the Titan augmentation.
			var appearance = new Lazy<DawnCharacterKit.Appearance>( () => DawnCharacterKit.Read( data, catalog, kit, TitanArmor ) );
			context.Add( ResourceType.Model, actor.ModelPath, new KitModel( appearance ) );
			context.Add( ResourceType.AnimationGraph, actor.GraphPath, new KitMotion( appearance, data, catalog, idle, walk, alarmedIdle, alarmedWalk ) );
		}
	}

	private sealed class KitModel( Lazy<DawnCharacterKit.Appearance> appearance ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			var kit = appearance.Value;
			return DawnModelLoader.Build( Path, kit.Geometry, slot =>
				DawnModelLoader.LoadMaterial( Host.Ident, kit.Materials[slot] )
				?? throw new InvalidDataException( $"Unable to mount London guard material '{kit.Materials[slot].Name}'." ),
				( builder, _, bones ) => DawnHumanoidRagdoll.Add( builder, bones ) );
		}
	}

	private sealed class KitMotion( Lazy<DawnCharacterKit.Appearance> appearance, DawnGameData data, DawnAssetCatalog catalog,
		DawnAssetCatalog.Entry idle, DawnAssetCatalog.Entry walk, DawnAssetCatalog.Entry alarmedIdle, DawnAssetCatalog.Entry alarmedWalk ) : ResourceLoader<GameMount>
	{
		protected override object Load() => DawnCharacterLocomotion.Build( Path, data, catalog, appearance.Value.Geometry, idle, walk, (alarmedIdle, alarmedWalk) );
	}
}
