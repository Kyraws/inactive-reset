# Changelog

## v0.6.0

**Less waiting between attempts, more control over how you start.** The app
should feel more responsive when setting up a session, and on-track teleports
are faster. You can now repeat a corner with the tyre wear and temperatures
you saved, right down to a flat spot.

**Before your first teleport**, check the start preview and tyre mode.
Rolling starts and **Captured** tyres are on by default. Choose **Live**
if you want to keep your current wear and temperatures.

### What's new since v0.5.1

- **One Teleport button.** The preview tells you whether you'll start moving
  or standing still. Turn off **Rolling start when available** for standing
  starts, or press Ctrl+Alt+Shift+R for just one. Ctrl+Alt+R follows your
  usual preference.
- **Keep your hands and feet in position.** You can hold steering, throttle
  and brake through a teleport. If you use auto-clutch, leave it on.
  You don't need to do anything with the clutch. If you use a clutch pedal
  or button, leave it unpressed until driving resumes. For a rolling start
  from the garage, stay in neutral until the app restores the gear.
- **Save a spot even when stopped.** Quick Capture (Ctrl+Alt+C) saves and
  selects it immediately. Captures below 0.5 km/h give you a standing start.
- **Practise on worn tyres.** Named and Quick captures can now save uneven
  wear and flat spots along with tyre and brake temperatures. Open **Tyres
  & brakes** to inspect the tyre map, adjust individual wheels or prepare
  your next garage departure.
- **Try a specific tyre setup.** Custom lets you set condition, override
  temperatures and add experimental flat spots wheel by wheel. For example,
  you can practise braking with a flat spot on just the front left.
- **Set up a session more easily.** You can see session lengths at a glance,
  choose grip evolution and time acceleration from lists, and edit the
  forecast to switch to Scripted weather. Switching back to fixed weather
  clears pending forecast edits.

### What's faster and what's fixed

- **Shorter pauses on track.** In our Barcelona test, the game resumed in
  under a second after the teleport request, down from about two seconds.
  Your times will vary by PC, car and session.
- Checkpoint numbers now match the map and the order you cycle through.
  Pressing Next and then Teleport quickly takes you to the checkpoint you
  just selected.
- The lap picker filters out laps that jump across the track during a
  teleport, including in older recordings.
- Fewer teleports should fail because tyre temperatures changed at the last
  moment or the car was still arriving from the garage. If temperatures
  still don't match, the app tells you which wheel and reading to check.
- Fixed cases where owned content was missing after LMU started, wetness
  settings were misread, or percentage race lengths and some race rules
  didn't apply correctly.

### What to watch for

- **Custom changes your fitted tyres every time you teleport.** Returning
  to the garage may keep those changes. Switch to Live when you're done
  experimenting. Live won't undo wear you've already applied.
- **Older checkpoints and recorded laps may keep your current wear.**
  Captured restores only what was saved and is compatible. Check Activity
  for anything skipped. Make a fresh capture for detailed wear, or set
  brake temperatures manually if an older checkpoint lacks them.
- **The car may feel different on the next attempt.** Restoring wear and
  temperatures can't reproduce the full heating and cooling history of
  a tyre. Grip and vibration can differ. Held inputs take effect as soon
  as driving resumes.
- **Rolling starts work best on straight, level sections.** The app can't
  recreate a car mid-turn. Fuel, energy, damage and the session clock
  continue from your current session.
- **If a teleport pauses more than once**, the app may be rechecking
  temperatures. The car can move between checks. If the app warns that
  only part of a reset was applied, restart LMU before trying again.
- Teleport and tyre changes require local single-player Practice with EAC
  off. Use one instance of Inactive Reset at a time.

We've changed several parts of Practice at once. You may run into new bugs,
including with cars or circuits that worked before. If something feels off,
please [report it](https://github.com/Kyraws/inactive-reset/issues) with
your car, circuit, start type, tyre mode and any message from Activity.

### Holiday break

I'll be on holiday for the next month, so I won't be releasing updates
during that time. Please keep [reporting issues](https://github.com/Kyraws/inactive-reset/issues)
while I'm away. I may have time to work on a few fixes during the break,
and I'll pick up the rest when I get back. Thanks for your patience!

## v0.5.1

- Updated automatic discovery to resolver 6 for LMU 1.5 build 15000. Session Builder reads the new split menu bundle and displays the Camaro's Innovative class.
- Standing direct reset and rolling motion restoration support validated 12- and 13-linked-body layouts. Direct reset captures the first advancing telemetry sample before restoring Hold Brakes.
- Practice Teleport resolves Barcelona's map when cached geometry includes older layout IDs. The Checkpoint Library offers map layouts for the selected circuit.
- Updated tyre preparation's separate resolver for the inventory and thermal code in LMU 1.5 build 15000. Tyre preparation now detects a pending garage tyre change before staging. LMU resets its reserved Wet set to 100% condition on Drive. Temperature preparation remains available at 100%.

Live validation used LMU executable SHA-256
`E3550310CFFE57B8ABDEF8A78AD5A40416AB777F1E328B0CBDE7EF7B2D345A3F`.
Resolver 6 verified all 104 live motion probes. In local Practice at Barcelona,
the BMW M Hybrid V8 #15 completed standing and rolling garage handoffs. Both
handoffs restored the original garage spot bytes, rules and Hold Brakes, with
physics unpaused. A rolling direct reset from a fresh 25.00 km/h capture
first reported 25.03 km/h in first gear. One rolling start/finish crossing
started the next timed lap.

The earlier synthetic speed shortfall did not recur in the fresh capture trial.
Earlier near-zero engine readings and SDK lap-distance differences remain
unexplained. The timed-lap check covered the crossing and timer start.
See [Status](STATUS.md#recorded-live-scope) for the other tested cars and circuits.
