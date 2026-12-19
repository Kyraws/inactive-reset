using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace InactiveReset.Core;

public sealed record WheelWear(double Fraction, double[] Depths, string Model);
public sealed record TyreWear(string Build, string Vehicle, WheelWear[] Wheels)
{
    public object[] DamagePreview() => Wheels.Select(w => Describe(w.Depths)).ToArray();

    internal static (double[] Loss, double Percent) Estimate(double[] depths)
    {
        // Compare each row with itself so shoulder taper isn't counted as damage.
        var loss = new double[72];
        double deepest = 0, percent = 0;
        for (int row = 0; row < 7; row++)
        {
            var sorted = Enumerable.Range(0, 72).Select(s => depths[7 * s + row]).Order().ToArray();
            var baseline = (sorted[35] + sorted[36]) / 2;
            for (int sector = 0; sector < 72; sector++)
            {
                var drop = (baseline - depths[sector * 7 + row]) * 1000;
                loss[sector] = Math.Max(loss[sector], drop);
                if (drop <= deepest) continue;
                deepest = drop;
                percent = 100 * drop / (baseline * 1000);
            }
        }
        return (loss, percent);
    }

    private static object Describe(double[] depths)
    {
        var (loss, percent) = Estimate(depths);
        return new { loss, percent };
    }

    internal static TyreWear? Load(JsonElement root)
    {
        if (!root.TryGetProperty("wear", out var value)) return null;
        try
        {
            var profile = value.Deserialize<TyreWear>(TyreState.JsonOptions);
            return profile?.Valid() == true ? profile : null;
        }
        catch (JsonException) { return null; }
    }

    internal bool Valid() => Build is { Length: 64 } && !string.IsNullOrWhiteSpace(Vehicle) &&
        Wheels is { Length: 4 } && Wheels.All(w => w is { Fraction: >= 0 and <= 1,
            Model.Length: 64, Depths.Length: 504 } && w.Depths.All(d => d is >= 0 and < .01));

    internal static WheelTyreState[] Intact(TyreState? state)
    {
        if (state is null || string.IsNullOrWhiteSpace(state.FrontCompound) || string.IsNullOrWhiteSpace(state.RearCompound))
            throw new GateException("Missing compound.");
        WheelTyreState[] wheels = [state.FrontLeft, state.FrontRight, state.RearLeft, state.RearRight];
        if (wheels.Any(w => w is not { Flat: false, Detached: false, WearRaw: >= 0 and <= 1 }))
            throw new GateException("Incomplete or damaged tyre.");
        return wheels;
    }

    internal static bool SameFitment(TyreState source, TyreState live)
    {
        var a = Intact(source);
        var b = Intact(live);
        return source.VehicleClass == live.VehicleClass && source.FrontCompound == live.FrontCompound &&
            source.RearCompound == live.RearCompound && Enumerable.Range(0, 4).All(i =>
                a[i].CompoundIndex == b[i].CompoundIndex && a[i].CompoundType == b[i].CompoundType);
    }

    internal bool Matches(TyreState source, TyreState live, TyreWear fitted)
    {
        var a = Intact(source);
        return Valid() && Build == fitted.Build && Vehicle == fitted.Vehicle && SameFitment(source, live) &&
            Enumerable.Range(0, 4).All(i => Math.Abs(a[i].WearRaw - Wheels[i].Fraction) < .001 &&
                Wheels[i].Model == fitted.Wheels[i].Model);
    }

    internal static TelemetrySnapshot RequireFrame(TelemetrySnapshot start, TelemetrySnapshot? frame, double previousTime)
    {
        if (frame?.Details?.Driving != true || frame.VehicleName != start.VehicleName ||
            frame.TrackName != start.TrackName || frame.Details.Session != start.Details?.Session)
            throw new GateException("Driving session changed during wear capture.");
        if (frame.ElapsedTime < previousTime || !(frame.ElapsedTime - start.ElapsedTime is >= 0 and <= .05))
            throw new GateException("Wear sampling outside the 50 ms checkpoint window.");
        return frame;
    }

