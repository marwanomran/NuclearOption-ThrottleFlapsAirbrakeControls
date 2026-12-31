# Throttle, Flaps & Airbrake Controls 0.5.0

Removable BepInEx controls plugin for Nuclear Option 0.35.4. The technical mod ID and DLL name are `ThrottleFlapsAirbrakeControls`.

## Features

- Throttle latch: capture the current throttle with a toggle action and hold it while raw input is ignored.
- Optional two-engine split controls for local aircraft with exactly two `Turbojet`/`Turbofan` engine states.
- Independent flap toggle: first press deploys the flaps; later presses switch them between deployed and retracted regardless of landing-gear state.
- Hold-to-deploy airbrake: the airbrake deploys while the action is held and retracts on release.
- Flap state changes use the game's existing action-report toast, showing `Flaps Enabled` or `Flaps Disabled`.
- Native Rewired actions appear before Rewired initialization and can be assigned in `Controls > Edit Bindings`; keyboard fallback keys remain configurable.
- `Enabled = false` by default, so the plugin is inert until explicitly enabled.

## Scope and limits

- Split mode is limited to local aircraft with exactly two `Turbojet`/`Turbofan` engine states.
- Split mode does not support propellers, rotors, ducted thrust, or remote simulations.
- Flaps and airbrake controls affect the local aircraft only.
- The current trainer flap animation uses the vanilla high-lift rotation path; its serialized position endpoints are zero, so position animation is intentionally not forced.

## Configuration

Open `Controls > Edit Bindings` and assign these native actions:

- `Throttle Preview: Toggle Latch`
- `Throttle Preview: Left Engine Up` / `Left Engine Down`
- `Throttle Preview: Right Engine Up` / `Right Engine Down`
- `Throttle Preview: Left Engine Axis` / `Right Engine Axis`
- `Throttle Preview: Flaps Toggle`
- `Throttle Preview: Airbrake Deploy`

The BepInEx configuration file also supports keyboard fallback keys:

```ini
[Preview]
Enabled = true
LatchToggleKey = None
TwoEngineJetSplit = false

[Split Keys]
LeftUp = None
LeftDown = None
RightUp = None
RightDown = None
AdjustRatePerSecond = 0.5

[Deploy Keys]
FlapsToggle = None
AirbrakeHold = None
```

## Validation

- Build: 0 errors; the existing `System.IO.Compression` reference-version warning remains.
- Logic and signature tests: 15 passed against the installed DLL.
- Installed v0.5.0 DLL SHA-256: `8EC26D51FCEFA1060FA13FDFE0A8A3B0552CCEC5D2BEDFC81B0C93A3352844E5`.
- Flap deployment/retraction and airbrake behavior were confirmed in game by the user. The flap toast was added after that playtest and has not yet been visually confirmed in game.

## Rollback

Delete `BepInEx\plugins\ThrottleFlapsAirbrakeControls.dll` and restart the game. The configuration file has no effect without the DLL.