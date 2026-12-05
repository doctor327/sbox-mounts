using System;
using System.Collections.Generic;
using System.IO;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnMapMission
{
	private const ulong ScenarioClass = 0x0054ca772bef9c81;
	private const uint EnterVolume = 0xd760452d;
	private const uint Activate = 0x4f1066fb;
	internal sealed record Scenario( string Name, DawnAssetCatalog.Entry[] Layers );
	internal sealed record ElevatorLink( string Cabin, string From, string To, string Landing, ulong LandingLayer, int LandingRow, ulong LandingModel );
	internal sealed record Elevator( Numerics.Vector3 UpperFloor, Numerics.Vector3 LowerFloor, Numerics.Matrix4x4 Landing );
	internal readonly record struct Trigger( string Name, Scenario Scenario, Numerics.Matrix4x4 Inverse, Numerics.Vector3 HalfSize )
	{
		public bool Contains( Numerics.Vector3 position )
		{
			var local = Numerics.Vector3.Abs( Numerics.Vector3.Transform( position, Inverse ) );
			return local.X <= HalfSize.X && local.Y <= HalfSize.Y && local.Z <= HalfSize.Z;
		}

		public bool Crosses( Numerics.Vector3 from, Numerics.Vector3 to, float playerRadius )
		{
			var start = Numerics.Vector3.Transform( from, Inverse );
			var delta = Numerics.Vector3.Transform( to, Inverse ) - start;
			var extents = HalfSize + new Numerics.Vector3( playerRadius );
			float first = 0f, last = 1f;
			return Clip( start.X, delta.X, extents.X, ref first, ref last )
				&& Clip( start.Y, delta.Y, extents.Y, ref first, ref last )
				&& Clip( start.Z, delta.Z, extents.Z, ref first, ref last );
		}

		private static bool Clip( float origin, float delta, float extent, ref float first, ref float last )
		{
			if ( MathF.Abs( delta ) < 0.0001f )
				return MathF.Abs( origin ) <= extent;
			float a = (-extent - origin) / delta;
			float b = (extent - origin) / delta;
			first = MathF.Max( first, MathF.Min( a, b ) );
			last = MathF.Min( last, MathF.Max( a, b ) );
			return first <= last;
		}
	}

	public Numerics.Matrix4x4 Start { get; }
	public IReadOnlyList<Trigger> Triggers { get; }
	public Elevator Lift { get; }
	public DawnEnvironmentLayout Environment { get; }

	private DawnMapMission( Numerics.Matrix4x4 start, List<Trigger> triggers, Elevator elevator, DawnEnvironmentLayout environment )
	{
		Start = start;
		Triggers = triggers;
		Lift = elevator;
		Environment = environment;
	}

	internal static IEnumerable<DawnAssetCatalog.Entry> CinematicOverlays( DawnAssetCatalog catalog, DawnMapTemplate table, ulong[] references )
	{
		var seen = new HashSet<ulong>();
		for ( int row = 0; row < table.Count; row++ )
		{
			var scenario = table[row];
			if ( scenario.Factory < 0 || references[scenario.Factory] != ScenarioClass || scenario.ScenarioLayers is not { } paths )
				continue;
			foreach ( var path in paths )
				if ( path.Contains( "_scenarios_cutscenes/", StringComparison.OrdinalIgnoreCase )
					&& catalog.FindSceneOverlay( path ) is { Resource.Type: DawnMapTemplate.Type } overlay && seen.Add( overlay.Id ) )
					yield return overlay;
		}
	}

	public static DawnMapMission Read( DawnGameData data, DawnAssetCatalog catalog, DawnAssetCatalog.Entry master, DawnMapTemplate table,
		ulong[] references, string startName, ElevatorLink elevatorLink, bool authoredLighting )
	{
		var pins = DawnMapBlueprint.Read( catalog, master, table, references );
		int entry = Find( pins, table.Count, startName );
		var start = World( pins, table, entry );
		var elevator = elevatorLink is null ? null : ReadElevator( data, catalog, elevatorLink,
			World( pins, table, Find( pins, table.Count, elevatorLink.Landing ) ) );

		var scenarios = new Dictionary<int, Scenario>();
		var triggers = new List<Trigger>();
		foreach ( var pin in pins.Connections )
		{
			if ( pin.Output != EnterVolume || pin.Input != Activate || (uint)pin.From >= (uint)table.Count || (uint)pin.To >= (uint)table.Count )
				continue;

			var trigger = table[pin.From];
			var target = table[pin.To];
			if ( trigger.BoxSize is not { } size || target.ScenarioLayers is not { Length: > 0 } paths
				|| (uint)target.Factory >= (uint)references.Length || references[target.Factory] != ScenarioClass
				|| (uint)trigger.Factory >= (uint)references.Length || !table.TryWorld( pin.From, out var world, applyScale: true )
				|| !Numerics.Matrix4x4.Invert( world, out var inverse ) )
				continue;
			var triggerFactory = catalog.Resolve( master, references[trigger.Factory] );
			if ( triggerFactory?.Name.Contains( "/triggervolumes/basetriggervolumes.template?/volumebox ", StringComparison.OrdinalIgnoreCase ) != true )
				continue;

			if ( !scenarios.TryGetValue( pin.To, out var scenario ) )
			{
				var layers = new DawnAssetCatalog.Entry[paths.Length];
				for ( int i = 0; i < paths.Length; ++i )
					layers[i] = catalog.FindSceneOverlay( paths[i] );
				if ( Array.Exists( layers, layer => layer is null ) || pins[pin.To] is not { Length: > 0 } name )
					continue;
				scenarios.Add( pin.To, scenario = new( name, layers ) );
			}
			triggers.Add( new( pins[pin.From], scenario, inverse, size * 0.5f ) );
		}
		var environment = authoredLighting ? DawnEnvironmentLayout.Read( catalog, master, table, references, pins, entry ) : null;
		return new( start, triggers, elevator, environment );
	}

	private static Elevator ReadElevator( DawnGameData data, DawnAssetCatalog catalog, ElevatorLink link, Numerics.Matrix4x4 landing )
	{
		var entry = catalog.Find( link.LandingLayer );
		if ( entry?.Resource.Type != DawnMapTemplate.Type )
			throw new InvalidDataException( $"The elevator source layer '{link.LandingLayer:x16}' could not be resolved." );
		var references = data.ReadReferences( entry );
		using var stream = DawnHeaderLibrary.OpenResource( entry.Archive, entry.Library, entry.Resource );
		var table = DawnMapTemplate.Read( stream, references.Length, readLogic: true );
		var blueprint = DawnMapBlueprint.Read( catalog, entry, table, references );
		int cabin = Find( blueprint, table.Count, link.Cabin );
		int from = Find( blueprint, table.Count, link.From );
		int to = Find( blueprint, table.Count, link.To );
		if ( table[cabin].ElevatorStops is not { } stops || Array.IndexOf( stops, from ) < 0 || Array.IndexOf( stops, to ) < 0 )
			throw new InvalidDataException( $"The elevator '{link.Cabin}' does not serve the authored floors." );
		return new( World( blueprint, table, from ).Translation, World( blueprint, table, to ).Translation, landing );
	}

	private static int Find( DawnMapBlueprint blueprint, int count, string name )
	{
		for ( int row = 0; row < count; ++row )
			if ( blueprint[row] == name )
				return row;
		throw new InvalidDataException( $"The authored entity '{name}' could not be resolved." );
	}

	private static Numerics.Matrix4x4 World( DawnMapBlueprint blueprint, DawnMapTemplate table, int row )
	{
		if ( !table[row].Local.HasValue || !table.TryWorld( row, out var transform, applyScale: true ) )
			throw new InvalidDataException( $"The authored entity '{blueprint[row]}' has no local placement." );
		return transform;
	}
}
