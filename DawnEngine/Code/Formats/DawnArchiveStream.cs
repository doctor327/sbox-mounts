
using System;
using System.Collections.Generic;
using System.IO;

namespace DawnEngine;

internal sealed class DawnArchiveStream : Stream
{
	private readonly Func<string, Stream> _openRead;
	private readonly DawnArchive.Chunk[] _chunks;
	private readonly long _start;
	private readonly long _length;
	private readonly Dictionary<string, Stream> _sources = new( StringComparer.OrdinalIgnoreCase );
	private bool _disposed;
	private long _position;
	private int _chunkIndex;

	public DawnArchiveStream( Func<string, Stream> openRead, DawnArchive.Entry entry, long start, long length )
	{
		_openRead = openRead;
		_chunks = entry.Chunks;
		_start = start;
		_length = length;
		Seek( 0, SeekOrigin.Begin );
	}

	public override bool CanRead => !_disposed;
	public override bool CanSeek => !_disposed;
	public override bool CanWrite => false;
	public override long Length
	{
		get
		{
			ObjectDisposedException.ThrowIf( _disposed, this );
			return _length;
		}
	}
	public override long Position
	{
		get
		{
			ObjectDisposedException.ThrowIf( _disposed, this );
			return _position;
		}
		set => Seek( value, SeekOrigin.Begin );
	}

	public override int Read( byte[] buffer, int offset, int count )
	{
		ArgumentNullException.ThrowIfNull( buffer );
		return Read( buffer.AsSpan( offset, count ) );
	}

	public override int Read( Span<byte> buffer )
	{
		ObjectDisposedException.ThrowIf( _disposed, this );
		var total = 0;
		while ( !buffer.IsEmpty && _position < _length )
		{
			var chunk = _chunks[_chunkIndex];
			if ( !_sources.TryGetValue( chunk.Path, out var source ) )
			{
				source = _openRead( chunk.Path );
				_sources.Add( chunk.Path, source );
			}

			var position = _start + _position;
			var available = Math.Min( chunk.End - position, _length - _position );
			var count = (int)Math.Min( buffer.Length, available );
			source.Position = chunk.Offset + (position - chunk.Start);
			source.ReadExactly( buffer[..count] );

			_position += count;
			total += count;
			buffer = buffer[count..];
			if ( _start + _position == chunk.End )
				_chunkIndex++;
		}

		return total;
	}

	public override long Seek( long offset, SeekOrigin origin )
	{
		ObjectDisposedException.ThrowIf( _disposed, this );
		var position = origin switch
		{
			SeekOrigin.Begin => offset,
			SeekOrigin.Current => checked(_position + offset),
			SeekOrigin.End => checked(_length + offset),
			_ => throw new ArgumentOutOfRangeException( nameof( origin ) )
		};
		if ( position < 0 )
			throw new IOException( "Cannot seek before the start of a resource library." );

		_position = position;
		if ( position >= _length )
			return position;

		var absolutePosition = _start + position;
		if ( _chunkIndex < _chunks.Length )
		{
			var current = _chunks[_chunkIndex];
			if ( absolutePosition >= current.Start && absolutePosition < current.End )
				return position;
		}

		var left = 0;
		var right = _chunks.Length;
		while ( left < right )
		{
			var middle = left + (right - left) / 2;
			if ( _chunks[middle].End <= absolutePosition )
				left = middle + 1;
			else
				right = middle;
		}

		_chunkIndex = left;
		return position;
	}

	public override void Flush() => ObjectDisposedException.ThrowIf( _disposed, this );
	public override void SetLength( long value ) => throw new NotSupportedException();
	public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();

	protected override void Dispose( bool disposing )
	{
		if ( disposing && !_disposed )
		{
			_disposed = true;
			foreach ( var source in _sources.Values )
				source.Dispose();
			_sources.Clear();
		}

		base.Dispose( disposing );
	}
}
