namespace InactiveReset.Core;

/// <summary>
/// How alarming a line is. Three levels, not two: <see cref="Good"/> exists
/// because some results are actively reassuring and should read that way.
///
/// The sector write is the case that forced this. It is the reason a placed lap
/// counts at all, and a driver who cannot see it succeed is flying blind on the
/// one thing they care about.
/// </summary>
public enum OutcomeSeverity
{
    /// <summary>A fact. Neither good nor bad.</summary>
    Normal,

    /// <summary>Something worked that could have failed.</summary>
    Good,

    /// <summary>Something did not work, or did not happen. Never fatal on its own.</summary>
    Warning,
}

/// <summary>
/// One line of a placement report.
/// </summary>
/// <param name="Label">Short name of the thing being reported. Stable enough to key on.</param>
/// <param name="Value">The result, already formatted for reading.</param>
/// <param name="Severity">How this should be presented.</param>
/// <param name="Sentence">
/// The consequence, in words a driver can act on, or null when the value speaks
/// for itself. This is where the project's hard-won distinctions live -- "gave
/// up waiting" is not "cleared", and saying so is the whole point.
/// </param>
public sealed record OutcomeLine(
    string Label,
    string Value,
    OutcomeSeverity Severity,
    string? Sentence = null);

/// <summary>
/// Turns a <see cref="PlacementOutcome"/> into the lines a human should read.
///
/// <para><b>Why this exists.</b> Both front ends used to assemble these
/// sentences themselves -- the CLI in about forty-five lines of conditionals,
/// the web page in a hand-built table of cells. They drifted, exactly as the
/// header on <see cref="PlacementService"/> warns front ends do: the page
/// reported the pit flag, which the measurements call a secondary guard, and
/// never reported the sector write, which the same measurements call the fix.
/// A driver placing from the UI was shown the guard and not the fix.</para>
///
/// <para>Deciding what an outcome MEANS is a single decision, so it is made
/// once, here. Front ends render; they do not interpret.</para>
///
/// <para>Pure, and deliberately so -- it is the part of the placement that can
/// be tested without a running game.</para>
/// </summary>
public static class PlacementReport
{
    /// <summary>
    /// Warn when a placement is materially worse than this calibration has ever
    /// been, and say why it probably is.
    ///
    /// <para>This is a MEASUREMENT, not a gate. Nothing here refuses anything: a
    /// stale calibration lands the car half a metre off, which is visible,
    /// harmless and still useful for getting back to a corner. Compare that to
    /// the offset profile, where being wrong means writing bytes to the wrong
    /// addresses -- that is gated on the executable hash and always will be. The
    /// severity of the check matches the blast radius of the mistake.</para>
    ///
    /// <para>It also beats gating on the calibration's build hash, which was the
    /// other candidate. The hash is a proxy; this is the thing itself. A patch
    /// that does not move D and L produces no warning, and a calibration that is
    /// wrong for some other reason -- a re-surfaced corner, a car that behaves
    /// differently, a measurement that was never good -- still produces one.</para>
    ///
    /// <para>The existing report already told users to "compare against the worst
    /// error recorded in the calibration, not a remembered number". This does it
    /// for them; <see cref="CalibrationProfile.WorstHorizontalErrorMetres"/> was
    /// being parsed and never read.</para>
    /// </summary>
    public static OutcomeLine? StalenessLine(
        PlacementOutcome outcome,
        CalibrationProfile? calibration,
        string? runningBuildSha256)
    {
        if (calibration is null)
        {
            return null;
        }

        // Anything inside the good threshold is not worth a word, whatever the
        // calibration claims about itself.
        if (outcome.HorizontalErrorMetres <= GoodHorizontalErrorMetres)
        {
            return null;
        }

        // A worst-error of zero means "never measured", not "perfect". Without a
        // baseline there is nothing to compare against, so only the raw size of
        // the miss is evidence -- and the line above already reported that.
        var recorded = calibration.WorstHorizontalErrorMetres;
        var haveBaseline = recorded > 0f;
        if (haveBaseline && outcome.HorizontalErrorMetres <= recorded + GoodHorizontalErrorMetres)
        {
            return null;
        }

        var mismatched =
            !string.IsNullOrWhiteSpace(runningBuildSha256)
            && !string.IsNullOrWhiteSpace(calibration.ExecutableSha256)
            && !string.Equals(
                calibration.ExecutableSha256, runningBuildSha256, StringComparison.OrdinalIgnoreCase);

        var comparison = haveBaseline
            ? $"this placement missed by {outcome.HorizontalErrorMetres:F3} m, but the best this "
              + $"calibration has ever recorded is {recorded:F3} m. "
            : $"this placement missed by {outcome.HorizontalErrorMetres:F3} m, and this calibration "
              + "has no measured error recorded to compare against. ";

        var cause = mismatched
            ? "It was measured on build "
              + $"{Short(calibration.ExecutableSha256)} but the game is running "
              + $"{Short(runningBuildSha256)}. D and L move between builds -- D changed by 0.5 m "
              + "across one patch -- so the calibration is very likely stale and wants "
              + "re-measuring."
            : "It was measured on the build now running, so the cause is something else: a "
              + "different spot, changed terrain, or a calibration that was never good.";

        return new OutcomeLine(
            "calibration", "worse than recorded", OutcomeSeverity.Warning, comparison + cause);
    }

