using System;
using Sandbox;
using Numerics = System.Numerics;

namespace DawnEngine;

[Hide]
public sealed class DawnEnvironmentLighting : Component
{
	[Property] public EnvmapProbe GlobalReflection { get; set; }

	private const float TransitionSeconds = 1f;
	private DawnEnvironmentLayout.Profile? _profile;
	private DawnEnvironmentLayout.Grading _previousGrade;
	private DawnColorCorrection _colorCorrection;
	private float _previousIrradiance, _irradiance, _blend;
	internal string ActiveArea => _profile?.Name;

	internal void UpdateEnvironment( DawnStaticDistrict district, Vector3 eye, CameraComponent camera )
	{
		if ( district.Mission?.Environment is not { } environment || Application.IsDedicatedServer )
			return;

		var position = eye / DawnModelLoader.UnitsPerMeter;
		var selected = environment.At( new Numerics.Vector3( position.x, position.y, position.z ) + district.Origin );
		bool changed = _profile != selected;
		if ( changed )
		{
			_previousGrade = _profile?.ColorGrading ?? selected.ColorGrading;
			_previousIrradiance = _profile.HasValue ? _irradiance : selected.IrradiancePower;
			_blend = _profile.HasValue ? 0f : 1f;
			if ( _profile?.Diffuse != selected.Diffuse || _profile?.Specular != selected.Specular )
				ApplyCubemaps( selected );
			_profile = selected;
		}

		_blend = Math.Min( 1f, _blend + RealTime.Delta / TransitionSeconds );
		float irradiance = _previousIrradiance + (selected.IrradiancePower - _previousIrradiance) * _blend;
		if ( changed || _irradiance != irradiance )
		{
			_irradiance = irradiance;
			Scene.RenderAttributes.Set( "DawnEnvironmentIrradiance", _irradiance );
		}
		if ( selected.ColorGrading.IsActive )
			_colorCorrection ??= new();
		_colorCorrection?.Update( camera, selected.ColorGrading, _previousGrade, selected.ColorGrading == _previousGrade ? 1f : _blend );
	}

	internal void DetachCamera() => _colorCorrection?.Detach();

	protected override void OnDestroy() => _colorCorrection?.Dispose();

	private void ApplyCubemaps( DawnEnvironmentLayout.Profile profile )
	{
		var diffuse = profile.Diffuse;
		var diffuseImage = Load( diffuse );
		var tint = diffuse.Tint * diffuse.Power;
		Scene.RenderAttributes.Set( "DawnEnvironmentEnabled", 1f );
		Scene.RenderAttributes.Set( "DawnEnvironmentDiffuseTint", new Vector4( tint.X, tint.Y, tint.Z, diffuseImage is not null ? 1f : 0f ) );
		if ( diffuseImage is not null )
			Scene.RenderAttributes.Set( "DawnEnvironmentDiffuse", diffuseImage );

		if ( !GlobalReflection.IsValid() )
			return;
		var specular = profile.Specular;
		var reflection = Load( specular );
		if ( reflection is not null )
		{
			var color = specular.Tint * specular.Power;
			GlobalReflection.Texture = reflection;
			GlobalReflection.TintColor = new Color( color.X, color.Y, color.Z );
		}
		GlobalReflection.Enabled = reflection is not null;
	}

	private static Texture Load( DawnEnvironmentLayout.Cubemap cube ) => cube is { Source: { } source, Power: > 0f }
		&& Texture.Load( $"mount://dxmd/{source.MountPath}" ) is { IsValid: true, IsError: false, Depth: 6 } texture ? texture : null;
}
