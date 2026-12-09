# Status and known limitations

Reviewed 2026-12-09. Implementation and recorded experiments do not guarantee
compatibility with every car, circuit or future build. See
[Architecture](ARCHITECTURE.md), [Placement](PLACEMENT.md) and [Tyres](TYRES.md).

## Current verification

- The November repository cleanup passed 666 offline backend tests and 247
  assertions across five WebView2 fixtures. Production HTTP, recorded selection,
  first-use/EAC, minimum-window access and Playwright checks also passed. After
  relocating the runtime captures, five focused capture checks passed and one
  skipped because its older baseline was unavailable. See [Testing](TESTING.md).
- Live read-only map validation/cache passed for Portimao (1,424 waypoints),
  Barcelona (1,502) and Monza (1,560). Extra types through 149 are valid; rendering
  selects circuit/pit types 0/1. On-track marker alignment remains untested.

## Priority fixes

The desktop app, `cli serve`, and `cli record` support bounded SDK recording.
Recorded-frame teleport has offline coverage and limited live garage-handoff
evidence from the integration trials below. Native-state restoration remains
unsupported. See the [native-state observation evidence](research/NATIVE_STATE_EVIDENCE.md).

The owner's 2026-11-03 Bahrain Paddock / TF Sport #2 recording contains 9,040
fresh driving samples over 181.59 simulation seconds (49.78 Hz), with zero reported
buffer drops and no intervals over 100 ms. Frozen-time periods were segmented.
An application-location gate that incorrectly refused realtime telemetry was removed. See the
[recorder contract](TELEMETRY_TIMELINE.md).

| Priority | Finding | Evidence / next step |
| --- | --- | --- |
| High | Multiple instances can compete over game writes | Runner locks are process-local; add a shared writer lock before allowing concurrent windows/CLI writers |
| Medium | Capture/measured rest can include motion | SDK reads are not one locked snapshot; rest is sampled 400 ms after player control |
| Medium | Ordinary-path calibration can cross builds | `PlacementService.Plan` requires a build match only for indexed placement; review staleness policy |
| Low | Invalid CLI sector input falls back to final sector | `Program.Place` should reject malformed/missing sector input |
| Low | Rule identity depends on display text | `PlacementRunner.State` uses label substrings; separate identity from presentation |
| Low | Polling reattaches and hashes the executable | Measure before optimizing; retain write-time checks |

## Recorded live scope

On 2026-12-08, build 15000 / executable SHA-256
`E3550310CFFE57B8ABDEF8A78AD5A40416AB777F1E328B0CBDE7EF7B2D345A3F`
passed live discovery and all 104 motion probes. In local Practice at
Indianapolis Road Course, the Hendrick Motorsport Chevrolet Camaro
2023 #24:ALT completed a standing direct reset with 1.65 cm horizontal error.
Physics resumed and rule values matched. A second reset restored first gear at
83.42 km/h on the first resumed sample versus 88.06 km/h requested. Hold Brakes
was restored. The car later ended against the barrier with no driver input.
Sustained rolling behavior and the SDK lap-distance discrepancy remain open.

Broader testing on the same build checked 62 saved checkpoint files offline and
42 more checkpoints in local Practice. Standing direct reset passed for all
36 trials in the Corvette #34 at Daytona and Laguna Seca, Ferrari #50 at Monza
Curva Grande, and Oreca #3 at Barcelona. The maximum horizontal error was
8.3 mm. All six rolling trials restored the requested gear. Their first resumed
speeds were 0.67 to 3.93 km/h below the captures. The Genesis GMR-001 and BMW M
Hybrid V8 refused all six standing trials at the 12-body preflight. The BMW
had 13 linked bodies. All trials left physics unpaused and the original rule
values and Hold Brakes in place. The private per-checkpoint results are in
`.scratch/lmu-1.5-reanchor/checkpoint-validation.md`.

The follow-up inventory on build 15000 found 13 linked bodies on all 15
installed Hypercar variants. The other 19 measured entries across GT3, GTE,
LMP2 and the Camaro had 12. The two reset paths now share validation for both
linked-body counts. On 2026-12-09 the BMW at Barcelona and Genesis at Daytona
passed all six previously refused standing trials, with under 1 mm horizontal
error. Both restored first gear from synthetic 25 km/h targets. The first
resumed speeds were 20.12 km/h for the BMW and 24.08 km/h for the Genesis.
Physics and rule cleanup passed. The private evidence is in
`.scratch/lmu-1.5-reanchor/body-layout-validation.md`.

The Barcelona BMW follow-up recorded first resumed speeds of 52.40 and
25.03 km/h for targets of 52.42 and 25.00 km/h. The direct reset now captures
its first resumed telemetry before the synchronous Hold Brakes restoration.
The earlier synthetic-target speed shortfall did not recur. The near-zero
engine readings from the earlier synthetic trials remain unexplained.
The 13-body standing and rolling garage handoffs arrived within 6 mm and
restored the original spot bytes, rules and Hold Brakes with physics unpaused.
A rolling reset from a recorded start/finish approach advanced the scored lap
and started its timer. This covered one crossing. The private trace and
checkpoint details are in `.scratch/lmu-1.5-reanchor/teleport-followup.md`.

Earlier engine tests below used build 14200 / executable SHA-256
`66942337813B301B87D12EDFA330F33354A2A4B8CD9B048885CBF77EB6F940CF`.
Owner-confirmed smooth motion is distinct from sampled telemetry.

