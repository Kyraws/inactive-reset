using InactiveReset.Core;
using Xunit;

namespace InactiveReset.Tests;

/// <summary>
/// A captured checkpoint must load back as the same pose. If save and load
/// disagree, placements silently target the wrong point — and every downstream
/// number would still look plausible.
/// </summary>
public sealed class CaptureRoundTripTests : IDisposable
{
    [Fact]
    public void MapIgnoresShoulderTaperAndLocatesLocalWear()
    {
        var depths = Enumerable.Range(0, 504).Select(i => i % 7 == 0 ? .002 : .004).ToArray();
        depths[71 * 7 + 1] = .003;
        var (loss, percent) = TyreWear.Estimate(depths);
        Assert.Equal(25, percent, 6);
        Assert.Equal(1, loss[71], 6);
        Assert.All(loss.Take(71), value => Assert.Equal(0, value));
    }

    [Fact]
    public void CaptureRequiresThePublishedFloatEvenWhenTheOldToleranceWouldPass()
    {
        const double cache = .9196142265551603;
        const double sdk = .9196142554283142;
        Assert.True(FittedWear.SameFraction(cache, sdk));
        Assert.False(FittedWear.SameFraction(cache - .000578, sdk));
        Assert.False(FittedWear.SameFraction(cache, MathF.BitIncrement((float)sdk)));
        Assert.False(FittedWear.SameFraction(double.NaN, sdk));
    }

    [Fact]
    public void LockupCanChangeWearBetweenFramesWithoutChangingFitment()
    {
        var temp = new TyreTemperatures(50, 60, 70);
        var wheel = new WheelTyreState(temp, 65, temp, .8312192, 1, 0);
        var start = new TyreState(2, "Medium", "Medium", wheel, wheel, wheel, wheel);
        var locked = start with { RearLeft = wheel with { WearRaw = .8267181 } };
        Assert.True(TyreWear.SameFitment(start, locked));
        Assert.False(TyreWear.SameFitment(start, locked with { RearLeft = wheel with { CompoundIndex = 2 } }));
        Assert.False(TyreWear.SameFitment(start, locked with { RearCompound = "Wet" }));
        Assert.Throws<GateException>(() => TyreWear.SameFitment(start, locked with { RearLeft = wheel with { Detached = true } }));
    }

