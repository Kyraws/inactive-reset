# Tyre telemetry and engine investigation

Captures store four-wheel telemetry in FL/FR/RL/RR order: surface, carcass and
inner-layer temperatures, brake temperatures in Celsius, raw wear, fitted compounds, flat tyres and
detached wheels. Surface and inner channels are physical left/centre/right.

## Practice teleport

While paused, heat and wear verification reads nearby fields together within
one system page. A field crossing a page boundary is checked separately.
Preflight checks the entire span. Comparisons cover only the requested bytes,
including every reconstructed coefficient. Writes keep their original order,
individual writable checks and immediate readbacks. No gap bytes are written.
This applies to both direct resets and temperature or wear application after Drive.

The Practice header sets all four wheels together. In **Tyres & brakes**,
pick a source beside each wheel. Different sources show as **Mixed**.
Editing a reading switches that wheel to Custom. Selecting Custom directly
brings back its last settings. Garage preparation requires a uniform mode.

- **Live** leaves fitted wear, tyre heat and brake heat alone.
- **Captured** (default) restores compatible wear and available temperatures.
  Older checkpoints, SDK-only recorded frames and captures without a stable
  profile keep live wear. Check Activity for skipped wear and heat targets.
- **Custom** applies the wheel's condition on every teleport. Set
  100% for full tread. The bulk slider sets all four, then you can adjust
  individual wheels. Blank or zero heat uses recorded temperatures where
  available. A staged garage departure uses its already prepared condition.

### Tyre map and custom flat spots (experimental)

Open the popup or press Refresh to sample the fitted tyres. Captured uses
the selected checkpoint or recorded sample. Each of the 72 map sectors
shows the largest depth deficit across seven rows, measured against each
row's median. The estimated percentage uses the median at the deepest dip.
It can include uneven wear. Missing profiles are marked unknown.

Each wheel starts with even wear at its selected condition. **Off** removes
previous flat spots. Choose 0–100% of the available patch
depth per wheel. The app subtracts a 0.7 mm reserve from the tread at the
selected condition and caps the available depth at 2.5 mm. For example,
1.7 mm of tread gives 1 mm available, so 50% makes a 0.5 mm patch.
The five-sector patch tapers at thin shoulders. If no depth remains,
Activity reports the skipped spot and the requested condition still applies.
Choices reset to Off on reload. Turn spots off before garage preparation.

The original experiment used a full-depth front-left Oreca Medium at
Barcelona. It verified the depth profile and garage persistence. The game
can report a different remaining percentage after the patch. Force feedback,
other wheels, worn tyres and other models have not been calibrated.

**LMU may save changes to the fitted set on return to the garage.** Use Live
to practise without editing that set. Teleport never changes the compound.

### Distributed wear

Named and Quick captures in local unprotected Practice use the verified
read-only attachment to sample 72 sectors × 7 rows per wheel. The app reads
the SDK frame between two physics reads. All ordered wear records and caches
must agree across both reads. Each cache must round to the SDK wear value
on its wheel. The accepted frame supplies the entire checkpoint, including
pose, speed and temperatures. Sampling can retry up to 48 attempts within
50 ms of simulation time from the first fresh driving frame. It rechecks
session, player ownership, fitment and model links. If sampling fails, the
original SDK checkpoint remains available without distributed wear.

After a stable pair disagrees with the SDK, the reader polls for a newer
simulation timestamp within a shared 45 ms wall-clock polling budget.
Duplicate polls leave at least 0.5 ms between SDK copies.
This only schedules the next pair. A poll cannot supply the checkpoint.
Unstable pairs retry immediately. The simulation window still applies to
every observation, including the final fitment check.

The SDK and internal physics have no shared tick identifier here. These
checks cannot rule out every change hidden by rounding or SDK publication
delay. A saved profile from an earlier version does not acquire the new
capture checks retroactively.

The checkpoint stores ordered depths in metres, four remaining fractions and
model fingerprints derived from the eight parameters of each row. It contains
no pointers. Restoration requires a matching verified executable, vehicle,
class, compounds, wheel indices and types, intact wheels and row fingerprints.
The SDK flat flag indicates a flat tyre, not a local wear patch.

During the reset pause, the app checks live coefficients, rebuilds seven
dependent values per point, verifies target ranges and reads back all 2,016
points and four caches. Zero-depth patches retain their angular position.
After resume, physics controls wear and heat. The SDK may still show the old
fraction while paused. If a partial write leaves physics paused, restart LMU
before retrying. Restored tyres can feel slightly different from naturally
worn tyres. The tread depths are restored, but the full thermal history is
unavailable, so grip and vibration may differ.

