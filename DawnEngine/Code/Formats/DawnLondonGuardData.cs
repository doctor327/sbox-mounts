using System;
using System.Collections.Generic;
using System.Linq;
using Numerics = System.Numerics;

namespace DawnEngine;

internal static class DawnLondonGuardData
{
	internal const ulong LayerId = 0x00c94b358d1a7e77;
	private const ulong ConfigurationClass = 0x00a7ad23b41deb4b;
	private const ulong WaypointSetClass = 0x00896c0eb14463dd;
	private const ulong TriggerPlaneAspect = 0x00a5272ee533846a;
	private const uint Activate = 0x4f1066fb;
	private const uint OnCross = 0x4d2178e4;
	private const uint OnCrossReverse = 0xe08b2377;

	internal sealed record Actor( string Name, int Row, ulong Factory, ulong Kit )
	{
		public string EntityName => $"FakeTarvos_CSO_{Name}";
		public string ModelPath => $"characters/london/{Name.ToLowerInvariant()}.vmdl";
		public string GraphPath => $"characters/london/{Name.ToLowerInvariant()}.ag";
	}

	internal static IReadOnlyList<Actor> Actors { get; } =
	[
		new( "Freddy", 11483, 0x0082a185b7052ab4, 0x001a739196bf4c6d ),
		new( "Norman", 10626, 0x00fdbc4099d5191b, 0x0040941544afbb84 ),
		new( "Mason", 10634, 0x00377a0b0a8dd34a, 0x00202102f5c1a71d ),
		new( "Anton", 10629, 0x009f461ed3dcf8f9, 0x0050083348dfb744 ),
		new( "Hannibal", 10632, 0x00df417a7f8abb17, 0x008b7310cd9287e2 ),
		new( "Gordon", 10636, 0x00094c8f152dff52, 0x00f105b0c0f7305c ),
		new( "Kurtz", 10642, 0x001f09371e885cda, 0x00445bc5cb62e2a1 ),
		new( "Tommy", 10644, 0x0049ddf31ec7af7a, 0x00210df95a9cab01 ),
		new( "Hank", 10638, 0x00367cf2777efdb4, 0x009550bbd4abb40e ),
		new( "Reception", 11484, 0x0035ce96264147c9, 0x00bae45dd945cd29 )
	];

	internal sealed record Placement( Actor Character, Numerics.Matrix4x4 Spawn, Numerics.Matrix4x4[] Patrol,
		Numerics.Matrix4x4[][] AlarmRoutes, RoutePlane[] RoutePlanes, int InitialAlarmRoute, string AlarmGroup );

	internal readonly record struct RoutePlane( Numerics.Matrix4x4 Inverse, Numerics.Vector3 HalfSize, int ForwardRoute, int ReverseRoute )
	{
		public int CrossedRoute( Numerics.Vector3 from, Numerics.Vector3 to, out float fraction )
		{
			var start = Numerics.Vector3.Transform( from, Inverse );
			var end = Numerics.Vector3.Transform( to, Inverse );
			fraction = 0f;
			if ( (start.Y < 0f) == (end.Y < 0f) )
				return -1;
			// The source trigger box is thin along local Y. OnCross travels toward local -Y.
			fraction = start.Y / (start.Y - end.Y);
			var point = Numerics.Vector3.Lerp( start, end, fraction );
			return MathF.Abs( point.X ) <= HalfSize.X && MathF.Abs( point.Z ) <= HalfSize.Z
				? (end.Y < 0f ? ForwardRoute : ReverseRoute)
				: -1;
		}

		public (int Route, float DistanceSquared) SideAt( Numerics.Vector3 position )
		{
			var local = Numerics.Vector3.Transform( position, Inverse );
			var nearest = new Numerics.Vector3( Math.Clamp( local.X, -HalfSize.X, HalfSize.X ), 0f,
				Math.Clamp( local.Z, -HalfSize.Z, HalfSize.Z ) );
			return (local.Y < 0f ? ForwardRoute : ReverseRoute, Numerics.Vector3.DistanceSquared( local, nearest ));
		}
	}

