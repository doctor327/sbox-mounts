using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

/// <summary>Transient geometry for the mounted map's editor viewport.</summary>
public sealed class DawnMapOverview : IDisposable
{
	private const int BatchSize = 16;
	private sealed record Group( DawnAssetCatalog.Entry Entry, bool Reflected, bool Vista, Numerics.Matrix4x4? Basis, DawnAssetCatalog.MaterialBinding MaterialOverride,
		List<Transform> Instances, int Priority );
	private sealed record Plan( Group[] Groups, BBox Bounds );
	private sealed record Meshes( Group Group, DawnPrimitive.ModelData Data, ulong[] References );

	private readonly Scene _scene;
	private readonly DawnGameData _data;
	private readonly DawnAssetCatalog _catalog;
	private readonly string _ident;
	private readonly DawnSceneLights _lighting;
	private readonly DawnCinematicLighting[] _cinematics;
	private readonly DawnStaticDistrict _layout;
	private readonly DawnEnvironmentLighting _environment;
	private readonly List<SceneObject> _objects = new();
	private readonly CancellationTokenSource _cancel = new();
	private readonly Task<Plan> _planning;
	private Plan _plan;
	private Task<Meshes[]> _reading;
	private Meshes[] _batch;
	private Model _model;
	private int _nextRead;
	private int _nextModel;
	private int _nextInstance;
	private int _skipped;
	private bool _reported;

	public BBox? FrameBounds => _plan?.Bounds;

	public static DawnMapOverview Create( Scene scene, GameMount mount )
	{
		var streamer = scene.GetAllComponents<DawnDistrictStreamer>().FirstOrDefault();
		var layout = mount.GetCampaignLayout( streamer?.MapIdent );
		return layout is not null ? new( scene, mount, layout, streamer ) : null;
	}

	private DawnMapOverview( Scene scene, GameMount mount, DawnStaticDistrict layout, DawnDistrictStreamer streamer )
	{
		_scene = scene;
		_data = mount.Data;
		_catalog = mount.Catalog;
		_ident = mount.Ident;
		_layout = layout;
		_environment = streamer.EnvironmentLighting;
		_cinematics = streamer.GameObject.Components.GetAll<DawnCinematicLighting>( FindMode.InDescendants | FindMode.Enabled | FindMode.Disabled ).ToArray();
		if ( layout.Lights.Count > 0 )
			_lighting = new( scene, layout.Lights );
		var cancellation = _cancel.Token;
		var spawn = streamer.SpawnPosition;
		_planning = GameTask.RunInThreadAsync( () => BuildPlan( layout, spawn, cancellation ) );
	}

	public void Update( CameraComponent camera )
	{
		if ( Game.IsPlaying || !_scene.IsValid() )
			return;
		foreach ( var lighting in _cinematics )
			if ( lighting.IsValid() )
				lighting.UpdatePreview( _layout );
		if ( camera.IsValid() )
		{
			var position = camera.WorldPosition;
			_lighting?.Update( position );
			_environment?.UpdateEnvironment( _layout, position, camera );
		}
		if ( _reported || !_planning.IsCompleted )
			return;
		if ( !_planning.IsCompletedSuccessfully )
		{
			_reported = true;
			Log.Warning( $"Could not prepare the DXMD editor overview. {_planning.Exception?.GetBaseException().Message}" );
			return;
		}
		_plan ??= _planning.Result;

		if ( _batch is null && _reading?.IsCompleted == true )
		{
			_batch = _reading.GetAwaiter().GetResult();
			_reading = null;
			_nextModel = 0;
		}
		if ( _reading is null && _nextRead < _plan.Groups.Length )
		{
			int first = _nextRead;
			_nextRead = Math.Min( first + BatchSize, _plan.Groups.Length );
			int count = _nextRead - first;
			var cancellation = _cancel.Token;
			_reading = GameTask.RunInThreadAsync( () => ReadBatch( first, count, cancellation ) );
		}
		if ( _batch is not null )
			PlaceBatch();
		if ( _reading is null && _batch is null && _nextRead == _plan.Groups.Length )
		{
			_reported = true;
			Log.Info( $"DXMD editor overview drew {_objects.Count:N0} placements. {_skipped:N0} placements use unsupported mesh or material data." );
		}
	}

