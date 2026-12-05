using System.Collections.Generic;
using Numerics = System.Numerics;

namespace DawnEngine;

internal sealed record DawnCampaignMap( string Ident, string Title, ulong[] Layers, int SpawnRow, ulong SpawnModel,
	Numerics.Vector3? SpawnPosition, float SpawnYaw, ulong MissionMaster = 0, string EntryMarker = null, ulong[] VistaLayers = null,
	DawnMapMission.ElevatorLink Elevator = null, bool StreamByFloor = false, bool AuthoredLighting = false )
{
	public string ScenePath => $"maps/{Ident}.scene";

	// Each map begins with the layer containing its verified spawn. The other entries are the
	// original master and base-geometry layers in the same source coordinate system.
	public static IReadOnlyList<DawnCampaignMap> Maps =>
	[
		new( "dubai", "Dubai",
		[
			0x0097db060cf8db36, // Penthouse
			0x00377a048acd57c6, // Dubai master
			0x000f91dc1e16a29a, 0x00b1119d5ed440c1, // Rooftop and its props
			0x001235133c994b1d, // Penthouse props
			0x00889417b5647566, // Atrium
			0x00d7ed45312fbc53, 0x00ccda94fac726e3, // Vista
			0x0069b91cf195919e // Hotel
		], 3075, 0x00af4c6c0a74112a, new( 233f, -12f, 346.9179f ), 0f ),

		new( "prague", "Prague",
		[
			0x0096e1c53b6e7d3a, // Modern District
			0x003dd92ba4f75e72, // Prague master
			0x006f796aff8c298a, 0x000634766057f908, // West and East Streets
			0x00cd12e722c750a4, 0x00921e5d7561ae8e, // Old District and Poor District
			0x000f3fc411c079d0, 0x006600a3b3989fca, // Palisade bank and vault
			0x0095eb5c6911e948, 0x00f6182bafe1318c, 0x008b8eddd1037873, // Sewers
			0x00c56f1e1b1adff5, 0x003cea0db3de762f, // Dvali Theater and Otar's casino
			0x0052c807577661d9, 0x002864050c7ff45e, 0x0040695e6d11c821, // Chikane, information centre, TF29
			0x008f54d8b256d0c2, 0x00b9685877b0099a, 0x00f727d2191e1d9b // Allison, Koller, safehouse
		], 24524, 0x00fc0e8c81540a97, null, -80f ),

		new( "nsn", "NSN",
		[
			0x00fa16b93adbc18c // NSN master
		], 140, 0x0028f71b2618fde4, new( 0.1360f, 2.5967f, -430.4345f ), 0f ),

		new( "golem_city", "Golem City",
		[
			0x00f73f24996fc63f, // Social Hub
			0x00af84a89d388616, // Golem City master
			0x00ea61154c8dabdc, // Transition
			0x00903af345a08af2, 0x003dfb6d97b128be, // ARC quarters and operations
			0x008e73d3af51e17e, 0x00f54d953a212057 // Escape and vista
		], 15167, 0x00dae267a2e3d0ee, new( -88f, 23f, -7.92f ), 90f ),

		new( "garm", "G.A.R.M.",
		[
			0x0034135f30c73882, // Hangars
			0x0086a2ea31241a89, // Swiss Alps master
			0x0068e8cc1cc13cd5, 0x0033b480d6e0edb4 // Insertion and vista
		], 11788, 0x00d32c014bfa46e3, new( -80.9662f, -15.5573f, -23.6984f ), 0f ),

		new( "london", "London",
		[
			0x00c94b358d1a7e77, // Reception Hall
			0x00853a9c53ddf208, // London master
			0x00e920c67dc05f3d, // Meeting rooms
			0x00e97d8c2fe56e10, 0x00136bf12e923b8c // Vista background and towers
		], 6554, 0x00908a4c0fda4095, null, 0f, 0x00853a9c53ddf208, "SpawnPoint_M07_Start",
		[0x00e97d8c2fe56e10, 0x00136bf12e923b8c],
		new( "elevator_box_a_cso", "elevator_floor_c_helipad", "elevator_floor_a_receptionhall", "SpawnPoint_M07_ReceptionHall",
			0x00c94b358d1a7e77, 9986, 0x00a6fd6abc5d7bdc ), StreamByFloor: true, AuthoredLighting: true ),

		new( "system_rift", "System Rift",
		[
			0x00a4e49b7d21b8e1, // Palisade Plaza
			0x0028124099349ce5, // Palisade master
			0x00b24d793a9a6941, 0x0075df60e559f761, // Safehouse and elevator
			0x004f54e1cbed3f63, 0x00e7951b1a3d5c24, 0x008177d22f54d4c9, 0x00ace91dddeecd3b // Offices, funicular, servers, NSN
		], 6966, 0x00f7508e22329470, new( 300f, 4f, -32.61f ), 90f ),

		new( "a_criminal_past", "A Criminal Past",
		[
			0x00c77a4735a4a8bf, // Administration
			0x009ae79f4017fbda, // Prison master
			0x002ba325c33ee6cd, 0x00781d76fb110153, 0x007a09b573205dc0, // Cell block, SHU, courtyard
			0x00ce073c18908fed, 0x005338034d7a474d, 0x003ae77d4ab0186e, 0x006f69e4ecb729db // Tower, helipad, vista
		], 4463, 0x00d442c12277bc03, new( 94f, 46f, -1.6f ), 135f )
	];
}
