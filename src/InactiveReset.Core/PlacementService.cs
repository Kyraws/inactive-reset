using System.Diagnostics;

namespace InactiveReset.Core;

public enum PlacementPhase
{
    Idle,
    WaitingForGarage,
    Gating,
    Armed,
    Settling,
    Restoring,
    WaitingToClear,
    Clear,
    LapValidity,
    Done,
    Failed,
    Cancelled,
}

public sealed record PlacementProgress(PlacementPhase Phase, string Message);

/// <summary>
/// What a placement WOULD do. Computed without writing anything, and reused
/// verbatim as the payload if the placement proceeds — so a preview cannot
/// describe a different placement from the one that happens.
/// </summary>
public sealed record PlacementPlan
{
    public required Checkpoint Checkpoint { get; init; }
    public required CalibrationProfile Calibration { get; init; }
    public required PlacementModel Model { get; init; }
    public required LiveState Live { get; init; }
    public required TargetPose Target { get; init; }
    public required SpotEntry ComputedEntry { get; init; }
    public required byte[] Payload { get; init; }

    /// <summary>
    /// Feeding the computed entry back through the forward model must return the
    /// target. A non-zero residual means the inverse and forward models
    /// disagree, i.e. one of them is wrong.
    /// </summary>
    public required Vec3 ForwardRecheck { get; init; }

    /// <summary>Where this plan's D and L came from.</summary>
    public required RestSource RestSource { get; init; }
    public SessionIdentity PlacementIdentity => new(Calibration.TrackName, Calibration.VehicleName);

    public float ResidualMetres => MathF.Sqrt(
        MathF.Pow(ForwardRecheck.X - Target.RestPosition.X, 2)
        + MathF.Pow(ForwardRecheck.Y - Target.RestPosition.Y, 2)
        + MathF.Pow(ForwardRecheck.Z - Target.RestPosition.Z, 2));

    public bool CanProceed => Target.Valid && Live.Preconditions.Passed;
}

public sealed record PlacementOutcome
{
    public double? DirectResetPauseMilliseconds { get; init; }
    public TyreResetResult? TyreReset { get; init; }
    public bool SpeedRestorationAttempted { get; init; }
    public RollingMotionResult? RollingMotion { get; init; }
    public required bool Completed { get; init; }
    public required string Message { get; init; }
    public Vec3 Achieved { get; init; }
    public float HorizontalErrorMetres { get; init; }
    public float VerticalErrorMetres { get; init; }
    public ArrivalVerification? Arrival { get; init; }
    public TimeSpan TimeToClear { get; init; }

    /// <summary>
    /// Whether pit state actually cleared. False means we stopped waiting, NOT
    /// that it is safe to accelerate — the two must never be conflated.
    /// </summary>
    public bool PitStateCleared { get; init; }

    /// <summary>How far the car travelled while waiting. Pit state clears with distance.</summary>
    public float DistanceToClearMetres { get; init; }

    /// <summary>
    /// True when the pit-state wait was skipped because the pit-speeding penalty
    /// is switched off. Distinguishes "we did not need to wait" from "it
    /// cleared", which look the same in the numbers but are not the same claim.
    /// </summary>
    public bool PitWaitSkipped { get; init; }
    public bool ReturnedToGarage { get; init; }
    public bool SessionEnded { get; init; }
    public bool Cancelled { get; init; }

    /// <summary>
    /// What clearing the pit flag did, or null if it was not written. A
    /// secondary guard, NOT the reason a placed lap was being lost -- see
    /// <see cref="SectorWrite"/> for that.
    /// </summary>
    public PitFlagClearResult? LapValidity { get; init; }

    /// <summary>
    /// Why the pit flag was not cleared, when it was attempted and failed. Null
    /// when it succeeded, and null when it was never asked for.
    /// </summary>
    public string? PitFlagFailure { get; init; }

    /// <summary>
    /// What restoring the sector index did, or null if it was not written.
    /// This is the one that actually makes the first crossing count.
    /// </summary>
    public RuleWriteResult? SectorWrite { get; init; }

