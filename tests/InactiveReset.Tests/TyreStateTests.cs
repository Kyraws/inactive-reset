using InactiveReset.Core;
using Xunit;

namespace InactiveReset.Tests;

public sealed class TyreStateTests
{
    [Fact]
    public void PausedReadsCompareOnlyExactFieldsAndIsolatePageCrossings()
    {
        ulong page = (ulong)Environment.SystemPageSize;
        var groups = TeleportHeatPlan.ReadGroups([
            (2 * page - 1, [7, 8]), (page + 3, [3]), (page, [1, 2]), (2 * page + 1, [4])
        ]).ToArray();
        Assert.Equal(3, groups.Length);
        var first = groups[0];
        Assert.Equal(4, first.Before.Length);
        first.Verify([0, 0, 99, 0], false);
        first.Verify([1, 2, 99, 3], true);
        Assert.Throws<GateException>(() => first.Verify([0, 0, 0, 1], false));
        Assert.Throws<GateException>(() => first.Verify([1, 4, 99, 3], true));
        groups[1].Verify([7, 8], true);
        Assert.Throws<GateException>(() => TeleportHeatPlan.ReadGroups([(page, [0, 1]), (page + 1, [2])]).ToArray());
    }

    [Fact]
    public void TemperaturePreflightIdentifiesTheLockupChannelAndKeepsTheTwoDegreeLimit()
    {
        TyreResetPreparation.RequireTemperatureAgreement(0, 0, 80, 82);
        var refusal = Assert.Throws<SurfaceTemperatureMismatch>(() =>
            TyreResetPreparation.RequireTemperatureAgreement(2, 5, 87.41493062319796, 84.13413764238442));
        Assert.Contains("RL surface centre SDK 87.415 °C, physics 84.134 °C, difference 3.281 °C", refusal.Message);
        Assert.Throws<GateException>(() => TyreResetPreparation.RequireTemperatureAgreement(1, 1, double.NaN, 80));
        Assert.Throws<GateException>(() => TyreResetPreparation.RequireTemperatureAgreement(1, 3, 83, 80));
        Assert.Throws<GateException>(() => TyreResetPreparation.RequireTemperatureAgreement(3, 6, 80, double.PositiveInfinity));
    }

    [Fact]
    public void DecodePreservesWheelOrderWearAndCompoundAndConvertsKelvin()
    {
        const int telem = 1000;
        var offsets = new TyreTelemetryOffsets(826, 620, 638, 18,
            848, 260, 128, 152, 204, 212, 240, 241, 198, 199, 24);
        var doubles = new Dictionary<int, double>();
        var bytes = new Dictionary<int, byte> { [telem + 826] = 6 };
        for (var i = 0; i < 4; i++)
        {
            int wheel = telem + 848 + i * 260;
            for (var j = 0; j < 3; j++)
            {
                doubles[wheel + 128 + j * 8] = 273.15 + 70 + i * 10 + j;
                doubles[wheel + 212 + j * 8] = 273.15 + 60 + i * 10 + j;
            }
            doubles[wheel + 24] = 273.15 + 200 + i;
            doubles[wheel + 204] = 273.15 + 55 + i;
            doubles[wheel + 152] = 0.9 - i * 0.1;
            bytes[wheel + 240] = (byte)(i + 3);
            bytes[wheel + 241] = 1;
            bytes[wheel + 198] = (byte)(i == 1 ? 1 : 0);
            bytes[wheel + 199] = (byte)(i == 3 ? 1 : 0);
        }
        var state = SharedMemoryReader.DecodeTyres(telem, offsets,
            address => doubles[address], address => bytes[address],
            (address, length) =>
            {
                Assert.Equal(18, length);
                return address == telem + 620 ? "Medium" : "Wet";
            });
        Assert.Equal((byte)6, state.VehicleClass);
        Assert.Equal("Medium", state.FrontCompound);
        Assert.Equal("Wet", state.RearCompound);
        var wheels = new[] { state.FrontLeft, state.FrontRight, state.RearLeft, state.RearRight };
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(70 + i * 10, wheels[i].SurfaceCelsius.Left, 8);
            Assert.Equal(71 + i * 10, wheels[i].SurfaceCelsius.Centre, 8);
            Assert.Equal(72 + i * 10, wheels[i].SurfaceCelsius.Right, 8);
            Assert.Equal(200 + i, wheels[i].BrakeCelsius!.Value, 8);
            Assert.Equal(55 + i, wheels[i].CarcassCelsius, 8);
            Assert.Equal(62 + i * 10, wheels[i].InnerLayerCelsius.Right, 8);
            Assert.Equal(0.9 - i * 0.1, wheels[i].WearRaw);
            Assert.Equal((byte)(i + 3), wheels[i].CompoundIndex);
            Assert.Equal((byte)1, wheels[i].CompoundType);
            Assert.Equal(i == 1, wheels[i].Flat);
            Assert.Equal(i == 3, wheels[i].Detached);
        }

