using System;
using System.Linq;
using Sandbox;
using Sandbox.Rendering;
using Sandbox.UI;

namespace DawnEngine;

[Hide]
public sealed class DawnSecurityTerminal : Component, Component.IPressable
{
	[Property] public uint PasswordKey { get; set; }
	[Property] public string[] Cameras { get; set; }
	[Property] public string[] AlarmGroups { get; set; }

	private const float FeedInterval = 1f / 12f;
	private static readonly Vector2 FeedSize = new( 480f, 270f );
	private DawnDistrictStreamer _district;
	private PlayerController _operator;
	private bool _savedMovement;
	private bool _savedLook;
	private GameObject _interface;
	private Panel _content;
	private bool _authorized;
	private int _cameraIndex;
	private DawnSecurityCameraController _camera;
	private Texture _feedTexture;
	private Panel _feedPanel;
	private Label _feedStatus;
	private float _nextCapture;

	private string SelectedCamera => Cameras[_cameraIndex];
	internal string MonitoredCamera => _authorized && _interface.IsValid() && _district.IsValid()
		&& !_district.IsCameraDisabled( SelectedCamera ) ? SelectedCamera : null;

	bool IPressable.CanPress( IPressable.Event e ) => Game.IsPlaying && Networking.IsHost && e.Source is PlayerController { Active: true, IsProxy: false }
		&& !_interface.IsValid() && Cameras is { Length: > 0 } && Password() is not null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => new( "Security hub", "computer", null );

	bool IPressable.Press( IPressable.Event e )
	{
		if ( !((IPressable)this).CanPress( e ) || e.Source is not PlayerController player )
			return false;
		_district = GetComponentInParent<DawnDistrictStreamer>();
		if ( !_district.IsValid() || !_district.TryUseSecurityTerminal( this ) )
			return false;

		_operator = player;
		_savedMovement = player.UseInputControls;
		_savedLook = player.UseLookControls;
		player.UseInputControls = false;
		player.UseLookControls = false;
		_interface = new GameObject( player.GameObject, true, "Security hub controls" ) { NetworkMode = NetworkMode.Never };
		_interface.AddComponent<DawnSecurityInput>().Controller = player;
		var screen = _interface.AddComponent<ScreenPanel>();
		screen.ZIndex = 100;
		var panel = screen.GetPanel();
		if ( !panel.IsValid() )
		{
			Close();
			return false;
		}
		BuildInterface( panel );
		return true;
	}

	private static GameMount MountedGame => Sandbox.Mounting.Directory.Get( "dxmd" ) as GameMount;
	private string Password() => MountedGame?.GetSecurityPassword( PasswordKey );

	internal bool Authenticate( string attempt )
	{
		if ( !_interface.IsValid() || !_operator.IsValid() || Password() is not { } code || !string.Equals( attempt?.Trim(), code, StringComparison.OrdinalIgnoreCase ) )
			return false;
		_authorized = true;
		ShowControls();
		return true;
	}

	internal void ToggleCameras()
	{
		if ( !_authorized || !_district.IsValid() )
			return;
		bool disable = !Cameras.All( _district.IsCameraDisabled );
		foreach ( var camera in Cameras )
			_district.SetCameraDisabled( camera, disable );
		ShowControls();
	}

	private void ToggleSelectedCamera()
	{
		if ( !_authorized || !_district.IsValid() )
			return;
		_district.SetCameraDisabled( SelectedCamera, !_district.IsCameraDisabled( SelectedCamera ) );
		ShowControls();
	}

	internal void ToggleAlarms()
	{
		if ( !_authorized || !_district.IsValid() || AlarmGroups is not { Length: > 0 } )
			return;
		bool disable = !AlarmGroups.All( _district.IsAlarmDisabled );
		foreach ( var group in AlarmGroups )
			_district.SetAlarmDisabled( group, disable );
		ShowControls();
	}