    /// <summary>
    /// Why the sector was not restored, when it was attempted and failed.
    ///
    /// <para>This field exists because "not requested" and "tried and failed"
    /// are different outcomes that used to look identical -- both left
    /// <see cref="SectorWrite"/> null. The CLI told them apart by inspecting its
    /// own command-line arguments, which is front-end knowledge standing in for
    /// a fact the outcome should have carried, and the web page could not tell
    /// them apart at all.</para>
    /// </summary>
    public string? SectorFailure { get; init; }

    /// <summary>
    /// What disabling the pit-speeding penalty did, or null if it was not
    /// written. Performed at arm time, before the car is placed.
    /// </summary>
    public RuleWriteResult? PitSpeedingPenalty { get; init; }

    /// <summary>Why the pit-speeding penalty could not be disabled, if it could not.</summary>
    public string? PitSpeedingPenaltyFailure { get; init; }
}

/// <summary>
/// What the session actually has loaded, as the game reports it.
///
/// Checkpoint geometry must match the loaded track. Calibration must match the
/// loaded car, which may differ from the capture car.
/// </summary>
public readonly record struct SessionIdentity(string TrackName, string VehicleName)
{
    public static SessionIdentity RequireKnown(SessionIdentity? identity) =>
        identity is { } known && !string.IsNullOrWhiteSpace(known.TrackName) && !string.IsNullOrWhiteSpace(known.VehicleName)
            ? known : throw new GateException("Live track and car identity are unavailable. Wait for telemetry before placing a checkpoint.");

    public static SessionIdentity? From(SharedMemoryReader reader)
    {
        var snapshot = reader.Read();
        return snapshot is null
            || string.IsNullOrWhiteSpace(snapshot.TrackName)
            || string.IsNullOrWhiteSpace(snapshot.VehicleName)
                ? null
                : new SessionIdentity(snapshot.TrackName, snapshot.VehicleName);
    }

    /// <summary>A recorded world pose can be reused by another car on the same track.</summary>
    public void RequireMatches(Checkpoint checkpoint)
    {
        if (!string.Equals(TrackName, checkpoint.TrackName, StringComparison.OrdinalIgnoreCase))
        {
            throw new CheckpointException(
                $"the session has '{TrackName}' / '{VehicleName}' loaded, but checkpoint "
                + $"'{checkpoint.Name}' was captured on '{checkpoint.TrackName}' / "
                + $"'{checkpoint.VehicleName}'. Choose a checkpoint on the loaded track.");
        }
    }

    public void RequireCalibration(CalibrationProfile calibration)
    {
        if (!string.Equals(TrackName, calibration.TrackName, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(VehicleName, calibration.VehicleName, StringComparison.OrdinalIgnoreCase))
            throw new CalibrationException($"calibration is for '{calibration.TrackName}' / " +
                $"'{calibration.VehicleName}', but placement uses '{TrackName}' / '{VehicleName}'");
    }
}

/// <summary>
/// The one implementation of plan → arm → write → settle → restore → clear.
///
/// CLI and UI both call this. When two front ends implement the same sequence
/// separately they drift, and they have done here — one of them kept an older
/// gate-write-restore ordering for a while.
/// </summary>
public sealed class PlacementService(GameSession session)
{
    private readonly GameSession _session = session;

    public static (Checkpoint Checkpoint, SessionIdentity Identity) ResolveDestination(
        string offsetDirectory, string checkpointDirectory, string name, Checkpoint? selected = null)
    {
        SessionIdentity? live = null;
        try
        {
            var path = Path.Combine(offsetDirectory, "shared-memory.json");
            if (!File.Exists(path))
                throw new SharedMemoryException($"missing {path}. Regenerate it with tools/dump-sdk-offsets.");
            using var reader = new SharedMemoryReader(SharedMemoryOffsets.Load(path));
            live = SessionIdentity.From(reader);
        }
        catch (SharedMemoryException)
        {
        }

        var checkpoint = selected ?? Checkpoint.Require(checkpointDirectory, name, live);
        var identity = SessionIdentity.RequireKnown(live);
        identity.RequireMatches(checkpoint);
        return (checkpoint, identity);
    }

    /// <summary>
    /// Compute a plan using live reads without writing game memory.
    /// Constants come from an eligible calibration or the running engine.
    /// </summary>
    public PlacementPlan Plan(
        Checkpoint checkpoint, string dataDirectory, SessionIdentity? sessionIdentity)
    {
        var identity = SessionIdentity.RequireKnown(sessionIdentity);
        identity.RequireMatches(checkpoint);
        var calibration = CalibrationProfile.Find(dataDirectory, identity.TrackName, identity.VehicleName)
            ?? CalibrationProfile.Placeholder(identity.TrackName, identity.VehicleName);
        identity.RequireCalibration(calibration);

        var model = calibration.ToPlacementModel(_session.ReadEngineTunables());

        // The container read does not depend on D or L, so it is safe to read
        // first and then decide the constants from what it says.
        var live = new LiveStateReader(_session).Read(model);

        var rest = !calibration.IsPlaceholder && (!live.IndexedDestination ||
                string.Equals(calibration.ExecutableSha256, _session.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
            ? new RestConstants(model.RestForwardDistance, model.RestLateralOffset, RestSource.Profile)
            : (live.IndexedDestination ? IndexedPlacementMath.Derive(live.Container) : RestModel.Derive(live.Container))
              ?? throw new CalibrationException(
                  $"no calibration for '{checkpoint.TrackName}' / '{checkpoint.VehicleName}', and "
                  + "this build's offset profile does not carry the engine placement fields, so "
                  + "nothing can be derived either.");

        model = model with
        {
            RestForwardDistance = rest.Forward,
            RestLateralOffset = rest.Lateral,
        };

        var target = Geometry.BuildTargetFromRecordedPose(checkpoint.Pose);

        var indexedOffset = new IndexedRestOffset(model.RestForwardDistance,
            model.RestLateralOffset, model.RestVerticalOffset, 0);
        var entry = live.IndexedDestination
            ? IndexedPlacementMath.Invert(target.RestPosition, target.Yaw, live.CurrentEntry, indexedOffset)
            : PlacementMath.InvertToPitPosEntry(target.RestPosition, target.Yaw, live.Container, model, live.CurrentEntry);

        var destination = PlacementMath.PredictDriveDestination(entry, live.Container, model);

        return new PlacementPlan
        {
            Checkpoint = checkpoint,
            Calibration = calibration,
            Model = model,
            Live = live,
            Target = target,
            ComputedEntry = entry,
            Payload = PlacementMath.EncodeSpotEntry(entry),
            ForwardRecheck = live.IndexedDestination ? IndexedPlacementMath.PredictRest(entry, indexedOffset)
                : PlacementMath.PredictRestPosition(destination, live.Container, model),
            RestSource = rest.Source,
        };
    }

    public PlacementOutcome Place(
        PlacementPlan plan, string offsetDirectory, LmuSessionClient menu,
        Action<PlacementProgress>? progress = null, CancellationToken cancellation = default,
        bool clearPitFlag = true, int? setSector = LapValidityController.LastSector,
        TyreResetOptions? tyreOptions = null, bool restoreSpeed = false, TyreResetPreparation? prepared = null, TeleportHeat? heat = null)
    {
        if (prepared is not null && tyreOptions is not null) throw new GateException("Tyres are already prepared.");
        heat?.RequireBuild(_session.ExecutableSha256);
        var standingHeat = !restoreSpeed && heat is not null ? new TeleportHeatPlan(_session, offsetDirectory, heat) : null;
        using var tyres = tyreOptions is null ? null : new TyreResetPreparation(_session, offsetDirectory, tyreOptions, menu, cancellation);
        var slot = plan.Live.Container.SlotIndex;
        var reader = new LiveStateReader(_session);
        bool SameContext() => !_session.Process.HasExited && reader.ResolveSlotIndex() == slot &&
            _session.Memory.ReadUInt64(_session.Resolve(_session.Offsets.SpotTable.IndexedDestination ??
                _session.Offsets.SpotTable.PitPosTable, "placement table")) == plan.Live.Globals.PitPosTable;

        if (restoreSpeed && plan.CanProceed && reader.ReadControlOwner(slot) != 1)
            throw new GateException("Return to the garage before preparing a rolling start.");
        using var brakeHold = restoreSpeed && plan.CanProceed
            ? RollingBrakeHold.Prepare(menu, SameContext,
                message => progress?.Invoke(new(PlacementPhase.Gating, message)), cancellation) : null;

        RollingMotionResult RestoreMotion()
        {
            try
            {
                // A car can creep on a slope after Drive.
                RollingMotion.WaitForGarageHandoff(_session, plan.Checkpoint, offsetDirectory, menu, SameContext,
                    message => progress?.Invoke(new(PlacementPhase.Restoring, message)), cancellation);
                return DirectReset.Restore(_session, plan.Checkpoint, offsetDirectory, menu, true,
                    message => progress?.Invoke(new(PlacementPhase.Restoring, message)), cancellation, heat).Motion
                    ?? throw new GateException("Reset completed without verified speed and gear restoration.");
            }
            finally { brakeHold?.Restore(); }
        }

        return PlacePrepared(plan, progress, cancellation: cancellation, clearPitFlag: clearPitFlag,
            setSector: setSector, tyres: prepared ?? tyres, restoreMotion: restoreSpeed ? RestoreMotion : null,
            heat: heat, applyHeat: standingHeat is null ? null : () => standingHeat.ApplyAfterDrive(slot, offsetDirectory, menu, SameContext, cancellation));
    }

    /// <summary>
    /// Perform the placement.
    ///
    /// The caller must press Drive when <see cref="PlacementPhase.Armed"/> is
    /// reported. The car MUST still be under Ai when the override goes in — if
    /// it is already under the player, Drive was pressed early and accepting
    /// that would measure a placement that never consumed the override.
    /// </summary>
    /// <param name="clearPitFlag">
    /// Clear the pit flag once the car is placed, so the first start/finish
    /// crossing is not demoted to an out-lap. A secondary guard: measurement
    /// shows the engine clears this itself within about half a minute, so this
    /// only matters if you reach the line before it does.
    /// </param>
    /// <param name="setSector">
    /// Sector index to restore after placing, or null to leave it alone.
    /// <see cref="LapValidityController.LastSector"/> by default, which is what
    /// makes the first crossing count at all. See
    /// <see cref="LapValidityController.SetSector"/> for why the value is a
    /// constant and why it is safe when the car is placed earlier in the lap.
    /// </param>
    private PlacementOutcome PlacePrepared(
        PlacementPlan plan,
        Action<PlacementProgress>? progress = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default,
        bool clearPitFlag = true,
        int? setSector = LapValidityController.LastSector,
        TyreResetPreparation? tyres = null,
        Func<RollingMotionResult>? restoreMotion = null, Action? applyHeat = null, TeleportHeat? heat = null)
    {
        if (cancellation.IsCancellationRequested)
            return Failed("cancelled before placement; nothing was written", progress, cancelled: true);
        if (!plan.CanProceed)
        {
            var reasons = plan.Target.Failures.Concat(plan.Live.Preconditions.Failures);
            return Failed($"preconditions not met: {string.Join("; ", reasons)}", progress);
        }

        // Check mapped code before trusting profile fields or changing rules.
        var mapped = _session.Memory.CaptureMappedModule(_session.Process);
        var spot = _session.Offsets.SpotTable;
        if (spot.IndexedDestination is null)
            SpotTableResolver.RequireOrdinaryPitPos(mapped, spot.PitPosTable.Require("PitPos table"));
        else
        {
            var container = _session.Offsets.Containers.ContainerAddress(_session.ModuleBase,
                plan.Live.Container.SlotIndex);
            RequireIndexedDestinationSelection(mapped, spot, plan.Live,
                offset => _session.Memory.ReadInt32(container + offset),
                rva => _session.Memory.ReadUInt64(_session.ModuleBase + rva));
        }
        SpotTableResolver.RequireContainerStride(mapped, _session.Offsets.Containers.Stride);
        SpotTableResolver.RequireContainerArrayBase(
            mapped, _session.Offsets.Containers.ArrayBase.Require("container array base"));
        SpotTableResolver.RequireSpecialSlotIndices(
            mapped, _session.Offsets.Containers, _session.Offsets.Probe.Rva.Require("transform probe"));
        SpotTableResolver.RequireControlOwner(mapped, _session.Offsets.Containers);
        SpotTableResolver.RequireLateralSign(mapped, _session.Offsets.Containers);
        SpotTableResolver.RequireVehicleDimensions(mapped, _session.Offsets.Containers);
        SpotTableResolver.RequirePitState(mapped, _session.Offsets.Containers);

        var reader = new LiveStateReader(_session);
        var slot = plan.Live.Container.SlotIndex;
        var driveWait = Stopwatch.StartNew();
        var driveTimeout = timeout ?? TimeSpan.FromSeconds(120);
        bool SameSession() => !_session.Process.HasExited &&
            _session.Memory.ReadUInt64(_session.Resolve(spot.IndexedDestination ?? spot.PitPosTable,
                "placement table")) == plan.Live.Globals.PitPosTable &&
            reader.ResolveSlotIndex() == slot;

        Report(progress, PlacementPhase.Gating, "checking gates");
        if (reader.ReadControlOwner(slot) != 1)
        {
            return Failed("the car is not parked under Ai - return to the garage first", progress);
        }
        if (!SameSession()) return Failed("the placement session changed; make a new plan", progress);
        tyres?.Stage(_session);

        // Rule restoration outlives the spot transaction: wait for pit clearing
        // or a garage return before re-enabling the saved rule value.
        var (penalty, penaltyFailure) = TryDisablePitSpeedingPenalty(progress);
        if (penalty is null || penalty.After != 0)
            return Failed($"placement was not armed: Flag Rules could not be disabled. {penaltyFailure}", progress);
        using var flags = new PlacementRestoreScope(penalty.Changed,
            () => new RulesController(_session).RestorePitSpeedingPenalty(penalty), SameSession,
            () =>
            {
                PitWaitEnd ReadRestoreState()
                {
                    if (!SameSession()) return PitWaitEnd.SessionEnded;
                    if (reader.ReadControlOwner(slot) == 1) return PitWaitEnd.Garage;
                    return reader.ReadPitState(slot) == 0 ? PitWaitEnd.Cleared : PitWaitEnd.Active;
                }
                if (ReadRestoreState() != PitWaitEnd.Active) return;
                Report(progress, PlacementPhase.WaitingToClear, "Restoring rules safely; return to the garage or wait for pit state to clear.");
                PlacementCleanup.WaitForSafeRestore(ReadRestoreState, () => Thread.Sleep(50), cancellation, () => { });
            });
        if (cancellation.IsCancellationRequested)
            return Failed("cancelled before arming; original Flag Rules restored", progress, cancelled: true);

        using var transaction = SpotWriteTransaction.Begin(
            _session, plan.Live.EntryAddress, plan.Live.EntryBytes, SameSession);

        transaction.Write(plan.Payload);
        Report(progress, PlacementPhase.Armed, "ARMED - press Drive");

        // Wait for a FRESH Ai -> Player transition.
        var sawTransition = false;
        while (driveWait.Elapsed < driveTimeout && !cancellation.IsCancellationRequested)
        {
            if (!SameSession())
                return Failed("the game session changed before Drive; saved values were not written into the new session", progress);
            if (reader.ReadControlOwner(slot) == 0)
            {
                sawTransition = true;
                break;
            }
            Thread.Sleep(15);
        }

        if (!sawTransition && SameSession() && reader.ReadControlOwner(slot) == 0)
            sawTransition = true;
        if (!sawTransition)
        {
            transaction.Restore();
            flags.Restore();
            return Failed((cancellation.IsCancellationRequested ? "cancelled" : "timed out waiting for Drive") +
                "; spot bytes and Flag Rules were restored", progress, cancellation.IsCancellationRequested);
        }

        tyres?.ObserveDrive();
        // Control can flip while the cached pose and motion still describe the garage.
        var arrival = new ArrivalState();
        var observation = Stopwatch.StartNew();
        try
        {
            while (observation.ElapsedMilliseconds < 50 && SameSession())
            {
                if (ArrivalCheck.AtDestination(ReadAchievedPosition(slot), plan.Target.RestPosition))
                {
                    arrival = reader.ReadArrival(slot);
                    break;
                }
                Thread.SpinWait(2500);
            }
        }
        catch (MemoryAccessException) { /* Unverified arrival must not interrupt cleanup. */ }

        Report(progress, PlacementPhase.Settling, "placed - letting the car settle");
        Thread.Sleep(400);

        Report(progress, PlacementPhase.Restoring, "restoring the original bytes");
        transaction.Restore();

        if (!SameSession())
            return Failed("the game session changed during placement; saved values were not written into the new session", progress);
        if (reader.ReadControlOwner(slot) != 0)
            return Failed("returned to the garage before settling; original values restored", progress);

        var tyreReset = tyres?.AfterDrive(heat);
        if (tyreReset is not null) Report(progress, PlacementPhase.Settling, tyreReset.Message);
        if (applyHeat is not null)
        {
            try { applyHeat(); }
            catch (Exception ex)
            {
                tyreReset = new(false, "Teleport tyre or brake update failed: " + ex.Message);
                Report(progress, PlacementPhase.Restoring, tyreReset.Message);
            }
        }
        var achieved = ReadAchievedPosition(slot);
        var dx = achieved.X - plan.Target.RestPosition.X;
        var dy = achieved.Y - plan.Target.RestPosition.Y;
        var dz = achieved.Z - plan.Target.RestPosition.Z;

        // Repair lap state now, before the driver reaches the timing line.
        if (PitPenaltyEnabled()) new RulesController(_session).SetPitSpeedingPenalty(false);
        var (sector, sectorFailure) = TrySetSector(slot, setSector, progress);
        var (lapFix, lapFixFailure) = TryClearPitFlag(slot, clearPitFlag, progress);
        RollingMotionResult? rolling = null;
        string? rollingFailure = null;
        if (restoreMotion is not null)
        {
            try { rolling = restoreMotion(); }
            catch (Exception ex)
            {
                rollingFailure = ex.Message;
                Report(progress, PlacementPhase.Restoring, "Speed restoration failed; continuing placement cleanup. " + ex.Message);
            }
        }
        var stopwatch = Stopwatch.StartNew();
        var distance = 0f;
        var skipped = !flags.Pending;
        var end = PitWaitEnd.Active;

        if (!skipped)
        {
            Report(progress, PlacementPhase.WaitingToClear,
                "placed - drive normally; Flag Rules stay off until pit state clears or you return to the garage");
            end = PlacementCleanup.WaitForSafeRestore(() =>
            {
                if (!SameSession()) return PitWaitEnd.SessionEnded;
                if (reader.ReadControlOwner(slot) == 1) return PitWaitEnd.Garage;
                if (reader.ReadPitState(slot) == 0) return PitWaitEnd.Cleared;
                // Keep suppression verified while this placement owns the session.
                if (PitPenaltyEnabled()) new RulesController(_session).SetPitSpeedingPenalty(false);
                var now = ReadAchievedPosition(slot);
                distance = MathF.Sqrt(MathF.Pow(now.X - achieved.X, 2) + MathF.Pow(now.Z - achieved.Z, 2));
                return PitWaitEnd.Active;
            }, () => Thread.Sleep(50), cancellation, () =>
                Report(progress, PlacementPhase.WaitingToClear,
                    "cleanup requested - return to the garage, or drive until pit state clears; Flag Rules remain off"));
        }
        flags.Restore();
        if (flags.SessionChanged) end = PitWaitEnd.SessionEnded;
        stopwatch.Stop();
        var cancelled = cancellation.IsCancellationRequested;
        var message = end == PitWaitEnd.SessionEnded
            ? "session ended; saved rules were not written into the new session"
            : end == PitWaitEnd.Garage ? "returned to the garage; original Flag Rules restored"
            : cancelled ? "cancelled; original Flag Rules restored"
            : skipped ? "placed; Flag Rules were already off"
            : "CLEAR - original Flag Rules restored";
        if (rollingFailure is not null) message += "; speed restoration failed: " + rollingFailure;
        else if (rolling is not null) message += $"; rolling start requested {rolling.RequestedSpeedKmh:F2} km/h, observed {rolling.ObservedSpeedKmh:F2} km/h";
        if (tyreReset is { Verified: false }) message += "; " + tyreReset.Message;
        Report(progress, end == PitWaitEnd.SessionEnded || rollingFailure is not null || tyreReset is { Verified: false } ? PlacementPhase.Failed
            : cancelled || end == PitWaitEnd.Garage ? PlacementPhase.Cancelled
            : PlacementPhase.Done, message);
        return new PlacementOutcome
        {
            Completed = end != PitWaitEnd.SessionEnded && !cancelled && rollingFailure is null && tyreReset is not { Verified: false },
            SpeedRestorationAttempted = restoreMotion is not null,
            RollingMotion = rolling,
            TyreReset = tyreReset,
            Message = message,
            Achieved = achieved,
            HorizontalErrorMetres = MathF.Sqrt(dx * dx + dz * dz),
            VerticalErrorMetres = dy,
            Arrival = ArrivalCheck.Verify(arrival),
            TimeToClear = stopwatch.Elapsed,
            PitStateCleared = end == PitWaitEnd.Cleared,
            PitWaitSkipped = skipped,
            ReturnedToGarage = end == PitWaitEnd.Garage,
            SessionEnded = end == PitWaitEnd.SessionEnded,
            Cancelled = cancelled,
            DistanceToClearMetres = distance,
            LapValidity = lapFix,
            PitFlagFailure = lapFixFailure,
            SectorWrite = sector,
            SectorFailure = sectorFailure,
            PitSpeedingPenalty = penalty,
            PitSpeedingPenaltyFailure = penaltyFailure,
        };
    }


    /// <summary>
    /// Restore the sector index so the next start/finish crossing is accepted as
    /// a lap completion.
    ///
    /// This is the fix. <c>Slot_Reset</c> zeroes the sector because it assumes
    /// you are leaving the pits at the start of a lap; a placement then breaks
    /// that assumption by putting the car mid-lap. The engine spends the rest of
    /// the lap waiting for a sector line that is already behind the car, and
    /// discards the start/finish crossing entirely -- no lap, no time, no
    /// promotion. Measured, not inferred: see docs/research/PLACEMENT_EVIDENCE.md.
    ///
    /// Like the pit-flag clear, never allowed to fail a placement that already
    /// succeeded.
    /// </summary>
    private (RuleWriteResult? Result, string? Failure) TrySetSector(
        int slot, int? sector, Action<PlacementProgress>? progress)
    {
        if (sector is null)
        {
            return (null, null);
        }

        try
        {
            var result = new LapValidityController(_session).SetSector(slot, sector.Value);
            Report(progress, PlacementPhase.LapValidity,
                   result.Changed
                       ? $"sector {result.Before} -> {result.After}; the next start/finish " +
                         "crossing will count as a lap"
                       : $"sector already {result.After}");
            return (result, null);
        }
        catch (Exception ex)
            when (ex is MemoryAccessException or OffsetProfileException or StaleOffsetException)
        {
            Report(progress, PlacementPhase.LapValidity,
                   $"sector NOT restored - {ex.Message}. The first crossing will be ignored.");
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Clear the pit flag so the next start/finish crossing is not demoted to an
    /// out-lap.
    ///
    /// Never allowed to fail a placement that already succeeded. A profile from
    /// before this field was derived has no <c>pitFlag</c> entry and will throw
    /// here; that is a missing improvement, not a broken placement, and the
    /// difference must survive into what the driver is told.
    /// </summary>
    private (PitFlagClearResult? Result, string? Failure) TryClearPitFlag(
        int slot, bool enabled, Action<PlacementProgress>? progress)
    {
        if (!enabled)
        {
            return (null, null);
        }

        try
        {
            var result = new LapValidityController(_session).ClearPitFlag(slot);
            Report(progress, PlacementPhase.LapValidity, result.Message);
            return (result, null);
        }
        catch (Exception ex)
            when (ex is MemoryAccessException or OffsetProfileException or StaleOffsetException)
        {
            Report(progress, PlacementPhase.LapValidity,
                   $"lap validity NOT applied - {ex.Message}");
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Temporarily switch off Flag Rules, at arm time.
    ///
    /// A failed suppression attempt blocks arming. The driver must never be
    /// told to drive normally unless the penalty gate was verified off.
    /// </summary>
    private (RuleWriteResult? Result, string? Failure) TryDisablePitSpeedingPenalty(
        Action<PlacementProgress>? progress)
    {
        try
        {
            var result = new RulesController(_session).SetPitSpeedingPenalty(enabled: false);
            Report(progress, PlacementPhase.Gating,
                   result.Changed
                       ? $"pit-speeding penalty {result.Before} -> {result.After}"
                       : "pit-speeding penalty already off");
            return (result, null);
        }
        catch (Exception ex)
            when (ex is MemoryAccessException or OffsetProfileException
                     or StaleOffsetException or InvalidOperationException)
        {
            Report(progress, PlacementPhase.Gating,
                   $"pit-speeding penalty NOT disabled - {ex.Message}");
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// Is the pit-lane speeding penalty currently active?
    ///
    /// Read live rather than assumed: this decides whether the driver is asked
    /// to wait at all, and being wrong in one direction wastes two minutes
    /// while being wrong in the other earns a stop/go.
    /// </summary>
    private bool PitPenaltyEnabled()
    {
        try
        {
            var field = _session.Offsets.Rules.FlagRules;
            var address = _session.ModuleBase + field.Rva.Require("Flag Rules");
            var value = field.Type == FieldType.Byte
                ? _session.Memory.ReadByte(address)
                : _session.Memory.ReadInt32(address);
            return value != 0;
        }
        catch (Exception ex) when (ex is MemoryAccessException or OffsetProfileException or StaleOffsetException)
        {
            // If it cannot be read, assume the penalty is live. The cautious
            // direction is the one that does not invite a stop/go.
            return true;
        }
    }

    private Vec3 ReadAchievedPosition(int slot)
    {
        var address = _session.Offsets.Containers.FieldAddress(
            _session.ModuleBase, slot, "vehCachedPose");
        return new Vec3(
            _session.Memory.ReadSingle(address),
            _session.Memory.ReadSingle(address + 4),
            _session.Memory.ReadSingle(address + 8));
    }

    // The normal-slot override selects a different reader's table. It does not
    // select the indexed mode-2 entry and may legitimately be enabled (Daytona).
    internal static void RequireIndexedDestinationSelection(ReadOnlySpan<byte> mapped,
        SpotTableSpec spot, LiveState live, Func<uint, int> readContainerField,
        Func<uint, ulong> readGlobalPointer)
    {
        var indexed = SpotTableResolver.FindIndexedDestination(mapped);
        var mode = SpotTableResolver.FindDestinationMode(mapped);
        if (!live.IndexedDestination || indexed is null ||
            indexed.TableRva != spot.IndexedDestination?.Require("indexed destination") ||
            mode is null || mode.Offset != spot.DestinationModeOffset)
            throw new GateException("the indexed destination reader no longer matches the offset profile; reconnect");
        if (readContainerField(mode.Offset) != 0)
            throw new GateException("the car's destination mode changed; return to the garage and retry");
        if (readContainerField(indexed.PitIndexOffset) != live.Container.PitIndex)
            throw new GateException("the car's pit index changed; make a new placement plan");
        if (readGlobalPointer(indexed.TableRva) != live.Globals.PitPosTable)
            throw new GateException("the indexed destination table changed; make a new placement plan");
        if (IndexedPlacementMath.EntryAddress(live.Globals.PitPosTable,
                live.Container.PitIndex) != live.EntryAddress)
            throw new GateException("the indexed destination entry does not match the placement plan");
    }

    private static PlacementOutcome Failed(string message, Action<PlacementProgress>? progress,
        bool cancelled = false)
    {
        progress?.Invoke(new PlacementProgress(cancelled ? PlacementPhase.Cancelled : PlacementPhase.Failed, message));
        return new PlacementOutcome { Completed = false, Message = message, Cancelled = cancelled };
    }

    /// <summary>
    /// Invoked SYNCHRONOUSLY and in order, deliberately.
    ///
    /// This was originally an <c>IProgress&lt;T&gt;</c>, which captures a
    /// SynchronizationContext and posts callbacks — on a console app, to the
    /// thread pool. Reports then arrive out of order, and "CLEAR" was observed
    /// printing after "done". These phases drive AUDIO CUES the driver acts on,
    /// so an out-of-order CLEAR tone could tell someone to accelerate while
    /// still carrying pit state. Ordering is a correctness requirement here, not
    /// a cosmetic one.
    ///
    /// A UI that needs to marshal to its own thread should do so inside its own
    /// callback, where it can preserve order explicitly.
    /// </summary>
    private static void Report(Action<PlacementProgress>? progress, PlacementPhase phase, string message) =>
        progress?.Invoke(new PlacementProgress(phase, message));
}
