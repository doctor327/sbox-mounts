using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnMapTemplate
{
	internal const uint Type = 0x504d4554; // TEMP
	internal const uint BlueprintType = 0x554c4254; // TBLU
	internal const uint AspectType = 0x54455341; // ASET
	internal const uint GeometryProperty = 0x3d22b5b4; // m_ResourceID
	internal readonly record struct EntityReference( int Row, string ExposedName );

	internal readonly record struct Row( int Factory, int Parent, int Geometry, bool Hidden, Numerics.Matrix4x4? Local, Numerics.Vector3 Scale )
	{
		public Numerics.Vector3? BoxSize { get; init; }
		public int[] TriggerActors { get; init; }
		public bool? TriggerOnPlayer { get; init; }
		public string[] ScenarioLayers { get; init; }
		public int[] ElevatorStops { get; init; }
		public DawnMapLight.Properties Light { get; init; }
		public DawnMapProbe.Properties Probe { get; init; }
		public DawnEnvironmentLayout.Properties Environment { get; init; }
		public DawnCinematicSequence.TimelineRow Timeline { get; init; }
		public int? AlarmGroup { get; init; }
		public int[] SecurityCameras { get; init; }
		public int[] SecurityAlarmPanels { get; init; }
		public int? PatrolConfiguration { get; init; }
		public int[] RelaxedPatrols { get; init; }
		public int[] AlarmedPatrols { get; init; }
		public int[] Waypoints { get; init; }
		public EntityReference[] MaterialTargets { get; init; }
		public Dictionary<uint, int> ModelProperties { get; init; }
		public Dictionary<string, Numerics.Vector4> MaterialParameters { get; init; }

		public Numerics.Matrix4x4? GetTransform( bool applyScale ) => applyScale && Scale != Numerics.Vector3.One
			? Numerics.Matrix4x4.CreateScale( Scale ) * (Local ?? Numerics.Matrix4x4.Identity)
			: Local;
	}
	private readonly Row[] _rows;
	public int Count => _rows.Length;
	public Row this[int index] => _rows[index];
	public int Blueprint { get; }
	public int Root { get; }

	private DawnMapTemplate( Row[] rows, int blueprint, int root )
	{
		_rows = rows;
		Blueprint = blueprint;
		Root = root;
	}

	public bool TryWorld( int entity, out Numerics.Matrix4x4 world, bool applyScale = false )
	{
		world = Numerics.Matrix4x4.Identity;
		for ( int depth = 0; entity != -1; ++depth )
		{
			if ( depth >= 48 || (uint)entity >= (uint)_rows.Length )
				return false;

			var row = _rows[entity];
			if ( row.GetTransform( applyScale ) is { } local )
				world *= local;
			entity = row.Parent;
		}

		return float.IsFinite( world.GetDeterminant() ) && float.IsFinite( world.Translation.LengthSquared() );
	}

	public bool TryRelativeToRoot( int entity, out Numerics.Matrix4x4 relative, bool applyScale = false )
	{
		relative = Numerics.Matrix4x4.Identity;
		for ( int depth = 0; depth < 32 && (uint)entity < (uint)_rows.Length; ++depth )
		{
			var row = _rows[entity];
			if ( row.Hidden )
				return false;
			// The overlay instance supplies the root placement; do not apply the factory root again.
			if ( entity == Root )
				return float.IsFinite( relative.GetDeterminant() ) && float.IsFinite( relative.Translation.LengthSquared() );
			if ( row.GetTransform( applyScale ) is { } local )
				relative *= local;
			entity = row.Parent;
		}

		return false;
	}

	public static DawnMapTemplate Read( Stream input, int refCount, bool readLogic = false, bool readLighting = false, Func<int, uint> resourceType = null,
		bool readEnvironment = false, bool readCinematics = false )
	{
		if ( input.Length is < 56 or > 64 * 1024 * 1024 )
			throw new InvalidDataException( "Unsupported Dawn map size." );
		var buffer = new byte[(int)input.Length];
		input.ReadExactly( buffer );
		var bytes = buffer.AsSpan();
		var length = BinaryPrimitives.ReadUInt32BigEndian( bytes[8..] );
		if ( !bytes[..4].SequenceEqual( "BIN1"u8 ) || BinaryPrimitives.ReadUInt32LittleEndian( bytes[4..] ) is not (0x00030800 or 0x00020800 or 0x00010800)
			|| length < 40 || length > (uint)(bytes.Length - 16) )
			throw new InvalidDataException( "Unsupported Dawn map BIN1 variant." );

		var body = bytes.Slice( 16, (int)length );
		int blueprint = Int( body );
		int count = Int( body[24..] );
		long start = Offset( body[16..] );
		int root = Int( body[4..] );
		if ( (uint)blueprint >= (uint)refCount || (uint)root >= (uint)count || count is < 1 or > 100000
			|| count != Int( body[28..] ) || !InBounds( start, count * 40L, body.Length ) )
			throw new InvalidDataException( "Invalid Dawn map entity table." );

		var rows = new Row[count];
		for ( int i = 0; i < count; ++i )
		{
			var entry = body.Slice( (int)start + i * 40, 40 );
			int factory = Int( entry[4..] );
			var row = new Row( (uint)factory < (uint)refCount ? factory : -1, -1, -1, false, null, Numerics.Vector3.One );
			DawnMapLight.Properties light = default;
			DawnMapProbe.Properties probe = default;
			bool material = row.Factory >= 0 && resourceType?.Invoke( row.Factory ) == DawnAssetCatalog.MaterialTemplate;
			var environment = readEnvironment ? new DawnEnvironmentLayout.Properties() : null;
			if ( readCinematics )
				row = row with { Timeline = new() };
			ReadProperties( body, entry[8..], count, refCount, readLogic, readLighting, resourceType, material, ref row, ref light, ref probe, environment );
			ReadProperties( body, entry[24..], count, refCount, readLogic, readLighting, resourceType, material, ref row, ref light, ref probe, environment );
			rows[i] = row with { Light = light, Probe = probe, Environment = environment };
		}

		return new( rows, blueprint, root );
	}

	private static void ReadProperties( ReadOnlySpan<byte> body, ReadOnlySpan<byte> array, int count, int refCount,
		bool readLogic, bool readLighting, Func<int, uint> resourceType, bool material, ref Row row,
		ref DawnMapLight.Properties light, ref DawnMapProbe.Properties probe, DawnEnvironmentLayout.Properties environment )
	{
		int n = Int( array[8..] );
		long off = Offset( array );
		if ( n == 0 )
			return;
		if ( n < 0 || !InBounds( off, n * 24L, body.Length ) )
			throw new InvalidDataException( "Invalid Dawn entity property bounds." );

		for ( int i = 0; i < n; ++i )
		{
			var entry = body.Slice( (int)off + 24 * i, 24 );
			long value = Offset( entry[16..] );
			uint key = BinaryPrimitives.ReadUInt32LittleEndian( entry );
			switch ( key )
			{
				case 0xd0d7c06c when value is 0 or 1: // m_bVisible
					row = row with { Hidden = value == 0 };
					break;
				case GeometryProperty:
					row = row with { Geometry = value >= 0 && value < refCount ? (int)value : -1 };
					break;
				case 0x95916441: // m_eidParent, not the logical parent
					int index = InBounds( value, 24, body.Length ) ? Int( body[(int)value..] ) : -2;
					row = row with { Parent = index >= -1 && index < count ? index : -2 };
					break;
				case 0x113d1a0b when InBounds( value, 48, body.Length ): // m_mTransform
					var transform = ReadMatrix( body[(int)value..] );
					float det = transform.GetDeterminant();
					if ( float.IsFinite( det ) && MathF.Abs( det ) > 1e-6f && float.IsFinite( transform.Translation.LengthSquared() ) )
						row = row with { Local = transform };
					break;
				case 0x6d041394 when InBounds( value, 12, body.Length ): // Signed entity scale, stored separately from m_mTransform.
					var p = body[(int)value..];
					var scale = new Numerics.Vector3( Float( p ), Float( p[4..] ), Float( p[8..] ) );
					if ( float.IsFinite( scale.LengthSquared() ) )
						row = row with { Scale = scale };
					break;
				case 0x9565d79f when readLogic && InBounds( value, 12, body.Length ): // m_vBoxSize
					var size = body[(int)value..];
					var boxSize = new Numerics.Vector3( Float( size ), Float( size[4..] ), Float( size[8..] ) );
					if ( float.IsFinite( boxSize.LengthSquared() ) && boxSize.X > 0f && boxSize.Y > 0f && boxSize.Z > 0f )
						row = row with { BoxSize = boxSize };
					break;
				case 0x9d3cca5c when readLogic && InBounds( value, 16, body.Length ): // ZTriggerEntity's entity filter
					row = row with { TriggerActors = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0xa17897a2 when readLogic && value is 0 or 1: // m_TriggerOnPlayer
					row = row with { TriggerOnPlayer = value != 0 };
					break;
				case 0xe3416740 when readLogic && InBounds( value, 16, body.Length ): // ZScenarioEntity overlay paths
					row = row with { ScenarioLayers = ReadScenePaths( body, body[(int)value..] ) };
					break;
				case 0xda5afcbd when readLogic && InBounds( value, 16, body.Length ): // Elevator cabin floor references
					row = row with { ElevatorStops = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0xcf7517e8 when InBounds( value, 16, body.Length ): // Material entity targets
					row = row with { MaterialTargets = ReadMaterialTargets( body, body[(int)value..], count ) };
					break;
				case 0x84b6947d when InBounds( value, 24, body.Length ): // ZAlarmGroupMemberEntity group reference
					int group = Int( body[(int)value..] );
					if ( group >= 0 )
						row = row with { AlarmGroup = group };
					break;
				case 0x31106b23 when InBounds( value, 16, body.Length ): // ZSecurityHubCamerasApplication camera list
					row = row with { SecurityCameras = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0x20b4612a when InBounds( value, 16, body.Length ): // ZSecurityHubAlarmApplication panel list
					row = row with { SecurityAlarmPanels = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0x943fbca0 when readLogic && InBounds( value, 24, body.Length ): // Actor patrol configuration
					row = row with { PatrolConfiguration = ReadEntityReference( body, body[(int)value..], count ).Row };
					break;
				case 0x45c6d4df when readLogic && InBounds( value, 16, body.Length ): // ZPatrolConfiguration relaxed route sets
					row = row with { RelaxedPatrols = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0x3a006968 when readLogic && InBounds( value, 16, body.Length ): // ZPatrolConfiguration alarmed route sets
					row = row with { AlarmedPatrols = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				case 0x8aadc357 when readLogic && InBounds( value, 16, body.Length ): // ZWaypointSetEntity ordered waypoints
					row = row with { Waypoints = ReadLocalReferences( body, body[(int)value..], count ) };
					break;
				default:
					if ( material && DawnMaterialTemplate.TryReadEntityParameter( key, value, body, out var name, out var parameter ) )
					{
						var parameters = row.MaterialParameters ?? new( StringComparer.Ordinal );
						parameters[name] = parameter;
						row = row with { MaterialParameters = parameters };
					}
					else if ( resourceType is not null && !material && row.Factory >= 0 && (ulong)value < (uint)refCount
						&& resourceType( (int)value ) == DawnAssetCatalog.RenderPrimitive )
					{
						var properties = row.ModelProperties ?? new();
						properties[key] = (int)value;
						row = row with { ModelProperties = properties };
					}
					if ( readLighting )
					{
						DawnMapLight.ReadProperty( key, value, body, ref light );
						DawnMapProbe.ReadProperty( key, value, refCount, ref probe );
					}
					if ( environment is not null )
						DawnEnvironmentLayout.ReadProperty( key, value, body, count, refCount, environment );
					row.Timeline?.ReadProperty( key, value, body, count );
					break;
			}
		}
	}

	private static EntityReference[] ReadMaterialTargets( ReadOnlySpan<byte> body, ReadOnlySpan<byte> array, int rowCount )
	{
		int count = Int( array[8..] );
		long offset = Offset( array );
		if ( count is < 1 or > 4096 || count != Int( array[12..] ) || !InBounds( offset, count * 24L, body.Length ) )
			return [];

		var targets = new EntityReference[count];
		for ( int i = 0; i < targets.Length; i++ )
			targets[i] = ReadEntityReference( body, body.Slice( (int)offset + i * 24, 24 ), rowCount );
		return targets;
	}

	internal static EntityReference ReadEntityReference( ReadOnlySpan<byte> body, ReadOnlySpan<byte> value, int rowCount )
	{
		int row = Int( value );
		int length = Int( value[16..] ) & 0x3fff_ffff;
		if ( (uint)row >= (uint)rowCount || length > 4096 )
			return new( -1, null );
		if ( length == 0 )
			return new( row, null );

		long name = Offset( value[8..] );
		return InBounds( name, length, body.Length )
			? new( row, Encoding.UTF8.GetString( body.Slice( (int)name, length ) ) )
			: new( -1, null );
	}

	internal static int[] ReadLocalReferences( ReadOnlySpan<byte> body, ReadOnlySpan<byte> array, int rowCount )
	{
		int count = Int( array[8..] );
		long offset = Offset( array );
		if ( count is < 1 or > 64 || count != Int( array[12..] ) || !InBounds( offset, count * 24L, body.Length ) )
			return [];
		var references = new int[count];
		for ( int i = 0; i < count; ++i )
		{
			int row = Int( body[((int)offset + i * 24)..] );
			references[i] = (uint)row < (uint)rowCount ? row : -1;
		}
		return references;
	}

	private static string[] ReadScenePaths( ReadOnlySpan<byte> body, ReadOnlySpan<byte> array )
	{
		int count = Int( array[8..] );
		long offset = Offset( array );
		if ( count is < 1 or > 256 || count != Int( array[12..] ) || !InBounds( offset, count * 16L, body.Length ) )
			return [];

		var paths = new string[count];
		for ( int i = 0; i < count; ++i )
		{
			var value = body[((int)offset + i * 16)..];
			long start = Offset( value );
			int length = Int( value[8..] ) & 0x3fff_ffff;
			if ( length is < 1 or > 2048 || !InBounds( start, length, body.Length ) )
				return [];
			paths[i] = Encoding.UTF8.GetString( body.Slice( (int)start, length ) );
		}
		return paths;
	}

	private static Numerics.Matrix4x4 ReadMatrix( ReadOnlySpan<byte> p ) =>
		new( Float( p ), Float( p[4..] ), Float( p[8..] ), 0,
			Float( p[12..] ), Float( p[16..] ), Float( p[20..] ), 0,
			Float( p[24..] ), Float( p[28..] ), Float( p[32..] ), 0,
			Float( p[36..] ), Float( p[40..] ), Float( p[44..] ), 1 );

	private static bool InBounds( long offset, long size, int length ) => offset >= 0 && offset <= length && size <= length - offset;
	private static int Int( ReadOnlySpan<byte> p ) => BinaryPrimitives.ReadInt32LittleEndian( p );
	private static long Offset( ReadOnlySpan<byte> p ) => BinaryPrimitives.ReadInt64LittleEndian( p );
	private static float Float( ReadOnlySpan<byte> p ) => BinaryPrimitives.ReadSingleLittleEndian( p );
}
