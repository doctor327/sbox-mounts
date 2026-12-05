
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace DawnEngine;

internal sealed class DawnGameData
{
	public const string Runtime = "runtime";
	public const string DlcRuntime = "DLC/runtime";
	public const string BaseArchive = "runtime/Game.layer.0.all.archive";
	public const string BaseArchiveSet = "runtime/Game.all";

	private readonly Func<string, Stream> _openRead;
	private readonly Dictionary<string, Lazy<DawnArchiveSet>> _archives = new( StringComparer.OrdinalIgnoreCase );

	private readonly record struct AssetLocation( string Key, DawnArchiveSet Archive, DawnHeaderLibrary.Library Library, DawnHeaderLibrary.Resource Resource );

	public IEnumerable<string> ArchiveSets => _archives.Keys;

	public DawnGameData( Func<string, Stream> openRead, IEnumerable<string> archivePaths )
	{
		_openRead = openRead;
		var groups = new Dictionary<string, SortedList<int, string>>( StringComparer.OrdinalIgnoreCase );
		foreach ( var path in archivePaths )
		{
			var parts = Path.GetFileName( path ).Split( '.' );
			if ( parts.Length != 5 || !parts[1].Equals( "layer", StringComparison.OrdinalIgnoreCase )
				|| !parts[4].Equals( "archive", StringComparison.OrdinalIgnoreCase )
				|| !int.TryParse( parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var layer ) )
				continue;

			var directory = Path.GetDirectoryName( path )?.Replace( '\\', '/' );
			var key = $"{directory}/{parts[0]}.{parts[3]}";
			if ( !groups.TryGetValue( key, out var group ) )
			{
				group = new();
				groups.Add( key, group );
			}

			group.Add( layer, path );
		}

		foreach ( var (key, group) in groups )
		{
			var layers = group.Values.ToArray();
			_archives.Add( key, new( () => new( openRead, layers ) ) );
		}
	}

	public DawnArchiveSet GetArchives( string key ) => _archives[key].Value;

	public DawnHeaderLibrary OpenHeaderLibrary( string path ) => new( _openRead( path ) );

	public IEnumerable<DawnAssetCatalog.Entry> FindAssets( string directory, IEnumerable<string> headers )
	{
		var libraries = new Dictionary<string, (string Key, DawnArchiveSet Archive)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var key in ArchiveSets.Order( StringComparer.OrdinalIgnoreCase ) )
		{
			if ( !key.StartsWith( directory + "/", StringComparison.OrdinalIgnoreCase ) || !key.EndsWith( ".all", StringComparison.OrdinalIgnoreCase ) )
				continue;

			var set = GetArchives( key );
			foreach ( var entry in set.Names )
				libraries.TryAdd( entry, (key, set) );
		}

