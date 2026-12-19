namespace InactiveReset.Core;

public sealed record HeatOverrides(double?[] Tyres, double? Brake, double?[]? Brakes = null)
{
    public void Validate()
    {
        if (Tyres is not { Length: 4 }) throw new GateException("Expected four tyre temperatures.");
        foreach (var target in Tyres) new TyreWheelOptions(TemperatureCelsius: target).Validate();
        if (Brake is { } b && (!double.IsFinite(b) || b is < 10 or > 1000))
            throw new GateException("Brake temperature must be between 10 and 1000 °C.");
        if (Brakes is not null && (Brake is not null || Brakes.Length != 4 ||
            Brakes.Any(v => v.HasValue && v.Value is not (>= 10 and <= 1000))))
            throw new GateException("Specify four brake temperatures from 10 to 1000 °C or leave them blank.");
    }
}

public sealed record TeleportHeat(double?[] Tyres, double?[] Brakes)
{
    private static readonly HashSet<string> VerifiedBuilds = new(StringComparer.OrdinalIgnoreCase)
    {
        "24CB5AC908A0C377B95853385F86F073CD4170109DBD34CCBBC1D2A40BC603C0",
        "1CFBEB123D0314589E18E4BB406278D0112754D6604FCA8C3BAB11417AD9ECCC",
    };

    internal static bool VerifiedBuild(string hash) => VerifiedBuilds.Contains(hash);
    public Checkpoint? WearSource { get; init; }
    public double[]? Condition { get; init; }
    public double[]? FlatSpotPercent { get; init; }
    public string[]? WheelModes { get; init; }
    public Action<string>? Notice { get; init; }

    public static TeleportHeat? ForTeleport(Checkpoint checkpoint, string mode, HeatOverrides? overrides,
        double[]? condition, bool prepared, Action<string> notice, double[]? flatSpotPercent = null, string[]? wheelModes = null)
    {
        if (wheelModes is not null && (mode != "custom" || prepared || wheelModes.Length != 4 ||
            wheelModes.Any(m => m is not ("live" or "captured" or "custom")) ||
            wheelModes.Contains("custom") && condition is not { Length: 4 }))
            throw new GateException("Invalid wheel modes or staged garage preparation.");
        if (flatSpotPercent is not null && (mode != "custom" || prepared || condition is not { Length: 4 } ||
            flatSpotPercent.Length != 4 || flatSpotPercent.Any(level => level is not (>= 0 and <= 100)) ||
            wheelModes is not null && flatSpotPercent.Where((v,i) => wheelModes[i] != "custom").Any(v => v != 0)))
            throw new GateException("Flat spots require four valid Custom depths and no staged garage preparation.");
        if (mode == "live") return null;
        if (mode is not ("captured" or "custom")) throw new GateException("Unknown tyre mode.");
        var heat = Resolve(checkpoint.Tyres, mode == "custom" ? overrides : null);
        if (prepared) return heat;
        if (wheelModes is not null)
        {
            var captured = Resolve(checkpoint.Tyres, null);
            if (!wheelModes.Contains("custom")) condition = null;
            if (heat is not null)
                for (int i = 0; i < 4; i++)
                {
                    if (wheelModes[i] == "custom") continue;
                    heat.Tyres[i] = wheelModes[i] == "captured" ? captured?.Tyres[i] : null;
                    heat.Brakes[i] = wheelModes[i] == "captured" ? captured?.Brakes[i] : null;
                }
        }
        var restoreWear = mode == "captured" || wheelModes?.Contains("captured") == true;
        var saved = restoreWear ? checkpoint.Wear : null;
        if (restoreWear && saved is null)
            notice("Wear unchanged. This checkpoint has no valid distributed profile.");
        if (saved is null && (mode != "custom" || condition is null)) return heat;
        return (heat ?? new(new double?[4], new double?[4])) with
        {
            WearSource = saved is null ? null : checkpoint,
            Condition = mode == "custom" ? condition : null,
            FlatSpotPercent = flatSpotPercent,
            WheelModes = wheelModes,
            Notice = notice
        };
    }

    public static TeleportHeat? Resolve(TyreState? captured, HeatOverrides? overrides)
    {
        overrides?.Validate();
        var wheels = new[] { captured?.FrontLeft, captured?.FrontRight, captured?.RearLeft, captured?.RearRight };
        var tyres = wheels.Select((wheel, i) => overrides?.Tyres[i] ??
            (wheel?.CarcassCelsius is >= 0 and <= 150 ? wheel.CarcassCelsius : (double?)null)).ToArray();
        var brakes = wheels.Select((wheel,i) => overrides?.Brakes?[i] ?? overrides?.Brake ??
            (wheel?.BrakeCelsius is >= 0 and <= 1500 ? wheel.BrakeCelsius : null)).ToArray();
        return tyres.Any(t => t.HasValue) || brakes.Any(b => b.HasValue) ? new(tyres, brakes) : null;
    }