| Date | Evidence | Limit |
| --- | --- | --- |
| 2026-11-18 | A local PR #2 integration passed two recorded-frame garage handoffs on Bahrain Paddock in TF Sport 2026 #2:LM. Both used the same first-gear sample at 59.84 km/h. Observed speed was 59.68 and 59.67 km/h, with spot-byte, Flag Rules and Hold Brakes restoration recorded. | Applies to that integration and sample. No live recorded-frame on-track reset or live rerun after the repository cleanup. Private report is in `.scratch/pr-2-validation/report.md`. |
| 2026-10-24 | Three live map responses validated/cached through the production client | No car-to-marker alignment measurement or physics writes |
| 2026-10-23 | Direct/EAC launch, local REST editing/loading/readback, SDK capture, official refresh and return to menu; original preset restored exactly | No online race joined; protected memory writes stayed blocked |
| 2026-10-23 | Ten events/twenty presets matched content; Bahrain Outer Race reproduced time, rules and thirty weather values | Configuration only; weekly HTTP 500 retained cached partial data |
| 2026-10-17 | United Autosports #23, Barcelona standing placement within 4.3 mm horizontal / 1.1 mm vertical; cancellation/return restored spot/padding/rules; menu/wrong-track writes refused | Moving restoration and deliberate memory failures not exercised |
| 2026-10-16 | Barcelona direct resets: stopped tests, about 819 m moving repair, automatic return from 110.36 km/h about 525 m away to 39.86 km/h; owner confirmed rolling | Earlier moving reset fell below road and recovered to pits; repeat/high-speed reliability remains limited |
| 2026-10-16 | Mercedes #62 optimized reset: 126.68 requested, 125.12 km/h observed, second gear, automatic resume after 470 ms pause; owner confirmed rolling | Later offset refactor was tested offline, not by another live reset |
| 2026-10-16 | Garage rolling checks covered neutral/first/third gear and 19.55–148.52 km/h; Hold Brakes/Flag Rules restored | Some starts were about 3–4% slower; initial RPM transient and other gears remain unresolved |
| 2026-10-16 | Ferrari 296 / Monza automatic prototype verified 514 bytes; 8.94 requested, 8.54 initial and 7.72 km/h after about 2 s / 4.47 m | Prototype and integrated handoff have distinct scopes |
| 2026-10-16 | Garage targets FL 100%/60°C, FR 95%/65°C, RL 90%/70°C, RR 85%/75°C passed; on-track standing reset preserved condition and refused conditioning | Exact previous distributed tyre model was not reconstructed |
| 2026-10-16 | Combined Mercedes #62 rolling/tyre handoff: 126.68 requested, 126.45 km/h observed in second gear | One earlier condition check failed for unresolved reasons; two later runs passed |
| 2026-10-16 | Native F8 rebinding, foreground gating and Next selection passed | Physical wheel disconnected; hardware verification deferred |

Details: [Local sessions](SESSIONS.md),
[Official scheduled sessions](LAB.md#official-scheduled-sessions),
[Placement](PLACEMENT.md), [Tyres](TYRES.md). Historical ordinary-path heading
measurements and the maintainer-only `66942337` experiment remain in
[research evidence](research/README.md); neither establishes general production accuracy.

## Remaining support boundaries

- Memory writes require local Practice, live track/car identity and verified
  discovery/probes. EAC absence is insufficient. Capture names stay confined;
  malformed files are skipped individually. Error/cancel cleanup rechecks
  ownership and waits for safe rule restoration.
- Discovery depends on supported instruction/helper shapes and SDK ABI. Route/
  port recovery, whole-profile cache checks and synthetic relocation do not prove
  unseen-patch compatibility. Reset uses 79 decoded values, 102 agreeing references
  and two drivetrain contracts; missing patterns disable that capability separately.
  The original offset refactor was checked offline against earlier live values.
- Speed/gear restoration requires the capture car and eligible straight, roughly
  level motion. Turning restoration is absent. Garage restoration waits at least
  three seconds and for released applied pedals, handles slope creep, and temporarily
  releases/restores Hold Brakes. Exact initial speed, clutch coupling and drivetrain/
  contact transients remain open. First-gear testing with Hold Clutch On did not
  establish sustained coupling; later third-gear testing stayed below 8,000 RPM
  after an initial transient.
- Partial motion failure can deliberately leave physics paused for recovery.
  Further live work must cover
  repeated resets, varied cars/setups/surfaces, capture coherence, session/close
  transitions, start/finish timing and forced-sector splits.
- Captured tyre-state, fuel and general damage restoration are absent. Garage tyre
  preparation keeps fitted compounds and sets per-wheel condition/optional initial
  heat; physics then evolves normally. Compound selection needs loaded-vehicle
  availability/index resolution. SDK wear is raw 0..1, not grip/tread percentage;
  temperature channels are physical left/centre/right.
- SDK telemetry remains read-only. Offline payload tests reach 350 km/h, and a
  recorded garage rolling-start test reached 148.52 km/h. Those bounds apply to
  their respective checks.

Record executable hash, track, car, setup, action and outcome for new live results.
Passing arithmetic/UI tests or finding a matching pattern does not establish
live placement, tyre behavior, cleanup or future compatibility.