		foreach ( var headerPath in headers.Order( StringComparer.OrdinalIgnoreCase ) )
		{
			using var header = OpenHeaderLibrary( headerPath );
			var pending = new Dictionary<(uint LibraryKey, int Index), AssetLocation>();
			foreach ( var library in header.Libraries )
			{
				if ( !libraries.Remove( library.ArchiveName, out var source ) )
					continue;

				foreach ( var resource in header.ReadResources( library ) )
				{
					if ( resource.Size > 0 && resource.Type is DawnTexture.ResourceType or DawnAssetCatalog.MaterialInstance
						or DawnAssetCatalog.MaterialBlueprint or DawnAssetCatalog.MaterialTemplate or DawnAssetCatalog.MaterialClass
						or DawnAssetCatalog.RenderPrimitive or DawnAssetCatalog.BoneRig
						or DawnAssetCatalog.AnimationClip or DawnAssetCatalog.AnimationRig or DawnMapTemplate.Type or DawnMapTemplate.BlueprintType
						or DawnMapTemplate.AspectType or DawnCollisionMesh.Type or DawnSoundBank.ArchiveType
						or DawnMapLight.ClassType or DawnSecurityHubData.TextListType or DawnCharacterKit.Type or DawnIrradianceGrid.ResourceType )
					{
						pending.Add( (library.RuntimeKey, resource.Index), new( source.Key, source.Archive, library, resource ) );
					}
				}
			}

			if ( pending.Count == 0 )
				continue;

			foreach ( var name in header.ReadNames( ( key, index ) => pending.ContainsKey( (key, index) ) ) )
			{
				var key = (name.LibraryKey, name.Index);
				if ( pending.Remove( key, out var asset ) && (asset.Resource.Type != DawnMapLight.ClassType || name.Id == DawnMapLight.ClassId)
					&& (asset.Resource.Type != DawnSecurityHubData.TextListType || name.Id == DawnSecurityHubData.LondonPasswords)
					&& (asset.Resource.Type != DawnCharacterKit.Type || DawnLondonGuardData.IsSupportedKit( name.Id )) )
					yield return new( asset.Key, headerPath, asset.Archive, asset.Library, asset.Resource, name.Id, name.Name );
			}

			foreach ( var asset in pending.Values )
			{
				if ( asset.Resource.Type is not (DawnMapLight.ClassType or DawnSecurityHubData.TextListType or DawnCharacterKit.Type) )
					yield return new( asset.Key, headerPath, asset.Archive, asset.Library, asset.Resource, 0, string.Empty );
			}
		}
	}

	public ulong[] ReadReferences( DawnAssetCatalog.Entry entry )
	{
		using var stream = _openRead( entry.HeaderPath );
		return DawnHeaderLibrary.ReadReferences( stream, entry.Resource );
	}

	public DawnPrimitive.ModelData ReadModel( DawnAssetCatalog.Entry entry, DawnAssetCatalog catalog, ulong[] references,
		out DawnAssetCatalog.Entry boneRigEntry, bool vistaLod = false, bool includePropLods = false )
	{
		DawnAssetCatalog.Entry rig = null;
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		var model = DawnPrimitive.Read( stream, ReadRig, vistaLod, includePropLods );
		boneRigEntry = rig;
		return model;

		DawnBoneRig ReadRig( int index )
		{
			rig = index >= 0 && index < references.Length ? catalog.Resolve( entry, references[index] ) : null;
			if ( rig?.Resource.Type != DawnAssetCatalog.BoneRig )
				throw new InvalidDataException( $"Missing Dawn bone rig reference {index} for '{entry.Name}'." );

			using var rigStream = DawnHeaderLibrary.OpenResource( rig.Archive, rig.Library, rig.Resource );
			return DawnBoneRig.Read( rigStream );
		}
	}

	public DawnMaterialInstance ReadMaterial( DawnAssetCatalog.Entry entry, DawnAssetCatalog catalog )
	{
		var references = ReadReferences( entry );
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		if ( entry.Resource.Type == DawnAssetCatalog.MaterialInstance )
			return ReadInstance( entry, stream, references );

		var linked = references.Select( id => catalog.Resolve( entry, id ) ).ToArray();
		var instance = linked.FirstOrDefault( item => item?.Resource.Type == DawnAssetCatalog.MaterialInstance );
		var blueprint = linked.FirstOrDefault( item => item?.Resource.Type == DawnAssetCatalog.MaterialBlueprint );
		if ( instance is null || blueprint is null )
			throw new InvalidDataException( $"Dawn material template '{entry.Name}' is missing its instance or blueprint." );

		using var instanceStream = DawnHeaderLibrary.OpenResource( instance.Archive, instance.Library, instance.Resource );
		var material = ReadInstance( instance, instanceStream, ReadReferences( instance ) );
		using var layout = DawnHeaderLibrary.OpenResource( blueprint.Archive, blueprint.Library, blueprint.Resource );
		DawnMaterialTemplate.Apply( material, layout, stream, references );
		return material;

		DawnMaterialInstance ReadInstance( DawnAssetCatalog.Entry source, Stream payload, ulong[] ids )
		{
			var parsed = DawnMaterialInstance.Read( payload, ids );
			if ( parsed.ShaderClass == "Standard" )
				foreach ( ulong id in ids )
					if ( catalog.Resolve( source, id ) is { Resource.Type: DawnAssetCatalog.MaterialClass } graph )
					{
						parsed.Graph = new( graph.Name );
						break;
					}
			return parsed;
		}
	}

	public DawnAssetCatalog.Entry FindAnimationRig( DawnAssetCatalog.Entry clip, DawnAssetCatalog catalog )
	{
		foreach ( var id in ReadReferences( clip ) )
		{
			if ( catalog.Resolve( clip, id ) is { Resource.Type: DawnAssetCatalog.AnimationRig } rig )
				return rig;
		}

		throw new InvalidDataException( $"Missing Dawn animation rig for '{clip.Name}'." );
	}
}