    private static string Short(string? sha256) =>
        string.IsNullOrWhiteSpace(sha256) ? "(unknown)"
        : sha256.Length >= 8 ? sha256[..8].ToUpperInvariant()
        : sha256.ToUpperInvariant();

    /// <summary>
    /// Below this, the placement landed where it was aimed. Above it something
    /// is wrong -- see docs/research/PLACEMENT_EVIDENCE.md. This used to be where the documented
    /// heading error was explained away as expected, which is precisely how a
    /// 1.07 m miss from an unsigned L survived a full session of placements
    /// without being read as a defect. The threshold is not a tolerance on the
    /// mechanism, which repeats to ~1.5 mm.
    /// </summary>
    internal const float GoodHorizontalErrorMetres = 0.05f;

    /// <summary>
    /// Build the report lines.
    ///
    /// <paramref name="calibration"/> and <paramref name="runningBuildSha256"/>
    /// are optional so that a caller with nothing to compare against still gets
    /// a full report. Supplying them adds the staleness check: see
    /// <see cref="StalenessLine"/>.
    /// </summary>
    public static IReadOnlyList<OutcomeLine> For(
        PlacementOutcome outcome,
        CalibrationProfile? calibration = null,
        string? runningBuildSha256 = null)
    {
        var lines = new List<OutcomeLine>();
        if (outcome.RollingMotion is { } rolling)
        {
            lines.Add(new("Rolling start", $"requested {rolling.RequestedSpeedKmh:F2} km/h; observed {rolling.ObservedSpeedKmh:F2} km/h", OutcomeSeverity.Good,
                rolling.RequestedGear is null ? "Speed changes naturally while coasting; captured gear is not restored." : "Speed changes naturally while coasting."));
            if (rolling.RequestedGear is { } gear)
                lines.Add(new("Restored gear", $"requested {gear}; observed {rolling.ObservedGear}", OutcomeSeverity.Good,
                    rolling.ObservedEngineRpm is { } rpm ? $"Engine observed at {rpm:F0} RPM after synchronized restoration." : null));
        }
        if (outcome.TyreReset is { } tyres)
            lines.Add(new("Tyres", tyres.Message, tyres.Verified ? OutcomeSeverity.Good : OutcomeSeverity.Warning));

        if (!outcome.Completed)
        {
            // A failed placement is not a silent one. The messages carry what was
            // attempted and, crucially, that the bytes went back -- which is the
            // fact a driver most needs after a failure.
            lines.Add(new OutcomeLine(
                "result", outcome.Cancelled ? "CANCELLED" : "FAILED",
                outcome.Cancelled ? OutcomeSeverity.Normal : OutcomeSeverity.Warning, outcome.Message));
            return lines;
        }

        if (outcome.DirectResetPauseMilliseconds is { } pauseMs)
        {
            lines.Add(new("result", "reset on track", OutcomeSeverity.Good));
            lines.Add(new("Physics pause", $"{pauseMs:F0} ms", OutcomeSeverity.Normal));
            return lines;
        }

        lines.Add(new OutcomeLine("result", "placed", OutcomeSeverity.Good));

        lines.Add(new OutcomeLine(
            "horizontal error",
            $"{outcome.HorizontalErrorMetres:F3} m",
            outcome.HorizontalErrorMetres < GoodHorizontalErrorMetres
                ? OutcomeSeverity.Good
                : OutcomeSeverity.Normal,
            outcome.HorizontalErrorMetres < GoodHorizontalErrorMetres
                ? null
                : "this is a real miss, not an expected offset. A placement in "
                  + "the open should land within a few millimetres and improve "
                  + "further as it learns. Two causes account for every large miss "
                  + "measured so far: the spot was close enough to a wall or "
                  + "another car that the engine stepped its clearance search out "
                  + "to a later candidate, which the plan does not model; or the "
                  + "constants belong to a different car. Move to open ground and "
                  + "place again before trusting anything else here."));

        var staleness = StalenessLine(outcome, calibration, runningBuildSha256);
        if (staleness is not null)
        {
            lines.Add(staleness);
        }

        lines.Add(new OutcomeLine(
            "vertical error", $"{outcome.VerticalErrorMetres:F3} m", OutcomeSeverity.Normal));

        AddSector(lines, outcome);
        AddPitState(lines, outcome);
        AddPitFlag(lines, outcome);
        AddArrival(lines, outcome);

        return lines;
    }

