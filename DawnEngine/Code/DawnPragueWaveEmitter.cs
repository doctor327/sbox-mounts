using System;
using Sandbox;

namespace DawnEngine;

/// <summary>Local, spatial wave samples for the opt-in Prague route preview.</summary>
public sealed class DawnPragueWaveEmitter : Component
{
	private const string Bank = "mount://dxmd/sounds/archive/00953bb54f1b4d34/";
	private static readonly string[] Waves =
	[
		"0000-pra_modern_district_sea_wave_01.vsnd",
		"0003-pra_modern_district_sea_wave_04.vsnd",
		"0005-pra_modern_district_sea_wave_06.vsnd",
		"0008-pra_modern_district_sea_wave_09.vsnd"
	];

	[Property] public float Loudness { get; set; } = 0.28f;
	private SoundHandle active;
	private SoundEvent pendingEvent;
	private TimeUntil next;
	private int variant;

	internal static void AddOriginalWaterfrontEmitter( GameObject root, DawnMapTemplate table,
		DawnAssetCatalog.Entry source, ulong[] references, DawnAssetCatalog catalog, System.Numerics.Vector3 origin )
	{
		const int WaveRow = 28887; // Paired Modern District TBLU labels this Sea_Wave3.
		if ( table.Count <= WaveRow || table[WaveRow].Hidden || !table[WaveRow].Local.HasValue )
			return;

		int index = table[WaveRow].Factory;
		if ( (uint)index >= (uint)references.Length || catalog.Resolve( source, references[index] )?.Id != 0x0068668eef6dcda2
			|| !table.TryWorld( WaveRow, out var waveSource ) )
			return;

		var position = waveSource.Translation - origin;
		var emitter = new GameObject( true, "Waterfront Wave Preview (Sea_Wave3)" )
		{
			Parent = root,
			WorldPosition = new Vector3( position.X, position.Y, position.Z ) * DawnModelLoader.UnitsPerMeter
		};
		emitter.AddComponent<DawnPragueWaveEmitter>();
	}

	protected override void OnEnabled()
	{
		next = 3.0f;
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || !next || active?.IsPlaying == true )
			return;

		next = 7.0f;
		string path = Bank + Waves[variant];
		variant = (variant + 1) % Waves.Length;
		if ( SoundFile.Load( path ) is not { IsValid: true } sample )
			return;

		pendingEvent = new SoundEvent
		{
			Sounds = [sample],
			Volume = Math.Clamp( Loudness, 0, 1 ),
			DistanceAttenuation = true,
			MinDistance = 80f,
			Distance = 1550f
		};
		active = Sound.Play( pendingEvent, WorldPosition );
	}

	protected override void OnDisabled()
	{
		active?.Stop();
		active = null;
		pendingEvent = null;
	}
}
