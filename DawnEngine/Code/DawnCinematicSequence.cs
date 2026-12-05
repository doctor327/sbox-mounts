using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed record DawnCinematicSequence( string Id, string Name, float Duration, DawnCinematicSequence.Light[] Lights )
{
	private const string SequenceClass = "[modules:/runtime.sequence2.moduleinfo?zsequenceentity.class]";
	private const uint DiffusePower = 0x9076f4d9;
	private const uint Visible = 0xd0d7c06c;
	private const float TicksPerSecond = 1 << 20;

	internal readonly record struct PowerKey( float Time, float Value, float C5, float C4, float C3, float C2, float C1, float C0 )
	{
		public float Evaluate( float t ) => ((((C5 * t + C4) * t + C3) * t + C2) * t + C1) * t + C0;
	}

	internal readonly record struct PowerClip( float Start, float Duration, PowerKey[] Keys )
	{
		public float Evaluate( float time )
		{
			float t = Duration > 0f ? Math.Clamp( (time - Start) / Duration, 0f, 1f ) : 0f;
			for ( int i = 1; i < Keys.Length; i++ )
			{
				var first = Keys[i - 1];
				var next = Keys[i];
				if ( t < next.Time )
					return first.Evaluate( Math.Clamp( (t - first.Time) / (next.Time - first.Time), 0f, 1f ) );
			}
			return Keys[^1].Value;
		}
	}

	internal readonly record struct VisibilityClip( float Start, bool Visible );

	internal sealed record Light( int Row, string Name, DawnMapLight.Placement Placement, bool Visible, PowerClip[] Power, VisibilityClip[] Visibility )
	{
		public float PowerAt( float time )
		{
			for ( int i = Power.Length - 1; i >= 0; i-- )
				if ( time >= Power[i].Start )
					return Math.Max( 0f, Power[i].Evaluate( time ) );
			return Placement.Power;
		}

		public bool VisibleAt( float time )
		{
			for ( int i = Visibility.Length - 1; i >= 0; i-- )
				if ( time >= Visibility[i].Start )
					return Visibility[i].Visible;
			return Visible;
		}
	}

	internal sealed class TimelineRow
	{
		public int Pivot { get; private set; } = -1;
		public float Start { get; private set; }
		public float Duration { get; private set; }
		public int[] Children { get; private set; } = [];
		public int[] Targets { get; private set; } = [];
		public int[] Items { get; private set; } = [];
		public uint Property { get; private set; }
		public PowerKey[] Curve { get; private set; } = [];
		public bool? Switch { get; private set; }

		public void ReadProperty( uint key, long value, ReadOnlySpan<byte> body, int rows )
		{
			switch ( key )
			{
				case 0xd077929f: // Clip start time
					Start = value / TicksPerSecond;
					break;
				case 0x890536b8: // Clip or sequence length
					Duration = value / TicksPerSecond;
					break;
				case 0x0de0daaf when (ulong)value <= uint.MaxValue: // Animated property hash
					Property = (uint)value;
					break;
				case 0xfff3cc4e when InBounds( value, 24, body.Length ):
					Pivot = DawnMapTemplate.ReadEntityReference( body, body[(int)value..], rows ).Row;
					break;
				case 0xb0732f1f when InBounds( value, 16, body.Length ):
					Children = DawnMapTemplate.ReadLocalReferences( body, body[(int)value..], rows );
					break;
				case 0x1fa76b4e when InBounds( value, 16, body.Length ):
					Targets = DawnMapTemplate.ReadLocalReferences( body, body[(int)value..], rows );
					break;
				case 0xde041ef6 when InBounds( value, 16, body.Length ):
					Items = DawnMapTemplate.ReadLocalReferences( body, body[(int)value..], rows );
					break;
				case 0x1b6ee2d3:
					Curve = ReadCurve( ReadArray( body, value, 32 ) );
					break;
				case 0x57c32688:
					var values = ReadArray( body, value, 1 );
					Switch = values.Length == 1 && values[0] <= 1 ? values[0] == 1 : null;
					break;
			}
		}

		private static bool InBounds( long offset, int size, int length ) => offset >= 0 && offset <= length - size;

		private static ReadOnlySpan<byte> ReadArray( ReadOnlySpan<byte> body, long pointer, int stride )
		{
			if ( !InBounds( pointer, 16, body.Length ) )
				return default;
			var header = body[(int)pointer..];
			int count = BinaryPrimitives.ReadInt32LittleEndian( header[8..] );
			long offset = BinaryPrimitives.ReadInt64LittleEndian( header );
			return count is > 0 and <= 4096 && count == BinaryPrimitives.ReadInt32LittleEndian( header[12..] )
				&& InBounds( offset, count * stride, body.Length ) ? body.Slice( (int)offset, count * stride ) : default;
		}

		private static PowerKey[] ReadCurve( ReadOnlySpan<byte> data )
		{
			if ( data.IsEmpty )
				return [];
			var keys = new PowerKey[data.Length / 32];
			float previous = -1f;
			for ( int i = 0; i < keys.Length; i++ )
			{
				var p = data[(i * 32)..];
				var key = new PowerKey( Float( p ), Float( p[4..] ), Float( p[8..] ), Float( p[12..] ),
					Float( p[16..] ), Float( p[20..] ), Float( p[24..] ), Float( p[28..] ) );
				if ( key.Time <= previous || key.Time is < 0f or > 1f || !float.IsFinite( key.Time )
					|| !float.IsFinite( key.Value + key.C5 + key.C4 + key.C3 + key.C2 + key.C1 + key.C0 ) )
					return [];
				keys[i] = key;
				previous = key.Time;
			}
			return keys;
		}

		private static float Float( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadSingleLittleEndian( data );
	}

	internal static IEnumerable<DawnCinematicSequence> Read( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry overlay,
		DawnMapLight.Properties defaults, Numerics.Vector3 origin )
	{
		var refs = data.ReadReferences( overlay );
		using var stream = DawnHeaderLibrary.OpenResource( overlay.Archive, overlay.Library, overlay.Resource );
		var table = DawnMapTemplate.Read( stream, refs.Length, readLighting: true, readCinematics: true );
		var names = DawnMapBlueprint.Read( catalog, overlay, table, refs );
		var lights = new List<Light>();
		for ( int row = 0; row < table.Count; row++ )
		{
			var entity = table[row];
			if ( entity.Factory < 0 || !DawnMapLight.IsLight( catalog.Resolve( overlay, refs[entity.Factory] ) )
				|| !table.TryWorld( row, out var world, applyScale: true ) )
				continue;
			world.Translation -= origin;
			if ( DawnMapLight.Place( entity.Light, defaults, world, allowUnlit: true ) is { } placement )
				lights.Add( new( row, names[row], placement, !entity.Hidden, [], [] ) );
		}
		for ( int row = 0; row < table.Count; row++ )
		{
			var entity = table[row];
			var timeline = entity.Timeline;
			if ( timeline.Pivot < 0 || timeline.Duration <= 0f || entity.Factory < 0
				|| catalog.Resolve( overlay, refs[entity.Factory] )?.Name.Contains( SequenceClass, StringComparison.OrdinalIgnoreCase ) != true )
				continue;
			int group = table[timeline.Pivot].Parent;
			var source = lights.Where( light => IsInGroup( table, light.Row, group ) ).ToDictionary( light => light.Row );
			if ( source.Count == 0 )
				continue;
			BindTracks( table, row, source );
			yield return new( FormattableString.Invariant( $"{overlay.Id:x16}:{row}" ), names[row], timeline.Duration, source.Values.ToArray() );
		}
	}

	private static bool IsInGroup( DawnMapTemplate table, int row, int group )
	{
		for ( int depth = 0; depth < 48 && (uint)row < (uint)table.Count; depth++, row = table[row].Parent )
			if ( row == group )
				return true;
		return false;
	}

	private static void BindTracks( DawnMapTemplate table, int sequence, Dictionary<int, Light> lights )
	{
		var pending = new Stack<(int Row, int[] Targets)>();
		var visited = new HashSet<int>();
		pending.Push( (sequence, []) );
		while ( pending.TryPop( out var current ) )
		{
			if ( current.Row < 0 || !visited.Add( current.Row ) )
				continue;
			var track = table[current.Row].Timeline;
			var targets = track.Targets.Length > 0 ? track.Targets : current.Targets;
			foreach ( int child in track.Children )
				pending.Push( (child, targets) );
			if ( track.Property is not (DiffusePower or Visible) )
				continue;
			foreach ( int target in targets )
			{
				if ( !lights.TryGetValue( target, out var light ) )
					continue;
				var clips = track.Items.Where( item => item >= 0 ).Select( item => table[item].Timeline );
				lights[target] = track.Property == DiffusePower ? light with
				{
					Power = light.Power.Concat( clips.Where( clip => clip.Curve.Length > 0 )
						.Select( clip => new PowerClip( clip.Start, clip.Duration, clip.Curve ) ) ).OrderBy( clip => clip.Start ).ToArray()
				} : light with
				{
					Visibility = light.Visibility.Concat( clips.Where( clip => clip.Switch.HasValue )
						.Select( clip => new VisibilityClip( clip.Start, clip.Switch.Value ) ) ).OrderBy( clip => clip.Start ).ToArray()
				};
			}
		}
	}
}