After hard braking, a large difference between paused physics and SDK
temperatures can block a reset before writes. The refusal identifies the
wheel, channel, SDK and physics readings and absolute difference. Each of
the 28 readings must be finite and agree within 2 °C. In a Barcelona Oreca
lock-up, the rear-left centre surface stayed at 84.05 °C in the SDK and
87.22 °C in physics throughout two paused observations 161 ms apart.
On track, the app looks for close agreement across the 28 readings
(0.001 °C for up to 55 ms) to time pause entry. Only the full frozen
preflight authorizes writes. A finite surface discrepancy there can
release the untouched pause and trigger up to two fresh observations.
Each requires advancing telemetry, renewed ownership checks and a new
plan. The car can move between pauses. No retry follows a possible reset
write, nonfinite value, inner or carcass failure, or brake refusal.
Let temperatures settle before retrying a refused preflight. Follow the restart warning instead
if the app reports a possible partial update.

## Teleport temperatures

**Captured** uses the saved carcass temperature per wheel and the saved brake
reading per disc. In **Custom**, use the all-wheel sliders first, then
adjust condition, tyre temperature or brake temperature for each wheel
using its slider or number field. Brake overrides accept 10–1000 °C.
Move a temperature slider to its left edge or clear the number field
to use captured heat. Older captures without brake readings leave
brakes unchanged unless overridden. Activity lists requested temperatures.

Teleport initializes each tyre uniformly from its target and sets brake
surface and core together, once. This approximates the recorded state.
Temperature gradients, wear and the disc's separate core history cannot be
reconstructed from these readings. Heating and cooling resume immediately.
In repeated Barcelona Oreca rolling resets, braking through pause entry
produced a large disc surface rise within 20–30 ms of advancing telemetry
even though both disc values had verified exactly while paused. Release
the brake before a rolling reset for more repeatable initial temperatures.
Brake writes require a verified LMU executable and matching live telemetry.
The app checks the full SHA-256 hash. Supported hashes start with `24CB5AC9`
or `1CFBEB12`. On the latter build, a rolling reset in the Oreca at Barcelona
targeted 80 °C tyres and 300 °C brakes. After two seconds, all four carcass
readings were within 0.1 °C of target and the brakes read 297.3–297.4 °C.

## Garage preparation for one departure

In **Tyres & brakes**, select **Prepare tyres for one garage departure**.
This selects Custom and stages condition and optional tyre temperatures.
When Activity confirms readiness, press **Drive** or choose a teleport and wait
for its Drive prompt. A pending preparation supplies the condition once.
Uncheck before Drive to cancel, or use **Cancel** after arming a teleport.
Ordinary Drive leaves brake heat to LMU.

Preparation edits the four selected inventory records and lets the game's Drive loader
rebuild the tyre models. It keeps the loaded car's fitted compounds and does not
allocate new inventory slots or copy another car's compound IDs. Cancel before
Drive to restore the pending records. Once Drive consumes them, cancellation
does not undo the fitted tyres. Unsupported builds refuse the reset. If a newly loaded session reports a compound/inventory mismatch, press Drive once and return to the garage before retrying; the tool refuses to write stale inventory records. Temperature
is an initial condition; the tyres continue heating and cooling normally.

After selecting a different set, press Drive to fit it and return to the
garage before preparing it. In LMU 1.5 build 15000, the Lamborghini SC63 at
Barcelona verified 70% condition and 60 °C on fitted Soft tyres during a
garage teleport, and 69% and 60 °C on Medium using standalone preparation.
With the fitted Wet set in the reserved slot, Drive replaced the staged 70%
with 100%. The app checks for a pending tyre change before staging and requires
100% condition for that reserved Wet set. A Wet trial at 100% verified 60 °C.

All four settings are validated and copied before preparation. Condition is
written to each wheel's selected inventory record; thermal writes apply only to
wheels with initial heat enabled. After Drive, each wheel is checked against its
own condition and optional temperature. Uniform Core/API callers remain supported.
Independent settings have automated parser, ordering and verification checks.
On 2026-10-16, build 14200 / executable SHA-256
`66942337813B301B87D12EDFA330F33354A2A4B8CD9B048885CBF77EB6F940CF`,
a standing garage teleport in United Autosports #23 at Barcelona verified
FL 100%/60 C, FR 95%/65 C, RL 90%/70 C and RR 85%/75 C. A subsequent
on-track standing reset preserved all four condition readings. An on-track
conditioning request was refused. The pre-test condition and carcass-temperature
targets were then restored through the garage and verified; this does not
reconstruct the exact prior distributed tyre model or surface temperatures.

The same date/build also verified rolling garage teleport in the solo Barcelona
session with Team Qatar by Iron Lynx Mercedes #62 and **End-of-Lap-Speed**:
126.68 km/h requested, 126.45 observed, second gear, and the same four individual
condition/temperature targets above. Brake telemetry remained zero while moving.
One earlier run failed condition verification; two subsequent combined runs
passed. The cause of that isolated failure is unresolved. A failed tyre check now
marks the overall placement failed after completing rule cleanup, instead of
reporting overall success alongside a tyre warning.

Activity diagnostics separate effective per-car invulnerability
from the stored invulnerability, wear multiplier and damage multiplier settings.
Tyre physics addresses are discovered from engine consumers for the current full
executable hash and cached only after every code probe matches. A missing or
ambiguous anchor makes the tyre controls unavailable; the app never reuses a
different build's addresses. Captured telemetry uses the compiler-generated SDK
layout independently.

