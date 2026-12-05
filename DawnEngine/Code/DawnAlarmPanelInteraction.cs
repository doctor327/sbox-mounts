using System.Linq;
using Sandbox;

namespace DawnEngine;

[Hide]
public sealed class DawnAlarmPanelInteraction : Component, Component.IPressable
{
	[Property] public string AlarmGroup { get; set; }
	private DawnAlarmPanelPlate _plate;
	private PlayerController _operator;

	bool IPressable.CanPress( IPressable.Event e ) => Game.IsPlaying && Networking.IsHost && e.Source is PlayerController && !_operator.IsValid();

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		bool alarmed = GetComponentInParent<DawnDistrictStreamer>()?.IsSecurityAlarmActive( AlarmGroup ) == true;
		return new( "Alarm panel", "lock", alarmed ? "Alarm active" : null );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( !((IPressable)this).CanPress( e ) || e.Source is not PlayerController player )
			return false;
		if ( !_plate.IsValid() )
			_plate = Scene.GetAllComponents<DawnAlarmPanelPlate>().FirstOrDefault( plate => plate.GameObject.Name == GameObject.Name );
		if ( !_plate.IsValid() || !_plate.SetOpen( true ) )
			return false;
		_operator = player;
		return true;
	}

	bool IPressable.Pressing( IPressable.Event e ) => _operator.IsValid() && e.Source == _operator && _plate.IsValid();

	void IPressable.Release( IPressable.Event e )
	{
		if ( e.Source == _operator )
			EndInteraction();
	}

	protected override void OnUpdate()
	{
		if ( _operator is not null && !_operator.IsValid() )
			EndInteraction();
	}

	protected override void OnDisabled() => EndInteraction( audible: false );

	private void EndInteraction( bool audible = true )
	{
		if ( _plate.IsValid() )
			_plate.SetOpen( false, audible );
		_operator = null;
	}
}
