using System.Text.Json;
using System.Text.Json.Nodes;
using InactiveReset.Core;

namespace InactiveReset.Ui;

/// <summary>
/// Adapts the Core services for the web front end.
///
/// A placement takes as long as the driver takes to press Drive, so it cannot
/// be a request/response: it runs on a background task and the page polls
/// <c>/api/state</c> for the current phase. Everything else is synchronous.
/// </summary>
public sealed class PlacementRunner(string offsetDirectory, string dataDirectory)
{
    // System.Threading.Lock is .NET 9+; this targets .NET 8.
    private readonly object _gate = new();
    private readonly List<string> _log = [];

    private PlacementPhase _phase = PlacementPhase.Idle;
    private string _phaseMessage = "";
    private string? _cleanupFailure;
    private bool _resetDuringCleanup;
    private PlacementOutcome? _lastOutcome;

    // Kept beside the outcome so the report can judge staleness later, when the
    // session and plan that produced it are long gone.
    private CalibrationProfile? _lastCalibration;
    private string? _lastBuildSha256;
    private Task? _running;
    private CancellationTokenSource? _placementCancellation;
    private bool _stopping;
    private GameSession? _captureSession;
    private bool _tyresPending;
    private Action<GameSession, TyreResetPreparation>? _garagePlacement;
    private readonly LmuSessionClient _sessionMenu = new(dataDirectory: dataDirectory);
    private readonly Func<GameSession> _readAttachment = () => GameSession.Attach(offsetDirectory, forWriting: false);
    private readonly Func<GameRunState> _gameRunning = GameLauncher.Running;
    private const string EacToolsMessage = "Teleporting, tyre preparation and practice-rule changes are disabled while Easy Anti-Cheat (EAC) is on. Close LMU and choose Launch local play to use them.";

    private void RequireMemoryAccess()
    {
        if (_gameRunning().Protected) throw new GateException(EacToolsMessage);
    }

    internal PlacementRunner(string offsetDirectory, string dataDirectory, LmuSessionClient menu,
        Func<GameSession> readAttachment, Func<GameRunState> gameRunning) : this(offsetDirectory, dataDirectory)
    { _sessionMenu = menu; _readAttachment = readAttachment; _gameRunning = gameRunning; }

    private string Checkpoints => Path.Combine(dataDirectory, "checkpoints");
    private readonly CheckpointLibrary _library = new(Path.Combine(dataDirectory, "checkpoints"));

    public Task<JsonObject> TrackMapAsync(string id) => _sessionMenu.TrackMapAsync(id);

    public JsonObject ManageCheckpoint(JsonObject body)
    {
        lock (_gate)
        {
            if (_stopping || _running is { IsCompleted: false }) throw new GateException("Wait for the current operation before changing checkpoints.");
            var action = body["action"]?.GetValue<string>();
            if (action == "clearQuick")
            {
                var nav = _sessionMenu.NavigationAsync().GetAwaiter().GetResult();
                var live = Session_();
                var track = live?["track"]?.GetValue<string>();
                var vehicle = live?["vehicle"]?.GetValue<string>();
                if (nav["state"]?["gameState"]?.GetValue<string>() != "GSTATE_DYN" ||
                    nav["loadingStatus"]?["loading"]?.GetValue<bool>() == true ||
                    string.IsNullOrWhiteSpace(track) || string.IsNullOrWhiteSpace(vehicle) ||
                    track != body["track"]?.GetValue<string>() || vehicle != body["vehicle"]?.GetValue<string>())
                    throw new GateException("The capture scope changed. Confirm again in the loaded session.");
                var ids = body["ids"] as JsonArray ?? throw new CheckpointException("Confirm the Quick Captures to clear.");
                return new() { ["ok"] = true, ["count"] = _library.ClearQuick(track, vehicle,
                    ids.Select(id => id?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal)) };
            }
            if (action == "undo") return new() { ["ok"] = true, ["id"] = _library.Undo(body["token"]?.GetValue<string>() ?? "") };
            var id = body["id"]?.GetValue<string>() ?? "";
            if (action == "delete") return new() { ["ok"] = true, ["token"] = _library.Delete(id) };
            if (action is "rename" or "copy") return new() { ["ok"] = true, ["id"] = _library.RenameOrCopy(id, body["name"]?.GetValue<string>() ?? "", action == "copy") };
            throw new GateException("Unknown checkpoint action.");
        }
    }
    // Both calibration directories are resolved from the data directory itself;
    // see CalibrationProfile.LoadAllForData.

    // ---- state -------------------------------------------------------------

