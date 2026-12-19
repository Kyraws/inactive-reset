# Status and known limitations

Reviewed 2026-12-18. Implementation and recorded experiments do not guarantee
compatibility with every car, circuit or future build. See
[Architecture](ARCHITECTURE.md), [Placement](PLACEMENT.md) and [Tyres](TYRES.md).

## Current verification

### Direct reset performance · local v0.5.2

On 2026-12-18, Direct with EAC off, solo Barcelona_2025 Practice, LMU
`1CFBEB123D0314589E18E4BB406278D0112754D6604FCA8C3BAB11417AD9ECCC`,
both versions completed 25/25 Mercedes Medium placements. For the same
162.23 km/h Quick checkpoint, five warm rolling Captured trials per build
gave these medians from the placement runner.

| Interval | Before | After |
| --- | ---: | ---: |
| Request to pause | 1,077 ms | 414 ms |
| Verified pause interval | 940 ms | 445 ms |
| Request to resume | 2,036 ms | 860 ms |
| First advancing SDK frame | 2,060 ms | 891 ms |
| Hold Brakes restored | 2,485 ms | 916 ms |
| Operation complete | 4,150 ms | 2,868 ms |

These are instrumented wall times. The pause interval brackets the
verified pause flag. The first moving frame with matching gear and control
owner, followed by assist restoration, estimates handoff. Hardware input
latency was not measured. The desktop can also refresh state before dispatch.
Three uninstrumented Quick rolling Captured trials per build gave median
completion of 4,258 and 2,949 ms. Quick Capture itself showed no clear
improvement. The two-second observation remains in place.

Separate Mercedes, Oreca and BMW verification runs reproduced all 15
reference payloads. Five recorded garage arrivals and three recorded
on-track resets passed. Of 31,567 correlated capture observations, 31,564
included matched wear. Three exceeded the 50 ms window during one BMW
corner. The production repeat completed 13,996/13,996 guided captures.
Across the two guided runs, the longest recorder gaps were 70 and 50 ms,
including part boundaries. These samples do not establish a reliability
guarantee. See [placement](PLACEMENT.md) and [tyres](TYRES.md).

### Captured tyre restoration · local v0.5.2

**2026-12-18 reliability follow-up.** Direct, EAC off, solo Barcelona_2025
Practice, zero AI, realistic wear, stock setup and assists. Executable
`1CFBEB123D0314589E18E4BB406278D0112754D6604FCA8C3BAB11417AD9ECCC`.
The final study instrumented the production algorithms with the recorder
running. These counts describe correlated samples within repeated manoeuvres.

| Vehicle | Earlier racing series | Final series |
| --- | ---: | ---: |
| Mercedes #79 Medium | 1,973 / 2,001 | 824 / 824 |
| Oreca #3 Medium | 4,970 / 4,984 | 1,492 / 1,492 |
| BMW #15 Soft | 17,162 / 17,300 | 16,010 / 16,011 |

Across 18,327 logged captures, every accepted profile matched all four SDK
fractions. No pair exhaustion or simulation-window refusal. One BMW capture
at 263.2 km/h omitted wear as the rear-left tyre went flat. The study logger
then stopped on a damaged tyre before logging another complete row.
Six passes above 300 km/h yielded 448/448, peak 306.52. Four earlier
matched BMW passes per sampler yielded 283/295 above 300 on the previous
loop and 304/304 with publication-aware retries before final poll spacing.

The final controller run yielded 14,075/14,075 guided captures over 260.75 s.
The recorder retained 12,939 samples during guidance with no reported drops
and a maximum gap of 50 ms. An earlier unspaced experiment had one SDK lock
timeout and a 1.28 s recording gap. The cause was not isolated.

All 24 final direct resets verified the entire paused heat and wear payload.
Earlier live trials reproduced surface refusals. Releasing an untouched pause
and rechecking on a fresh frame recovered a 9.215 °C discrepancy in the
aligned prototype. The 2 °C guard remains. In separate Oreca controls,
holding the brake into pause entry produced up to 85.50 °C of surface change
after resume, versus 0.23 °C on released repeats. These are advancing readings.
All five production garage placements verified arrival after the sampling-order
fix. Three on-track recorded placements also passed. See [Tyres](TYRES.md),
[Placement](PLACEMENT.md) and local issue 04 for protocols and limitations.

**Earlier racing baseline, 2026-12-18.** Direct solo Barcelona Practice, same build,
cars and dry compounds as below, realistic wear. These are correlated
capture attempts across scripted sections, including some spins and excursions.
Rolling starts were synthetic. Speeds are measured after the two-second
observation, under keyboard control or coasting.

