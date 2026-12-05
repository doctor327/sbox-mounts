
using System;
using System.Collections.Generic;
using System.IO;

namespace DawnEngine;

internal sealed class DawnArchiveSet
{
	private readonly Func<string, Stream> _openRead;
	private readonly Dictionary<string, DawnArchive.Entry> _entries = new( StringComparer.OrdinalIgnoreCase );

	public IEnumerable<string> Names => _entries.Keys;

	public DawnArchiveSet( Func<string, Stream> openRead, IReadOnlyList<string> layers )
	{
		_openRead = openRead;
		var locations = new Dictionary<string, DawnArchive.Location>( StringComparer.OrdinalIgnoreCase );
		foreach ( var path in layers )
		{
			using var stream = openRead( path );
			locations.Add( Path.GetFileName( path ), DawnArchive.ReadLocation( path, stream ) );
		}

		// The higher layer can reference both its own payload and blocks in the lower archive.
		foreach ( var path in layers )
		{
			using var stream = openRead( path );
			var archive = locations[Path.GetFileName( path )];
			foreach ( var (name, entry) in DawnArchive.ReadDirectory( stream, archive, locations ) )
				_entries[name] = entry;
		}
	}

	public Stream OpenRead( string name )
	{
		var entry = GetEntry( name );
		return new DawnArchiveStream( _openRead, entry, 0, entry.Length );
	}

	public Stream OpenRead( string name, long offset, long length )
	{
		var entry = GetEntry( name );
		if ( offset < 0 || length < 0 || offset > entry.Length || length > entry.Length - offset )
			throw new InvalidDataException( $"Read range extends beyond resource library '{name}'." );

		return new DawnArchiveStream( _openRead, entry, offset, length );
	}

	private DawnArchive.Entry GetEntry( string name )
	{
		if ( !_entries.TryGetValue( name, out var entry ) )
			throw new FileNotFoundException( $"Resource library '{name}' is missing from the archive set.", name );

		return entry;
	}
}