	private void BuildInterface( Panel screen )
	{
		var overlay = screen.AddChild<Panel>();
		overlay.Style.Width = Length.Percent( 100 );
		overlay.Style.Height = Length.Percent( 100 );
		overlay.Style.AlignItems = Align.Center;
		overlay.Style.JustifyContent = Justify.Center;
		overlay.Style.PointerEvents = PointerEvents.All;
		overlay.Style.BackgroundColor = new Color( 0.018f, 0.025f, 0.04f, 0.68f );

		_content = overlay.AddChild<Panel>();
		_content.Style.Width = Length.Percent( 92 );
		_content.Style.MaxWidth = 360f;
		_content.Style.Padding = 20f;
		_content.Style.FlexDirection = FlexDirection.Column;
		_content.Style.BackgroundColor = new Color( 0.07f, 0.09f, 0.12f );
		_content.Style.FontColor = Color.White;
		_content.Style.FontSize = 17f;

		AddTitle();
		var password = _content.AddChild<TextEntry>();
		password.Placeholder = "Password";
		password.Style.Height = 42f;
		password.Style.Padding = 8f;
		password.Style.BackgroundColor = new Color( 0.16f, 0.19f, 0.23f );
		var status = _content.AddChild<Label>();
		AddButton( "Log in", () =>
		{
			if ( !Authenticate( password.Text ) )
				status.Text = "Incorrect password";
		} );
		AddButton( "Close", Close );
		password.Focus();
	}

	private void ShowControls()
	{
		if ( !_content.IsValid() )
			return;
		DetachFeedImage();
		_content.DeleteChildren();
		_content.Style.MaxWidth = 520f;
		AddTitle();
		AddFeed();
		AddButton( _district.IsCameraDisabled( SelectedCamera ) ? "Enable this camera" : "Disable this camera", ToggleSelectedCamera );
		if ( Cameras.Length > 1 )
			AddButton( Cameras.All( _district.IsCameraDisabled ) ? "Enable cameras" : "Disable cameras", ToggleCameras );
		if ( AlarmGroups is { Length: > 0 } )
			AddButton( AlarmGroups.All( _district.IsAlarmDisabled ) ? "Enable alarms" : "Disable alarms", ToggleAlarms );
		AddButton( "Close", Close );
	}

	private void AddFeed()
	{
		_feedPanel = _content.AddChild<Panel>();
		_feedPanel.Style.Width = Length.Percent( 100 );
		_feedPanel.Style.AspectRatio = FeedSize.x / FeedSize.y;
		_feedPanel.Style.AlignItems = Align.Center;
		_feedPanel.Style.JustifyContent = Justify.Center;
		_feedPanel.Style.BackgroundColor = new Color( 0.025f, 0.030f, 0.035f );
		_feedPanel.Style.BackgroundSizeX = Length.Percent( 100 );
		_feedPanel.Style.BackgroundSizeY = Length.Percent( 100 );
		_feedStatus = _feedPanel.AddChild<Label>();
		_feedStatus.Text = _district.IsCameraDisabled( SelectedCamera ) ? "Camera disabled" : "Connecting…";

		if ( Cameras.Length == 1 )
			return;
		var channels = _content.AddChild<Panel>();
		for ( int i = 0; i < Cameras.Length; i++ )
		{
			int channel = i;
			var button = AddButton( $"Camera {channel + 1}", () =>
			{
				if ( _authorized && _cameraIndex != channel )
				{
					_cameraIndex = channel;
					_camera = null;
					ShowControls();
				}
			}, channels );
			button.Style.FlexGrow = 1;
			button.Style.JustifyContent = Justify.Center;
			if ( channel == _cameraIndex )
				button.Style.BackgroundColor = new Color( 0.32f, 0.40f, 0.49f );
		}
	}

