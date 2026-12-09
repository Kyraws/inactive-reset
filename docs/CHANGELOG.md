# Changelog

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