    /// <summary>
    /// The sector write. Reported FIRST among the lap-validity lines because it
    /// is the one that decides whether the next crossing counts as a lap at all.
    /// </summary>
    private static void AddSector(List<OutcomeLine> lines, PlacementOutcome outcome)
    {
        if (outcome.SectorWrite is { } write)
        {
            lines.Add(new OutcomeLine(
                "sector",
                write.Changed ? $"{write.Before} -> {write.After}" : $"already {write.After}",
                OutcomeSeverity.Good,
                "the next start/finish crossing will count as a lap"));
            return;
        }

        if (outcome.SectorFailure is { } failure)
        {
            lines.Add(new OutcomeLine(
                "sector", "NOT RESTORED", OutcomeSeverity.Warning,
                $"{failure}. If this checkpoint is in the final sector, the first "
                + "crossing will be ignored and the lap lost."));
            return;
        }

        lines.Add(new OutcomeLine(
            "sector", "left alone", OutcomeSeverity.Normal,
            "not requested; the first crossing will be IGNORED if this checkpoint "
            + "is in the final sector"));
    }

    /// <summary>
    /// Pit state. "Skipped" and "cleared" are different claims and must never be
    /// shown as one: the first says there was nothing to wait for, the second
    /// says something happened. Conflating them would tell a driver it is safe to
    /// accelerate on the strength of a wait that never ran.
    /// </summary>
    private static void AddPitState(List<OutcomeLine> lines, PlacementOutcome outcome)
    {
        if (outcome.ReturnedToGarage || outcome.SessionEnded)
        {
            lines.Add(new OutcomeLine("pit state",
                outcome.ReturnedToGarage ? "returned to garage" : "session ended",
                OutcomeSeverity.Normal, "pit state was not reported as cleared"));
            return;
        }
        if (outcome.PitWaitSkipped)
        {
            lines.Add(new OutcomeLine(
                "pit state", "not applicable", OutcomeSeverity.Good,
                "the pit-speeding penalty is off, so there was nothing to wait for"));
            return;
        }

        if (outcome.PitStateCleared)
        {
            lines.Add(new OutcomeLine(
                "pit state", "cleared", OutcomeSeverity.Good,
                $"cleared after {outcome.TimeToClear.TotalSeconds:F1} s and "
                + $"{outcome.DistanceToClearMetres:F0} m - safe to accelerate"));
            return;
        }

        // Never soften this one. We stopped looking; that is not the same as the
        // pit state having cleared, and the driver acts on the difference.
        lines.Add(new OutcomeLine(
            "pit state", "STILL SET", OutcomeSeverity.Warning,
            $"gave up waiting after {outcome.TimeToClear.TotalSeconds:F1} s and "
            + $"{outcome.DistanceToClearMetres:F0} m. Accelerating now may earn a stop/go."));
    }

