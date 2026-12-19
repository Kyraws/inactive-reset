using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace InactiveReset.Core;

public sealed class SharedMemoryException(string message) : Exception(message);

/// <summary>
/// Byte offsets into LMU's shared memory, emitted by the compiler from the
/// official SDK header. Never hand-edit — re-run tools/dump-sdk-offsets.
/// </summary>
public sealed class SharedMemoryOffsets
{
    internal JsonElement Layout { get; init; }
    internal TyreTelemetryOffsets? Tyres { get; init; }
    public required string MapName { get; init; }
    public required string EventName { get; init; }
    public required int LayoutSize { get; init; }
    public required string SdkHeaderSha256 { get; init; }

    public required int PlayerVehicleIdx { get; init; }
    public int? ActiveVehicles { get; init; }
    public required int PlayerHasVehicle { get; init; }
    public required int TelemInfo { get; init; }
    public required int TelemInfoStride { get; init; }

    public required int TelemPos { get; init; }
    public int? TelemLocalVelocity { get; init; }
    public required int TelemOri { get; init; }
    public required int TelemGear { get; init; }
    public required int TelemElapsedTime { get; init; }
    public required int Vect3Stride { get; init; }

    /// <summary>
    /// 8 means the SDK stores positions and orientations as DOUBLES. Reading
    /// them as floats yields plausible nonsense rather than an error, so this is
    /// asserted rather than assumed.
    /// </summary>
    public required int Vect3ComponentSize { get; init; }

    public required int ScoringInfo { get; init; }
    public required int VehScoringInfo { get; init; }
    public required int VehScoringInfoStride { get; init; }
    public required int TrackName { get; init; }
    public required int TrackNameSize { get; init; }
    public required int NumVehicles { get; init; }
    public required int VehId { get; init; }
    public required int VehName { get; init; }
    public required int VehNameSize { get; init; }
    public required int VehIsPlayer { get; init; }
    public required int VehLapDist { get; init; }

    public static SharedMemoryOffsets Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        var root = document.RootElement;
        var telemetry = root.GetProperty("telemetry");
        var telem = root.GetProperty("telemInfo");
        var scoring = root.GetProperty("scoring");
        var scoringInfo = root.GetProperty("scoringInfo");
        var veh = root.GetProperty("vehScoringInfo");

        var offsets = new SharedMemoryOffsets
        {
            Layout = root.Clone(),
            Tyres = TyreTelemetryOffsets.Load(root, telem),
            MapName = root.GetProperty("mapName").GetString()!,
            EventName = root.GetProperty("eventName").GetString()!,
            LayoutSize = root.GetProperty("layoutSize").GetInt32(),
            SdkHeaderSha256 = root.GetProperty("sdkHeaderSha256").GetString()!,

            PlayerVehicleIdx = telemetry.GetProperty("playerVehicleIdx").GetInt32(),
            ActiveVehicles = telemetry.TryGetProperty("activeVehicles", out var active) ? active.GetInt32() : null,
            PlayerHasVehicle = telemetry.GetProperty("playerHasVehicle").GetInt32(),
            TelemInfo = telemetry.GetProperty("telemInfo").GetInt32(),
            TelemInfoStride = telemetry.GetProperty("telemInfoStride").GetInt32(),

            TelemPos = telem.GetProperty("mPos").GetInt32(),
            TelemLocalVelocity = telem.TryGetProperty("mLocalVel", out var velocity)
                ? velocity.GetInt32() : null,
            TelemOri = telem.GetProperty("mOri").GetInt32(),
            TelemGear = telem.GetProperty("mGear").GetInt32(),
            TelemElapsedTime = telem.GetProperty("mElapsedTime").GetInt32(),
            Vect3Stride = telem.GetProperty("vect3Stride").GetInt32(),
            Vect3ComponentSize = telem.GetProperty("vect3ComponentSize").GetInt32(),

            ScoringInfo = scoring.GetProperty("scoringInfo").GetInt32(),
            VehScoringInfo = scoring.GetProperty("vehScoringInfo").GetInt32(),
            VehScoringInfoStride = scoring.GetProperty("vehScoringInfoStride").GetInt32(),
            TrackName = scoringInfo.GetProperty("mTrackName").GetInt32(),
            TrackNameSize = scoringInfo.GetProperty("mTrackNameSize").GetInt32(),
            NumVehicles = scoringInfo.GetProperty("mNumVehicles").GetInt32(),
            VehId = veh.GetProperty("mID").GetInt32(),
            VehName = veh.GetProperty("mVehicleName").GetInt32(),
            VehNameSize = veh.GetProperty("mVehicleNameSize").GetInt32(),
            VehIsPlayer = veh.GetProperty("mIsPlayer").GetInt32(),
            VehLapDist = veh.GetProperty("mLapDist").GetInt32(),
        };

