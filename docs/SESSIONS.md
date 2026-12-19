# Local session setup

The windowed app opens **Session & Conditions** for car and livery, circuit
layout, weekend timing, AI grid, weather and session rules.
**Practice Teleport** provides checkpoints, recorded laps and tyre preparation.
Driving assists stay configured in LMU.

The shared header opens the review panel from **Session summary**. Practice
instructions and cancellation stay visible while the tool area scrolls. Tyre
choices and the selected checkpoint survive navigation.

1. Keep Steam running and select **Launch local play**.
2. In LMU, dismiss the startup video's **Press any button** prompt.
3. Choose your car, livery and circuit in the app. LMU reports ownership for
   each vehicle and layout. The app refreshes the catalogue when LMU starts,
   again if the first read preceded menu readiness, and on **Reload from LMU**.
   Only owned content can be selected.
4. Configure Practice, Qualifying, Warmup and Race. Counts, durations, start times,
   race length modes and track conditions follow LMU's available settings.
5. Adjust weather at Start, 25%, 50%, 75% and Finish for each supported session,
   or choose a forecast preset. Editing a point or choosing a forecast
   switches the weather mode to Scripted. Switching back to a fixed mode
   clears pending timeline edits.
   Configure AI opponents and class selection, then
   rules. Additional session controls are under Rules.
6. **Apply session** is highlighted while there are unapplied edits. Select it to
   commit the draft and read back LMU's values. Once the settings are in sync,
   **Start session** is highlighted and becomes available when LMU is ready at its
   single-player main menu. Once loaded, switch to LMU and press **Drive**.

The overview and detail popups share one draft. Enter a duration or clock time
directly, or choose a track-default or random start time in the timing popup.
New drafts initially select Solo. To replace your draft with the current LMU
configuration, select **Reload from LMU**, then **Are you sure?** Reload uses
LMU's exact values, including the AI count, and writes nothing to the game.
If the read fails, the draft stays available. **Load preset** opens the saved
preset library. If Apply stops after a confirmed change, the draft remains
available for adjustment and retry.

Starting checks the displayed setup against LMU again, applies a grid limited
to the requested AI count (zero loads only the player), and verifies session
settings, amounts, weather, assists, car and track after applying the preset.
The generated save must contain that same preset before it can be loaded.
An insufficient opponent selection or changed setup stops the launch with an
explanation. The applied grid can reduce the available class selection; choose
classes again when increasing the grid for a later session.

Returning to the menu first performs LMU's event-exit handoff, then waits for
the actual setup state. Showing the home screen alone does not establish that
the previous event has unloaded.

Live regression checks on 2026-10-16, build 14200 / executable SHA-256
`66942337813B301B87D12EDFA330F33354A2A4B8CD9B048885CBF77EB6F940CF`,
loaded the Mercedes #62 at Barcelona with zero AI (one car total) and two AI
(three cars total). Practice duration, AI strength, Flag Rules, qualifying
enablement and forecast temperature edits read back and restored exactly.
The corrected return-to-menu sequence reached `GSTATE_SETUP`. These checks
cover the recorded settings and content, rather than every session combination.

### Track surface and weather

| Control | How to choose |
| --- | --- |
| Starting grip | Choose Green, Naturally Progressing or a rubber preset. LMU assigns menu positions to files, so a larger number does not mean more grip. AutoSave needs a saved surface for this circuit. |
| Grip evolution | Session % scales evolution to session length. Static freezes it, Normal runs at 1× and 2× through 15× accelerate it. Event time acceleration is separate. |
| Starting wetness | LMU samples water depth within each named condition. The app verifies the chosen condition because Dry and Damp can report the same rounded depth. |
| Track temperatures | Generated lets LMU calculate them. From file asks LMU to use temperature data from the selected RealRoad surface file. Use Generated if you have no saved temperature data. |
| Forecast | Air temperature is 5–40 °C. Wind speed is in m/s. LMU displays the corresponding km/h. Humidity and rain chance use percentages. Rain chance needs a rain-capable sky. |

On build 15000 at Barcelona the From file option set
`LoadTemperaturesFromRealRoadFile` on the selected road while keeping the
same `.RRBIN` file. The menu does not confirm whether that file contains
temperatures or what LMU will do if the data is missing.

### Returning to the menu

You can edit and load a preset into the next-session draft while a session is
loaded. **Return to menu** asks before ending the loaded session. Applying
settings and starting require the single-player main menu with EAC either on
or off. Checkpoint capture uses shared telemetry in either launch mode when
LMU exposes a valid position.
Teleporting, tyre preparation and practice rule toggles require EAC off and an
active single-player Practice session.

