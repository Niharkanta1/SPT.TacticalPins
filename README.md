# TacticalPins

TacticalPins is a standalone client-side SPT 5.0 mod that marks active quest
objectives and eligible extraction points with elevated, colored world-space
beams. Optional screen-space pins show the distance to each marker.

## Requirements

- SPT 5.0 with the IL2CPP BepInEx installation.
- .NET 10 SDK to build from source.

The mod has no server-side component, browser runtime, external UI framework,
or package dependencies.

## Build

The project defaults to `F:\SPT-5.0-BE`. If SPT is installed elsewhere, pass
its directory as `SptPath`:

```powershell
dotnet build TacticalPins.csproj -c Release -p:SptPath=E:\Games\SPT
```

The Release build also stages the SPT folder structure at
`release\BepInEx\plugins\TacticalPins\TacticalPins.dll` and creates a
versioned archive such as `artifacts\TacticalPins-1.5.0.zip`. The archive
contains only `BepInEx\plugins\TacticalPins\TacticalPins.dll` and can be
extracted over the SPT installation directory.

## Usage

During a raid, press **F9** to show markers. Configure the key, marker
duration (**FiveSeconds**, **TenSeconds**, or **Always**), UI range, opacity,
size, colors, screen icons, and world beams independently in the F12 menu or
`BepInEx\config\com.maschine.TacticalPins.cfg`. Screen pins are limited to
100 m by default, with 50% opacity and 50% size. Double-press the toggle key
to temporarily show quest/extraction names; set the reveal duration to five
or ten seconds. Pressing the key restarts a timed display; in **Always** mode
a single press toggles markers off. Disabling either **Show screen icons** or
**Show world beams** hides that marker type; disable both to hide markers
entirely.

Extraction markers are raised three meters above their scanned positions;
quest objective markers stay at their scanned height. Quest beams are gold;
extraction beam colors indicate their current state. Screen pins use Unity's
native `OnGUI` drawing path and `WorldToViewportPoint`, mapping the camera
viewport directly to the display rather than converting pixel coordinates
through a Canvas. The active `FPS Camera` is preferred so pins use the same
view and FOV as the game image. On-screen pins stay anchored to their projected
world positions; only labels move to avoid collisions. Off-screen pins rotate
toward their targets and are clamped/distributed along screen edges; repeated
quest objectives at the same world location are merged. Pins show the
bracketed distance, and show the target name temporarily after a double press.
The task, extraction, and neutral/white pin colors are configurable. Up to 16
nearest quest objectives and all eligible extraction points are scanned;
screen pins independently obey the configured distance limit. Target
discovery refreshes every two seconds; marker positions update during
rendering.

Marker updates run from Unity's before-render callback. The native HUD is an
IL2CPP-registered Unity component, created on the first toggle inside a raid.
Raid/player state is queried after the toggle is pressed and while markers are
active.

The scanner supports world-positioned quest conditions, quest items, and
extracts available to the local player. Conditions without a known world
position (such as kill counters and category-only item searches) cannot be
marked. Extracts whose game state is not yet available are not shown.

The quest-target scanning logic was adapted from
[QuestMarkers](https://github.com/maschine34675/QuestMarkers) by maschine
under the MIT license. TacticalPins has its own SPT 5.0 plugin, HUD, marker
rendering, and configuration.