| Vehicle | Complete profiles | Peak km/h |
| --- | ---: | ---: |
| Mercedes #79 Medium | 1,973 / 2,001 | 254.55 |
| Oreca #3 Medium | 4,970 / 4,984 | 274.72 |
| BMW #15 Soft | 17,162 / 17,300 | 306.49 |

All 24,105 accepted profiles matched all four SDK wear fractions. Of 24,285
attempts, 179 exhausted the paired reads and one exceeded the simulation
window. Above 300 km/h, six BMW runs yielded 375/387. The BMW also completed
a 135.59 s lap under waypoint control at lower speeds.

All 43 successful direct restores reproduced their respective paused heat
and wear payloads. Four more refused temperature preflight. Rapidly changing
surface readings sometimes differed even after the pause settled. The
baseline had no automatic retry. A shared SDK/physics tick remains unavailable.

Recorded-frame placement completed 19 on-track and ten garage operations
across the three modes. Six garage arrivals warned about small nonzero
motion before handoff. Rule and Hold Brakes cleanup passed where applicable.
The BMW's recorded 305.24 km/h target resumed at 304.33 on track and 304.36
from the garage. A Mercedes recording was refused in the Oreca. Four false
laps spanning resets were excluded on replay while the complete lap remained.
See [Recorder](TELEMETRY_TIMELINE.md) and local issue 04.

Solo Barcelona Practice on 2026-12-17, Direct launch, zero AI, unchanged setup
apart from tyre selection, executable SHA-256
`1CFBEB123D0314589E18E4BB406278D0112754D6604FCA8C3BAB11417AD9ECCC`.
Production wear capture and reset passed on Mercedes #79:Spa Medium and Wet,
BMW #15:SPA Soft, Medium and Wet, and DKR Oreca #3:ELMS25 Medium and Wet.
This covers standing and rolling direct and garage paths across the sample.
Vehicle, compound and model mismatches skipped wear. Matching profiles passed
afterwards. A saved rolling Oreca profile restored after a Direct game restart.
A subsequent Quick Capture retained ten zero-depth points. Live and Captured
standing resets passed. Menu settings matched the initial snapshot.

On 2026-12-18 in the same solo setup and build, the previous sampler completed
649/685 attempts. In 273 accepted profiles at least one cache rounded to a
different value from the saved SDK wear. The revised sampler brackets the
checkpoint frame with matching physics reads and requires SDK precision.

| Final series | Complete / attempts |
| --- | ---: |
| Mercedes #79 Medium | 480 / 481 |
| Oreca #3 Medium with natural flat spots | 670 / 670 |
| BMW #15 Soft | 488 / 488 |

All 1,638 accepted profiles agreed at SDK precision. One Mercedes braking
capture omitted wear after 48 tries. Of 1,639 attempts, 726 retried.
Median/p95/max capture times were 15.78/30.09/47.41 ms including SDK wait,
excluding attachment and saving. The sample included 240 stopped, 231 at
120–145.1 km/h and 262 under braking with a wheel below 1 rad/s above
20 km/h. Categories overlap. Short scripted runs do not establish endurance
or atomic agreement between the SDK and unpublished physics ticks.

The Oreca's 30 successful Saved and six Quick restores each reproduced
their source's paused wear and heat payloads exactly, including ten zero
depths. One additional reset after braking refused temperature preflight
before writes. A settled retry passed. Under braking, subsequent point loss
reached 1.81 mm. See local issue 04 for the first resumed samples and limits.
No new physical wheel binding, older build or injected
mid-write failure trial. Handling was accepted for Practice. Exact grip
equivalence remains unproven.

### Earlier verification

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
Recorded-frame teleport has offline and live coverage above. Native-state restoration remains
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
- Fuel and general damage restoration are absent. [Tyres & brakes](TYRES.md)
  can restore compatible distributed wear and approximate heat. Captures without
  profiles, including SDK-only recorded frames, preserve fitted wear in Captured.
  LMU can persist changes to garage inventory. Compound selection stays in LMU.
  SDK wear is raw 0..1. Temperature channels are physical left/centre/right.
- SDK telemetry remains read-only. Offline payload tests reach 350 km/h, and a
  recorded garage rolling-start test reached 148.52 km/h. Those bounds apply to
  their respective checks.

Record executable hash, track, car, setup, action and outcome for new live results.
Passing arithmetic/UI tests or finding a matching pattern does not establish
live placement, tyre behavior, cleanup or future compatibility.