    internal static TelemetrySnapshot WaitForPublication(TelemetrySnapshot start, TelemetrySnapshot stale,
        Func<TelemetrySnapshot?> read, long started)
    {
        // A frozen publisher must not turn a bounded capture into an indefinite wait.
        while (Stopwatch.GetElapsedTime(started).TotalMilliseconds < 45)
        {
            var next = RequireFrame(start, read(), stale.ElapsedTime);
            if (next.ElapsedTime > stale.ElapsedTime) return next;
            // Leave the SDK lock available to the publisher and the concurrent recorder.
            var copied = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(copied).TotalMilliseconds < .5)
                Thread.SpinWait(1200);
        }
        return stale;
    }

    internal static TyreWear Capture(GameSession game, SharedMemoryReader reader, ref TelemetrySnapshot sample) =>
        ReadGrid(game, reader, ref sample).Profile;

    public static object Preview(GameSession game, SharedMemoryReader reader, TelemetrySnapshot sample)
    {
        var grid = ReadGrid(game, reader, ref sample);
        return new { damage = grid.Profile.DamagePreview(), nominalMm = grid.NominalMm, tyres = sample.Tyres };
    }

    private static FittedWear ReadGrid(GameSession game, SharedMemoryReader reader, ref TelemetrySnapshot sample)
    {
        var live = new LiveStateReader(game);
        int slot = live.ResolveSlotIndex();
        if (slot is < 0 or >= 104 || live.ReadControlOwner(slot) != 0)
            throw new GateException("No player-owned tyre physics.");
        var containers = game.Offsets.Containers;
        var pointer = containers.ContainerAddress(game.ModuleBase, slot) + containers.VehicleDelta + game.RequireMotion().VehiclePhysics;
        var physics = game.Memory.ReadUInt64(pointer);
        var grid = new FittedWear(game, physics, sample, reader);
        var frame = grid.Frame;
        var end = RequireFrame(sample, reader.Read(), frame.ElapsedTime);
        if (live.ResolveSlotIndex() != slot ||
            live.ReadControlOwner(slot) != 0 || game.Memory.ReadUInt64(pointer) != physics)
            throw new GateException("Tyre physics ownership changed during capture.");
        // A lock-up can change condition by more than .001 between SDK publications.
        // Compare condition to the bracketed frame only, but require the same fitment throughout.
        if (!SameFitment(sample.Tyres!, frame.Tyres!) || !grid.Profile.Matches(frame.Tyres!, end.Tyres!, grid.Profile))
            throw new GateException("Tyre fitment or profile changed during capture.");
        sample = frame;
        return grid;
    }
}

internal sealed class FittedWear
{
    private readonly ProcessMemory _memory;
    private readonly List<(ulong Address, ulong Value)> _links = [];
    private sealed record Wheel(ulong Cache, ulong Points, double[][] Rows)
    {
        public readonly byte[] Block = new byte[504 * 288];
        public double Fraction;
    }
    private readonly List<Wheel> _wheels = [];
    internal double[] NominalMm => _wheels.Select(w => w.Rows[5][0] * 1000).ToArray();
    internal TyreWear Profile { get; }
    internal TelemetrySnapshot Frame { get; }
    private readonly byte[] _check = new byte[504 * 288];