Choose **Launch local play** for all practice tools, or **Launch with EAC** for
normal online access plus REST session setup and telemetry capture. Both choices
describe their capabilities before launching. To switch modes, close LMU first;
the app does not restart a running game. An EAC notice stays visible throughout
the app and disabled practice actions explain their requirements.

Live checks on 2026-10-23, executable `66942337`, launched through EAC and verified
REST setup/readback, official-event refresh, solo Practice loading, telemetry
checkpoint capture, teleport refusal and return to the menu. The original full
native preset restored exactly. API route discovery reads installed UI/settings
files under EAC without inspecting the protected process's modules. Online-session
changes remain blocked; no online race was joined for this validation.

## Official event practice

For official-event practice, use **Official Events → Qualifying practice / Race practice**
or the official entries in **Session presets**. Both reproduce that session's
conditions in solo Practice, after review. The event library is cached separately
from personal presets. See [Official scheduled sessions](LAB.md#official-scheduled-sessions)
for refresh behavior, supported conditions and live-validation limits.

## Startup prompt and cancellation

The current API cannot distinguish LMU's intro screen from its visible main
menu. A backend session can load while the intro remains on screen. Dismiss the
prompt manually once per launch. The app has no confirmation checkbox; it enables
Start from the available menu/setup state and still refuses loading, online and
active-session states.

**Stop monitoring** cancels the app's wait. After LMU accepts the load request,
it does not undo that load. Check LMU before attempting another start. Failed
writes are not automatically repeated.

## Implementation and validation

`LmuSessionClient` recovers routes from the running install's `Bin/UI.zip` (or the
located install before launch) without executing JavaScript. It finds the unique
`start/assets/app-*.js` menu bundle, skipping the driver-label overlay. It resolves
supported named helpers and URL constants, including the settings helpers imported
from LMU 1.5's shared module, and checks their HTTP wrappers, parameter expressions
and known request shapes.
Changed route prefixes and leaf names are supported when those helper shapes
remain identifiable. The configured `WebUI port` is read from `Settings.JSON`;
requests always use `127.0.0.1`, with redirects and proxies disabled. Port 6397 is
the recorded build's setting, rather than a discovery assumption.

Setup and catalogue reads each resolve routes once for their parallel GETs.
Each menu change, launch or return to menu holds the installed UI archive open
read-only and reuses its routes while checking the game process, protection
mode and port. Each change returns a full setup readback for verification.
Repeated option cycles stop with an error. During direct reset the attached game's
`UI.zip` stays open for reading with writes and replacement denied through
assist cleanup. The reset uses one route table and checks the process handle and
configured port on every request. A changed endpoint or exited process stops
the operation. The next reset opens the package again. Parsing is reused only when
the bundle contents and port match. Missing, ambiguous or conflicting helpers,
unsupported expressions and detected request-shape changes refuse use before
that request is sent. There is no fallback to stale routes and no automatic retry
of a failed write. Helper renaming/minification, arbitrary payload changes,
response schema changes and new launch sequences still require explicit support;
route discovery does not prove engine behavior. The track catalog continues to
use GET on the track resource recovered from the selection helper, with response
shape checked by the client.

It reads live
setting metadata, all session settings (62 on the tested build), 21 driving
assists, the vehicle/track catalog and weather nodes. It uses LMU's own relative
step semantics for session/weather controls and absolute values for assists.
Direct numeric entry rereads the current setting and calculates one relative
write on the server. Clock entry changes only the selected start-time field in
the current native preset, preserving the rest, then confirms readback. The UI
serializes these saves, keeps newer drafts over older replies, and preserves the
focused editor node. Saved-plan numeric/time changes use the same direct setter.
Launching requests the current preset, applies it, generates a save and loads
that generated save. Unrelated player settings are retained. The obsolete
`/rest/race/startRace` route is not used.

On 2026-10-08, build 14200, executable SHA-256
`66942337813B301B87D12EDFA330F33354A2A4B8CD9B048885CBF77EB6F940CF`:
live checks passed for duration, session enablement, weather temperature,
automatic wipers, car/track selection and multiclass grid selection. Each edit
was read back and the original setup restored. The published app also completed a BMW M4 LMGT3 Practice load at Daytona,
with the API confirming the player vehicle loaded in the garage and the UI
showing completion. The same sequence previously had user confirmation of the
visible session. Automated API and browser checks do not establish every
combination of content, conditions or future game build.
