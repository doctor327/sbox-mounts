using System;
using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace DawnEngine;

internal sealed class DawnSoundLoader( Func<Stream> open, uint codec, DawnSoundBank.Sample sample ) : ResourceLoader<GameMount>
{
	// FromOgg decodes the entire sound before creating the native resource.
	// Do not expose a multi-hour ambience as an in-memory asset.
	private const long MaxDecodedBytes = 64L * 1024 * 1024;

	public static bool CanLoad( uint codec, DawnSoundBank.Sample sample )
	{
		if ( (long)sample.Frames * sample.Channels * sizeof( float ) > MaxDecodedBytes )
			return false;

		return codec is DawnSoundBank.Pcm16 || (codec is DawnSoundBank.Vorbis
			&& sample.SetupId is uint setup && DawnVorbisSetup.Supports( setup ));
	}

	protected override object Load()
	{
		using var stream = open();
		var loopStart = sample.LoopStart >= 0 && sample.LoopEnd > sample.LoopStart && sample.LoopEnd <= sample.Frames
			? sample.LoopStart : -1;
		var loopEnd = loopStart >= 0 ? sample.LoopEnd : 0;
		return codec switch
		{
			DawnSoundBank.Pcm16 => SoundFile.FromPcm( Path, DawnSoundBank.ReadPcm16( stream, sample ), new SoundFile.PcmOptions
			{
				Channels = sample.Channels,
				Rate = (uint)sample.Rate,
				Bits = 16,
				LoopStart = loopStart,
				LoopEnd = loopEnd
			} ),
			DawnSoundBank.Vorbis => SoundFile.FromOgg( Path, DawnVorbis.ReadOgg( stream, sample ).Ogg, new SoundFile.LoadOptions
			{
				LoopStart = loopStart,
				LoopEnd = loopEnd
			} ),
			_ => throw new NotSupportedException( $"Unsupported Dawn audio codec {codec}." )
		};
	}

	public static string GetMountPath( string bankPath, int index, string sampleName )
	{
		var bank = System.IO.Path.ChangeExtension( bankPath, null ).ToLowerInvariant();
		Span<char> safeName = stackalloc char[Math.Min( sampleName.Length, 64 )];
		for ( int i = 0; i < safeName.Length; ++i )
		{
			char ch = char.ToLowerInvariant( sampleName[i] );
			safeName[i] = ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' ? ch : '_';
		}

		return $"sounds/{bank}/{index:D4}-{safeName.ToString()}.vsnd";
	}
}
