
# Deus Ex: Mankind Divided

The Dawn Engine mount uses `Sandbox.Mounting` to resolve the Steam installation. Its ident is `dxmd` and its Steam App ID is `337000`. It indexes archive libraries and registers `TEXT` textures, `MATI` and `MATT` materials, static and rigged `PRIM` models, and loose FSB5 audio from the base game and installed DLC. [s&box Game Mounts](https://sbox.game/dev/doc/game-mounts/)

## View or play a campaign map

In the **Asset Browser**, enable the Deus Ex mount and open a scene from its `maps` folder. The editor viewport progressively draws the imported base geometry and distant scenery as soon as the scene opens. Architecture and props use the first authored LOD. Vista layers keep their distant LOD. For the base geometry, the editor keeps albedo and detail normals up to 512 pixels from the original mip chains. Vista layers and other standard texture inputs start at 256 pixels or less where available. Mission-triggered layers follow their conditions in Play.

Press **Play** to walk around and test the map. This project uses the standard Facepunch Sandbox parent package, which supplies the player, camera and controls and can start a network session in Play. That session follows the editor's lobby privacy setting.

Each imported campaign map has one scene. Its districts, rooms and other base layers stream within that scene.

## Verified PC layout

All ARCH fields are little-endian. Each index starts at the 64-bit offset in the archive header. The linked filenames come first, followed by the internal files and their chunk lists. [DXMD ARCH format research](https://gist.github.com/SeanPesce/ef2dd86a0204bcdfe8b42b9cd233ef30)

| Structure | Verified fields |
| --- | --- |
| ARCH header | Magic at 0x00, build tag at 0x04, file count at 0x08, link count at 0x0C, directory offset at 0x10. Total size 0x18. |
| ARCH filenames | A 32-bit byte count, UTF-8 bytes and a separate NUL terminator. Each internal file starts with 24 metadata bytes and stores its chunk count after its filename. |
| ARCH chunk | A 32-bit link index, then three 64-bit fields for the logical start, physical offset and size. Total size 0x1C. |
| BILH header | Magic at 0x00, reference size at 0x04, state size at 0x08 and data size at 0x0C. BIN1 follows the 24-byte header and the reference and state sections. |
| BIN1 wrapper | The body starts after the 16-byte wrapper. The body length at wrapper offset 0x08 is big-endian. Table pointers are relative to the body. |
| BIN1 library array | At body offset 0x10. In each 0xB0-byte record, the resource library ID is at 0x00, the languages at 0x38, the embedded BILR header at 0x70 and the resource header array at 0x80. |
| BIN1 name table | The array at body offset 0x40 contains a count and variable-length records. Each record has a 32-bit library key, a 32-bit resource index with flags, a 64-bit runtime resource ID, a 32-bit UTF-8 byte length, the name and six trailing bytes. |
| Resource references | The resource header is followed by a 32-bit count with two high flag bits. The 64-bit runtime resource IDs are contiguous and followed by six bytes of metadata per reference. |
| BILR payload | Data starts at 0x18. Resource offsets accumulate from the sizes in BIN1 order. FSBS adds its own 24-byte header to the stored size. |

The archive filename is the uppercase hexadecimal MD5 of the lowercased UTF-8 library ID through its final period, followed by `.pc_resourcelib`. For example, the hash input ends in `(0000).` when the ID ends in `(0000).pc_resourcelib`. The name table's library key is the big-endian word at offset 0x04 of the MD5 of the complete lowercased library ID.

The 24,594,575,271-byte base archive and the 16,986,849-byte patch each index 7,654 entries. The patch directory points to 204,678 base chunks and 44 patch chunks. The reader applies layers in numeric order to each archive set and follows the link specified for every chunk. The archive indexes are read independently from library payloads, which are exposed as bounded, seekable streams.

Validation against the installed Windows files covered all 14 ARCH indexes, 1,574 BILH files and 6,106,392 resource records. Of the 18,383 library names in those headers, 11,907 resolved in the matching runtime directories. Every resolved BILR size matched its header. The remaining 6,476 names refer to language archives absent from the installation.

## Texture resources

The mount builds its texture catalog from header libraries and opens pixel data on demand. A mount path uses the archive set, the resource library's hash and the resource's zero-based index. For example, `mount://dxmd/textures/runtime/game.all/5448a2d3b41f2d3a1a9fd4c62f285e3e/00023.vtex` refers to a base-game BC7 texture with nine stored mips.

In the Windows installation tested, `TEXT` contains the full-resolution image and its authored mip chain. The file starts with a 32-bit surface count. Each surface has a 32-byte header followed by largest-to-smallest mips and optional atlas data.

| Surface header offset | Data |
| --- | --- |
| 0x00 | Surface size including the header and any atlas data |
| 0x08 and 0x0A | Width and height |
| 0x0E | Pixel format code |
| 0x10 | Number of stored mip levels |
| 0x13 | Dimension tag, with 1 identifying cubemap faces |
| 0x18 | Atlas size |
| 0x1C | End of pixel data relative to the surface header |

BC1, BC3, BC4, BC5, BC6H and BC7 are passed to s&box in their original block formats. The reader also handles uncompressed scalar, RGBA and 16-bit RG textures. Uploads retain the original mip levels and put the pixels in the order expected by the s&box texture builders. The material shader converts diffuse and emissive samples from sRGB and reads normal, roughness and opacity samples in linear space.

The installed headers contain 87,935 `TEXT` records. Validation accepted 87,932 layouts, including 2,547 cubemaps and 12 arrays. The remaining three use the unidentified format code `0x3C`. The installed headers contain zero `TEXD` records. Byte comparisons covered every mip and surface of representative textures.

## Material resources

The mount resolves textures and materials by runtime resource ID, preferring the source header library. A `MATI` contains the shader class, render state and named texture and parameter bindings. A `MATT` supplies ordered overrides to a `MATI` using the property names and types in its `MATB`. Placed material entities also supply supported numeric parameters from `TEMP`, including tints, normal strength, and opacity. Identical placements share the same mounted variant.

The `Standard` shader binds diffuse, normal, reflectance, roughness, emissive and opacity maps. The original `MATC` graph selects each supported slot's UV set and transform. Layers can use an authored mask texture or channels of the original vertex colors. The shader reads the diffuse, normal, reflectance and metal channels independently for vertex masks. The London screwdriver uses this mask to give its handle and shaft different material responses. Roughness applies the source tint, brightness and contrast settings. [Dawn's two-UV workflow](https://static.au-uw2-prd.autodesk.com/handout_23563_AE23563-Corriveau-AU_202016.pdf#page=25)

Opaque surfaces with authored diffuse and reflectance inputs pass each to the s&box lighting combiner. Single-channel reflectance maps are read as grayscale. For surfaces with a neutral diffuse slot and only a reflectance texture, the shader uses the authored reflectance as the conductor color. The electrochromic switch and photocopier read their packed display masks. Supported states include opaque, alpha-tested, alpha-blended, additive and `MODULATE` surfaces. Additional mask-channel graphs, curves and particle materials remain open.

Clear smartglass panes with no diffuse or opacity map use their source reflection cubemap and angle-dependent reflectance without writing depth. A positive `u_fRefractionStrength` adds screen-space transmission using the scene color and opaque depth. Samples that cross foreground geometry fall back to regular transparency. Opaque decals with an opacity texture also use the authored `u_fDiscard` value. A diffuse texture reused as a mask supplies coverage from its alpha channel. A placed material entity can inherit the original cutout controls from its bound MATI when its template exposes zeroed defaults for the same mask.

London's layered displays use a separate shader for the corridor advertisements, the reception holograms, the café menu, the DJ waveform and the council glass. It reads the original artwork, masks, emissive textures and authored UV settings. The corridor sky and DJ waveform scroll on the GPU. The original flipbooks modulate the distortion. The menu composites its lettering using the foreground texture's alpha. The distortion and compositing are adapted to s&box. Display textures requested through the editor material variant start at a maximum of 1024 pixels and retain their original lower mips.

Validation against the base game and installed DLC read 57,861 `MATI` instances and applied 13,501 `MATT` templates with their `MATB` blueprints. Of 279,136 named texture bindings, 276,998 resolved to `TEXT`. The other 2,138 belonged to `mapCurvesMap`. The shader was compiled with the s&box shader compiler and verified in London's security office in the viewport and Play.

## Static models

The mount builds `Model` resources on demand from the original `.pc_prim` payloads. The loader keeps the original triangle order, the first two UV sets, tangent handedness and vertex colors, and converts Z-up mesh coordinates from meters to s&box units. Each submesh loads its material using the index into the resource's reference list. In map placements, `TBLU` property aliases route `TEMP` model references to the intended sub-entity, including individual locker doors, ventilation grilles and the doors of London's security office. Material targets resolve separately through exposed entities. Model reuse accounts for each geometry and material variant in the editor and in Play.

The `CoverBox` and `CollisionBox` guide meshes are omitted from scene rendering. A placement with a matching original collision resource still builds its collider with the authored transform.

| PRIM PC structure | Verified fields |
| --- | --- |
| Primary header | The offset at file position 0x00 leads to the primary header. It stores flags at 0x04, mesh count at 0x0C and mesh offset table pointer at 0x10. Flag `0x200` selects float32 positions. |
| Mesh record | LOD mask at 0x06, material reference index at 0x0A, submesh table pointer at 0x34 and count at 0x38. The primary UV scale and bias are at 0x60 and 0x68. |
| Submesh record | Vertex count and vertex buffer pointer at 0x34 and 0x38, index count and index buffer pointer at 0x3C and 0x40, and UV set count at 0x4E. |
| Buffers | Indices are little-endian `ushort` values. Position records are 8-byte half-float records or 12-byte float32 triples, followed by interleaved byte-packed normal, color and tangent basis and signed 16-bit UV pairs. |

In the installed archives, 57,778 static `PRIM` records accounted for 139,217 submeshes across all authored LODs. Every static submesh's material reference resolved to `MATI`. The same archives contain another 2,756 linked and 8,422 weighted primitive records.

The geometry reader decoded the first available LOD of all 20,529 distinct static runtime IDs, covering 55,752 submeshes and 56,099,226 triangles. Bounds comparisons allowed for rounding in half-float positions. Of the decoded models, 1,286 reference at least one material whose class or blend mode the current shader loader does not support. A representative Breach ladder loaded in the s&box editor with three meshes. Full visual parity is not verified.

## Rigged models

Linked and weighted `PRIM` models use the rig reference at offset `0x08` in the primary header. The `BORG` header points to 64-byte bone definitions and 48-byte inverse bind matrices. The definition contains the parent index at `0x0C` and the bone name at `0x1C`. The mount reconstructs bind poses from the inverse matrices and computes bone-local render bounds from the influenced vertices. Procedural meshes use model-space bind poses. Animation skeletons and frames use parent-relative transforms. Duplicate names receive their bone index as a suffix so they remain independently addressable.

A linked mesh stores rigid bone assignments as cumulative triangle-index ranges. A weighted mesh stores four byte weights and four byte matrix-row indices per vertex. Dividing each row index by three addresses the local palette, which maps back to the original skeleton. The reader handles the half-float and full-float vertex layouts. The installed s&box procedural vertex API accepts 8-bit bone indices. The loader preserves every weighted bone for models that fit a 256-slot palette; larger source rigs drop unused bones and preserve their bind transforms. Nine models exceed 256 weighted bones and load their original geometry in the bind pose without skinning. For example, `mount://dxmd/models/runtime/game.all/5448a2d3b41f2d3a1a9fd4c62f285e3e/00022.vmdl` is a retractable Breach ladder with 34 bones. [s&box ModelBuilder](https://sbox.game/api/Sandbox.ModelBuilder)

Validation decoded all 1,310 distinct rigged resources and their bone rigs from the base game and installed DLC, including 427 linked and 883 weighted models. It checked a vertex in each of the 4,314 submeshes with geometry in its bind pose and after an individual bone displacement. The largest rig had 335 bones. One linked resource contains a skeleton-only locator. Fourteen models reference a material class or blend mode outside the current shader loader. A linked Breach button loaded in the editor with two meshes and four bones. Chikane rendered in the editor with 12 meshes and 139 bones in two animated poses.

## Original animation

The mount registers `ARTY` animation clips and their `RRTY` skeletons by runtime ID. For example, `mount://dxmd/animations/00bb6fba0e98ab3a.anim` is the original `hacking_ioport_a_loop`. The standalone clips use their original local poses and sample rates. Compatible object models also expose sequences directly when the names, hierarchy and bind poses match their `BORG` skeleton. A model sequence named as a loop is marked for looping only when every joint closes within position and rotation tolerances, including the root.

| Animation structure | Verified fields |
| --- | --- |
| BIN1 wrapper | PC animation variant `0x00021000`. The big-endian body size is at byte `0x08`. Pointers are little-endian offsets relative to the body beginning at `0x10`. |
| `RRTY` rig | Parent, bind transform and joint name arrays are at body offsets `0x18`, `0x38` and `0x48`. Bind transforms consist of a quaternion and a position. |
| `ARTY` clip | Clip name at body offset `0x00`, joint count at `0x12`, frame rate at `0x14`, frame count at `0x18` and channel array at `0x40`. The 40-byte channel records contain a channel kind, a joint-index array and a payload array. |
| Channel payloads | The decoder handles bind-pose channels, constant and sampled positions, 64- and 32-bit packed quaternions, and fixed-axis rotations. Animated samples are ordered by frame and then joint. |

Validation read all 2,061 distinct animation rigs and sampled the start, middle and end of all 15,458 distinct installed clips. All 544 joint samples for the Breach ladder deployment matched the retraction samples in reverse. The s&box editor evaluated the ladder's 90-degree rung rotation over a half-second sequence. It also sampled the 121-frame hacking loop, which had no root translation and less than 0.1 degrees of joint rotation difference immediately before wrapping. Event tracks remain pending.

The base security camera aspect loads its original weighted model, including the fixed mount and yaw and pitch joints. The `tracking` clips contain individual poses. In Play the mount uses the center and side poses for a continuous eight-second forward sweep, including mirrored placements. The placed light volume is excluded from the static scene.

During Play the host checks line of sight from the moving lens after the relevant collision sectors have loaded. The camera pauses its sweep to confirm sight and resumes the sweep when contact is lost. Alarm groups use the source layer and its group reference. An active group pulses the nearby fixtures and repeats the original `alarm_light_a` sample. The current confirmation and reset timing are the mount's adaptation.

London's four security laptops load their original bodies, collisions and screensavers through the nested `ASET` references. Press Use to open a native s&box login panel. The supported terminals look up their password keys in the original installed `TELI` resource. Their controls act on cameras and, where available, alarm panels linked by the original `TEMP` entities. Camera and alarm settings persist across sector unloads for the current Play session. Disabling an alarm group also stops its active siren and lights.

The four hubs provide eleven live views from the animated lenses. The hub renders the selected view to a 480 × 270 texture at up to 12 frames per second. The feed uses the mount's 70-degree camera field of view and the selected camera's nearby sectors and lights. Disabling the selected camera blanks its feed. Closing the hub releases its texture and remote streaming demand.

Hold Use on a wall-mounted alarm panel to move its original skinned cover. Releasing Use plays the matching close animation. Both movements play the original positional sound. The Use interaction is an adaptation for the mount. The hacking minigame and other terminal applications remain pending.

### London security patrol

The Reception Hall `TEMP` links ten guards to the security office alarm through its original group reference. Each guard uses the initial patrol and alarmed routes or post from his patrol configuration. Each `KSRE` combines the original outfit pieces into one skinned model with its authored material substitutions.

Hank and the reception guard have separate alarmed routes for the lobby and the security office. The mount reads each guard's two directed trigger planes from `TEMP` and the route activations connected to `OnCross` and `OnCrossReverse` in `TBLU`. It takes the initial alarm route from the guard's spawn side. The selected route follows the guard's movement through the bounded apertures and persists when the sector streams out.

The guards spawn in Play as the player approaches and their spawn surfaces become available. They follow their alarmed routes or hold their posts while their group is active and resume their initial patrols when the alarm clears. They share a bounded s&box navigation mesh built from streamed colliders. Movement follows `NavMesh.CalculatePath` with a capsule sweep and step handling. A capsule embedded by a newly streamed floor piece can regain its footing within the normal step height. If the generated mesh cannot reach a point in a looping route, the guard tries the next authored point and revisits the route on future laps. Relaxed and alarmed clips blend with root travel removed. The sampled walk speeds are 0.849 m/s and 0.608 m/s respectively. The humanoid joint bodies support a native `ModelPhysics` ragdoll.

Normal Play verification covered both directions through both apertures for Hank and the reception guard, the selected route when the alarm sounded, and route persistence across sector unload and return. It also reproduced capsule overlap with the streamed maintenance mat and verified floor recovery. Earlier tests covered alarm group isolation and confirmed that the camera's alarm started the original siren, activated four lights and alerted Tommy. Freddy reached his alarmed post via the original stairs, stopped within 6 cm of its authored location and fell into a native ragdoll. The introductory conversations and scripted occupations, equipped weapons and the Titan armour augmentation are pending.

### Chikane locomotion

The mount adapts the original `MLE_NcbStandIdle_Rlx` and `MLE_NcbSlowwalkN_Rlx` clips to Chikane's `BORG` skinning rig. It preserves the target bone lengths and transfers the authored joint orientations and pelvis motion. The converted clips remove the trajectory from `Ground`. The source walk travels 2.264 m in 2.667 seconds, so the patrol walks at approximately 0.85 m/s.

```csharp
renderer.Model = Model.Load( "mount://dxmd/models/runtime/game.all/b99469e6093f0175f7bd7963e2bf5dd5/00076.vmdl" );
renderer.UseAnimGraph = true;
renderer.Animation.Graph = Sandbox.Animation.Graph.Load( "mount://dxmd/characters/chikane/locomotion.ag" );
renderer.Animation.Parameters.Set( "walking", true );
```

The `walking` parameter defaults to false. Both transitions blend over 0.2 seconds. The editor evaluated idle, walking and the return to idle with zero root displacement. Across all joints the largest difference between the first and last walk frames was 0.042 mm and less than 0.1 degrees. The original standalone clips remain available by runtime ID.

## Original audio

The mount reads the loose MBSF and SBSF wrappers around FSB5 and registers supported samples as `mount://dxmd/sounds/...` assets. PCM16 data is read directly. FSB5 Vorbis packets are reconstructed into Ogg using four setup packets included with their license; s&box decodes them on demand. No original audio is copied into the project. The loader caps the estimated decoded memory per asset; very long tracks need a streaming loader.

Validation parsed 184 installed banks and 487 samples, reconstructed all 485 Vorbis samples locally, and independently decoded one sample for each setup ID. The mount registers 398 samples under the current cap and defers 89 oversized entries. A stereo Prague combat stinger loaded in the editor and reported a duration of 5.455 seconds. Speaker playback in a scene has not yet been tested.

### Archive-backed sound effects

The mount also reads a bounded selection of original FSBF sound banks from installed archives, not just loose bank files. Each bank is checked against its resource size and uses a stable sounds/archive mount path. The current selection focuses on footsteps and interactive objects; unsupported Vorbis setups are skipped, and FSBS dialogue wrappers are not yet supported. An engine test preloaded and checked two original metal footsteps and one interface effect against exact source durations. The old loose sound path still works. No audio files are written to the project.

## Local smoke test

In s&box 26.12.01, the DXMD mount detected the Steam installation and mounted successfully. The editor loaded the 3-mesh ladder, a 2-mesh/4-bone Breach button, a 1024×1024 texture and the original stereo stinger. The mount is enabled in this DXMD project. Mount data is runtime-only and requires the original Steam installation.

## Campaign maps

| Map | Mounted scene | Base geometry layers |
| --- | --- | --- |
| Dubai | `mount://dxmd/maps/dubai.scene` | Rooftop, penthouse, atrium, hotel and vistas |
| Prague | `mount://dxmd/maps/prague.scene` | West and East Streets, Modern District, Old District, Poor District, sewers and interiors |
| NSN | `mount://dxmd/maps/nsn.scene` | Neural SubNet master geometry |
| Golem City | `mount://dxmd/maps/golem_city.scene` | Social Hub, transition, ARC quarters and operations, and escape |
| G.A.R.M. | `mount://dxmd/maps/garm.scene` | Swiss Alps insertion area, hangars and vista |
| London | `mount://dxmd/maps/london.scene` | Apex Centre helipad, Reception Hall, security office, meeting rooms, exhibition hall and city vistas |
| System Rift | `mount://dxmd/maps/system_rift.scene` | Palisade Plaza, safehouse, elevator, offices, funicular, servers and NSN |
| A Criminal Past | `mount://dxmd/maps/a_criminal_past.scene` | Administration, cell block, SHU, courtyard, tower and helipad |

The DLC scenes are registered when their source layers are installed. Each imported map groups selected original base overlays and its master entity table in their authored coordinate system. The loader keeps the original factory hierarchy and signed transforms, deduplicates identical model placements, and streams nearby geometry and collision by sector in Play.

The `TEMP` reader accepts compact `BIN1` templates with version `0x00010800` as well as the larger variants. They use the same entity table and can reference mesh factories without per-row property overrides. These templates contribute original architectural pieces and props to both the editor viewport and Play.

The scene importer excludes authored visibility proxies and the empty replacement mesh used by destructible props. A placement that combines rotations and non-uniform scales can contain shear. The mount bakes its linear transform into the original mesh and matching collider, keeping the authored position on the scene object.

### London mission entry and elevator

Play starts at the original `SpawnPoint_M07_Start` marker on the Apex Centre helipad. Use the standard **Use** action at the rooftop elevator landing to go down to Reception Hall. The mount checks that the original landing collider and player clearance are ready before transferring the player in the same scene. The cabin animation is pending.

The paired `TEMP` and `TBLU` tables identify the elevator's original stops and the volume in its shaft. The original volume-to-scenario connection activates the Reception Hall overlay when the lift route crosses it. The London skyline streams as distant scenery. The final safehouse, additional mission branches, cutscenes and full mission progression still need their original event chains to be implemented.

### Streaming

The streamer queries grid cells around players and the camera when their sectors change, then shares a frame budget across nearby sectors. It gives floors and structural meshes priority within each sector and retires out-of-range sectors with a small margin. London uses the original `PRIM` bounds to stream around the active height of the building and prioritizes the occupied cells within that budget. Tall structural pieces remain shared between floors, and the elevator preloads the destination height.

Small static environment props use their authored `PRIM` LOD masks in Play, with switch distances tuned for s&box. Vista layers use larger cells, the furthest available authored static LOD and the editor's bounded mip chain. Repeated opaque vista models within a cell use native GPU instancing. Transparent models remain independently sorted. Vista geometry uses no physics or dynamic shadows. [Eidos on dynamic loading and instancing](https://static.au-uw2-prd.autodesk.com/handout_23563_AE23563-Corriveau-AU_202016.pdf#page=13) · [s&box graphics API](https://sbox.game/api/Sandbox.Graphics)

The original triangle, box and convex hull colliders load through the model mount where the matching collision payload is supported. [NVIDIA PhysX convex mesh format](https://github.com/NVIDIAGameWorks/PhysX-3.4/blob/master/PhysX_3.4/Source/GeomUtils/src/convex/GuConvexMesh.cpp#L150)

London reads `ZLightEntity` defaults from `CPPT` and its placed overrides from `TEMP`, including lights inside static prop factories. The editor and Play stream point and spot lights with source positions, tints, ranges and cone angles. s&box uses a calibrated diffuse power scale and circular cones for square spotlights. The scene reprojects the `IRRV` luminance and chroma into a native RGB ambient volume bounded by the playable district. Each local reflection probe uses the primary authored HDR cubemap and its influence radius.

The original rendering areas select postfilter and cubemap parameters as the camera moves through London. The standard shader applies each area's baked diffuse intensity without duplicating the irradiance texture. The authored global cubemap supplements the local reflection probes. This runs both in the editor viewport and on the mission route from the helipad through the elevator to the reception hall. Scripted cinematic overrides, secondary local cubemaps, capsule lights, light projectors and water still need support. Maps without a connected mission entry use walkable surfaces from the source geometry.

London's postfilters link separate near and far color-grading entities. The mount builds 32³ lookup textures using their level controls, brightness, contrast, color balance and tonal adjustments. A camera pass after tone mapping blends the lookups with the source depth range. The mount uses smooth interpolation between the source curve keys and reuses the lookup textures in the editor and during Play. [Dawn's frame pipeline](https://s3-eu-west-1.amazonaws.com/editor.production.pressmatrix.com/emags/211203/pdfs/original/fe919d53-2941-4a70-a8bc-a7e87800ab68.pdf#page=43)

## Zenith 10mm

Spawn the mounted weapon prefab `mount://dxmd/entities/weapons/zenith.prefab` and equip it with the standard s&box inventory. Primary fire shoots once. Secondary fire fires up to three rounds from the same magazine. The prefab uses a 10-round magazine and the engine's bottomless reserve for this integration.

The first-person model and the lower-detail world model assemble the installed Zenith frame, slide, magazine and barrel. The first-person model also includes the original ejection-port piece and the default arm and hand meshes from Jensen's installed model. The mount combines the original player and weapon animation tracks at the right-hand attachment and positions the result relative to the original first-person camera. The resulting s&box model has seven sequences for draw, idle, firing, dry firing, empty idle, full reload and partial reload. Each sleeve follows its clavicle at the shoulder seam. The skinning helpers for the wrists and shoulders follow the animated bones. The elbow helpers interpolate between the upper arm and forearm. The muzzle attachment follows the weapon pose. Shots use a native point light, beam tracer and the base weapon's surface impact handling.

The mount loads six original FSB5 banks for the four shot variants, the empty click, draw and three reload sounds. These samples are preloaded when their sound events are prepared. If the Jensen resources are absent, the prefab uses the standalone first-person weapon model. The original weapon upgrade and augmentation switching systems remain pending.

Scripted editor tests verified pickup, the original draw sequence, a single shot, a three-round burst, a shared empty magazine, and both reload sequences on the Jensen viewmodel. The empty trigger started the full reload with the default automatic reload setting. A separate check with automatic reload disabled played the dry-fire sequence. The shot spawned a native point light. Earlier weapon tests also verified a one-round burst from the last cartridge, a tracer using the engine's line material, and around 54 mm of travel in the original slide sequence. All nine sound samples decoded to PCM and started playback in s&box at a muted test volume.

## Implementation phases

1. **Read and convert assets.** Extend animation playback to additional rigs and event tracks. Continue material conversion for specular textures, layered maps and glass. Validate mesh LOD and texture LOD in s&box.
2. **Build playable scene imports.** Resolve TEMP and TBLU dependencies and transforms. Validate geometry, lights, sky, collision and spawns in a small scene before scaling to larger scenes. Add native door and physics interactions where the game data identifies them.
3. **Decode original audio.** Stream oversized original samples, inspect archive-backed audio, and validate in-scene playback.
4. **Register weapons and NPCs.** Build prefabs using the existing s&box mount conventions. Validate viewmodel animation, attacks, audio and native effects. Exercise NPC capsule collision, NavMesh paths, animation loops and ModelPhysics ragdolls.
5. **Verify integration.** Recheck formatting and builds, then test mount discovery, client loading and behavior with base, language and DLC installations.