        if (offsets.Vect3ComponentSize != 8)
        {
            throw new SharedMemoryException(
                $"vect3ComponentSize is {offsets.Vect3ComponentSize}, expected 8 (double). " +
                "The SDK layout changed; re-run tools/dump-sdk-offsets and review the reader.");
        }
        return offsets;
    }
}

/// <summary>One sample of the player's car from LMU's own telemetry.</summary>
public sealed record TelemetrySnapshot(
    string TrackName,
    string VehicleName,
    RecordedPose Pose,
    float LapDistance,
    int Gear,
    double ElapsedTime,
    TyreState? Tyres = null,
    Vec3? LocalVelocityMetresPerSecond = null)
{
    public TelemetryDetails? Details { get; init; }
    public double? SpeedKmh => LocalVelocityMetresPerSecond is { } v
        ? MotionCapture.SpeedKmh(v) : null;
}

/// <summary>
/// Reads LMU's official shared memory, read-only.
///
/// This is the SUPPORTED interface — the same one plugins use. It is not a
/// memory hack, and it is where every checkpoint pose comes from. All layout
/// knowledge is data, produced by the compiler from the SDK header, so a new
/// SDK version means regenerating a JSON rather than editing this file.
/// </summary>
public sealed partial class SharedMemoryReader : IDisposable
{
    private const uint FILE_MAP_READ = 0x0004;

    private readonly SharedMemoryOffsets _offsets;
    private nint _mapping;
    private nint _view;
    private readonly SdkReadGate _gate;
    private readonly byte[] _copy;
    private readonly object _readLock = new();

    public SharedMemoryReader(SharedMemoryOffsets offsets)
    {
        _offsets = offsets;

        _mapping = OpenFileMapping(FILE_MAP_READ, false, offsets.MapName);
        if (_mapping == 0)
        {
            throw new SharedMemoryException(
                $"cannot open the '{offsets.MapName}' mapping. Is Le Mans Ultimate running, " +
                "and has it loaded a session?");
        }

        _view = MapViewOfFile(_mapping, FILE_MAP_READ, 0, 0, (nuint)offsets.LayoutSize);
        if (_view == 0)
        {
            CloseHandle(_mapping);
            _mapping = 0;
            throw new SharedMemoryException("cannot map a read-only view of LMU's shared memory");
        }
        try { _gate = new SdkReadGate(offsets.Layout); }
        catch { Dispose(); throw; }
        _copy = new byte[offsets.LayoutSize];
    }

    /// <summary>
    /// Sample the player's car. Returns null when there is no player vehicle,
    /// which is the normal state in menus.
    /// </summary>
    public TelemetrySnapshot? Read() => ReadFrame(includeDetails: true);

    internal TelemetrySnapshot? ReadPauseBoundary() => ReadFrame(includeDetails: false);

    private TelemetrySnapshot? ReadFrame(bool includeDetails)
    {
        lock (_readLock)
        {
            ObjectDisposedException.ThrowIf(_view == 0, this);
            _gate.Copy(() => Marshal.Copy(_view, _copy, 0, _copy.Length));
            return Decode(includeDetails);
        }
    }

    public bool WaitForFrame(uint timeoutMilliseconds = 20) => _gate.WaitForFrame(timeoutMilliseconds);

    private TelemetrySnapshot? Decode(bool includeDetails)
    {
        if (ReadByte(_offsets.PlayerHasVehicle) == 0)
        {
            return null;
        }

        int playerIndex = ReadByte(_offsets.PlayerVehicleIdx);
        if (playerIndex >= 104) throw new SharedMemoryException("Invalid SDK player index.");
        if (_offsets.ActiveVehicles is { } active &&
            (ReadByte(active) > 104 || playerIndex >= ReadByte(active)))
            throw new SharedMemoryException("SDK player index does not identify an active vehicle.");
        var telem = _offsets.TelemInfo + playerIndex * _offsets.TelemInfoStride;

        var pose = new RecordedPose(
            Position: ReadVec3(telem + _offsets.TelemPos),
            Row0: ReadVec3(telem + _offsets.TelemOri + 0 * _offsets.Vect3Stride),
            Row1: ReadVec3(telem + _offsets.TelemOri + 1 * _offsets.Vect3Stride),
            Row2: ReadVec3(telem + _offsets.TelemOri + 2 * _offsets.Vect3Stride));

        var trackName = ReadAscii(_offsets.ScoringInfo + _offsets.TrackName, _offsets.TrackNameSize);
        var (vehicleName, lapDistance) = FindPlayerScoring();

        return new TelemetrySnapshot(
            TrackName: trackName,
            VehicleName: vehicleName,
            Pose: pose,
            LapDistance: lapDistance,
            Gear: ReadInt32(telem + _offsets.TelemGear),
            ElapsedTime: ReadDouble(telem + _offsets.TelemElapsedTime),
            Tyres: ReadTyres(telem),
            LocalVelocityMetresPerSecond: _offsets.TelemLocalVelocity is { } velocity
                ? MotionCapture.ReadLocalVelocity(telem + velocity, ReadDouble) : null)
        { Details = includeDetails ? TelemetryDetails.Decode(_offsets, telem, _copy) : null };
    }