	private void UpdateFeed()
	{
		if ( !_feedPanel.IsValid() || Time.Now < _nextCapture )
			return;
		_nextCapture = Time.Now + FeedInterval;

		string name = MonitoredCamera;
		if ( name is null )
		{
			SetFeed( "Camera disabled" );
			return;
		}
		if ( _district.SecurityCameraPosition( name ) is not { } cameraPosition )
		{
			SetFeed( "Camera unavailable" );
			return;
		}
		if ( !_district.IsSecurityViewReady( cameraPosition ) )
		{
			SetFeed( "Connecting…" );
			return;
		}

		if ( !_camera.IsValid() )
			_camera = Scene.GetAllComponents<DawnSecurityCameraController>().FirstOrDefault( camera => camera.GameObject.Name == name );
		if ( !_camera.IsValid() || !_camera.TryGetLens( out var lens, out var direction ) || Scene.Camera is not { IsValid: true } viewer )
		{
			SetFeed( "Connecting…" );
			return;
		}

		_feedTexture ??= Texture.CreateRenderTarget( "DXMD security feed", ImageFormat.RGBA8888, FeedSize );
		var view = new ViewSetup
		{
			Transform = new Transform( lens, Rotation.LookAt( direction ) ),
			FieldOfView = DawnSecurityCameraController.FieldOfView,
			ZNear = 2f,
			ZFar = DawnSecurityCameraController.SightRange,
			EnableUI = false,
			EnableDebugOverlays = false,
			EnablePostprocessing = false,
			ViewHash = StringComparer.Ordinal.GetHashCode( name )
		};
		if ( viewer.RenderToTexture( _feedTexture, view ) )
			SetFeed( string.Empty, _feedTexture );
	}

	private void SetFeed( string status, Texture texture = null )
	{
		if ( _feedPanel.Style.BackgroundImage != texture )
			_feedPanel.Style.BackgroundImage = texture;
		if ( _feedStatus.Text != status )
			_feedStatus.Text = status;
	}

	private void DetachFeedImage()
	{
		if ( _feedPanel.IsValid() )
			_feedPanel.Style.BackgroundImage = null;
		_feedPanel = null;
		_feedStatus = null;
	}

	private void AddTitle()
	{
		var title = _content.AddChild<Label>();
		title.Text = "Security hub";
		title.Style.MarginBottom = 12f;
	}

	private Button AddButton( string text, Action action, Panel parent = null )
	{
		var button = (parent ?? _content).AddChild<Button>();
		button.Text = text;
		button.AddEventListener( "onclick", action );
		button.Style.Height = 40f;
		button.Style.Padding = 8f;
		button.Style.MarginTop = 8f;
		button.Style.BackgroundColor = new Color( 0.19f, 0.26f, 0.34f );
		return button;
	}

	protected override void OnUpdate()
	{
		if ( _operator is null )
			return;
		if ( !_interface.IsValid() || !_operator.IsValid() || !_operator.Active || WorldPosition.Distance( _operator.EyePosition ) > 124f )
		{
			Close();
			return;
		}
		UpdateFeed();
	}

	protected override void OnDisabled() => Close();

	private void Close()
	{
		DetachFeedImage();
		_feedTexture?.Dispose();
		_feedTexture = null;
		_camera = null;
		_cameraIndex = 0;
		_nextCapture = 0f;
		if ( _interface.IsValid() )
			_interface.Destroy();
		_interface = null;
		_content = null;
		if ( _operator.IsValid() )
		{
			_operator.UseInputControls = _savedMovement;
			_operator.UseLookControls = _savedLook;
		}
		_operator = null;
		_authorized = false;
		if ( _district.IsValid() )
			_district.ReleaseSecurityTerminal( this );
		_district = null;
	}
}

[Hide]
public sealed class DawnSecurityInput : Component, PlayerController.IEvents
{
	internal PlayerController Controller { get; set; }

	void PlayerController.IEvents.PreInput()
	{
		if ( !Controller.IsValid() )
			return;
		Controller.UseInputControls = false;
		Controller.UseLookControls = false;
		Controller.WishVelocity = Vector3.Zero;
	}
}
