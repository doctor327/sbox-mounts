using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnAssetCatalog
{
	internal const uint MaterialInstance = 0x4954414D; // MATI
	internal const uint MaterialTemplate = 0x5454414D; // MATT
	internal const uint MaterialBlueprint = 0x4254414D; // MATB
	internal const uint MaterialClass = 0x4354414D; // MATC
	internal const uint RenderPrimitive = 0x4D495250; // PRIM
	internal const uint BoneRig = 0x47524F42; // BORG
	internal const uint AnimationClip = 0x59545241; // ARTY
	internal const uint AnimationRig = 0x59545252; // RRTY
	internal const int MaterialVariantLength = 24;

	internal sealed record MaterialBinding( Entry Entry, string Variant )
	{
		public ulong Id => Entry.Id;
	}

	internal sealed record Entry( string ArchiveKey, string HeaderPath, DawnArchiveSet Archive, DawnHeaderLibrary.Library Library,
		DawnHeaderLibrary.Resource Resource, ulong Id, string Name )
	{
		public string MountPath
		{
			get
			{
				if ( Resource.Type == AnimationClip )
					return FormattableString.Invariant( $"animations/{Id:x16}.anim" );
				if ( Resource.Type == AnimationRig )
					return FormattableString.Invariant( $"animationrigs/{Id:x16}.skel" );

				var (directory, extension) = Resource.Type switch
				{
					DawnTexture.ResourceType => ("textures", "vtex"),
					RenderPrimitive => ("models", "vmdl"),
					_ => ("materials", "vmat")
				};
				var group = Path.GetFileNameWithoutExtension( Library.ArchiveName ).ToLowerInvariant();
				return FormattableString.Invariant( $"{directory}/{ArchiveKey.ToLowerInvariant()}/{group}/{Resource.Index:D5}.{extension}" );
			}
		}
	}

	private readonly Dictionary<(string HeaderPath, ulong Id), Entry> _local = new();
	private readonly Dictionary<ulong, Entry> _global = new();
	private readonly Dictionary<string, List<Entry>> _objectClips = new( StringComparer.OrdinalIgnoreCase );
	private readonly Dictionary<string, Entry> _collisions = new( StringComparer.OrdinalIgnoreCase );
	private readonly Dictionary<string, Entry> _sceneOverlays = new( StringComparer.OrdinalIgnoreCase );
	private readonly ConcurrentDictionary<(ulong Material, string Variant), IReadOnlyDictionary<string, Numerics.Vector4>> _materialVariants = new();

	internal MaterialBinding BindMaterial( Entry entry, IReadOnlyDictionary<string, Numerics.Vector4> parameters )
	{
		if ( parameters is null || parameters.Count == 0 )
			return new( entry, null );
		using var bytes = new MemoryStream();
		using var writer = new BinaryWriter( bytes );
		foreach ( var (name, value) in parameters.OrderBy( pair => pair.Key, StringComparer.Ordinal ) )
		{
			writer.Write( name );
			writer.Write( value.X );
			writer.Write( value.Y );
			writer.Write( value.Z );
			writer.Write( value.W );
		}
		// Identical settings in different factory rows share the same material and model.
		var variant = Convert.ToHexStringLower( SHA256.HashData( bytes.GetBuffer().AsSpan( 0, (int)bytes.Length ) ) )[..MaterialVariantLength];
		_materialVariants.TryAdd( (entry.Id, variant), parameters );
		return new( entry, variant );
	}

	internal IReadOnlyDictionary<string, Numerics.Vector4> FindMaterialVariant( ulong id, string variant ) =>
		_materialVariants.GetValueOrDefault( (id, variant) );

	public void Add( Entry entry )
	{
		if ( entry.Id == 0 )
			return;

		if ( entry.Resource.Type == DawnCollisionMesh.Type && !_collisions.TryAdd( entry.Name, entry )
			&& _collisions[entry.Name]?.Id != entry.Id )
			_collisions[entry.Name] = null;
		if ( entry.Resource.Type == DawnMapTemplate.Type && entry.Name.EndsWith( ".overlay].pc_entitytemplate", StringComparison.OrdinalIgnoreCase ) )
			_sceneOverlays.TryAdd( entry.Name[..entry.Name.IndexOf( ']' )], entry );

		_local.TryAdd( (entry.HeaderPath, entry.Id), entry );
		if ( !_global.TryAdd( entry.Id, entry ) || entry.Resource.Type != AnimationClip
			|| !entry.Name.StartsWith( "[assembly:/objects/", StringComparison.OrdinalIgnoreCase ) )
			return;

		int extension = entry.Name.IndexOf( ".fbx?/", StringComparison.OrdinalIgnoreCase );
		if ( extension < 0 )
			return;
		var key = entry.Name[..extension];
		if ( !_objectClips.TryGetValue( key, out var clips ) )
		{
			clips = new();
			_objectClips.Add( key, clips );
		}

		clips.Add( entry );
	}

	public Entry Resolve( Entry source, ulong id )
	{
		return _local.GetValueOrDefault( (source.HeaderPath, id) ) ?? _global.GetValueOrDefault( id );
	}

	public IReadOnlyList<Entry> FindObjectClips( Entry rig )
	{
		int extension = rig.Name.IndexOf( ".wl2?/", StringComparison.OrdinalIgnoreCase );
		return extension >= 0 && _objectClips.TryGetValue( rig.Name[..extension], out var clips ) ? clips : Array.Empty<Entry>();
	}

	public Entry Find( ulong id ) => _global.GetValueOrDefault( id );

	public Entry FindSceneOverlay( string reference )
	{
		int end = reference.IndexOf( ']' );
		return end > 0 ? _sceneOverlays.GetValueOrDefault( reference[..end] ) : null;
	}

	public Entry FindCollision( Entry visual, bool reflected, out bool reflectGeometry )
	{
		reflectGeometry = false;
		if ( !visual.Name.EndsWith( ".pc_prim", StringComparison.OrdinalIgnoreCase ) )
			return null;

		var name = visual.Name[..^8];
		if ( reflected && _collisions.GetValueOrDefault( name + "(swapy).pc_coll" ) is { } original )
			return original;

		reflectGeometry = reflected;
		return _collisions.GetValueOrDefault( name + ".pc_coll" );
	}
}