	private void PlaceBatch()
	{
		long start = Stopwatch.GetTimestamp();
		while ( _nextModel < _batch.Length && Stopwatch.GetElapsedTime( start ).TotalMilliseconds < 4 )
		{
			var item = _batch[_nextModel];
			if ( item.Data is null )
			{
				_skipped += item.Group.Instances.Count;
				_nextModel++;
				continue;
			}
			if ( _model is null )
			{
				try
				{
					var entry = item.Group.Entry;
					var material = item.Group.MaterialOverride;
					var quality = item.Group.Vista ? DawnMaterialQuality.Preview : DawnMaterialQuality.Overview;
					_model = DawnModelLoader.Build( $"dxmd editor {entry.Id:x16}:{item.Group.Reflected}:{item.Group.Vista}:{item.Group.Basis?.GetHashCode():x8}:{material?.Id:x16}:{material?.Variant}", item.Data,
						index => DawnModelLoader.TryLoadMaterial( _ident, _catalog, entry, item.References, index, quality, material ), null );
				}
				catch ( Exception ex ) when ( ex is ArgumentException or InvalidDataException or NotSupportedException )
				{
					_skipped += item.Group.Instances.Count;
					_nextModel++;
					continue;
				}
			}
			var scenery = new SceneObject( _scene.SceneWorld, _model, item.Group.Instances[_nextInstance++] );
			scenery.Flags.IsStatic = true;
			scenery.Flags.CastShadows = _lighting is not null && !item.Group.Vista;
			_objects.Add( scenery );
			if ( _nextInstance == item.Group.Instances.Count )
			{
				_model = null;
				_nextInstance = 0;
				_nextModel++;
			}
		}
		if ( _nextModel == _batch.Length )
			_batch = null;
	}

	private Meshes[] ReadBatch( int first, int count, CancellationToken cancellation )
	{
		var batch = new Meshes[count];
		for ( int i = 0; i < count; ++i )
		{
			cancellation.ThrowIfCancellationRequested();
			var group = _plan.Groups[first + i];
			DawnPrimitive.ModelData preview = null;
			ulong[] references = null;
			try
			{
				var entry = group.Entry;
				references = _data.ReadReferences( entry );
				var original = _data.ReadModel( entry, _catalog, references, out _, vistaLod: group.Vista );
				if ( original.Sections.Count > 0 )
				{
					if ( group.Reflected )
						DawnModelLoader.ReflectSections( original );
					if ( group.Basis is { } basis )
						DawnModelLoader.BakePlacement( original, basis );
					preview = new( original.Sections, null );
				}
			}
			catch ( Exception ex ) when ( ex is IOException or InvalidDataException or NotSupportedException ) { }
			batch[i] = new( group, preview, references );
		}
		return batch;
	}

	private static Plan BuildPlan( DawnStaticDistrict layout, Vector3 spawn, CancellationToken cancellation )
	{
		var groups = new Dictionary<(DawnAssetCatalog.Entry Entry, bool Reflected, bool Vista, Numerics.Matrix4x4? Basis, DawnAssetCatalog.MaterialBinding MaterialOverride), Group>();
		var bounds = BBox.FromPositionAndSize( spawn, 512 );
		AddPlacements( layout.Cells, isVista: false );
		AddPlacements( layout.Vista, isVista: true );
		return new( groups.Values.OrderBy( group => group.Priority ).ThenByDescending( group => group.Instances.Count ).ToArray(), bounds );

		void AddPlacements( IReadOnlyDictionary<DawnStaticDistrict.Cell, List<DawnStaticDistrict.Placement>> cells, bool isVista )
		{
			foreach ( var (cell, parts) in cells )
				foreach ( var part in parts )
				{
					cancellation.ThrowIfCancellationRequested();
					if ( DawnStaticDistrict.IsCollisionGuide( part.Visual )
						|| (!isVista && (part == layout.SpawnFloor || part == layout.ElevatorFloor
						|| DawnCampaignSceneLoader.IsSeed( part, spawn, layout.StreamByFloor, cell.Height )))
						|| !DawnCampaignSceneLoader.TryModelPlacement( part.Transform, out var transform, out bool reflected, out var basis ) )
						continue;
					var key = (part.Visual, reflected, isVista, basis, part.MaterialOverride);
					if ( !groups.TryGetValue( key, out var group ) )
						groups.Add( key, group = new( part.Visual, reflected, isVista, basis, part.MaterialOverride, new(), isVista ? 3 : part.Priority ) );
					group.Instances.Add( transform );
					if ( !isVista )
						bounds = bounds.AddPoint( transform.Position );
				}
		}
	}

	public void Dispose()
	{
		_environment?.DetachCamera();
		_lighting?.Dispose();
		foreach ( var lighting in _cinematics )
			if ( lighting.IsValid() )
				lighting.Clear();
		_cancel.Cancel();
		_cancel.Dispose();
		if ( _scene.IsValid() )
			foreach ( var scenery in _objects )
				scenery.Delete();
		_objects.Clear();
	}
}