    [Fact]
    public void WearRetriesKeepTheWholeMatchedFrameWithinTheOriginalDrivingWindow()
    {
        var details = new TelemetryDetails(1, 0, 5, true, 0, 0, new Dictionary<string, double?>(), [], null)
            { IdentityMatches = true };
        var start = new TelemetrySnapshot(Original.TrackName, Original.VehicleName, Original.Pose, 0, 1, 10)
            { Details = details };
        var later = start with { ElapsedTime = 10.02, LapDistance = 1, Gear = 2 };
        Assert.Same(later, TyreWear.RequireFrame(start, later, start.ElapsedTime));
        var publications = new Queue<TelemetrySnapshot>([start, start, later]);
        Assert.Same(later, TyreWear.WaitForPublication(start, start, publications.Dequeue,
            System.Diagnostics.Stopwatch.GetTimestamp()));
        Assert.Same(start, TyreWear.WaitForPublication(start, start, publications.Dequeue, 0));
        foreach (var invalid in new TelemetrySnapshot?[] {
            null, start, later with { ElapsedTime = 10.051 }, later with { ElapsedTime = double.NaN },
            later with { VehicleName = "Other" }, later with { TrackName = "Other" },
            later with { Details = details with { Session = 2 } },
            later with { Details = details with { Control = 3 } } })
            Assert.Throws<GateException>(() => TyreWear.RequireFrame(start, invalid, later.ElapsedTime));
    }

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "ir-tests-" + Guid.NewGuid().ToString("N"));

    // A real capture from Circuit de Barcelona, taken through shared memory.
    private static readonly Checkpoint Original = new()
    {
        Name = "roundtrip",
        TrackName = "Circuit de Barcelona",
        VehicleName = "Richard Mille AF Corse 2025 #50:ELMS",
        Pose = new RecordedPose(
            new Vec3(110.76835f, 0.83845913f, 206.76581f),
            new Vec3(0.53692055f, 0.0009529372f, -0.8436323f),
            new Vec3(5.547176E-05f, 0.99999934f, 0.0011648682f),
            new Vec3(0.8436328f, -0.00067223946f, 0.53692013f)),
        CapturedUtc = DateTimeOffset.UtcNow,
        LapDistance = 76.6936f,
        Gear = 0,
    };

    [Fact]
    public void SavedCheckpointLoadsBackIdentically()
    {
        CaptureService.Save(Original, _directory);
        var loaded = Checkpoint.Require(_directory, "roundtrip");

        Assert.Equal(Original.TrackName, loaded.TrackName);
        Assert.Equal(Original.VehicleName, loaded.VehicleName);
        Assert.Equal(Original.Gear, loaded.Gear);
        Assert.Null(loaded.Tyres); // Legacy captures have no tyre block.
        Assert.Null(loaded.LocalVelocityMetresPerSecond);
        Assert.Null(loaded.SpeedKmh);
        Assert.Equal(Original.LapDistance, loaded.LapDistance, 4);

        Assert.Equal(Original.Pose.Position, loaded.Pose.Position);
        Assert.Equal(Original.Pose.Row0, loaded.Pose.Row0);
        Assert.Equal(Original.Pose.Row1, loaded.Pose.Row1);
        Assert.Equal(Original.Pose.Row2, loaded.Pose.Row2);
        var before = Geometry.BuildTargetFromRecordedPose(Original.Pose);
        var after = Geometry.BuildTargetFromRecordedPose(loaded.Pose);
        Assert.True(before.Valid);
        Assert.True(after.Valid);
        Assert.Equal(before.Yaw, after.Yaw);
        Assert.Equal(before.RestPosition, after.RestPosition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrderedWearSurvivesDiskAndInvalidWearLeavesHeatAvailable(bool quick)
    {
        var temp = new TyreTemperatures(50, 60, 70);
        var wheel = new WheelTyreState(temp, 65, temp, .9, 1, 0, BrakeCelsius: 200);
        var tyres = new TyreState(6, "Medium", "Medium", wheel, wheel, wheel, wheel);
        var wear = new TyreWear(new string('A', 64), Original.VehicleName,
            Enumerable.Range(0, 4).Select(i => new WheelWear(.9,
                Enumerable.Range(0, 504).Select(j => (i * 504 + j) * 1e-6).ToArray(),
                new string((char)('A' + i), 64))).ToArray());
        var point = new Checkpoint
        {
            Name = quick ? CaptureService.QuickCaptureName : Original.Name, Pose = Original.Pose,
            TrackName = Original.TrackName, VehicleName = Original.VehicleName, Tyres = tyres, Wear = wear
        };
        var file = CaptureService.Save(point, _directory, quick, quick);
        var loaded = Checkpoint.Load(file);
        for (int i = 0; i < 4; i++) Assert.Equal(wear.Wheels[i].Depths, loaded.Wear!.Wheels[i].Depths);
        Assert.True(wear.Matches(tyres, tyres, loaded.Wear!));
        Assert.False(wear.Matches(tyres, tyres with { RearCompound = "Wet" }, wear));
        Assert.False(wear.Matches(tyres, tyres with { FrontLeft = wheel with { CompoundIndex = 0 } }, wear));
        Assert.False(wear.Matches(tyres, tyres, wear with { Vehicle = "other" }));
        Assert.False(wear.Matches(tyres, tyres, wear with { Build = new string('B', 64) }));
        loaded.Wear!.Wheels[3] = loaded.Wear.Wheels[0];
        Assert.False(wear.Matches(tyres, tyres, loaded.Wear));
        var notices = new List<string>();
        var custom = new HeatOverrides([75, null, null, null], 300);
        TeleportHeat? Plan(string mode, bool staged = false) =>
            TeleportHeat.ForTeleport(loaded, mode, custom, [99,98,97,96], staged, notices.Add);
        Assert.Null(Plan("live"));
        Assert.Same(loaded, Plan("captured")!.WearSource);
        Assert.Equal(65, Plan("captured")!.Tyres[0]);
        Assert.Equal(75, Plan("custom")!.Tyres[0]);
        Assert.Equal(65, Plan("custom")!.Tyres[1]);
        Assert.Equal(300, Plan("custom")!.Brakes[3]);
        Assert.Null(Plan("custom", true)!.Condition);
        Assert.Equal(96, Plan("custom")!.Condition![3]);
        var brakes = new HeatOverrides([null,null,null,null], null, [100,null,300,400]);
        var resolved = TeleportHeat.Resolve(loaded.Tyres, brakes)!;
        Assert.Equal(100, resolved.Brakes[0]);
        Assert.Equal(Plan("captured")!.Brakes[1], resolved.Brakes[1]);
        Assert.Equal(400, resolved.Brakes[3]);
        Assert.Throws<GateException>(() => (brakes with { Brakes = [100, 200, 300, 1001] }).Validate());
        var spots = new double[] { 0, 25, 0, 0 };
        Assert.Equal(spots, TeleportHeat.ForTeleport(loaded, "custom", custom, [100,90,80,70], false, notices.Add, spots)!.FlatSpotPercent);
        var mixed = TeleportHeat.ForTeleport(loaded, "custom", custom, [99,98,97,96], false, notices.Add,
            [35,0,0,0], ["custom","live","captured","live"])!;
        Assert.Null(mixed.Brakes[1]);
        Assert.Equal(Plan("captured")!.Tyres[2], mixed.Tyres[2]);
        Assert.Same(loaded, mixed.WearSource);
        Assert.Throws<GateException>(() => TeleportHeat.ForTeleport(loaded, "custom", custom, [100,90,80,70], false, notices.Add, [0,101,0,0]));
        Assert.Throws<GateException>(() => TeleportHeat.ForTeleport(loaded, "custom", custom, [100,90,80,70], true, notices.Add, spots));
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        var depths = json["wear"]!["wheels"]![2]!["depths"]!.AsArray();
        depths[0] = -1;
        File.WriteAllText(file, json.ToJsonString());
        loaded = Checkpoint.Load(file);
        Assert.Null(loaded.Wear);
        Assert.Equal(200, Plan("captured")!.Brakes[0]);
        Assert.Single(notices);
        depths.RemoveAt(0);
        File.WriteAllText(file, json.ToJsonString());
        Assert.Null(Checkpoint.Load(file).Wear);
    }

    [Fact]
    public void FlatSpotReconstructionHandlesZeroAndLimitsEachPair()
    {
        double[] row = [.003, 1, 2, 1, 2, 2, 1, 100];
        var v = FittedWear.Rebuild(0, row);
        Assert.Equal(Math.ScaleB(1, 126), v[1]);
        Assert.Equal(23.4375, v[3], 10);
        Assert.Equal(23.4375, v[5], 10);
        Assert.Equal(23.4375, v[6], 10);
        Assert.Throws<GateException>(() => FittedWear.Rebuild(.004, row));
        Assert.Throws<GateException>(() => FittedWear.Rebuild(double.NaN, row));
    }

    [Fact]
    public void FlatSpotLevelsFitAvailableTread()
    {
        foreach (var depth in new[] {0, .0005, .0007, .001, .00215, .0032071, .003236, .008})
        foreach (var level in new[] {0,10,25,50,100})
        {
            double mm = FittedWear.PeakMillimetres(depth, level);
            Assert.InRange(mm, 0, 2.5);
            Assert.InRange(FittedWear.CustomDepth(depth, 5, mm), Math.Min(depth,.0007)-1e-12, depth);
        }
        Assert.Equal(.15, FittedWear.PeakMillimetres(.001, 50), 8);
    }

    [Fact]
    public void MercedesMediumSupportsFullPeakWithThinnerShoulders()
    {
        double[][] wheels = [
            [.0021508,.0032071,.003216,.003216,.003216,.0032071,.0021508],
            [.0023313,.003216,.003216,.003216,.003216,.003216,.0023313]
        ];
        foreach (var rows in wheels)
        {
            double Depth(int point) => FittedWear.CustomDepth(rows[point % 7], point, 2.5);
            Assert.Equal(.0025, rows[5] - Depth(5), 10);
            Assert.Equal(.0007, Depth(6), 10);
            Assert.True(Depth(6) < Depth(13) && Depth(13) < Depth(20));
            for (int j = 0; j < 504; j++)
                Assert.InRange(Depth(j), .0007 - 1e-12, rows[j % 7]);
        }
        Assert.Equal(.0004, FittedWear.CustomDepth(.0004, 6, 2.5));
    }

    [Fact]
    public void FlatSpotWrapsAndPreservesRemainingTread()
    {
        double Depth(int sector) => FittedWear.CustomDepth(.003236, sector * 7 + 5, 2.5);
        Assert.Equal(.000736, Depth(0), 9);
        Assert.Equal(Depth(1), Depth(71));
        Assert.Equal(Depth(2), Depth(70));
        Assert.Equal(.003236, Depth(3));
        Assert.Equal(0, FittedWear.CustomDepth(0, 5, 0));
        Assert.Throws<GateException>(() => FittedWear.CustomDepth(.001, 5, .7));
    }

    [Fact]
    public void SavingTheSameNameTwiceIsRefused()
    {
        CaptureService.Save(Original, _directory);
        var second = Assert.Throws<CheckpointException>(
            () => CaptureService.Save(Original, _directory));
        Assert.Contains("already exists", second.Message);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(0.49, 1, false)]
    [InlineData(0.50, 1, true)]
    [InlineData(90, 3, true)]
    [InlineData(90, 9, false)]
    public void QuickCapturePersistsRegardlessOfRollingEligibility(double speed, int gear, bool rolling)
    {
        var point = new Checkpoint
        {
            Name = CaptureService.QuickCaptureName, TrackName = Original.TrackName,
            VehicleName = Original.VehicleName, Pose = Original.Pose, Gear = gear,
            LocalVelocityMetresPerSecond = new(0, 0, (float)(-speed / 3.6)),
        };
        var saved = Checkpoint.Load(CaptureService.Save(point, _directory, quick: true, appendQuick: true));
        Assert.Equal(point.LocalVelocityMetresPerSecond, saved.LocalVelocityMetresPerSecond);
        Assert.Equal(gear, saved.Gear);
        Assert.Equal(rolling, RollingMotion.CaptureIssue(saved.LocalVelocityMetresPerSecond, saved.Gear) is null);
    }

    [Fact]
    public void QuickCaptureReplacesOnlyItsOwnTrackAndCarSlot()
    {
        Checkpoint Quick(string vehicle, float distance, int gear) => new()
        {
            Name = CaptureService.QuickCaptureName, TrackName = Original.TrackName,
            VehicleName = vehicle, Pose = Original.Pose, LapDistance = distance,
            Gear = gear, LocalVelocityMetresPerSecond = new(0, 0, -35),
        };
        CaptureService.Save(Original, _directory);
        var first = CaptureService.Save(Quick(Original.VehicleName, 100, 2), _directory, quick: true);
        Assert.Equal(100, Checkpoint.Load(first).LapDistance);
        var otherCar = CaptureService.Save(Quick("Other car", 200, 3), _directory, quick: true);
        var replaced = CaptureService.Save(Quick(Original.VehicleName, 300, 4), _directory, quick: true);
        Assert.Equal(first, replaced);
        var loaded = Checkpoint.Load(replaced);
        Assert.Equal(300, loaded.LapDistance);
        Assert.Equal(4, loaded.Gear);
        Assert.Equal(Original.Pose, loaded.Pose);
        Assert.Equal(new Vec3(0, 0, -35), loaded.LocalVelocityMetresPerSecond);
        Assert.Equal(200, Checkpoint.Load(otherCar).LapDistance);
        Assert.Equal(Original.LapDistance, Checkpoint.Require(_directory, Original.Name).LapDistance);
        Assert.Equal(3, Checkpoint.LoadAll(_directory).Count);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories));
        Assert.Throws<CheckpointException>(() => CaptureService.Save(loaded, _directory));
        Assert.Throws<CheckpointException>(() => CaptureService.Save(Original, _directory, quick: true));
    }

    private static Checkpoint Named(string name) => new()
    {
        Name = name, TrackName = Original.TrackName, VehicleName = Original.VehicleName,
        Pose = Original.Pose,
    };

    [Theory]
    [InlineData("../outside")]
    [InlineData("..\\outside")]
    [InlineData("C:\\outside")]
    [InlineData("bad:stream")]
    [InlineData("CON")]
    [InlineData("nul.backup")]
    [InlineData("COM1")]
    [InlineData("LPT²")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("")]
    public void InvalidNamesAreRejectedBeforeCreatingFiles(string name)
    {
        Assert.Throws<CheckpointException>(() => CaptureService.Save(Named(name), _directory));
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public async Task ConcurrentLibrarySavesNeverOverwriteTheWinner()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            try { CaptureService.Save(Original, _directory); return true; }
            catch (CheckpointException) { return false; }
        })));
        Assert.Single(results, saved => saved);
        Assert.Equal(Original.Pose, Checkpoint.Require(_directory, Original.Name).Pose);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void DamagedFilesAreReportedWithoutHidingValidCheckpoints()
    {
        var valid = CaptureService.Save(Original, _directory);
        File.WriteAllText(Path.Combine(_directory, "truncated.json"), "{");
        File.WriteAllText(Path.Combine(_directory, "missing.json"), "{}");
        File.WriteAllText(Path.Combine(_directory, "wrong-type.json"), "{\"pose\":42}");
        File.WriteAllText(Path.Combine(_directory, "overflow.json"),
            File.ReadAllText(valid).Replace("76.6936", "1e99"));
        var errors = new List<string>();
        var checkpoints = Checkpoint.LoadAll(_directory, errors.Add);
        Assert.Equal(Original.Name, Assert.Single(checkpoints).Name);
        Assert.Equal(4, errors.Count);
        Assert.Contains(errors, error => error.Contains("truncated.json"));
        Assert.Equal(Original.Name, Checkpoint.Require(_directory, Original.Name).Name);
        Assert.Equal("{", File.ReadAllText(Path.Combine(_directory, "truncated.json")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
