using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Rendering;

namespace DawnEngine;

internal sealed class DawnColorCorrection : IDisposable
{
	private readonly Dictionary<DawnColorGrade, Texture> _luts = new();
	private Texture _identity;
	private CameraComponent _camera;
	private CommandList _commands;
	private RenderAttributes _attributes;
	private DawnEnvironmentLayout.Grading _current, _previous;
	private float _mix = float.NaN;

	internal void Update( CameraComponent camera, DawnEnvironmentLayout.Grading current, DawnEnvironmentLayout.Grading previous, float mix )
	{
		if ( !camera.IsValid() || (!current.IsActive && (mix >= 1f || !previous.IsActive)) )
		{
			Detach();
			return;
		}

		if ( _commands is null )
		{
			var shader = Material.FromShader( "shaders/dawnengine/color_correction.shader" );
			if ( shader is not { IsValid: true, IsError: false } )
				return;
			_attributes = new();
			_commands = new( "Dawn color correction" );
			_commands.Attributes.GrabFrameTexture( "ColorBuffer" );
			_commands.Blit( shader, _attributes );
		}
		if ( camera != _camera )
		{
			Detach();
			_camera = camera;
			_camera.AddCommandList( _commands, Stage.AfterPostProcess );
		}

		if ( _current != current || float.IsNaN( _mix ) )
		{
			SetLuts( current, "DawnGradeNear", "DawnGradeFar", "DawnGradeRange" );
			_current = current;
		}
		if ( mix < 1f && (_previous != previous || _mix >= 1f || float.IsNaN( _mix )) )
		{
			SetLuts( previous, "DawnGradePreviousNear", "DawnGradePreviousFar", "DawnGradePreviousRange" );
			_previous = previous;
		}
		if ( _mix != mix )
		{
			_mix = mix;
			_attributes.Set( "DawnGradeMix", mix );
		}
	}

	private void SetLuts( DawnEnvironmentLayout.Grading grade, string near, string far, string range )
	{
		_attributes.Set( near, Load( grade.Near ) );
		_attributes.Set( far, Load( grade.Far ) );
		_attributes.Set( range, new Vector4( grade.Start * DawnModelLoader.UnitsPerMeter,
			MathF.Max( grade.Start, grade.End ) * DawnModelLoader.UnitsPerMeter, grade.Near == grade.Far ? 0f : 1f, 0f ) );
	}

	private Texture Load( DawnColorGrade grade )
	{
		if ( grade is null )
			return _identity ??= Bake( null );
		if ( !_luts.TryGetValue( grade, out var texture ) )
			_luts.Add( grade, texture = Bake( grade ) );
		return texture;
	}

	private static Texture Bake( DawnColorGrade grade ) =>
		Texture.CreateVolume( DawnColorGrade.LutSize, DawnColorGrade.LutSize, DawnColorGrade.LutSize, ImageFormat.RGBA16161616F )
			.WithStaticUsage().WithData( DawnColorGrade.Bake( grade ) ).Finish();

	internal void Detach()
	{
		if ( _camera.IsValid() )
			_camera.RemoveCommandList( _commands );
		_camera = null;
	}

	public void Dispose()
	{
		Detach();
		_commands?.Reset();
		foreach ( var texture in _luts.Values )
			texture.Dispose();
		_luts.Clear();
		_identity?.Dispose();
	}
}