    private TyreState? ReadTyres(int telem)
    {
        if (_offsets.Tyres is not { } layout) return null;
        return DecodeTyres(telem, layout, ReadDouble, ReadByte, ReadAscii);
    }

    internal static TyreState DecodeTyres(int telem, TyreTelemetryOffsets layout,
        Func<int, double> readDouble, Func<int, byte> readByte, Func<int, int, string> readAscii)
    {
        TyreTemperatures Temperatures(int address) => new(
            readDouble(address) - 273.15,
            readDouble(address + 8) - 273.15,
            readDouble(address + 16) - 273.15);
        WheelTyreState Wheel(int index)
        {
            var address = telem + layout.Wheels + index * layout.WheelStride;
            return new(Temperatures(address + layout.Temperature),
                readDouble(address + layout.Carcass) - 273.15,
                Temperatures(address + layout.InnerLayer),
                readDouble(address + layout.Wear),
                readByte(address + layout.CompoundIndex),
                readByte(address + layout.CompoundType),
                layout.Flat is { } flat && readByte(address + flat) != 0,
                layout.Detached is { } detached && readByte(address + detached) != 0,
                layout.Brake is { } brake && readDouble(address + brake) is > 0 and < 3000
                    ? readDouble(address + brake) - 273.15 : null);
        }
        return new(readByte(telem + layout.VehicleClass),
            readAscii(telem + layout.FrontCompound, layout.CompoundNameSize),
            readAscii(telem + layout.RearCompound, layout.CompoundNameSize),
            Wheel(0), Wheel(1), Wheel(2), Wheel(3));
    }

    /// <summary>
    /// The vehicle name lives in the SCORING array, which is ordered
    /// independently of telemetry — so it is found by the mIsPlayer flag rather
    /// than by reusing the telemetry index.
    /// </summary>
    private (string Name, float LapDistance) FindPlayerScoring()
    {
        var count = Math.Clamp(ReadInt32(_offsets.ScoringInfo + _offsets.NumVehicles), 0, 104);
        for (var i = 0; i < count; i++)
        {
            var entry = _offsets.VehScoringInfo + i * _offsets.VehScoringInfoStride;
            if (ReadByte(entry + _offsets.VehIsPlayer) != 0)
            {
                return (ReadAscii(entry + _offsets.VehName, _offsets.VehNameSize),
                        (float)ReadDouble(entry + _offsets.VehLapDist));
            }
        }
        return ("", 0f);
    }

    // ---- primitives --------------------------------------------------------

    private Vec3 ReadVec3(int offset) => new(
        (float)ReadDouble(offset),
        (float)ReadDouble(offset + 8),
        (float)ReadDouble(offset + 16));

    private byte ReadByte(int offset)
    {
        Bounds(offset, 1);
        return _copy[offset];
    }

    private int ReadInt32(int offset)
    {
        Bounds(offset, 4);
        return BitConverter.ToInt32(_copy, offset);
    }

    private double ReadDouble(int offset)
    {
        Bounds(offset, 8);
        return BitConverter.ToDouble(_copy, offset);
    }

    private string ReadAscii(int offset, int maxLength)
    {
        Bounds(offset, maxLength);
        var bytes = new byte[maxLength];
        Array.Copy(_copy, offset, bytes, 0, maxLength);
        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.ASCII.GetString(bytes, 0, end < 0 ? maxLength : end).Trim();
    }

    private void Bounds(int offset, int length)
    {
        if (offset < 0 || offset + length > _offsets.LayoutSize)
        {
            throw new SharedMemoryException(
                $"read of {length} bytes at {offset} is outside the {_offsets.LayoutSize}-byte " +
                "mapping - the offsets do not describe this SDK version");
        }
    }

    public void Dispose()
    {
        _gate?.Dispose();
        if (_view != 0)
        {
            UnmapViewOfFile(_view);
            _view = 0;
        }
        if (_mapping != 0)
        {
            CloseHandle(_mapping);
            _mapping = 0;
        }
    }

    // EntryPoint is explicit: unlike DllImport with CharSet, LibraryImport does
    // NOT append the A/W suffix, so "OpenFileMapping" resolves to nothing. LMU
    // creates the mapping with the ANSI variant and an ASCII name, and UTF-8
    // marshalling is byte-identical for ASCII.
    [LibraryImport("kernel32.dll", EntryPoint = "OpenFileMappingA",
                   SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint OpenFileMapping(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, string name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint MapViewOfFile(nint mapping, uint access,
        uint offsetHigh, uint offsetLow, nuint bytes);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnmapViewOfFile(nint address);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
