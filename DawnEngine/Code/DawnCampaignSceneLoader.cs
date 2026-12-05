using System;
using System.IO;
using Sandbox;
using Sandbox.Mounting;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed class DawnCampaignSceneLoader( DawnCampaignMap map ) : SceneLoader<GameMount>
{
	private const float InitialRadius = 12f;

	public override string Title => map.Title;

	protected override void BuildScene()
	{
		var district = Host.GetCampaignLayout( map.Ident );
		var originalFloor = district.SpawnFloor;
		var entry = FindSpawn( district );
		var spawn = entry.Position;
		var root = new GameObject( true, map.Title ) { NetworkMode = NetworkMode.Never };
		var seed = new GameObject( root, true, "Spawn surroundings" ) { NetworkMode = NetworkMode.Never };
		var models = new DawnDistrictModels( Host );
		if ( !models.Place( seed, originalFloor, out bool floorCollision ) || !floorCollision )
			throw new InvalidDataException( $"The spawn floor collider for '{map.Title}' could not be created." );
		if ( district.ElevatorFloor is { } landing && (!models.Place( seed, landing, out bool landingCollision ) || !landingCollision) )
			throw new InvalidDataException( $"The elevator landing collider for '{map.Title}' could not be created." );

		var center = DawnStaticDistrict.CellAt( spawn.x / DawnModelLoader.UnitsPerMeter, spawn.y / DawnModelLoader.UnitsPerMeter );
		int height = DawnStaticDistrict.FloorAt( spawn.z / DawnModelLoader.UnitsPerMeter );
		for ( int x = -1; x <= 1; ++x )
			for ( int y = -1; y <= 1; ++y )
			{
				var cell = new DawnStaticDistrict.Cell( center.X + x, center.Y + y );
				if ( !district.StreamByFloor )
				{
					PlaceSeed( cell );
					continue;
				}
				PlaceSeed( cell with { Height = DawnStaticDistrict.SharedHeight } );
				for ( int z = height - DawnStaticDistrict.FloorRadius; z <= height + DawnStaticDistrict.FloorRadius; ++z )
					PlaceSeed( cell with { Height = z } );
			}

		var spawnObject = new GameObject( root, true, $"{map.Title} Spawn" )
		{
			WorldPosition = spawn,
			WorldRotation = entry.Rotation
		};
		spawnObject.AddComponent<SpawnPoint>().Priority = 10;
		var streamer = root.AddComponent<DawnDistrictStreamer>();
		streamer.MapIdent = map.Ident;
		streamer.SpawnPosition = spawn;
		AddCinematicLighting( root, streamer, district );

		var ambient = new GameObject( root, true, "District Ambient Light" );
		ambient.AddComponent<AmbientLight>().Color = district.Lights.Count > 0 ? new Color( 0.12f, 0.12f, 0.12f ) : Color.White * 0.45f;
		if ( map.AuthoredLighting && !Application.IsDedicatedServer )
			AddIndirectLighting( root, district );
		if ( district.Mission?.Environment is not null && !Application.IsDedicatedServer )
		{
			var fallback = new GameObject( root, true, "Environment reflection" );
			var reflection = fallback.AddComponent<EnvmapProbe>();
			reflection.Enabled = false;
			reflection.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
			reflection.Projection = SceneCubemap.ProjectionMode.Sphere;
			reflection.Priority = -1;
			reflection.Bounds = new BBox( new Vector3( -1000000f ), new Vector3( 1000000f ) );
			var environment = root.AddComponent<DawnEnvironmentLighting>();
			environment.GlobalReflection = reflection;
			streamer.EnvironmentLighting = environment;
		}
		if ( district.Lights.Count == 0 )
		{
			var sun = new GameObject( root, true, "District Daylight" ) { WorldRotation = Rotation.From( 48, 40, 0 ) };
			sun.AddComponent<DirectionalLight>().SkyColor = Color.White * 0.55f;
		}
		Log.Info( $"{map.Title} indexed {district.Placements} placements, {district.Cells.Count} local sectors, {district.Vista.Count} skyline sectors, {district.Lights.Count} lights and {district.ScenarioLayers.Count} conditional overlays. {district.UnsupportedFactories} factories need additional format support." );

		void PlaceSeed( DawnStaticDistrict.Cell cell )
		{
			if ( !district.Cells.TryGetValue( cell, out var parts ) )
				return;
			foreach ( var part in parts )
				if ( part != originalFloor && part != district.ElevatorFloor && IsSeed( part, spawn, district.StreamByFloor, cell.Height ) )
					models.Place( seed, part, out _ );
		}
	}

	private static void AddCinematicLighting( GameObject root, DawnDistrictStreamer streamer, DawnStaticDistrict district )
	{
		if ( district.Cinematics.Count == 0 )
			return;
		var group = new GameObject( root, true, "Cinematic lighting" ) { NetworkMode = NetworkMode.Never };
		foreach ( var sequence in district.Cinematics )
		{
			var node = new GameObject( group, false, sequence.Name ) { NetworkMode = NetworkMode.Never };
			var lighting = node.AddComponent<DawnCinematicLighting>();
			lighting.District = streamer;
			lighting.SequenceId = sequence.Id;
		}
	}

	private void AddIndirectLighting( GameObject root, DawnStaticDistrict district )
	{
		if ( district.Irradiance is { } volume
			&& Texture.Load( $"mount://{Host.Ident}/{DawnIrradianceVolumeLoader.ResourcePath( map.Ident )}" ) is { IsValid: true, IsError: false } irradiance )
		{
			var min = ToSceneUnits( volume.Grid.Min );
			var max = ToSceneUnits( volume.Grid.Max );
			var center = (min + max) * 0.5f;
			var node = new GameObject( root, false, "Baked indirect light" ) { LocalPosition = center };
			var probe = node.AddComponent<LightProbeVolume>();
			probe.Bounds = new BBox( min - center, max - center );
			probe.Texture = irradiance;
			node.Enabled = true;
		}

		if ( district.Reflections.Count == 0 )
			return;
		var group = new GameObject( root, true, "Baked reflections" );
		foreach ( var reflection in district.Reflections )
		{
			if ( Texture.Load( $"mount://{Host.Ident}/{reflection.Image.MountPath}" ) is not { IsValid: true, IsError: false } texture )
				continue;
			float radius = reflection.Radius * DawnModelLoader.UnitsPerMeter;
			var size = new Vector3( radius );
			var node = new GameObject( group, false, "Reflection probe" ) { LocalPosition = ToSceneUnits( reflection.Position ) };
			var probe = node.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
			probe.Texture = texture;
			probe.Bounds = new BBox( -size, size );
			probe.Projection = SceneCubemap.ProjectionMode.Sphere;
			probe.Priority = 100 - Math.Min( 100, (int)reflection.Radius );
			probe.Feathering = radius * 0.2f;
			node.Enabled = true;
		}

		static Vector3 ToSceneUnits( Numerics.Vector3 meters ) => new Vector3( meters.X, meters.Y, meters.Z ) * DawnModelLoader.UnitsPerMeter;
	}

	private Transform FindSpawn( DawnStaticDistrict district )
	{
		if ( district.Mission is { } mission )
		{
			var source = mission.Start;
			source.Translation -= district.Origin;
			if ( !TryPlacement( source, out var authored, out bool mirrored ) || mirrored )
				throw new InvalidDataException( $"The authored entry transform for '{map.Title}' is invalid." );
			return authored;
		}
		var rotation = Rotation.FromYaw( map.SpawnYaw );
		if ( map.SpawnPosition is { } original )
		{
			var local = original - district.Origin;
			var position = new Vector3( local.X, local.Y, local.Z ) * DawnModelLoader.UnitsPerMeter;
			return new( position + Vector3.Up * 40f, rotation );
		}

		var floor = district.SpawnFloor;
		if ( !TryPlacement( floor.Transform, out var ground, out bool reflected ) || reflected
			|| DawnPraguePreviewLoader.FindSpawnSurface( Host.Data, Host.Catalog, floor.Visual ) is not { } point )
			throw new InvalidDataException( $"The original spawn surface for '{map.Title}' could not be resolved." );
		return new( ground.PointToWorld( point ) + Vector3.Up * 40f, rotation );
	}

	internal static bool IsSeed( DawnStaticDistrict.Placement part, Vector3 spawn, bool streamByFloor, int heightBand )
	{
		if ( streamByFloor && heightBand != DawnStaticDistrict.SharedHeight
			&& Math.Abs( (long)heightBand - DawnStaticDistrict.FloorAt( spawn.z / DawnModelLoader.UnitsPerMeter ) ) > DawnStaticDistrict.FloorRadius )
			return false;

		float x = part.Transform.M41 - spawn.x / DawnModelLoader.UnitsPerMeter;
		float y = part.Transform.M42 - spawn.y / DawnModelLoader.UnitsPerMeter;
		float z = part.Transform.M43 - spawn.z / DawnModelLoader.UnitsPerMeter;
		// SceneFile can serialize mounted models. A mesh with baked placement scale
		// is built by the streamer when its sector is needed.
		return x * x + y * y + z * z <= InitialRadius * InitialRadius && TryPlacement( part.Transform, out _, out _ );
	}

	internal static bool TryModelPlacement( Numerics.Matrix4x4 source, out Transform transform, out bool reflected, out Numerics.Matrix4x4? basis )
	{
		basis = null;
		if ( TryPlacement( source, out transform, out reflected ) )
			return true;

		// Nested non-uniform transforms can have shear. Bake the linear part into
		// the model and keep the authored translation on the scene object.
		float determinant = source.GetDeterminant();
		if ( !float.IsFinite( determinant ) || MathF.Abs( determinant ) <= 1e-6f || !float.IsFinite( source.Translation.LengthSquared() ) )
			return false;
		reflected = false;
		var position = source.Translation;
		source.Translation = Numerics.Vector3.Zero;
		basis = source;
		transform = new Transform( new Vector3( position.X, position.Y, position.Z ) * DawnModelLoader.UnitsPerMeter );
		return true;
	}

	internal static bool TryPlacement( Numerics.Matrix4x4 source, out Transform transform, out bool reflected )
	{
		reflected = source.GetDeterminant() < 0f;
		if ( reflected )
			source = Numerics.Matrix4x4.CreateScale( 1f, -1f, 1f ) * source;

		transform = default;
		if ( !Numerics.Matrix4x4.Decompose( source, out var scale, out var q, out var position )
			|| scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0 )
			return false;

		transform = new( new Vector3( position.X, position.Y, position.Z ) * DawnModelLoader.UnitsPerMeter,
			new Rotation( q.X, q.Y, q.Z, q.W ), new Vector3( scale.X, scale.Y, scale.Z ) );
		return true;
	}
}