    internal FittedWear(GameSession game, ulong physics, TelemetrySnapshot sample, SharedMemoryReader? reader = null)
    {
        if (!TeleportHeat.VerifiedBuild(game.ExecutableSha256) || physics == 0)
            throw new GateException("Unverified fitted tyre layout.");
        _memory = game.Memory;
        var sdk = TyreWear.Intact(sample.Tyres);
        var wheels = new WheelWear[4];
        for (int i = 0; i < 4; i++)
        {
            ulong wheel = physics + (ulong)i * 0x6C0;
            var model = Link(wheel + 0xA00);
            var points = Link(model + 0x318);
            var config = Link(model + 0xF10);
            var rows = Enumerable.Range(1, 7).Select(j =>
            {
                var data = _memory.ReadBytes(config + (ulong)j * 0x1CD0, 0x190);
                return new[] { 0x68, 0x148, 0x150, 0x158, 0x160, 0x168, 0x170, 0x188 }
                    .Select(k => BitConverter.ToDouble(data, k)).ToArray();
            }).ToArray();
            if (rows.Any(r => r[0] is not (> 0 and < .01) || !r.All(double.IsFinite)))
                throw new GateException("Unexpected fitted tyre parameters.");
            _wheels.Add(new(wheel + 0x9E0, points, rows));
        }

        // Bracket the checkpoint SDK copy with identical physics reads. A stable grid alone can be ahead of the SDK.
        Frame = sample;
        bool mismatch = false;
        var started = Stopwatch.GetTimestamp();
        int maxAttempts = reader is null ? 4 : 48;
        for (int attempt = 0; ; attempt++)
        {
            foreach (var w in _wheels)
            {
                w.Fraction = Read(w.Cache);
                _memory.ReadExact(w.Points, w.Block);
            }
            if (reader is not null)
            {
                Frame = TyreWear.RequireFrame(sample, reader.Read(), Frame.ElapsedTime);
                sdk = TyreWear.Intact(Frame.Tyres);
            }
            if (Stable())
            {
                if (reader is null || Enumerable.Range(0, 4).All(i => SameFraction(_wheels[i].Fraction, sdk[i].WearRaw))) break;
                mismatch = true;
                // This copy only paces retries. The next pair must bracket its own complete SDK frame.
                if (attempt + 1 < maxAttempts)
                    Frame = TyreWear.WaitForPublication(sample, Frame, reader.Read, started);
            }
            if (attempt + 1 >= maxAttempts)
                throw new GateException(mismatch ? "No stable wear matched the SDK frame." : "Wear changed during sampling.");
        }
        CheckLinks();
        for (int i = 0; i < 4; i++)
        {
            var wheel = _wheels[i];
            var rows = wheel.Rows;
            var block = wheel.Block;
            var fraction = wheel.Fraction;
            if (!(fraction is >= 0 and <= 1 && Math.Abs(fraction - sdk[i].WearRaw) < .001))
                throw new GateException("Fitted wear disagrees with telemetry.");
            var depths = new double[504];
            for (int j = 0; j < depths.Length; j++)
            {
                int offset = j * 288 + 48;
                depths[j] = BitConverter.ToDouble(block, offset);
                var values = Rebuild(depths[j], rows[j % 7]);
                for (int k = 0; k < 8; k++)
                    if (!(Math.Abs(values[k] - BitConverter.ToDouble(block, offset + k * 8)) <= 1e-7 * Math.Max(1, Math.Abs(values[k]))))
                        throw new GateException("Fitted wear coefficients disagree.");
            }
            var hash = SHA256.HashData(rows.SelectMany(r => r).SelectMany(BitConverter.GetBytes).ToArray());
            wheels[i] = new(fraction, depths, Convert.ToHexString(hash));
        }
        Profile = new(game.ExecutableSha256, sample.VehicleName, wheels);
    }

    internal static bool SameFraction(double fraction, double sdk) => (float)fraction == sdk;

    private double Read(ulong address) => BitConverter.ToDouble(_memory.ReadBytes(address, 8));

    private ulong Link(ulong address)
    {
        var value = _memory.ReadUInt64(address);
        if (value == 0) throw new GateException("Missing tyre model.");
        _links.Add((address, value));
        return value;
    }

    internal void CheckLinks()
    {
        if (_links.Any(l => _memory.ReadUInt64(l.Address) != l.Value))
            throw new GateException("Fitted tyre model changed.");
    }

    private bool Stable()
    {
        for (int i = 0; i < 4; i++)
        {
            var w = _wheels[i];
            _memory.ReadExact(w.Points, _check);
            if (Read(w.Cache) != w.Fraction) return false;
            for (int j = 0; j < 504; j++)
                if (!_check.AsSpan(j * 288 + 48, 64).SequenceEqual(w.Block.AsSpan(j * 288 + 48, 64)))
                    return false;
        }
        return true;
    }