Cache reuse also derives the field values again from the verified code operands.
Altered values or incomplete probes trigger fresh discovery. Tyre resolver 3
passed discovery and cache verification against the recorded LMU 1.5 build
15000 image. The build 14200 image and its modified copy with moved globals and
structure offsets also passed.

## Engine evidence, 2026-10-07

Read-only inspection of the running Team WRT 2026 #32:LM at Daytona located the
physics pointer at vehicle + `0x159A0`. These offsets are specific to the build
above. Wheel blocks have a `0x6B0` stride, with the following offsets from physics
base plus wheel index times that stride:

| Offset | Observed state |
| --- | --- |
| `0x988` | Carcass temperature, Kelvin; agrees with telemetry |
| `0x998`, `0x9A0`, `0x9A8` | Inner-layer temperatures, Kelvin; agree with telemetry |
| `0x9B0`, `0x9B8`, `0x9C0` | Surface temperatures, Kelvin; agree within 0.002 K in the sampled FL wheel |
| `0x9E0` | Cached wear double; all four wheels agree with telemetry within 3e-8 |
| `0xA00` | Pointer to the detailed tyre model |
| `0xA08` | Separate heat-related scalar; **not** the telemetry carcass temperature |

Static traces identify these engine paths (all addresses are module RVAs):

| RVA | Evidence |
| --- | --- |
| `0xED2550` | Tyre replacement/initialisation path: sets surface readings from the initial temperature, resets wear at `0xED2708` to 1.0, and creates the detailed tyre model when absent |
| `0xED2E60` | Logs uniform wear setting, writes cached wheel wear, then calls `0xF12B10` on the detailed tyre model |
| `0xED2DF0` | Routes saved wear/heat data through the wheel's detailed tyre pointer to `0xF128D0`; logs a missing-model failure |
| `0xF12B10` | Uniform setter updates distributed wear state and heat indices, with negative inputs skipping the corresponding update |
| `0xF128D0` | Restores distributed saved wear values; clamps each value to its model maximum and updates dependent factors |
| `0xC57A30`, `0xC57C90` | Save tyre state into the tyre inventory; log before/after wear and copy distributed state |
| `0xF5EEE0` | Updates four per-car wear values and calls the uniform setter for each wheel when the control check permits |
| `0xEE8650` | Copies stored aids into per-car physics and clamps them to session allowances; invulnerability lands at physics + `0x13D` |
| `0xF4D2EC` | Checks that effective invulnerability byte; nonzero branches to the early return at `0xF4DB20`. An auto-pit aid check can also take that return under a separate condition |
| `0xF5D218` | Packs effective invulnerability into bit 7 of the vehicle's aid/status byte |

The current live rule sample was effective invulnerability off, stored
invulnerability 0, stored wear multiplier 1 and stored damage multiplier 100.
The global settings are separate from copied per-car flags and rates. Do not
assume changing a stored setting immediately changes tyre physics, or that
invulnerability disables every form of wear and heat. The exact scope of the
early-return path and all other wear/damage gates still need tracing.

The detailed tyre model has distributed contact-node state. Its wear setters
also recompute dependent values. Writing the cached `0x9E0` or reported
temperatures alone is not established as a persistent physics modification.
The garage-to-Drive fresh-condition test on the build above returned wear 1.0
for all four wheels, retained Medium compounds, and reported neither flat nor
detached flags. The owner confirmed all four tyres behaved normally and the
punctures were gone. A false SDK flat flag alone did not explain the previously
exhausted rear-left tyre.
Inventory wear is stored as percent (100 is fresh), while physics/telemetry use
0–1 remaining condition. The prepared record sets the uniform-reset flags and
leaves the separate heat-index setter untouched.

Optional temperature application writes all five layers of every thermal node,
the detailed model's bulk temperature, and the seven observed temperature
channels after Drive. It uses bounded numeric readback because physics continues
updating these values. It also checks four-wheel telemetry against the request;
failure is reported rather than claimed successful. The live 70°C test returned
69.997–70.000°C carcass/inner layers on all four wheels, with 100% condition;
surfaces had cooled to 63.1–64.1°C by the sampled readback. Verification checks
internal layers within 2°C and reports current surfaces separately. The first
exact-byte verification attempt stopped partway through the first tyre; numeric
readback fixed that race. No engine function is injected or invoked directly. Per-frame
thermal writers and every damage suppression gate are not yet fully mapped.

Local mapped image, disassembly, probe code and live comparisons are retained
under `.scratch/tyre-state/`; proprietary SDK headers and memory dumps are not
distributed. The verified 1.4.2.0 profile remains in
`tests/Fixtures/offsets/tyre-physics-66942337.json` as dated evidence. Runtime discovery writes
an ignored `tyre-physics-<full-hash>.auto.json` cache under `offsets/`.
