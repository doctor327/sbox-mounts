
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

public sealed class GameMount : BaseGameMount
{
	private const long AppId = 337000;
	private static readonly HashSet<ulong> PragueSceneSoundBanks =
	[
		0x0019c169bc309ab7, 0x0023b3925e506d20, 0x003447b8661509b4,
		0x00423beda73c5a83, 0x004e874e927e0282, 0x00594d2b10277f57,
		0x005ffa5f036ec072, 0x00953bb54f1b4d34, 0x00a4f5630f7f48c6,
		0x00ac26a9830cd49e, 0x00afd3113c346c96, 0x00b4aa14be4cbc30,
		0x00b53f8b07e52c52
	];

	public override string Ident => "dxmd";
	public override string Title => "Deus Ex: Mankind Divided";
	public override long? SteamAppId => AppId;

	private BaseFileSystem _fileSystem;
	private readonly Dictionary<string, Lazy<DawnStaticDistrict>> _campaignLayouts = new( StringComparer.OrdinalIgnoreCase );
	private Dictionary<uint, string> _securityPasswords;
	internal DawnGameData Data { get; private set; }
	internal DawnAssetCatalog Catalog { get; private set; }
	internal DawnStaticDistrict GetCampaignLayout( string ident ) =>
		ident is not null && _campaignLayouts.TryGetValue( ident, out var layout ) ? layout.Value : null;
	internal string GetSecurityPassword( uint key ) => _securityPasswords?.GetValueOrDefault( key );

	protected override void Initialize( InitializeContext context )
	{
		Data = null;
		Catalog = null;
		_securityPasswords = null;
		_campaignLayouts.Clear();
		_fileSystem = context.GetFileSystem( AppId );
		IsInstalled = _fileSystem?.FileExists( DawnGameData.BaseArchive ) == true;
		IsMounted = false;
	}

	protected override Task Mount( MountContext context )
	{
		var fileSystem = _fileSystem;
		if ( fileSystem is null || !IsInstalled )
			return Task.CompletedTask;

		var data = new DawnGameData( path => fileSystem.OpenRead( path ), FindFiles( fileSystem, "*.archive" ) );
		data.GetArchives( DawnGameData.BaseArchiveSet );
		var assets = new List<DawnAssetCatalog.Entry>();
		foreach ( var directory in new[] { DawnGameData.Runtime, DawnGameData.DlcRuntime } )
		{
			if ( !fileSystem.DirectoryExists( directory ) )
				continue;

			var headers = FindFiles( fileSystem, directory, "*.pc_headerlib" );
			assets.AddRange( data.FindAssets( directory, headers ) );
		}

		var catalog = new DawnAssetCatalog();
		foreach ( var entry in assets )
			catalog.Add( entry );

		if ( catalog.Find( DawnSecurityHubData.LondonPasswords ) is { } passwords )
		{
			try
			{
				using var stream = DawnHeaderLibrary.OpenResource( passwords.Archive, passwords.Library, passwords.Resource );
				_securityPasswords = DawnSecurityHubData.ReadPasswords( stream );
			}
			catch ( Exception ex ) when ( ex is IOException or InvalidDataException )
			{
				Log.Warning( $"DXMD security passwords could not be indexed: {ex.Message}" );
			}
		}

		var registeredAnimations = new HashSet<ulong>();
		foreach ( var entry in assets )
		{
			if ( entry.Resource.Type == DawnTexture.ResourceType )
				context.Add( ResourceType.Texture, entry.MountPath, new DawnTextureLoader( entry ) );
			else if ( entry.Resource.Type is DawnAssetCatalog.MaterialInstance or DawnAssetCatalog.MaterialTemplate )
				context.Add( ResourceType.Material, entry.MountPath, new DawnMaterialLoader( data, catalog, entry ) );
			else if ( entry.Resource.Type == DawnAssetCatalog.RenderPrimitive )
				context.Add( ResourceType.Model, entry.MountPath, new DawnModelLoader( data, catalog, entry ) );
			else if ( entry.Resource.Type == DawnAssetCatalog.AnimationRig && entry.Id != 0 && registeredAnimations.Add( entry.Id ) )
				context.Add( ResourceType.AnimationSkeleton, entry.MountPath, new DawnAnimationSkeletonLoader( entry ) );
			else if ( entry.Resource.Type == DawnAssetCatalog.AnimationClip && entry.Id != 0 && registeredAnimations.Add( entry.Id ) )
				context.Add( ResourceType.AnimationClip, entry.MountPath, new DawnAnimationClipLoader( data, catalog, entry ) );
		}

		DawnCharacterLocomotion.Register( context, data, catalog );
		DawnLondonGuardAssets.Register( context, data, catalog );
		if ( DawnZenithModel.Register( context, data, catalog ) )
			DawnZenithPrefab.Register( context );
		DawnPavementCollisionLoader.Register( context, data, catalog, assets );
		foreach ( var map in DawnCampaignMap.Maps )
		{
			var layers = map.Layers.Select( catalog.Find ).ToArray();
			if ( layers.Any( layer => layer?.Resource.Type != DawnMapTemplate.Type ) )
				continue;
			_campaignLayouts[map.Ident] = new( () => DawnStaticDistrict.Read( data, catalog, layers, map.SpawnRow, map.SpawnModel, map ) );
			if ( map.AuthoredLighting )
				context.Add( ResourceType.Texture, DawnIrradianceVolumeLoader.ResourcePath( map.Ident ), new DawnIrradianceVolumeLoader( map.Ident ) );
			context.Add( ResourceType.Scene, map.ScenePath, new DawnCampaignSceneLoader( map ) );
		}
		RegisterSounds( fileSystem, context );
		RegisterArchiveSounds( context, assets );
		Data = data;
		Catalog = catalog;
		IsMounted = true;
		return Task.CompletedTask;
	}