    internal void Verify()
    {
        if (!Stable()) throw new GateException("Wear changed while paused.");
        CheckLinks();
    }

    // Five-sector lock-up profile measured across seven rows, centred at sector zero.
    private static readonly double[][] Patch =
    [
        [0,.88,.96,.96,.98,1,.87],
        [0,.40,.74,.81,.90,.92,.44],
        [0,0,.09,.21,.35,.34,0]
    ];

    private const double MinimumTread = .0007;

    internal static double PeakMillimetres(double treadMetres, double level) =>
        Math.Clamp((treadMetres - MinimumTread) * 1000, 0, 2.5) * level / 100;

    internal static double CustomDepth(double depth, int point, double millimetres)
    {
        if (millimetres == 0) return depth;
        var sector = point / 7;
        var distance = Math.Min(sector, 72 - sector);
        if (distance >= Patch.Length) return depth;
        var row = point % 7;
        var weight = Patch[distance][row];
        if (weight == 0) return depth;
        var available = Math.Max(0, depth - MinimumTread);
        var peak = millimetres * .001;
        if (Patch[0][row] == 1 && peak > available + 1e-12)
            throw new GateException($"Only {available * 1000:F3} mm available for a {millimetres:G} mm flat spot. Increase condition or reduce flat spot depth.");
        // Taper thinner shoulders without flattening the five-sector curve or reducing the peak.
        var scale = Math.Min(peak, available / Patch[0][row]);
        return depth - Math.Min(available, scale * weight);
    }

    internal IEnumerable<(ulong Address, byte[] Payload)> Targets(TyreWear? saved, double[]? percent, double[]? flatSpotPercent, Action<string>? notice, string[]? modes)
    {
        for (int i = 0; i < 4; i++)
        {
            var w = _wheels[i];
            if (modes?[i] == "live") continue;
            var original = modes?[i] == "custom" ? null : saved?.Wheels[i];
            if (modes?[i] == "captured" && original is null) continue;
            var fraction = original?.Fraction ?? percent![i] / 100;
            var peak = PeakMillimetres(fraction * w.Rows[5][0], flatSpotPercent?[i] ?? 0);
            if (flatSpotPercent?[i] > 0)
            {
                var wheel = i switch { 0 => "FL", 1 => "FR", 2 => "RL", _ => "RR" };
                notice?.Invoke(peak > 0 ? $"{wheel} flat spot target {peak:F3} mm." : $"{wheel} flat spot skipped. No usable tread remaining.");
            }
            for (int j = 0; j < 504; j++)
            {
                var row = w.Rows[j % 7];
                var depth = original?.Depths[j] ?? CustomDepth(fraction * row[0], j, peak);
                var values = Rebuild(depth, row);
                yield return (w.Points + (ulong)j * 288 + 48, System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()).ToArray());
            }
            yield return (w.Cache, BitConverter.GetBytes(fraction));
        }
    }

    internal static double[] Rebuild(double depth, double[] row)
    {
        if (!(depth >= 0 && depth <= row[0] * 1.00001)) throw new GateException("Depth outside fitted tread.");
        // LMU regularises zero depth with FLT_MIN, then limits three coefficient pairs.
        double inverse = 1 / (depth + 1.1754943508222875e-38);
        double x = Math.Min(inverse, row[7]);
        double[] v = [depth, inverse, row[1], x * row[2], x * x * row[3], x * x * row[4], x * row[5], row[6]];
        for (int k = 2; k < 8; k += 2)
        {
            double peak = Math.Max(v[k], v[k + 1]);
            if (peak <= 23.4375) continue;
            double scale = 23.4375 / peak;
            v[k] *= scale;
            v[k + 1] *= scale;
        }
        if (!v.All(double.IsFinite)) throw new GateException("Invalid wear coefficients.");
        return v;
    }
}