    internal void RequireBuild(string hash)
    {
        new HeatOverrides(Tyres, null).Validate();
        if (Brakes is not { Length: 4 } || Brakes.Any(b => b.HasValue && b is not (>= 0 and <= 1500)))
            throw new GateException("Invalid recorded brake temperatures.");
        if (Brakes.Any(b => b.HasValue) && !VerifiedBuilds.Contains(hash))
            throw new GateException("Brake temperature reset is unavailable on this unverified LMU build.");
    }

    internal static byte[] BrakePair(double celsius)
    {
        var kelvin = BitConverter.GetBytes(celsius + 273.15);
        return [.. kelvin, .. kelvin];
    }
}

internal sealed class TeleportHeatPlan
{
    private readonly GameSession _game;
    private readonly TeleportHeat _heat;
    private readonly Dictionary<string, ulong>? _offsets;
    private readonly ulong[] _channels = [];
    private readonly List<(ulong Address, byte[] Payload)> _targets = [];
    private readonly List<(ulong Address, ulong Tyre)> _models = [];
    private readonly List<ReadGroup> _reads = [];
    private readonly byte[] _check = new byte[Environment.SystemPageSize];
    private ulong _physics;
    private FittedWear? _wear;
    private int _heatCount;

    public TeleportHeatPlan(GameSession game, string directory, TeleportHeat heat)
    {
        heat.RequireBuild(game.ExecutableSha256);
        var layout = game.RequireMotion();
        _game = game;
        _heat = heat;
        if (!heat.Tyres.Any(t => t.HasValue)) return;
        (_offsets, _channels) = TyreResetPreparation.LoadLayout(game, directory);
        if (_offsets["physicsPointerOffset"] != layout.VehiclePhysics || _channels.Length != 7)
            throw new GateException("Tyre layout disagrees with the current motion profile.");
    }

    public bool Aligned(ulong physics, TelemetrySnapshot sample) => _offsets is null ||
        TyreResetPreparation.CheckTemperatures(_game, physics, _offsets, _channels, sample.Tyres, synchronizing: true);

    public void Prepare(ulong physics, TelemetrySnapshot sample)
    {
        _physics = physics;
        if (_offsets is not null)
        {
            var (targets, models) = TyreResetPreparation.TemperatureTargets(_game, physics, _offsets,
                _channels, _heat.Tyres, sample.Tyres);
            _targets.AddRange(targets);
            _models.AddRange(models);
        }
        if (_heat.Brakes.Any(b => b.HasValue))
        {
            var state = sample.Tyres ?? throw new GateException("No brake telemetry.");
            var wheels = new[] { state.FrontLeft, state.FrontRight, state.RearLeft, state.RearRight };
            // Each verified layout stores adjacent surface and core Kelvin doubles.
            for (int i = 0; i < 4; i++)
            {
                if (_heat.Brakes[i] is not { } brake) continue;
                var address = physics + (ulong)i * 0x6C0 + 0xC10;
                var pair = _game.Memory.ReadBytes(address, 16);
                var surface = BitConverter.ToDouble(pair);
                var core = BitConverter.ToDouble(pair, 8);
                if (!(surface is > 0 and < 3000 && core is > 0 and < 3000 &&
                      wheels[i].BrakeCelsius is { } observed && Math.Abs(surface - 273.15 - observed) < 2))
                    throw new GateException("Brake layout disagrees with live telemetry.");
                _targets.Add((address, TeleportHeat.BrakePair(brake)));
            }
        }
        _heatCount = _targets.Count;
        if (_heat.WearSource is not null || _heat.Condition is not null)
        {
            try
            {
                var fitted = new FittedWear(_game, physics, sample);
                var source = _heat.WearSource;
                if (source is not null && (source.VehicleName != sample.VehicleName ||
                    source.Wear?.Matches(source.Tyres!, sample.Tyres!, fitted.Profile) != true))
                {
                    if (_heat.WheelModes is null) throw new GateException("Vehicle, build, compound or tyre model differs.");
                    source = null;
                    _heat.Notice?.Invoke("Captured wheels keep live wear. Vehicle, build, compound or tyre model differs.");
                }
                if (_heat.Condition is { } values && (values.Length != 4 || values.Any(v => v is not (>= 0 and <= 100))))
                    throw new GateException("Invalid wheel condition.");
                var targets = fitted.Targets(source?.Wear, _heat.Condition, _heat.FlatSpotPercent, _heat.Notice, _heat.WheelModes).ToArray();
                fitted.Verify();
                _targets.AddRange(targets);
                if (targets.Length > 0) _wear = fitted;
            }
            catch (Exception ex) when (_heat.Condition is null && ex is GateException or MemoryAccessException)
            {
                _heat.Notice?.Invoke("Wear unchanged. " + ex.Message);
            }
        }
        foreach (var group in ReadGroups(_targets))
        {
            _game.Memory.RequireWritableDataPage(group.Address, group.Before.Length);
            _reads.Add(group);
        }
        foreach (var group in _reads) _game.Memory.ReadExact(group.Address, group.Before);
    }