        var directory = Path.Combine(Path.GetTempPath(), "ir-tyres-" + Guid.NewGuid().ToString("N"));
        try
        {
            var checkpoint = new Checkpoint
            {
                Name = "tyres", TrackName = "Test track", VehicleName = "Test car",
                Pose = new RecordedPose(new(1, 2, 3), new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)),
                Tyres = state,
            };
            var path = CaptureService.Save(checkpoint, directory);
            var saved = Checkpoint.Load(path).Tyres;
            Assert.Equal(state, saved);
            var captured = TeleportHeat.Resolve(saved, null)!;
            Assert.Equal(new double?[] { 55, 56, 57, 58 }, captured.Tyres);
            Assert.Equal(new double?[] { 200, 201, 202, 203 }, captured.Brakes);
            var custom = TeleportHeat.Resolve(saved, new([80, null, null, 65], 300))!;
            Assert.Equal(new double?[] { 80, 56, 57, 65 }, custom.Tyres);
            Assert.All(custom.Brakes, b => Assert.Equal(300, b));
            Assert.Throws<GateException>(() => custom.RequireBuild("unknown"));
            custom.RequireBuild("24CB5AC908A0C377B95853385F86F073CD4170109DBD34CCBBC1D2A40BC603C0");
            custom.RequireBuild("1cfbeb123d0314589e18e4bb406278d0112754d6604fca8c3bab11417ad9eccc");
            Assert.Throws<GateException>(() => custom.RequireBuild("1CFBEB12"));
            new TeleportHeat(custom.Tyres, new double?[4]).RequireBuild("unknown");
            var pair = TeleportHeat.BrakePair(200);
            Assert.Equal(473.15, BitConverter.ToDouble(pair));
            Assert.Equal(473.15, BitConverter.ToDouble(pair, 8));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void MissingTemperaturesStayUntouchedAndInvalidOverridesFail()
    {
        Assert.Null(TeleportHeat.Resolve(null, null));
        var brakes = TeleportHeat.Resolve(null, new([null, null, null, null], 200))!;
        Assert.All(brakes.Tyres, t => Assert.Null(t));
        Assert.Throws<GateException>(() => TeleportHeat.Resolve(null, new([], 200)));
        Assert.Throws<GateException>(() => TeleportHeat.Resolve(null, new(new double?[4], 1001)));
        Assert.Throws<ArgumentException>(() => TeleportHeat.Resolve(null, new([151, null, null, null], null)));
    }

    [Theory]
    [InlineData(0, "Soft,Medium,Hard,Wet")]
    [InlineData(5, "Soft,Medium,Hard,Wet")]
    [InlineData(2, "Medium,Wet")]
    [InlineData(3, "Medium,Wet")]
    [InlineData(4, "Medium,Wet")]
    [InlineData(6, "Medium,Wet")]
    [InlineData(8, "")]
    [InlineData(255, "")]
    public void CompoundPolicyUsesSdkClass(byte vehicleClass, string expected) =>
        Assert.Equal(expected, string.Join(',', TyreState.AllowedCompounds(vehicleClass)));
}