	private void RegisterArchiveSounds( MountContext context, List<DawnAssetCatalog.Entry> assets )
	{
		// Initial cut: interactive/footstep banks relevant to the model and map previews.
		// Scanning all archived localization and streaming banks during Mount would stall the editor.
		var selected = assets.Where( e => e.Id != 0 && e.Resource.Type == DawnSoundBank.ArchiveType
			&& (e.Name.Contains( "/ladders/", System.StringComparison.OrdinalIgnoreCase )
				|| e.Name.Contains( "/hacking/", System.StringComparison.OrdinalIgnoreCase )
				|| e.Name.Contains( "/footsteps/", System.StringComparison.OrdinalIgnoreCase )
				|| e.Name.Contains( "/keypad", System.StringComparison.OrdinalIgnoreCase )) )
			.DistinctBy( e => e.Id ).OrderBy( e => e.Id ).Take( 128 )
			.Concat( assets.Where( e => e.Resource.Type == DawnSoundBank.ArchiveType
				&& (e.Id is DawnSecurityCamera.AlarmBank or DawnAlarmPanel.OpenBank or DawnAlarmPanel.CloseBank
					|| PragueSceneSoundBanks.Contains( e.Id ) || DawnZenithAudio.IsBank( e.Id )) ) )
			.DistinctBy( e => e.Id );
		foreach ( var entry in selected )
		{
			try
			{
				using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
				var bank = DawnSoundBank.ReadArchive( stream );
				var path = System.FormattableString.Invariant( $"archive/{entry.Id:x16}.pc_fsb" );
				for ( int i = 0; i < bank.Samples.Length; ++i )
				{
					var sample = bank.Samples[i];
					if ( DawnSoundLoader.CanLoad( bank.Codec, sample ) )
						context.Add( ResourceType.Sound, DawnSoundLoader.GetMountPath( path, i, sample.Name ),
							new DawnSoundLoader( () => DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource ),
								bank.Codec, sample ) );
				}
			}
			catch ( System.Exception ex ) when ( ex is IOException or InvalidDataException or System.NotSupportedException )
			{
				Log.Warning( $"Dawn archive audio {entry.Id:x16} was skipped: {ex.Message}" );
			}
		}
	}

	private void RegisterSounds( BaseFileSystem fileSystem, MountContext context )
	{
		int skippedSamples = 0;
		int skippedBanks = 0;
		foreach ( var pattern in new[] { "*.pc_fsb", "*.pc_fsbm" } )
		{
			foreach ( var bankPath in FindFiles( fileSystem, pattern ) )
			{
				DawnSoundBank.Bank bank;
				try
				{
					using var stream = fileSystem.OpenRead( bankPath );
					bank = DawnSoundBank.Read( stream );
				}
				catch ( System.Exception ex ) when ( ex is IOException or InvalidDataException or System.NotSupportedException )
				{
					++skippedBanks;
					continue;
				}

				for ( int i = 0; i < bank.Samples.Length; ++i )
				{
					var sample = bank.Samples[i];
					if ( !DawnSoundLoader.CanLoad( bank.Codec, sample ) )
					{
						++skippedSamples;
						continue;
					}

					var path = DawnSoundLoader.GetMountPath( bankPath, i, sample.Name );
					context.Add( ResourceType.Sound, path, new DawnSoundLoader( () => fileSystem.OpenRead( bankPath ), bank.Codec, sample ) );
				}
			}
		}

		if ( skippedSamples > 0 || skippedBanks > 0 )
			Log.Warning( $"DXMD audio skipped {skippedSamples} oversized or unsupported samples and {skippedBanks} unreadable banks." );
	}
	private static IEnumerable<string> FindFiles( BaseFileSystem fileSystem, string pattern )
	{
		foreach ( var directory in new[] { DawnGameData.Runtime, DawnGameData.DlcRuntime } )
		{
			if ( !fileSystem.DirectoryExists( directory ) )
				continue;

			foreach ( var path in FindFiles( fileSystem, directory, pattern ) )
				yield return path;
		}
	}

	private static IEnumerable<string> FindFiles( BaseFileSystem fileSystem, string directory, string pattern )
	{
		foreach ( var path in fileSystem.FindFile( directory, pattern, false ) )
			yield return $"{directory}/{path}";
	}

	protected override void Shutdown()
	{
		Data = null;
		_securityPasswords = null;
		base.Shutdown();
	}
}