    // Read gaps only inside one page. Never compare or write those bytes.
    internal sealed record ReadGroup(ulong Address, byte[] Before, (ulong Address, byte[] Payload)[] Fields)
    {
        internal void Verify(ReadOnlySpan<byte> current, bool applied)
        {
            foreach (var (address, payload) in Fields)
            {
                var start = checked((int)(address - Address));
                if (!current.Slice(start, payload.Length).SequenceEqual(applied ? payload : Before.AsSpan(start, payload.Length)))
                    throw new GateException("Tyre or brake state changed unexpectedly while paused.");
            }
        }
    }

    internal static IEnumerable<ReadGroup> ReadGroups(IEnumerable<(ulong Address, byte[] Payload)> targets)
    {
        var sorted = targets.OrderBy(t => t.Address).ToArray();
        var page = (ulong)Environment.SystemPageSize;
        ulong end = 0;
        for (int i = 0; i < sorted.Length;)
        {
            int first = i;
            var start = sorted[i].Address;
            do
            {
                var (address, payload) = sorted[i++];
                if (address < end || address == 0 || payload.Length == 0 || (ulong)payload.Length > page)
                    throw new GateException("Overlapping or invalid tyre or brake targets.");
                end = checked(address + (ulong)payload.Length);
            } while (i < sorted.Length && checked(sorted[i].Address + (ulong)sorted[i].Payload.Length - 1) / page == start / page);
            yield return new(start, new byte[end - start], sorted[first..i]);
        }
    }

    public void Verify(bool applied)
    {
        if (applied) _wear?.CheckLinks();
        else _wear?.Verify();
        if (_offsets is not null)
        {
            var (current, models) = TyreResetPreparation.TemperatureTargets(_game, _physics, _offsets,
                _channels, _heat.Tyres, null, validateTelemetry: false);
            if (!models.SequenceEqual(_models) || current.Count != _heatCount - _heat.Brakes.Count(b => b.HasValue)
                || current.Where((t, i) => t.Address != _targets[i].Address).Any())
                throw new GateException("Tyre thermal targets changed while paused.");
        }
        foreach (var group in _reads)
        {
            var current = _check.AsSpan(0, group.Before.Length);
            _game.Memory.ReadExact(group.Address, current);
            group.Verify(current, applied);
        }
    }

    public void ApplyAfterDrive(int slot, string directory, LmuSessionClient menu, Func<bool> sameContext, CancellationToken cancellation)
    {
        menu.RequirePracticeAsync(cancellation, retryOnTimeout: true).GetAwaiter().GetResult();
        DirectReset.RequireDriver(menu.GameStateAsync(cancellation).GetAwaiter().GetResult());
        var live = new LiveStateReader(_game);
        var vehicle = _game.Offsets.Containers.ContainerAddress(_game.ModuleBase, slot) + _game.Offsets.Containers.VehicleDelta;
        var pointer = vehicle + _game.RequireMotion().VehiclePhysics;
        var physics = _game.Memory.ReadUInt64(pointer);
        bool Same() => sameContext() && live.ReadControlOwner(slot) == 0 && physics != 0 && _game.Memory.ReadUInt64(pointer) == physics;
        using var sdk = new SharedMemoryReader(SharedMemoryOffsets.Load(Path.Combine(directory, "shared-memory.json")));
        using var pause = PhysicsPause.Prepare(_game, Same);
        double frozen = 0;
        void Boundary()
        {
            cancellation.ThrowIfCancellationRequested();
            if (!pause.IsPaused || sdk.Read()?.ElapsedTime != frozen)
                throw new GateException("Tyre or brake pause boundary changed.");
        }
        var started = false;
        try
        {
            RollingMotion.ApplyWhilePaused(pause, () =>
            {
                Thread.Sleep(25);
                var sample = sdk.Read() ?? throw new GateException("No player telemetry.");
                frozen = sample.ElapsedTime;
                Prepare(physics, sample);
                Thread.Sleep(25);
                Verify(false);
                Boundary();
            }, () => { started = true; Apply(Boundary); }, Boundary);
        }
        catch (Exception ex) when (started)
        {
            throw new GateException("Possible partial tyre or brake update. Restart LMU before retrying. " + ex.Message);
        }
    }

    public void Apply(Action boundary)
    {
        Verify(false);
        for (int i = 0; i < _targets.Count; i++)
        {
            if (i % 64 == 0)
            {
                boundary();
                _wear?.CheckLinks();
                if (_models.Any(m => _game.Memory.ReadUInt64(m.Address) != m.Tyre))
                    throw new GateException("Tyre model changed during temperature reset.");
            }
            var (address, payload) = _targets[i];
            _game.Memory.WriteVerified(address, payload);
        }
        boundary();
        Verify(true);
        if (_wear is not null) _heat.Notice?.Invoke(_heat.WheelModes is not null ? "Per-wheel wear applied." : _heat.Condition is null ? "Captured wear restored." : "Custom tyre condition applied.");
    }
}