	internal static bool IsSupportedKit( ulong id )
	{
		foreach ( var character in Actors )
			if ( character.Kit == id )
				return true;
		return false;
	}

	internal static IReadOnlyList<Placement> Read( DawnMapTemplate table, DawnMapBlueprint blueprint, ulong[] references, Numerics.Vector3 origin )
	{
		var result = new List<Placement>( Actors.Count );
		foreach ( var character in Actors )
			if ( ReadActor( character ) is { } placement )
				result.Add( placement );
		return result;

		Placement ReadActor( Actor character )
		{
			int row = character.Row;
			if ( Factory( row ) != character.Factory || table[row].Hidden || table[row].AlarmGroup is not { } alarm
				|| table[row].PatrolConfiguration is not { } behavior || Factory( behavior ) != ConfigurationClass
				|| table[behavior].RelaxedPatrols is not [var relaxed] || table[behavior].AlarmedPatrols is not { Length: > 0 } alarmed
				|| !TryPlace( row, out var spawn ) || ReadRoute( relaxed ) is not { } patrol )
				return null;

			var routes = Array.ConvertAll( alarmed, ReadRoute );
			if ( Array.Exists( routes, route => route is null ) )
				return null;
			var planes = routes.Length > 1 ? ReadPlanes( row, alarmed ).ToArray() : [];
			if ( routes.Length > 1 && planes.Length == 0 )
				return null;
			int initial = planes.Length == 0 ? 0 : planes.Select( plane => plane.SideAt( spawn.Translation ) ).MinBy( side => side.DistanceSquared ).Route;
			return new( character, spawn, patrol, routes, planes, initial, FormattableString.Invariant( $"{LayerId:x16}:{alarm:x8}" ) );
		}

		IEnumerable<RoutePlane> ReadPlanes( int actor, int[] routes )
		{
			var connections = blueprint.Connections.Where( pin => pin.Input == Activate && pin.Output is OnCross or OnCrossReverse
				&& Factory( pin.From ) == TriggerPlaneAspect && Array.IndexOf( routes, pin.To ) >= 0 );
			foreach ( var pins in connections.GroupBy( pin => pin.From ) )
			{
				var source = table[pins.Key];
				if ( source.Hidden || source.TriggerOnPlayer != false || source.TriggerActors is not [var target] || target != actor
					|| source.BoxSize is not { } size || !TryPlace( pins.Key, out var transform, applyScale: true )
					|| !Numerics.Matrix4x4.Invert( transform, out var inverse ) )
					continue;
				int forward = -1, reverse = -1;
				foreach ( var pin in pins )
				{
					int route = Array.IndexOf( routes, pin.To );
					if ( pin.Output == OnCross )
						forward = route;
					else
						reverse = route;
				}
				if ( forward >= 0 && reverse >= 0 && forward != reverse )
					yield return new( inverse, size * 0.5f, forward, reverse );
			}
		}

		Numerics.Matrix4x4[] ReadRoute( int set )
		{
			if ( Factory( set ) != WaypointSetClass || table[set].Waypoints is not { Length: > 0 } route )
				return null;
			var points = new Numerics.Matrix4x4[route.Length];
			for ( int i = 0; i < points.Length; ++i )
				if ( !TryPlace( route[i], out points[i] ) )
					return null;
			return points;
		}

		ulong Factory( int row ) => (uint)row < (uint)table.Count && (uint)table[row].Factory < (uint)references.Length ? references[table[row].Factory] : 0;
		bool TryPlace( int row, out Numerics.Matrix4x4 world, bool applyScale = false )
		{
			world = default;
			if ( (uint)row >= (uint)table.Count || table[row].Local is null || !table.TryWorld( row, out world, applyScale ) )
				return false;
			world.Translation -= origin;
			return true;
		}
	}
}
