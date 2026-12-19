# Inactive Reset

Inactive Reset is a Windows practice companion for **Le Mans Ultimate**. Save a
checkpoint, then teleport back to repeat a corner without driving a full lap.
Build local sessions or use official-event conditions for solo practice.

**[Download for Windows x64](https://github.com/Kyraws/inactive-reset/releases/latest)** ·
[Report an issue](https://github.com/Kyraws/inactive-reset/issues)

> [!WARNING]
> Use **Launch local play** for teleporting, tyre preparation, and live penalty
> changes. These features require offline single-player Practice with Easy
> Anti-Cheat (EAC) off. Close Inactive Reset before racing online, and close LMU
> completely before switching launch modes.
>
> Keep the clutch released. Steering, throttle and brake can remain held.
> If prompted in the garage, press **Drive** in LMU.

![Inactive Reset tour showing session setup, car selection, Practice Teleport, the checkpoint library, and official events](docs/media/workspace-tour.gif)

*Current interface with sample data.*

## Get started

1. Extract the release ZIP and keep its files together. With Steam running, open
   `inactive-reset-ui.exe`. The app requires the
   [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/).
   The ZIP includes .NET.
2. Select **Launch local play** and dismiss LMU's **Press any button** prompt.
3. In **Session & Conditions**, choose a car and circuit, select **Apply session**
   at LMU's single-player main menu, then select **Start session**. Press **Drive**
   in LMU once Practice loads.
4. In **Practice Teleport**, use **Quick capture** to save your starting point.
   Select the checkpoint and check the preview beside **Teleport**. Turn off
   **Rolling start when available** for a standing start. Press **Teleport**.

## Features

- **Checkpoint capture** saves quick or named starting points.
- **[Tyres & brakes](docs/TYRES.md)** restores compatible distributed wear and heat by default. Choose Live to preserve the fitted set or Custom for individual overrides. LMU can retain changes in the garage.
- **Practice Teleport** returns you to a checkpoint standing or with eligible speed and gear, from the garage or using the experimental on-track reset.
- **Recorded-lap teleport** records driving telemetry in the background and lets you pick a frame to return to.
- **Circuit maps and checkpoint library** let you preview and organise saved points, including offline with cached maps.
- **Local session builder** configures cars, liveries, circuits, schedules, AI grids, weather, track conditions, and rules.
- **Personal presets** save and share reusable session setups.
- **Official-event practice** brings supported RaceControl qualifying and race conditions into solo Practice.
- **Tyre preparation** sets condition and starting temperature per wheel in the garage.
- **Practice rules and lap repair** include live penalty controls in the CLI and automatic lap repair during garage teleport.
- **Keyboard and wheel controls** provide shortcuts for captures, teleports, and checkpoint cycling, with optional spoken feedback.
- **Activity and recovery** show progress, let you cancel placement, and export diagnostics.
- **Desktop updates** offer to install newer GitHub releases and restart.
- **Command-line tools** launch LMU, capture checkpoints, record telemetry, inspect or place checkpoints, and serve the workspace locally. Run `inactive-reset.exe --help`.


[Build and contribute](docs/CONTRIBUTING.md) · [MIT licence](LICENSE) ·
[Third-party notices](NOTICE)

Unofficial project. Inactive Reset has no affiliation with Studio 397,
Motorsport Games, or the ACO.
