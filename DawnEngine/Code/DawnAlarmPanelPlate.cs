using System;
using Sandbox;

namespace DawnEngine;

[Hide]
public sealed class DawnAlarmPanelPlate : Component
{
	private SkinnedModelRenderer _renderer;
	private SoundHandle _motionSound;
	private bool _open;

	protected override void OnStart()
	{
		_renderer = GetComponent<SkinnedModelRenderer>();
		if ( !_renderer.IsValid() )
			return;
		_renderer.UseAnimGraph = false;
		_renderer.Sequence.Name = DawnAlarmPanel.CloseClip;
		_renderer.Sequence.Looping = false;
		_renderer.Sequence.Time = _renderer.Sequence.Duration;
		_renderer.PlaybackRate = 0f;
	}

	internal bool SetOpen( bool open, bool audible = true )
	{
		if ( !_renderer.IsValid() || _open == open )
			return false;

		var sequence = _renderer.Sequence;
		float progress = sequence.Duration > 0f ? Math.Clamp( sequence.Time / sequence.Duration, 0f, 1f ) : 1f;
		sequence.Name = open ? DawnAlarmPanel.OpenClip : DawnAlarmPanel.CloseClip;
		sequence.Looping = false;
		sequence.Time = sequence.Duration * (1f - progress);
		_renderer.PlaybackRate = 1f;
		_open = open;

		_motionSound?.Stop();
		if ( audible && !Application.IsDedicatedServer )
		{
			var bank = FormattableString.Invariant( $"archive/{(open ? DawnAlarmPanel.OpenBank : DawnAlarmPanel.CloseBank):x16}.pc_fsb" );
			var sampleName = open ? "alarm_panel_a_open" : "alarm_panel_a_close";
			if ( SoundFile.Load( "mount://dxmd/" + DawnSoundLoader.GetMountPath( bank, 0, sampleName ) ) is { IsValid: true } sample )
			{
				var motion = new SoundEvent { Sounds = [sample], Volume = 0.8f, DistanceAttenuation = true, MinDistance = 24f, Distance = 180f };
				_motionSound = Sound.Play( motion, WorldPosition );
			}
		}
		return true;
	}

	protected override void OnDisabled() => _motionSound?.Stop();
}