    public JsonObject State()
    {
        var state = new JsonObject();
        var protectedGame = _gameRunning().Protected;
        GameSession? session = null;

        try
        {
            if (protectedGame) throw new GateException(EacToolsMessage);
            session = _readAttachment();
            state["connected"] = true;
            state["pid"] = session.Process.Id;
            state["build"] = session.ExecutableSha256[..8];
            state["rollingStartSupported"] = session.Offsets.Motion is not null;
            state["resetUnavailableReason"] = session.Offsets.MotionUnavailableReason;
            state["moduleBase"] = $"0x{session.ModuleBase:X}";
            state["gameVersion"] = session.Offsets.FileVersion;

            var gates = new JsonArray();
            foreach (var gate in session.Gates)
            {
                gates.Add(new JsonObject
                {
                    ["name"] = gate.Name,
                    ["passed"] = gate.Passed,
                    ["detail"] = gate.Detail,
                });
            }
            state["gates"] = gates;

            var all = new RulesController(session).ReadAll();

            var rules = new JsonArray();
            foreach (var rule in all)
            {
                rules.Add(new JsonObject
                {
                    ["name"] = rule.Name,
                    ["value"] = rule.Value,
                    ["display"] = rule.Display,
                    ["resolved"] = rule.Resolved,
                    ["effect"] = rule.Resolved
                        ? rule.Effect
                        : "address not re-derived for this build - not read",
                    ["writableLive"] = rule.WritableLive,
                    ["domain"] = rule.Domain,
                    ["rva"] = $"0x{rule.Rva:X7}",
                    ["address"] = $"0x{rule.Address:X}",
                });
            }
            state["rules"] = rules;

            // Track limits is the only penalty left as a choice. Steward
            // penalties are absent because nothing here can change them, and an
            // unusable control is worse than none.
            var pit = all.FirstOrDefault(r => r.Name.Contains("Pit-speeding"));
            var limits = all.FirstOrDefault(r => r.Name.Contains("lap invalidation"));

            state["penalties"] = new JsonObject
            {
                ["trackLimits"] = new JsonObject
                {
                    ["label"] = "Track Limits",
                    ["detail"] = "penalties and lap invalidation for going off track",
                    ["on"] = limits is not null && limits.Resolved && limits.Value != 0,
                    // An unresolved address is not a known "off": the control must
                    // be unusable, not confidently wrong.
                    ["known"] = limits is not null && limits.Resolved,
                },
            };

            // The pit-speeding penalty is NOT a toggle. Placement temporarily
            // disables Flag Rules, then restores them when pit state clears.
            // Show the live value, not an assumption about the last write.
            //
            // NOTE: this is the penalty, not the car's pit limiter, which this
            // tool never touches. See docs/CONTEXT.md; the two were confused for as
            // long as this control was labelled "Pit Limiter".
            state["pitSpeedingPenalty"] = new JsonObject
            {
                ["label"] = "Pit-speeding penalty",
                ["detail"] = "Flag Rules temporarily off during placement, restored after pit state clears",
                ["on"] = pit is not null && pit.Resolved && pit.Value != 0,
                ["known"] = pit is not null && pit.Resolved,
            };

            state["lapValidity"] = LapValidity_(session);
            try
            {
                var live = new LiveStateReader(session);
                var owner = live.ReadControlOwner(live.ResolveSlotIndex());
                if (owner is 0 or 1) state["inGarage"] = owner == 1;
            }
            catch (Exception ex) when (ex is MemoryAccessException or GateException) { }
            try
            {
                state["tyreRules"] = JsonSerializer.SerializeToNode(
                    TyrePhysicsReader.Read(session, offsetDirectory),
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            }
            catch (Exception ex) when (ex is MemoryAccessException or OffsetProfileException or StaleOffsetException or GateException or InvalidOperationException or FormatException or OverflowException or IOException)
            {
                state["tyreRulesError"] = ex.Message;
            }
        }
        catch (Exception ex)
        {
            state["connected"] = false;
            if (protectedGame) state["memoryUnavailableReason"] = EacToolsMessage;
            else state["error"] = ex.Message;
            if (ex is GameAccessDeniedException)
            {
                state["processAccessDenied"] = true;
                state["memoryUnavailableReason"] = ex.Message;
            }
        }

        // Reuse the verified read-only handle so a Quick Capture samples at the key press.
        lock (_gate)
        {
            _captureSession?.Dispose();
            if (_stopping || state["connected"]?.GetValue<bool>() != true)
            {
                session?.Dispose();
                session = null;
            }
            _captureSession = session;
        }
        state["game"] = Game_();
        state["session"] = Session_();
        var checkpointErrors = new JsonArray();
        state["checkpoints"] = Checkpoints_(checkpointErrors);
        state["checkpointErrors"] = checkpointErrors;
        state["calibrations"] = Calibrations_();

        lock (_gate)
        {
            state["phase"] = _phase.ToString();
            state["phaseMessage"] = _phaseMessage;
            state["busy"] = _running is { IsCompleted: false };
            state["operationId"] = _running?.Id;
            state["tyresPending"] = _tyresPending;
            state["preparingTyres"] = _tyresPending || _garagePlacement is not null;
            state["log"] = new JsonArray(_log.TakeLast(40).Select(l => (JsonNode)l!).ToArray());
            state["outcome"] = _lastOutcome is null ? null : new JsonObject
            {
                ["completed"] = _lastOutcome.Completed,
                ["lines"] = OutcomeLines(_lastOutcome, _lastCalibration, _lastBuildSha256),
            };
        }
        return state;
    }

    /// <summary>
    /// The placement report, verbatim.
    ///
    /// This method does not decide what anything means, and must not start. The
    /// page renders whatever lines arrive, so a line added in
    /// <see cref="PlacementReport"/> reaches the driver without either front end
    /// being touched. That is the whole point: the previous hand-built version
    /// of this block silently omitted the sector write -- the one field that
    /// decides whether a placed lap counts -- for as long as it existed.
    /// </summary>
    private static JsonArray OutcomeLines(
        PlacementOutcome outcome, CalibrationProfile? calibration, string? buildSha256)
    {
        var penalty = PlacementReport.ForPenalty(outcome);
        var lines = penalty is null
            ? PlacementReport.For(outcome, calibration, buildSha256)
            : [penalty, .. PlacementReport.For(outcome, calibration, buildSha256)];

        return new JsonArray(lines.Select(line => (JsonNode)new JsonObject
        {
            ["label"] = line.Label,
            ["value"] = line.Value,
            ["severity"] = line.Severity.ToString().ToLowerInvariant(),
            ["sentence"] = line.Sentence,
        }).ToArray());
    }

    /// <summary>
    /// Whether the current and next lap will be timed.
    ///
    /// Read back from memory on every refresh, like the rules are — the state
    /// the engine is actually in, not what the tool last asked for. Null when
    /// there is no slot to read (menus) or when the loaded profile predates
    /// these fields; both are absences, not failures, so neither is allowed to
    /// take the rest of the state down with it.
    /// </summary>
    private static JsonNode? LapValidity_(GameSession session)
    {
        try
        {
            var slot = new LiveStateReader(session).ResolveSlotIndex();
            var lap = new LapValidityController(session).Read(slot);
            return new JsonObject
            {
                ["countLapFlag"] = lap.CountLapFlag,
                ["counting"] = lap.Counting.ToString(),
                ["lapCountsNext"] = lap.LapCountsNext,
                ["pitFlag"] = lap.PitFlag,
                ["pitState"] = lap.PitState,
                ["sector"] = lap.Sector,
                ["lapNumber"] = lap.LapNumber,
                ["lapStartEt"] = lap.LapStartEt,
                ["currentLapTimed"] = lap.CurrentLapIsTimed,
                ["nextLapTimed"] = lap.NextLapWillBeTimed,
                ["summary"] = lap.Summary,
            };
        }
        catch (Exception ex)
            when (ex is MemoryAccessException or OffsetProfileException or StaleOffsetException)
        {
            return null;
        }
    }

    /// <summary>
    /// Track, car and where it currently is, from LMU's own shared memory.
    ///
    /// Null while the game is in menus, which is the normal state between
    /// sessions rather than an error worth showing.
    /// </summary>
    /// <summary>
    /// Whether the game is up, how it was started, and whether we could start
    /// it. Reported even when <c>connected</c> is false -- especially then,
    /// since "not running" and "running, but protected" are the two cases the
    /// launch buttons exist for and they must not look alike.
    /// </summary>
    private JsonNode? Game_()
    {
        var running = _gameRunning();
        var game = new JsonObject
        {
            ["running"] = running.Running,
            ["protected"] = running.Protected,
            ["attachable"] = running.Attachable,
            ["pid"] = running.ProcessId,
        };

        try
        {
            var install = GameLauncher.Locate(dataDirectory);
            game["install"] = install.Root;
            game["foundBy"] = install.Source;
            game["canLaunchDirect"] = File.Exists(install.DirectExe);
            game["canLaunchProtected"] = File.Exists(install.ProtectedExe);
        }
        catch (GameInstallException ex)
        {
            // Not being able to find the install disables the launch buttons.
            // It says nothing about a session that is already running, so it
            // must not be reported as a connection failure.
            game["installError"] = ex.Message;
            game["canLaunchDirect"] = false;
            game["canLaunchProtected"] = false;
        }

        return game;
    }

    /// <summary>
    /// Start the game one way or the other.
    ///
    /// The mode is required in the body and not defaulted, for the same reason
    /// the CLI verb requires it: the two launches are not interchangeable, and
    /// only one of them produces a session this tool can use.
    /// </summary>
    public JsonObject Launch(JsonObject body)
    {
        var mode = body["mode"]?.GetValue<string>() switch
        {
            "direct" => LaunchMode.Direct,
            "eac" => LaunchMode.Protected,
            _ => throw new InvalidOperationException("mode must be 'direct' or 'eac'"),
        };

        var result = GameLauncher.Launch(mode, dataDirectory);

        lock (_gate)
        {
            _log.Add($"launched {Path.GetFileName(result.ExecutablePath)} (pid {result.ProcessId})");
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["mode"] = mode == LaunchMode.Direct ? "direct" : "eac",
            ["pid"] = result.ProcessId,
            ["message"] = result.Message,
        };
    }

    private JsonNode? Session_()
    {
        try
        {
            var path = Path.Combine(offsetDirectory, "shared-memory.json");
            if (!File.Exists(path))
            {
                return null;
            }

            using var reader = new SharedMemoryReader(SharedMemoryOffsets.Load(path));
            var snapshot = reader.Read();
            if (snapshot is null)
            {
                return null;
            }

            var target = Geometry.BuildTargetFromRecordedPose(snapshot.Pose);
            return new JsonObject
            {
                ["track"] = snapshot.TrackName,
                ["vehicle"] = snapshot.VehicleName,
                ["vehicleModel"] = VehicleCatalog.Model(snapshot.VehicleName) ?? VehicleCatalog.UnknownModel,
                ["vehicleCompatibilityKey"] = VehicleCatalog.CompatibilityKey(snapshot.VehicleName),
                ["lapDistance"] = snapshot.LapDistance,
                ["gear"] = snapshot.Gear,
                ["speedKmh"] = snapshot.SpeedKmh,
                ["x"] = snapshot.Pose.Position.X,
                ["y"] = snapshot.Pose.Position.Y,
                ["z"] = snapshot.Pose.Position.Z,
                ["yaw"] = target.Yaw,
                ["capturable"] = snapshot.Details?.Driving == true,
                ["tyres"] = JsonSerializer.SerializeToNode(snapshot.Tyres,
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private JsonArray Checkpoints_(JsonArray errors)
    {
        var array = new JsonArray();
        foreach (var checkpoint in Checkpoint.LoadAll(Checkpoints, message => errors.Add((JsonNode)message)).OrderBy(c => c.Name))
        {
            var rollingIssue = RollingMotion.CaptureIssue(checkpoint.LocalVelocityMetresPerSecond, checkpoint.Gear);
            array.Add(new JsonObject
            {
                ["name"] = checkpoint.IsQuickCapture && checkpoint.CapturedUtc is { } when
                    ? $"Quick capture · {when.ToLocalTime():MMM d HH:mm:ss.fff}" : checkpoint.Name,
                ["id"] = checkpoint.SelectionId(Checkpoints),
                ["track"] = checkpoint.TrackName,
                ["vehicle"] = checkpoint.VehicleName,
                ["vehicleModel"] = VehicleCatalog.Model(checkpoint.VehicleName) ?? VehicleCatalog.UnknownModel,
                ["vehicleCompatibilityKey"] = VehicleCatalog.CompatibilityKey(checkpoint.VehicleName),
                ["lapDistance"] = checkpoint.LapDistance,
                ["speedKmh"] = checkpoint.SpeedKmh,
                ["hasWear"] = checkpoint.Wear is not null,
                ["rollingEligible"] = rollingIssue is null,
                ["rollingUnavailableReason"] = rollingIssue,
                ["gear"] = checkpoint.Gear,
                ["quick"] = checkpoint.IsQuickCapture,
                ["x"] = checkpoint.Pose.Position.X,
                ["z"] = checkpoint.Pose.Position.Z,
            });
        }
        return array;
    }

    private JsonArray Calibrations_()
    {
        var array = new JsonArray();
        foreach (var calibration in CalibrationProfile.LoadAllForData(dataDirectory))
        {
            array.Add(new JsonObject
            {
                ["track"] = calibration.TrackName,
                ["vehicle"] = calibration.VehicleName,
                ["forwardDistance"] = calibration.ForwardDistance,
                ["verticalOffset"] = calibration.VerticalOffset,
                ["lateralOffset"] = calibration.LateralOffset,
                ["locked"] = calibration.Locked,
                ["advisory"] = calibration.Advisory,
                ["build"] = calibration.ExecutableSha256 is { Length: >= 8 } hash ? hash[..8] : null,
            });
        }
        return array;
    }


    public Task<JsonObject> SessionSetupAsync() => _sessionMenu.SetupAsync();
    public Task<JsonObject> SessionCatalogAsync() => _sessionMenu.CatalogAsync();
    public async Task<JsonObject> SessionNavigationAsync()
    {
        var result = await _sessionMenu.NavigationAsync();
        var game = _gameRunning();
        result["protected"] = game.Protected;
        result["pid"] = game.ProcessId;
        lock (_gate)
        {
            result["operationBusy"] = _running is { IsCompleted: false };
            result["operationMessage"] = _phaseMessage;
        }
        return result;
    }

    public Task<JsonObject> SessionActionAsync(JsonObject body)
    {
        TaskCompletionSource<JsonObject> completion;
        CancellationToken token;
        lock (_gate)
        {
            if (_stopping) throw new GateException("The app is closing.");
            if (_running is { IsCompleted: false }) throw new GateException("Wait for the current operation to finish before changing sessions.");
            var game = _gameRunning();
            if (!game.Running) throw new GateException("Open LMU and return to its single-player main menu before setting up a session.");
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _running = completion.Task;
            _placementCancellation?.Dispose();
            _placementCancellation = new CancellationTokenSource();
            token = _placementCancellation.Token;
        }
        _ = RunSessionActionAsync(body, completion, token);
        return completion.Task;
    }

    private async Task RunSessionActionAsync(JsonObject body, TaskCompletionSource<JsonObject> completion, CancellationToken cancellation)
    {
        var starting = body["action"]?.GetValue<string>() == "start";
        try
        {
            JsonObject result;
            if (starting)
            {
                lock (_gate) { _log.Clear(); _lastOutcome = null; }
                await _sessionMenu.StartAsync(message => OnProgress(new(PlacementPhase.Gating, message)), cancellation, body["setup"] as JsonObject);
                OnProgress(new(PlacementPhase.Done, "Session loaded. Switch to LMU and press Drive."));
                result = new() { ["ok"] = true };
            }
            else if (body["action"]?.GetValue<string>() == "menu")
            {
                await _sessionMenu.ReturnToMenuAsync(cancellation);
                result = await _sessionMenu.SetupAsync(cancellation);
            }
            else result = await _sessionMenu.ChangeAsync(body, cancellation);
            completion.SetResult(result);
        }
        catch (OperationCanceledException)
        {
            if (starting) OnProgress(new(PlacementPhase.Cancelled, "Monitoring stopped. A session already accepted by LMU may still load."));
            completion.SetResult(new() { ["error"] = "Operation cancelled. Check LMU before starting again." });
        }
        catch (Exception ex)
        {
            if (starting) OnProgress(new(PlacementPhase.Failed, ex.Message));
            completion.SetResult(new() { ["error"] = ex.Message });
        }
    }

    // ---- actions -----------------------------------------------------------

    public JsonObject SetRules(JsonObject body)
    {
        RequireMemoryAccess();
        lock (_gate)
        {
            if (_stopping || _running is { IsCompleted: false }) throw new GateException("Wait for the current operation before changing rules.");
            _sessionMenu.RequirePracticeAsync().GetAwaiter().GetResult();
            return SetRulesCore(body);
        }
    }

    private JsonObject SetRulesCore(JsonObject body)
    {
        var enable = body["enable"]?.GetValue<bool>() ?? false;
        var pit = body["pitSpeeding"]?.GetValue<bool>() ?? false;
        var limits = body["trackLimits"]?.GetValue<bool>() ?? false;

        using var session = GameSession.Attach(offsetDirectory, forWriting: true);
        var rules = new RulesController(session);

        var changes = new JsonArray();
        if (pit)
        {
            Add(changes, rules.SetPitSpeedingPenalty(enable));
        }
        if (limits)
        {
            foreach (var result in rules.SetTrackLimits(enable))
            {
                Add(changes, result);
            }
        }

        Log(enable ? "penalties enabled" : "penalties disabled");
        return new JsonObject { ["ok"] = true, ["changes"] = changes };

        static void Add(JsonArray array, RuleWriteResult result) => array.Add(new JsonObject
        {
            ["name"] = result.Name,
            ["address"] = $"0x{result.Address:X}",
            ["before"] = result.Before,
            ["after"] = result.After,
            ["changed"] = result.Changed,
        });
    }

    public JsonObject TyrePreview(JsonObject body)
    {
        var source = body["recording"]?.GetValue<string>() is string segment
            ? new TelemetryTimeline(dataDirectory).Select(segment, sequence: body["sequence"]?.GetValue<long>()
                ?? throw new GateException("An exact sample sequence is required.")).Checkpoint
            : body["checkpoint"]?.GetValue<string>() is { Length: > 0 } id ? Checkpoint.Require(Checkpoints, id) : null;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var result = new JsonObject();
        if (source?.Tyres is not null)
            result["captured"] = JsonSerializer.SerializeToNode(new { tyres = source.Tyres, damage = source.Wear?.DamagePreview() }, options);
        lock (_gate)
        {
            var game = _gameRunning();
            if (_stopping || _running is { IsCompleted: false } || !game.Attachable ||
                _captureSession is null || _captureSession.Process.Id != game.ProcessId) return result;
            try
            {
                _sessionMenu.RequirePracticeAsync().GetAwaiter().GetResult();
                using var reader = new SharedMemoryReader(SharedMemoryOffsets.Load(Path.Combine(offsetDirectory, "shared-memory.json")));
                if (reader.Read() is { Details.Driving: true } frame)
                    result["live"] = JsonSerializer.SerializeToNode(TyreWear.Preview(_captureSession, reader, frame), options);
            }
            catch (Exception ex) when (ex is GateException or MemoryAccessException or IOException or OffsetProfileException or StaleOffsetException)
            {
                result["liveError"] = ex.Message;
            }
        }
        return result;
    }

    public JsonObject Capture(JsonObject body)
    {
        lock (_gate)
        {
            if (_stopping || _running is { IsCompleted: false }) throw new GateException("Wait for the current operation before capturing a checkpoint.");
            return CaptureCore(body);
        }
    }

    private JsonObject CaptureCore(JsonObject body)
    {
        var navigation = _sessionMenu.NavigationAsync().GetAwaiter().GetResult();
        if (navigation["state"]?["gameState"]?.GetValue<string>() != "GSTATE_DYN" ||
            navigation["loadingStatus"]?["loading"]?.GetValue<bool>() == true)
            throw new CheckpointException("Load a session and press Drive in LMU before capturing a checkpoint. The menu may still show the previous car position.");
        var quick = body["quick"]?.GetValue<bool>() ?? false;
        var name = quick ? CaptureService.QuickCaptureName : body["name"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new CheckpointException("a checkpoint name is required");
        }

        var offsets = SharedMemoryOffsets.Load(Path.Combine(offsetDirectory, "shared-memory.json"));
        using var reader = new SharedMemoryReader(offsets);
        var running = _gameRunning();
        var game = running.Attachable && _captureSession?.Process.Id == running.ProcessId &&
            navigation["state"]?["settingMode"]?.GetValue<string>() == "SETTING_GRANDPRIX" &&
            navigation["state"]?["gameSession"]?.GetValue<string>()?.StartsWith("PRACTICE", StringComparison.Ordinal) == true
            ? _captureSession : null;
        var result = new CaptureService(reader).Capture(name, game, Log);
        if (result.Checkpoint.Wear is null) Log("No stable fitted wear profile. Captured mode will keep live wear.");

        if (!result.Usable)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["error"] = "this pose cannot become a placement target",
                ["failures"] = new JsonArray(result.Target.Failures.Select(f => (JsonNode)f!).ToArray()),
            };
        }

        var path = CaptureService.Save(result.Checkpoint, Checkpoints, quick, appendQuick: quick);
        var rollingIssue = RollingMotion.CaptureIssue(result.Checkpoint.LocalVelocityMetresPerSecond, result.Checkpoint.Gear);
        Log($"captured '{name}' at {result.Checkpoint.LapDistance:F0} m");
        return new JsonObject { ["ok"] = true, ["path"] = path, ["rollingIssue"] = rollingIssue,
            ["id"] = Path.GetRelativePath(Checkpoints, path).Replace('\\', '/') };
    }

    /// <summary>
    /// Start a placement on a background task. Returns immediately; the page
    /// follows progress through <see cref="State"/>.
    /// </summary>
    public JsonObject StartPlace(JsonObject body)
    {
        RequireMemoryAccess();
        var tyreOptions = ReadTyreOptions(body);
        var heat = body["heat"]?.Deserialize<HeatOverrides>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        heat?.Validate();
        var mode = body["tyreMode"]?.GetValue<string>() ?? (heat is null ? "captured" : "custom");
        var condition = body["condition"]?.Deserialize<double[]>();
        if (body["flatSpotsMm"] is not null) throw new GateException("Refresh the app to choose tyre-relative flat spots.");
        var flatSpots = body["flatSpotPercent"]?.Deserialize<double[]>();
        var wheelModes = body["wheelModes"]?.Deserialize<string[]>();
        if (wheelModes is not null && (tyreOptions is not null || body["preparationId"] is not null))
            throw new GateException("Cancel garage preparation before using per-wheel modes.");
        if (flatSpots is not null && (tyreOptions is not null || body["preparationId"] is not null))
            throw new GateException("Cancel garage preparation before applying flat spots.");
        if (mode is not ("live" or "captured" or "custom") ||
            condition is not null && (mode != "custom" || condition.Length != 4 || condition.Any(v => v is not (>= 0 and <= 100))))
            throw new GateException("Invalid tyre mode or condition.");
        if (mode == "live" && (tyreOptions is not null || body["preparationId"] is not null))
            throw new GateException("Cancel garage preparation before using Live.");
        var restoreSpeed = body["restoreSpeed"]?.GetValue<bool>() ?? true;
        var directReset = body["directReset"]?.GetValue<bool>() ?? false;
        var recorded = body["recording"]?.GetValue<string>();
        var selection = recorded is null ? null : new TelemetryTimeline(dataDirectory).Select(recorded,
            sequence: body["sequence"]?.GetValue<long>() ?? throw new GateException("An exact sample sequence is required."));
        if (selection is not null && restoreSpeed && selection.RollingUnavailableReason is { } reason) throw new GateException(reason);
        var name = selection?.Checkpoint.Name ?? body["checkpoint"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new CheckpointException("a checkpoint name is required");
        }

        lock (_gate)
        {
            if (_stopping) return new JsonObject { ["error"] = "the app is closing" };
            if (body["preparationId"] is JsonNode id)
            {
                if (!_tyresPending || _placementCancellation!.IsCancellationRequested || id.GetValue<int>() != _running?.Id || directReset || tyreOptions is not null)
                    return new JsonObject { ["error"] = "Tyre preparation changed. Check Activity before teleporting." };
                _tyresPending = false;
                _phase = PlacementPhase.Gating;
                _phaseMessage = "Checking the checkpoint with prepared tyres. Wait for Drive.";
                var preparationToken = _placementCancellation.Token;
                _garagePlacement = (session, tyres) => RunPlacement(name, null, restoreSpeed, false,
                    preparationToken, selection: selection, garage: session, prepared: tyres, heat: heat, mode: mode, condition: condition);
                return new JsonObject { ["ok"] = true };
            }
            Task? cleanup = null;
            if (_running is { IsCompleted: false })
            {
                if (_phase != PlacementPhase.WaitingToClear || _resetDuringCleanup)
                    return new JsonObject { ["ok"] = false, ["error"] = "a placement is already running" };
                cleanup = _running;
            }
            _cleanupFailure = null;
            _resetDuringCleanup = cleanup is not null;
            _log.Clear();
            _lastOutcome = null;
            _lastCalibration = null;
            _lastBuildSha256 = null;
            _phase = PlacementPhase.Gating;
            _phaseMessage = "Checking the live Practice session";
            _placementCancellation?.Dispose();
            _placementCancellation = new CancellationTokenSource();
            var token = _placementCancellation!.Token;
            _running = Task.Run(() => RunPlacement(name, tyreOptions, restoreSpeed, directReset, token, cleanup, selection, heat: heat, mode: mode, condition: condition, flatSpots: flatSpots, wheelModes: wheelModes));
        }
        return new JsonObject { ["ok"] = true };
    }

    private static TyreResetOptions? ReadTyreOptions(JsonObject body)
    {
        if (body["tyres"] is not JsonObject value) return null;
        using var document = JsonDocument.Parse(value.ToJsonString());
        return TyreResetOptions.FromJson(document.RootElement);
    }

    public JsonObject StartTyres(JsonObject body)
    {
        RequireMemoryAccess();
        var options = ReadTyreOptions(body) ?? new TyreResetOptions();
        lock (_gate)
        {
            if (_stopping) return new JsonObject { ["error"] = "the app is closing" };
            if (_running is { IsCompleted: false })
                return new JsonObject { ["error"] = "an operation is already running" };
            _log.Clear();
            _lastOutcome = null;
            _phase = PlacementPhase.Gating;
            _phaseMessage = "preparing tyres";
            _placementCancellation?.Dispose();
            _placementCancellation = new CancellationTokenSource();
            var token = _placementCancellation.Token;
            _running = Task.Run(() => RunTyres(options, token));
        }
        return new JsonObject { ["ok"] = true };
    }

    private void RunTyres(TyreResetOptions options, CancellationToken cancellation)
    {
        try
        {
            _sessionMenu.RequirePracticeAsync(cancellation, retryOnTimeout: true).GetAwaiter().GetResult();
            using var session = GameSession.Attach(offsetDirectory, forWriting: true);
            using var tyres = new TyreResetPreparation(session, offsetDirectory, options, _sessionMenu, cancellation);
            var reader = new LiveStateReader(session);
            var slot = reader.ResolveSlotIndex();
            cancellation.ThrowIfCancellationRequested();
            tyres.Stage();
            lock (_gate)
            {
                _tyresPending = true;
                OnProgress(new(PlacementPhase.Armed, "Tyres prepared for one departure. Press Drive or choose a teleport first."));
            }
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                Action<GameSession, TyreResetPreparation>? place;
                lock (_gate)
                {
                    if (reader.ReadControlOwner(slot) == 0)
                    {
                        _tyresPending = false;
                        if (_garagePlacement is not null) Log("Drive started before teleport was armed. Applying tyres only.");
                        break;
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (timer.Elapsed.TotalSeconds > 120) throw new GateException("Timed out waiting for Drive. Prepare tyres again.");
                    place = _garagePlacement;
                }
                tyres.CheckContext();
                if (place is not null)
                {
                    place(session, tyres);
                    return;
                }
                Thread.Sleep(20);
            }
            tyres.ObserveDrive();
            OnProgress(new(PlacementPhase.Settling, "checking fitted tyres"));
            Thread.Sleep(400);
            var result = tyres.AfterDrive();
            OnProgress(new(result.Verified ? PlacementPhase.Done : PlacementPhase.Failed, result.Message));
        }
        catch (OperationCanceledException)
        {
            OnProgress(new(PlacementPhase.Cancelled, "cancelled; pending tyre records restored where the garage session is unchanged"));
        }
        catch (Exception ex) { OnProgress(new(PlacementPhase.Failed, ex.Message)); }
        finally
        {
            lock (_gate)
            {
                _tyresPending = false;
                _garagePlacement = null;
            }
        }
    }

    public JsonObject CancelPlace()
    {
        lock (_gate) _placementCancellation?.Cancel();
        return new JsonObject { ["ok"] = true };
    }

    public Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            _captureSession?.Dispose();
            _captureSession = null;
            _placementCancellation?.Cancel();
            return _running ?? Task.CompletedTask;
        }
    }

    private void RunPlacement(string name, TyreResetOptions? tyreOptions, bool restoreSpeed, bool directReset, CancellationToken cancellation, Task? cleanup = null, TimelineSelection? selection = null,
        GameSession? garage = null, TyreResetPreparation? prepared = null, HeatOverrides? heat = null, string mode = "captured", double[]? condition = null, double[]? flatSpots = null, string[]? wheelModes = null)
    {
        try
        {
            _sessionMenu.RequirePracticeAsync(cancellation, retryOnTimeout: true).GetAwaiter().GetResult();
            using var attachment = garage is null ? GameSession.Attach(offsetDirectory, forWriting: true) : null;
            var session = garage ?? attachment!;
            var placementReader = new LiveStateReader(session);
            directReset = placementReader.ReadControlOwner(placementReader.ResolveSlotIndex()) == 0;
            if (cleanup is not null && !directReset) throw new GateException("Wait for the previous garage placement to finish cleanup.");
            if (directReset && prepared is not null) throw new GateException("Drive started before teleport was armed.");
            if (directReset && tyreOptions is not null)
                throw new GateException("Return to the garage to apply tyre overrides, or turn off the override to teleport with your current tyres.");
            var (checkpoint, identity) = PlacementService.ResolveDestination(
                offsetDirectory, Checkpoints, name, selection?.Checkpoint);
            selection?.RequireContext(session.ExecutableSha256, identity);
            if (selection is not null)
                Log($"Recorded segment {selection.SegmentId}, sample {selection.Sequence}, simulation {selection.Timestamp:R} s; restoring pose{(restoreSpeed ? ", speed and gear" : " standing")}.");
            var temperatures = TeleportHeat.ForTeleport(checkpoint, mode, heat, condition,
                prepared is not null || tyreOptions is not null, Log, flatSpots, wheelModes);
            if (temperatures is not null)
            {
                static string Targets(double?[] values) => string.Join("/", values.Select(v => v?.ToString("F1") ?? "unchanged"));
                Log($"Teleport °C (FL/FR/RL/RR): tyres {Targets(temperatures.Tyres)}, brakes {Targets(temperatures.Brakes)}.");
            }
            if (restoreSpeed) RollingMotion.RequireEligible(checkpoint, session.Offsets.Motion is not null, identity);
            if (directReset)
            {
                var reset = DirectReset.Restore(session, checkpoint, offsetDirectory, _sessionMenu, restoreSpeed,
                    message => OnProgress(new(PlacementPhase.Restoring, message)), cancellation, temperatures);
                cleanup?.GetAwaiter().GetResult();
                lock (_gate)
                    if (cleanup is not null && _cleanupFailure is not null)
                        throw new GateException("Checkpoint reset completed, but the previous placement cleanup failed: " + _cleanupFailure);
                lock (_gate)
                {
                    _lastOutcome = new PlacementOutcome { Completed = true, Message = "reset on track",
                        Achieved = reset.Observed, DirectResetPauseMilliseconds = reset.PauseMilliseconds,
                        SpeedRestorationAttempted = restoreSpeed, RollingMotion = reset.Motion };
                    _lastBuildSha256 = session.ExecutableSha256;
                }
                OnProgress(new(PlacementPhase.Done, "Checkpoint restored on track."));
                return;
            }
            var service = new PlacementService(session);
            var plan = service.Plan(checkpoint, dataDirectory, identity);

            Log($"plan residual {plan.ResidualMetres:F6} m");
            if (!plan.CanProceed)
            {
                foreach (var failure in plan.Live.Preconditions.Failures.Concat(plan.Target.Failures))
                {
                    Log($"blocked: {failure}");
                }
            }

            var outcome = service.Place(plan, offsetDirectory, _sessionMenu, OnProgress, cancellation,
                tyreOptions: tyreOptions, restoreSpeed: restoreSpeed, prepared: prepared, heat: temperatures);
            lock (_gate)
            {
                _lastOutcome = outcome;
                _lastCalibration = plan.Calibration;
                _lastBuildSha256 = session.ExecutableSha256;
            }
            Log(outcome.Completed
                ? $"placed, error {outcome.HorizontalErrorMetres:F4} m"
                : $"{(outcome.Cancelled ? "cancelled" : "failed")}: {outcome.Message}");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _cleanupFailure = ex.Message;
                _phase = PlacementPhase.Failed;
                _phaseMessage = ex.Message;
            }
            Log($"error: {ex.Message}");
        }
        finally
        {
            // A refused reset must leave the original rule-cleanup task available and cancellable.
            if (cleanup is not null)
            {
                lock (_gate)
                {
                    _resetDuringCleanup = false;
                    if (!cleanup.IsCompleted)
                    {
                        _running = cleanup;
                        _phase = PlacementPhase.WaitingToClear;
                        _phaseMessage = "Reset failed; drive until pit state clears, retry reset, or return to the garage.";
                    }
                }
                // Shutdown may already be awaiting this task, so retain the cleanup lifetime on failure too.
                cleanup.GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>
    /// Called synchronously and in order by the placement service.
    ///
    /// Ordering still matters even without audio: the page renders a step trail
    /// from these phases, and a reordered report would show the driver a state
    /// the placement is not actually in.
    /// </summary>
    private void OnProgress(PlacementProgress progress)
    {
        lock (_gate)
        {
            _phase = progress.Phase;
            _phaseMessage = progress.Message;
        }
        Log($"[{progress.Phase}] {progress.Message}");
    }

    private void Log(string message)
    {
        lock (_gate)
        {
            _log.Add($"{DateTime.Now:HH:mm:ss}  {message}");
        }
    }
}
