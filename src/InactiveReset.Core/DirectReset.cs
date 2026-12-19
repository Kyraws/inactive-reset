using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace InactiveReset.Core;

public sealed record DirectResetResult(Vec3 Target, Vec3 Observed, double PauseMilliseconds,
    RollingMotionResult? Motion);

public static class DirectReset
{
    internal static void RequireCoherentObservation(Vec3 target,double initialSpeedKmh,TelemetrySnapshot sample,double elapsed)
    {
        var speed=sample.SpeedKmh;
        if(!target.IsFinite||!sample.Pose.Position.IsFinite||speed is null||!double.IsFinite(speed.Value)||
            !double.IsFinite(initialSpeedKmh)||initialSpeedKmh<0||!double.IsFinite(elapsed)||elapsed<=0)
            throw new GateException("Direct reset produced invalid resumed telemetry.");
        var p=sample.Pose.Position;
        var distance=Math.Sqrt(Math.Pow((double)p.X-target.X,2)+Math.Pow((double)p.Y-target.Y,2)+Math.Pow((double)p.Z-target.Z,2));
        // Allow normal acceleration and travel at any speed, but detect a jump or automatic pit recovery.
        var travel=MotionCapture.TravelBound(elapsed,initialSpeedKmh,speed.Value);
        if(distance>travel)throw new GateException("Direct reset became unstable after resume; the car left the expected travel area.");
    }

    internal static void RequireDriver(JsonObject state)
    {
        if(state["MultiStintState"]?.GetValue<string>() != "DRIVING" ||
            state["playerVehicleLoaded"]?.GetValue<bool>() != true ||
            state["inControlOfVehicle"]?.GetValue<bool>() != true ||
            state["inMonitor"]?.GetValue<bool>() != false ||
            state["isReplayActive"]?.GetValue<bool>() != false ||
            string.IsNullOrWhiteSpace(state["PitState"]?.GetValue<string>()))
            throw new GateException("Direct reset requires active driving control outside the garage.");
    }

    internal static void RequireTeleportControls(TelemetrySnapshot sample)
    {
        var inputs = sample.Details?.Values;
        if (inputs is null)
            throw new GateException("Driver input telemetry is unavailable. On-track reset refused.");
        foreach (var field in new[] { "mUnfilteredThrottle", "mUnfilteredBrake", "mUnfilteredClutch", "mUnfilteredSteering" })
        {
            if (!inputs.TryGetValue(field, out var reading) || reading is not { } value || !double.IsFinite(value))
                throw new GateException("Driver input telemetry is unavailable. On-track reset refused.");
            if (field == "mUnfilteredClutch" && Math.Abs(value) > 0.01)
                throw new GateException("Release the clutch and retry the teleport.");
        }
    }

    // Discard the teleported partial lap; the next line crossing starts a timed lap.
    internal static Dictionary<string, byte[]> LapRepair() => new()
    {
        ["pitState"] = BitConverter.GetBytes(0), ["pitFlag"] = [0],
        ["sector"] = BitConverter.GetBytes(LapValidityController.LastSector),
        ["countLapFlag"] = BitConverter.GetBytes((int)LapCounting.LapOnly), ["lapCountsNext"] = [1],
    };

    internal static void ApplyWithThermalPreflight(Func<bool, PhysicsPause> acquire, Action prepare,
        Action apply, Action verify, Action<string> progress)
    {
        for (int attempt = 0; ; attempt++)
        {
            var pause = acquire(attempt > 0);
            bool writing = false;
            try
            {
                RollingMotion.ApplyWhilePaused(pause, prepare, () => { writing = true; apply(); }, verify);
                return;
            }
            catch (SurfaceTemperatureMismatch ex) when (!writing && attempt < 2)
            {
                // Check after unwinding the owned pause. Exception filters run before Dispose.
                if (pause.IsPaused) throw;
                progress(ex.Message + " Rechecking on a fresh frame before any reset writes.");
            }
        }
    }