    private static void AddPitFlag(List<OutcomeLine> lines, PlacementOutcome outcome)
    {
        if (outcome.LapValidity is { } result)
        {
            lines.Add(new OutcomeLine(
                "pit flag",
                result.Changed ? $"{result.Before} -> {result.After}" : $"already {result.After}",
                result.After == 0 ? OutcomeSeverity.Good : OutcomeSeverity.Warning,
                result.Message));
            return;
        }

        if (outcome.PitFlagFailure is { } failure)
        {
            lines.Add(new OutcomeLine(
                "pit flag", "NOT CLEARED", OutcomeSeverity.Warning, failure));
            return;
        }

        lines.Add(new OutcomeLine(
            "pit flag", "left alone", OutcomeSeverity.Normal,
            "not requested; expect the first crossing to be an out-lap"));
    }

    private static void AddArrival(List<OutcomeLine> lines, PlacementOutcome outcome)
    {
        if (outcome.Arrival is not { } arrival)
        {
            return;
        }

        if (arrival.Verified)
        {
            lines.Add(new OutcomeLine(
                "arrival", "verified", OutcomeSeverity.Good,
                "every field matched what the engine produces on a correct placement"));
            return;
        }

        lines.Add(new OutcomeLine(
            "arrival", "NOT VERIFIED", OutcomeSeverity.Warning,
            string.Join("; ", arrival.Anomalies)));
    }

    /// <summary>
    /// The temporary Flag Rules write performed at arm time, if there was one.
    /// Flag Rules also gates track-limit invalidation, so report its restoration.
    /// </summary>
    public static OutcomeLine? ForPenalty(PlacementOutcome outcome)
    {
        if (outcome.PitSpeedingPenalty is { } write)
        {
            if (write.Changed)
            {
                if (outcome.SessionEnded)
                    return new OutcomeLine("Flag Rules", "session ended", OutcomeSeverity.Normal,
                        "the saved value was not applied to the replacement session");
                var safelyRestored = outcome.PitStateCleared || outcome.ReturnedToGarage;
                return new OutcomeLine(
                    "Flag Rules",
                    $"{write.Before} -> {write.After} -> {write.Before}",
                    safelyRestored ? OutcomeSeverity.Good : OutcomeSeverity.Warning,
                    safelyRestored
                        ? outcome.ReturnedToGarage ? "original value restored on return to the garage"
                            : "temporarily disabled for placement; restored after pit state cleared"
                        : "restored before pit state cleared; keep the pit limiter on or a stop/go may follow");
            }
            return new OutcomeLine(
                "Flag Rules", "already off", OutcomeSeverity.Normal);
        }

        if (outcome.PitSpeedingPenaltyFailure is { } failure)
        {
            return new OutcomeLine(
                "Flag Rules", "NOT DISABLED", OutcomeSeverity.Warning,
                $"{failure}. Speeding in the pit lane may still earn a stop/go.");
        }

        return null;
    }
}