    public static DirectResetResult Restore(GameSession game,Checkpoint checkpoint,string offsets,
        LmuSessionClient menu,bool restoreSpeed,Action<string> progress,CancellationToken cancellation, TeleportHeat? heat = null)
    {
        var layout=game.RequireMotion();
        var root = Path.GetDirectoryName(game.Process.MainModule?.FileName)
            ?? throw new GateException("Cannot locate the attached LMU installation.");
        using var bundle = File.OpenRead(Path.Combine(root, "Bin", "UI.zip"));
        menu = menu.ForReset(root, bundle, () => game.Memory.WriteProcessRunning);
        menu.RequirePracticeAsync(cancellation, retryOnTimeout: true).GetAwaiter().GetResult();
        RequireDriver(menu.GameStateAsync(cancellation).GetAwaiter().GetResult());
        using var sdk=new SharedMemoryReader(SharedMemoryOffsets.Load(Path.Combine(offsets,"shared-memory.json")));
        var live=new LiveStateReader(game);var slot=live.ResolveSlotIndex();
        if(slot is <0 or >=104)throw new GateException("Invalid direct-reset player slot.");
        var vehicle=game.Offsets.Containers.ContainerAddress(game.ModuleBase,slot)+game.Offsets.Containers.VehicleDelta;
        var physics=game.Memory.ReadUInt64(vehicle+layout.VehiclePhysics);
        bool Same()=>game.Memory.WriteProcessRunning&&live.ResolveSlotIndex()==slot&&live.ReadControlOwner(slot)==0&&
            physics!=0&&game.Memory.ReadUInt64(vehicle+layout.VehiclePhysics)==physics;
        TelemetrySnapshot Read(bool boundary = false){cancellation.ThrowIfCancellationRequested();if(!Same())throw new GateException("Direct-reset session changed.");
            var s=(boundary ? sdk.ReadPauseBoundary() : sdk.Read())??throw new GateException("No player telemetry.");
            new SessionIdentity(s.TrackName,s.VehicleName).RequireMatches(checkpoint);
            if(restoreSpeed)RollingMotion.RequireIdentity(checkpoint,s);return s;}
        var thermal = heat is null ? null : new TeleportHeatPlan(game, offsets, heat);
        var first=Read();
        RequireTeleportControls(first);
        layout.ReadEngineSetter(game,game.Memory.ReadUInt64(physics+layout.PhysicsEngine));
        if(restoreSpeed)RollingMotion.RequireEligible(checkpoint,true,new(first.TrackName,first.VehicleName));
        var advancing = Stopwatch.StartNew();
        while (Read().ElapsedTime <= first.ElapsedTime)
        {
            if (advancing.ElapsedMilliseconds >= 50) throw new GateException("Resume the game before direct reset.");
            Thread.Sleep(5);
        }
        using var hold=restoreSpeed?RollingBrakeHold.Prepare(menu,Same,progress,cancellation,onTrack:true):null;
        var pause=PhysicsPause.Prepare(game,Same);
        var lapRepair=LapRepair();
        ulong LapAddress(string field)=>game.Offsets.Containers.FieldAddress(game.ModuleBase,slot,field);
        foreach(var (field,bytes) in lapRepair)game.Memory.RequireWritableDataPage(LapAddress(field),bytes.Length);
        DirectPosePlan? pose=null;GearMotionPlan? gears=null;double frozen=0;var duration=Stopwatch.StartNew();
        void Boundary(){cancellation.ThrowIfCancellationRequested();if(!pause.IsPaused||Read(boundary: true).ElapsedTime!=frozen)throw new GateException("Direct-reset pause boundary changed.");}
        void Paused(JsonObject state){RequireDriver(state);Boundary();}
        progress("Resetting to checkpoint. Keep the clutch released until driving resumes.");
        RequireTeleportControls(Read());
        PhysicsPause Acquire(bool retry)
        {
            if (thermal is null) return pause;
            if (retry)
            {
                pause = PhysicsPause.Prepare(game, Same);
                thermal = new TeleportHeatPlan(game, offsets, heat!);
            }
            // Pace pause entry only. Always repeat the full layout check while frozen.
            var sync = Stopwatch.StartNew();
            do
            {
                var sample = Read();
                RequireTeleportControls(sample);
                if (retry && !(sample.ElapsedTime > frozen))
                {
                    if (sync.ElapsedMilliseconds >= 55)
                        throw new GateException("No fresh telemetry for temperature preflight.");
                }
                else if (thermal.Aligned(physics, sample) || sync.ElapsedMilliseconds >= 55)
                    return pause;
                Thread.SpinWait(1200);
            } while (true);
        }
        try{
            ApplyWithThermalPreflight(Acquire,()=>{
                var stateTask=menu.GameStateAsync(cancellation);
                Thread.Sleep(25);
                var pausedSample=Read();
                frozen=pausedSample.ElapsedTime;
                RequireTeleportControls(pausedSample);
                pose=DirectPosePlan.Prepare(game,slot,checkpoint.Pose,restoreSpeed?checkpoint.LocalVelocityMetresPerSecond:null);
                gears=GearMotionPlan.PrepareForReset(game,slot,pose,restoreSpeed?checkpoint.Gear:0);
                Paused(stateTask.GetAwaiter().GetResult());
                string State()=>JsonSerializer.Serialize(new{body=pose.ReadState(),gear=gears.ReadState()});
                thermal?.Prepare(physics, pausedSample);
                var before=State();Thread.Sleep(25);Boundary();
                if(before!=State())throw new GateException("Direct-reset state is not stable while paused.");
                thermal?.Verify(false);
                pose.Preflight();gears.Preflight();
                RequireTeleportControls(Read());
            },()=>{pose!.Apply(Boundary);gears!.Apply(Boundary);
                foreach(var (field,bytes) in lapRepair){Boundary();game.Memory.WriteVerified(LapAddress(field),bytes);}
                thermal?.Apply(Boundary);
            },()=>{
                var stateTask=menu.GameStateAsync(cancellation);
                Boundary();pose!.VerifyApplied();gears!.VerifyApplied();
                foreach(var (field,bytes) in lapRepair)
                    if(!game.Memory.ReadBytes(LapAddress(field),bytes.Length).SequenceEqual(bytes))
                        throw new GateException($"Direct-reset lap repair did not verify: {field}.");
                Paused(stateTask.GetAwaiter().GetResult());
            },progress);
        }catch(Exception ex){bool paused;try{paused=pause.IsPaused;}catch{paused=false;}
            throw new GateException((paused?"Direct reset failed; physics remains paused after a possible partial update. Restart LMU before another reset. ":"Direct reset failed. ")+ex.Message);}
        duration.Stop();
        var wait=Stopwatch.StartNew();
        TelemetrySnapshot? resumed=null;
        do{
            var after=Read();
            if(after.ElapsedTime>frozen){
                RequireCoherentObservation(checkpoint.Pose.Position,restoreSpeed?checkpoint.SpeedKmh!.Value:0,after,after.ElapsedTime-frozen);
                if(resumed==null){
                    if(after.Gear!=(restoreSpeed?checkpoint.Gear:0))throw new GateException("Direct reset resumed without the requested gear.");
                    resumed=after;
                    // Capture the first resumed telemetry before Hold Brakes makes synchronous menu requests.
                    hold?.Restore();
                    progress("Pit state cleared; sector and out-lap state repaired. Cross the line to start a clean timed lap. Simulation resumed; observing the direct reset.");
                }
                if(after.ElapsedTime-frozen>=2){
                    RequireDriver(menu.GameStateAsync(cancellation).GetAwaiter().GetResult());
                    return new(checkpoint.Pose.Position,after.Pose.Position,duration.Elapsed.TotalMilliseconds,
                        restoreSpeed?new(checkpoint.SpeedKmh!.Value,resumed.SpeedKmh??0,checkpoint.Gear,resumed.Gear,gears!.ReadEngineRpm()):null);
                }
            }
            Thread.Sleep(20);
        }while(wait.ElapsedMilliseconds<6000);
        throw new GateException("Direct pose was written, but two seconds of resumed simulation could not be verified.");
    }
}
