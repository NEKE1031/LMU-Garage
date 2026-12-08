using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace LMUGarage.Services;

public readonly record struct SmVec3(double X, double Y, double Z);

public sealed class SmWheelTelemetry
{
    public double SurfaceTempC { get; init; }
    /// <summary>Core/carcass tire temperature in Celsius (matches LMU cockpit dashboard display).</summary>
    public double CarcassTempC { get; init; }
    public double BrakeTempC { get; init; }
    public double Wear { get; init; } = 1.0; // 0..1 remaining
    public bool Flat { get; init; }
    public bool Detached { get; init; }
    public double SuspensionDeflection { get; init; }
}

public sealed class SmVehicleTelemetry
{
    public int Id { get; init; }
    public double ElapsedTime { get; init; }
    public int LapNumber { get; init; }
    public double LapStartET { get; init; }
    public string VehicleName { get; init; } = string.Empty;
    public string TrackName { get; init; } = string.Empty;
    public SmVec3 Pos { get; init; }
    public SmVec3 LocalVel { get; init; }
    public SmVec3 Ori0 { get; init; }
    public SmVec3 Ori1 { get; init; }
    public SmVec3 Ori2 { get; init; }
    public int Gear { get; init; }
    public double EngineRpm { get; init; }
    public double EngineMaxRpm { get; init; }
    public double UnfilteredThrottle { get; init; }
    public double UnfilteredBrake { get; init; }
    public double UnfilteredSteering { get; init; }
    public double UnfilteredClutch { get; init; }
    public double FilteredThrottle { get; init; }
    public double FilteredBrake { get; init; }
    public double Fuel { get; init; }
    public double FuelCapacity { get; init; }
    public bool Overheating { get; init; }
    public bool Detached { get; init; }
    public byte[] DentSeverity { get; init; } = new byte[8];
    public int CurrentSector { get; init; }
    public bool SpeedLimiterOn { get; init; }
    public string FrontTireCompoundName { get; init; } = string.Empty;
    public string RearTireCompoundName { get; init; } = string.Empty;

    // Native LMU InternalsPlugin.hpp extensions
    public double DeltaBest { get; init; }
    public bool LapInvalidated { get; init; }
    public bool NativeAbsActive { get; init; }
    public bool NativeTcActive { get; init; }
    public bool NativeSpeedLimiterActive { get; init; }
    public byte TrackLimitsSteps { get; init; }
    public float VirtualEnergy { get; init; } // 0..1 fraction (or 0 if N/A)
    public float TimeGapCarAhead { get; init; }
    public float TimeGapCarBehind { get; init; }

    public SmWheelTelemetry[] Wheels { get; init; } = new SmWheelTelemetry[4];

    public double SpeedKmh => Math.Sqrt(LocalVel.X * LocalVel.X + LocalVel.Y * LocalVel.Y + LocalVel.Z * LocalVel.Z) * 3.6;
}

public sealed class SmVehicleScoring
{
    public int Id { get; init; }
    public string DriverName { get; init; } = string.Empty;
    public string VehicleName { get; init; } = string.Empty;
    public string VehicleClass { get; init; } = string.Empty;
    public int TotalLaps { get; init; }
    public sbyte Sector { get; init; }
    public double LapDist { get; init; }
    public double BestLapTime { get; init; }
    public double LastLapTime { get; init; }
    public double CurSector1 { get; init; }
    public double CurSector2 { get; init; }
    public int NumPitstops { get; init; }
    public int NumPenalties { get; init; }
    public bool IsPlayer { get; init; }
    public sbyte Control { get; init; }
    public bool InPits { get; init; }
    public int Place { get; init; }
    public double TimeBehindNext { get; init; }
    public int LapsBehindNext { get; init; }
    public double TimeBehindLeader { get; init; }
    public int LapsBehindLeader { get; init; }
    public double LapStartET { get; init; }
    public SmVec3 Pos { get; init; }
    public SmVec3 Ori0 { get; init; }
    public SmVec3 Ori1 { get; init; }
    public SmVec3 Ori2 { get; init; }
    public byte PitState { get; init; }
    public double TimeIntoLap { get; init; }
    public double EstimatedLapTime { get; init; }
    public byte Flag { get; init; }
    public bool UnderYellow { get; init; }
    public byte CountLapFlag { get; init; }
    public bool InGarageStall { get; init; }
    public byte FuelFractionByte { get; init; } // 0..255
}

public sealed class SmScoringSnapshot
{
    public string TrackName { get; init; } = string.Empty;
    public int Session { get; init; }
    public double CurrentET { get; init; }
    public double EndET { get; init; }
    public int MaxLaps { get; init; }
    public double LapDist { get; init; }
    public byte GamePhase { get; init; }
    public sbyte YellowFlagState { get; init; }
    public sbyte[] SectorFlags { get; init; } = new sbyte[3];
    public bool InRealtime { get; init; }
    public double DarkCloud { get; init; }
    public double Raining { get; init; }
    public double AmbientTempC { get; init; }
    public double TrackTempC { get; init; }
    public double MinPathWetness { get; init; }
    public double MaxPathWetness { get; init; }
    public double AvgPathWetness { get; init; }
    public float SessionTimeRemaining { get; init; }
    public byte TrackGripLevel { get; init; }
    public byte TrackLimitsStepsPerPenalty { get; init; }
    public byte TrackLimitsStepsPerPoint { get; init; }
    public List<SmVehicleScoring> Vehicles { get; init; } = new();
}

public sealed class LmuSharedMemorySnapshot
{
    public string SourceName { get; init; } = "LMU_Data";
    public byte OptionsLocation { get; init; } = 3; // 0=main UI, 1=loading, 2=monitor, 3=on track
    public string OptionsPage { get; init; } = string.Empty; // non-empty when an in-game options/settings page is open
    public bool PlayerHasVehicle { get; init; } = true;
    public SmScoringSnapshot Scoring { get; init; } = new();
    public SmVehicleTelemetry? PlayerTelemetry { get; init; }
    public SmVehicleScoring? PlayerScoring { get; init; }
    /// <summary>High-frequency world positions for all active vehicles keyed by slot mID (eliminates 5Hz scoring jitter on map &amp; radar).</summary>
    public Dictionary<int, SmVec3> VehiclePositions60Hz { get; init; } = new();
    /// <summary>High-frequency vehicle speeds (km/h) keyed by slot mID (for yellow-flag distance, fast-approaching spotter &amp; map filter).</summary>
    public Dictionary<int, double> VehicleSpeedsKmh { get; init; } = new();

    /// <summary>True only when the player is actively driving on track (false in main UI, loading, monitor, or any options/settings page).</summary>
    public bool IsDrivingOnTrack =>
        Scoring.InRealtime
        && PlayerHasVehicle
        && OptionsLocation == 3
        && PlayerScoring != null
        && IsOptionsPageDriving(OptionsPage);

    private static bool IsOptionsPageDriving(string? page)
    {
        if (string.IsNullOrWhiteSpace(page))
            return true;
        string u = page.Trim().ToUpperInvariant();
        return u is "DRIVE" or "REALTIME" or "ON_TRACK" or "TRACK" or "HUD" or "NONE" or "NULL";
    }
}

/// <summary>
/// Zero-dependency, read-only 60Hz shared memory reader for Le Mans Ultimate.
/// Priority 1: Native built-in LMU shared memory ("LMU_Data", exact layout from Studio 397 SharedMemoryInterface.hpp).
/// Priority 2: Legacy/plugin rF2 Shared Memory Map ("$rFactor2SMMP_Telemetry$" + "$rFactor2SMMP_Scoring$").
/// </summary>
public sealed class LmuSharedMemoryReader : IDisposable
{
    // ---- Native LMU_Data constants (exact MSVC x64 offsets from SharedMemoryInterface.hpp + InternalsPlugin.hpp) ----
    private const string NativeMapName = "LMU_Data";
    private const string NativeLockMapName = "LMU_SharedMemoryLockData";

    private const int NativeMaxVehicles = 104;
    private const int NativeOptionsLocationOffset = 72 + 24;   // generic.appInfo.mOptionsLocation
    private const int NativeScoringInfoOffset = 1632;          // generic(332) + paths(1300)
    private const int NativeVehScoringArrayOffset = 1632 + 560;// scoringInfo(548) + pad(4) + size_t(8)
    private const int NativeTelemetryOffset = 128464;          // 1632 + SharedMemoryScoringData(126832)
    private const int NativeTelemInfoArrayOffset = 128468;     // activeVehicles(1)+playerIdx(1)+hasVeh(1)+pad(1)
    private const int NativeTotalMinSize = 324820;

    // ---- Legacy rF2 SharedMemoryMapPlugin constants ----
    private const string SmmpTelemetryMapName = "$rFactor2SMMP_Telemetry$";
    private const string SmmpScoringMapName = "$rFactor2SMMP_Scoring$";
    private const int SmmpTelemetryHeaderSize = 16; // Begin(4) + End(4) + BytesHint(4) + NumVehicles(4)
    private const int SmmpScoringHeaderSize = 12;   // Begin(4) + End(4) + BytesHint(4)

    // ---- Shared InternalsPlugin.hpp (Pack=4) struct strides ----
    private const int WheelStride = 260;
    private const int VehicleTelemetryStride = 1888;
    private const int ScoringInfoSize = 548;
    private const int VehicleScoringStride = 584;

    // Native LMU_Data handles (segmented buffers avoid copying unused 65KB scoringStream & inactive vehicles at 240Hz)
    private MemoryMappedFile? _nativeMmf;
    private MemoryMappedViewAccessor? _nativeView;
    private MemoryMappedFile? _nativeLockMmf;
    private MemoryMappedViewAccessor? _nativeLockView;
    private byte[]? _nativeAppBuf;
    private byte[]? _nativeScoringBuf;
    private byte[]? _nativeTelemBuf;
    private const int NativeScoringReadSize = 560 + NativeMaxVehicles * VehicleScoringStride; // 61,296 bytes (skips 65KB scoringStream)

    // Legacy SMMP handles
    private MemoryMappedFile? _smmpTelemetryMmf;
    private MemoryMappedViewAccessor? _smmpTelemetryView;
    private MemoryMappedFile? _smmpScoringMmf;
    private MemoryMappedViewAccessor? _smmpScoringView;
    private byte[]? _smmpTelemetryBuf;
    private byte[]? _smmpScoringBuf;
    private int _smmpMaxTelemetryVehicles;
    private int _smmpMaxScoringVehicles;

    private DateTime _lastConnectAttemptUtc = DateTime.MinValue;
    private uint _lastSmmpScoringVersion;
    private DateTime _lastSmmpAdvanceUtc = DateTime.MinValue;
    private double _lastNativeEt = -1;
    private DateTime _lastNativeAdvanceUtc = DateTime.MinValue;

    public bool IsConnected => _nativeView != null || (_smmpTelemetryView != null && _smmpScoringView != null);
    public string ActiveSourceName => _nativeView != null ? "LMU 原生共享内存" : (_smmpTelemetryView != null ? "rF2 SMMP 共享内存" : string.Empty);

    public LmuSharedMemorySnapshot? TryReadSnapshot()
    {
        if (!EnsureConnected())
            return null;

        if (_nativeView != null)
            return ReadNativeSnapshot();

        return ReadSmmpSnapshot();
    }

    private bool EnsureConnected()
    {
        if (IsConnected)
            return true;

        if ((DateTime.UtcNow - _lastConnectAttemptUtc).TotalSeconds < 1.2)
            return false;

        _lastConnectAttemptUtc = DateTime.UtcNow;

        // Priority 1: Try LMU native built-in LMU_Data shared memory
        if (TryConnectNative())
            return true;

        // Priority 2: Fallback to rF2 SharedMemoryMapPlugin ($rFactor2SMMP_*)
        if (TryConnectSmmp())
            return true;

        return false;
    }

    private bool TryConnectNative()
    {
        try
        {
            _nativeMmf = MemoryMappedFile.OpenExisting(NativeMapName, MemoryMappedFileRights.Read);
            _nativeView = _nativeMmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (_nativeView.Capacity < NativeTotalMinSize)
            {
                DisconnectNative();
                return false;
            }

            _nativeAppBuf = new byte[32]; // OptionsLocation(1) + OptionsPage(31)
            _nativeScoringBuf = new byte[NativeScoringReadSize];
            _nativeTelemBuf = new byte[4 + NativeMaxVehicles * VehicleTelemetryStride];

            // Optional read-only spin-wait handle on Studio 397's lock status (pure read-only, never writes to game lock)
            try
            {
                _nativeLockMmf = MemoryMappedFile.OpenExisting(NativeLockMapName, MemoryMappedFileRights.Read);
                _nativeLockView = _nativeLockMmf.CreateViewAccessor(0, 8, MemoryMappedFileAccess.Read);
            }
            catch
            {
                // Lock inspection is optional
            }

            _lastNativeEt = -1;
            _lastNativeAdvanceUtc = DateTime.UtcNow;
            return true;
        }
        catch
        {
            DisconnectNative();
            return false;
        }
    }

    private bool TryConnectSmmp()
    {
        try
        {
            _smmpScoringMmf = MemoryMappedFile.OpenExisting(SmmpScoringMapName, MemoryMappedFileRights.Read);
            _smmpScoringView = _smmpScoringMmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            _smmpTelemetryMmf = MemoryMappedFile.OpenExisting(SmmpTelemetryMapName, MemoryMappedFileRights.Read);
            _smmpTelemetryView = _smmpTelemetryMmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            int scCap = (int)Math.Min(_smmpScoringView.Capacity, SmmpScoringHeaderSize + ScoringInfoSize + 128 * VehicleScoringStride);
            int telCap = (int)Math.Min(_smmpTelemetryView.Capacity, SmmpTelemetryHeaderSize + 128 * VehicleTelemetryStride);

            if (scCap < SmmpScoringHeaderSize + ScoringInfoSize + VehicleScoringStride ||
                telCap < SmmpTelemetryHeaderSize + VehicleTelemetryStride)
            {
                DisconnectSmmp();
                return false;
            }

            _smmpMaxScoringVehicles = Math.Clamp((scCap - SmmpScoringHeaderSize - ScoringInfoSize) / VehicleScoringStride, 1, 128);
            _smmpMaxTelemetryVehicles = Math.Clamp((telCap - SmmpTelemetryHeaderSize) / VehicleTelemetryStride, 1, 128);
            _smmpScoringBuf = new byte[SmmpScoringHeaderSize + ScoringInfoSize + _smmpMaxScoringVehicles * VehicleScoringStride];
            _smmpTelemetryBuf = new byte[SmmpTelemetryHeaderSize + _smmpMaxTelemetryVehicles * VehicleTelemetryStride];

            _lastSmmpScoringVersion = 0;
            _lastSmmpAdvanceUtc = DateTime.UtcNow;
            return true;
        }
        catch
        {
            DisconnectSmmp();
            return false;
        }
    }

    private LmuSharedMemorySnapshot? ReadNativeSnapshot()
    {
        if (_nativeView == null || _nativeAppBuf == null || _nativeScoringBuf == null || _nativeTelemBuf == null)
            return null;

        WaitForNativeNotBusy();
        byte activeVehicles;
        byte playerVehicleIdx;
        bool playerHasVehicle;
        int clampedActive;
        try
        {
            // 1. Read appInfo.mOptionsLocation + mOptionsPage[31] (32 bytes)
            _nativeView.ReadArray(NativeOptionsLocationOffset, _nativeAppBuf, 0, 32);
            // 2. Read scoringInfo + vehScoringInfo[104] (skips unused 65KB scoringStream)
            _nativeView.ReadArray(NativeScoringInfoOffset, _nativeScoringBuf, 0, NativeScoringReadSize);
            // 3. Read telemetry header (4 bytes) + only activeVehicles * 1888 bytes
            _nativeView.ReadArray(NativeTelemetryOffset, _nativeTelemBuf, 0, 4);
            activeVehicles = _nativeTelemBuf[0];
            playerVehicleIdx = _nativeTelemBuf[1];
            playerHasVehicle = _nativeTelemBuf[2] != 0;
            clampedActive = Math.Clamp((int)activeVehicles, 0, NativeMaxVehicles);
            if (clampedActive > 0)
            {
                _nativeView.ReadArray(NativeTelemInfoArrayOffset, _nativeTelemBuf, 4, clampedActive * VehicleTelemetryStride);
            }
        }
        catch
        {
            DisconnectNative();
            return null;
        }

        byte optionsLocation = _nativeAppBuf[0]; // 0=UI, 1=loading, 2=monitor, 3=on track
        string optionsPage = ReadNullTerminatedString(_nativeAppBuf.AsSpan(1, 31));

        var scoring = ParseScoringInfo(_nativeScoringBuf, 0, 560, NativeMaxVehicles);

        // Verify game is still alive / updating (if LMU closed, MMF stays alive until we close our handle!)
        if (Math.Abs(scoring.CurrentET - _lastNativeEt) > 1e-6)
        {
            _lastNativeEt = scoring.CurrentET;
            _lastNativeAdvanceUtc = DateTime.UtcNow;
        }
        else if (!IsLmuProcessRunning())
        {
            DisconnectNative();
            return null;
        }

        var playerScoring = scoring.Vehicles.FirstOrDefault(v => v.IsPlayer);

        SmVehicleTelemetry? playerTelemetry = null;
        var positions60Hz = new Dictionary<int, SmVec3>(clampedActive);
        var speedsKmh = new Dictionary<int, double>(clampedActive);
        if (clampedActive > 0)
        {
            ReadOnlySpan<byte> tSpan = _nativeTelemBuf;
            int chosenIdx = -1;
            if (playerHasVehicle && playerVehicleIdx < clampedActive)
                chosenIdx = playerVehicleIdx;

            for (int i = 0; i < clampedActive; i++)
            {
                int vo = 4 + i * VehicleTelemetryStride;
                int id = BinaryPrimitives.ReadInt32LittleEndian(tSpan.Slice(vo, 4));
                positions60Hz[id] = ReadVec3(tSpan, vo + 160);
                var lv = ReadVec3(tSpan, vo + 184);
                speedsKmh[id] = Math.Sqrt(lv.X * lv.X + lv.Y * lv.Y + lv.Z * lv.Z) * 3.6;
                if (chosenIdx < 0 && playerScoring != null && id == playerScoring.Id)
                    chosenIdx = i;
            }

            if (chosenIdx >= 0)
                playerTelemetry = ParseVehicleTelemetryAt(tSpan, 4 + chosenIdx * VehicleTelemetryStride);
        }

        return new LmuSharedMemorySnapshot
        {
            SourceName = "LMU_Data",
            OptionsLocation = optionsLocation,
            OptionsPage = optionsPage,
            PlayerHasVehicle = playerHasVehicle,
            Scoring = scoring,
            PlayerScoring = playerScoring,
            PlayerTelemetry = playerTelemetry,
            VehiclePositions60Hz = positions60Hz,
            VehicleSpeedsKmh = speedsKmh
        };
    }

    private LmuSharedMemorySnapshot? ReadSmmpSnapshot()
    {
        if (_smmpScoringView == null || _smmpScoringBuf == null || _smmpTelemetryView == null || _smmpTelemetryBuf == null)
            return null;

        if (!TryReadConsistentSmmpBuffer(_smmpScoringView, _smmpScoringBuf, out uint scoringVersion))
            return null;

        if (scoringVersion != _lastSmmpScoringVersion)
        {
            _lastSmmpScoringVersion = scoringVersion;
            _lastSmmpAdvanceUtc = DateTime.UtcNow;
        }
        else if (_lastSmmpAdvanceUtc != DateTime.MinValue && (DateTime.UtcNow - _lastSmmpAdvanceUtc).TotalSeconds > 4.0 && !IsLmuProcessRunning())
        {
            DisconnectSmmp();
            return null;
        }

        ReadOnlySpan<byte> scSpan = _smmpScoringBuf;
        var scoring = ParseScoringInfo(
            scSpan,
            SmmpScoringHeaderSize,
            SmmpScoringHeaderSize + ScoringInfoSize,
            _smmpMaxScoringVehicles);

        var playerScoring = scoring.Vehicles.FirstOrDefault(v => v.IsPlayer);

        SmVehicleTelemetry? playerTelemetry = null;
        var positions60Hz = new Dictionary<int, SmVec3>();
        if (TryReadConsistentSmmpBuffer(_smmpTelemetryView, _smmpTelemetryBuf, out _))
        {
            ReadOnlySpan<byte> tSpan = _smmpTelemetryBuf;
            int numTel = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(tSpan.Slice(12, 4)), 0, _smmpMaxTelemetryVehicles);
            if (numTel > 0)
            {
                int chosenIndex = 0;
                for (int i = 0; i < numTel; i++)
                {
                    int vo = SmmpTelemetryHeaderSize + i * VehicleTelemetryStride;
                    int id = BinaryPrimitives.ReadInt32LittleEndian(tSpan.Slice(vo, 4));
                    positions60Hz[id] = ReadVec3(tSpan, vo + 160);
                    if (playerScoring != null && id == playerScoring.Id)
                        chosenIndex = i;
                }
                playerTelemetry = ParseVehicleTelemetryAt(tSpan, SmmpTelemetryHeaderSize + chosenIndex * VehicleTelemetryStride);
            }
        }

        return new LmuSharedMemorySnapshot
        {
            SourceName = "rF2_SMMP",
            OptionsLocation = scoring.InRealtime ? (byte)3 : (byte)2,
            PlayerHasVehicle = playerScoring != null,
            Scoring = scoring,
            PlayerScoring = playerScoring,
            PlayerTelemetry = playerTelemetry,
            VehiclePositions60Hz = positions60Hz
        };
    }

    private static bool TryReadConsistentSmmpBuffer(MemoryMappedViewAccessor view, byte[] buffer, out uint version)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint beginBefore = view.ReadUInt32(0);
            uint endBefore = view.ReadUInt32(4);
            // Note: rF2 SMMP increments version by +1 (odd or even); consistent iff begin == end
            if (beginBefore != endBefore)
                continue;

            view.ReadArray(0, buffer, 0, buffer.Length);

            uint beginAfter = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(0, 4));
            uint endAfter = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4, 4));
            uint endNow = view.ReadUInt32(4);

            if (beginBefore == beginAfter && beginAfter == endAfter && endAfter == endNow)
            {
                version = beginAfter;
                return true;
            }
        }

        version = 0;
        return false;
    }

    private void WaitForNativeNotBusy()
    {
        if (_nativeLockView == null) return;
        try
        {
            // Pure read-only check on LockData.busy (offset 4) so we never block or deadlock LMU
            for (int spin = 0; spin < 80; spin++)
            {
                if (_nativeLockView.ReadInt32(4) == 0)
                    return;
                Thread.SpinWait(10);
            }
        }
        catch { }
    }

    private static bool IsLmuProcessRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("Le Mans Ultimate").Length > 0;
        }
        catch
        {
            return true;
        }
    }

    private static SmScoringSnapshot ParseScoringInfo(ReadOnlySpan<byte> s, int o, int vehArrayOffset, int maxVehicles)
    {
        string trackName = ReadNullTerminatedString(s.Slice(o + 0, 64));
        int session = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 64, 4));
        double currentET = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 68, 8));
        double endET = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 76, 8));
        int maxLaps = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 84, 4));
        double lapDist = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 88, 8));
        int numVehicles = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 104, 4)), 0, maxVehicles);
        byte gamePhase = s[o + 108];
        sbyte yellowFlag = unchecked((sbyte)s[o + 109]);
        var sectorFlags = new sbyte[3]
        {
            unchecked((sbyte)s[o + 110]),
            unchecked((sbyte)s[o + 111]),
            unchecked((sbyte)s[o + 112])
        };
        bool inRealtime = s[o + 115] != 0;
        double darkCloud = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 212, 8));
        double raining = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 220, 8));
        double ambientTemp = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 228, 8));
        double trackTemp = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 236, 8));
        double minWet = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 268, 8));
        double maxWet = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 276, 8));
        double avgWet = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 332, 8));
        float sessionTimeRemaining = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o + 340, 4));
        byte trackGripLevel = s[o + 349];
        byte tlPerPenalty = s[o + 351];
        byte tlPerPoint = s[o + 352];

        var vehicles = new List<SmVehicleScoring>(numVehicles);
        for (int i = 0; i < numVehicles; i++)
        {
            int vo = vehArrayOffset + i * VehicleScoringStride;
            if (vo + VehicleScoringStride > s.Length) break;

            vehicles.Add(new SmVehicleScoring
            {
                Id = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(vo + 0, 4)),
                DriverName = ReadNullTerminatedString(s.Slice(vo + 4, 32)),
                VehicleName = ReadNullTerminatedString(s.Slice(vo + 36, 64)),
                TotalLaps = BinaryPrimitives.ReadInt16LittleEndian(s.Slice(vo + 100, 2)),
                Sector = unchecked((sbyte)s[vo + 102]),
                LapDist = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 104, 8)),
                BestLapTime = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 144, 8)),
                LastLapTime = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 168, 8)),
                CurSector1 = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 176, 8)),
                CurSector2 = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 184, 8)),
                NumPitstops = BinaryPrimitives.ReadInt16LittleEndian(s.Slice(vo + 192, 2)),
                NumPenalties = BinaryPrimitives.ReadInt16LittleEndian(s.Slice(vo + 194, 2)),
                IsPlayer = s[vo + 196] != 0,
                Control = unchecked((sbyte)s[vo + 197]),
                InPits = s[vo + 198] != 0,
                Place = s[vo + 199],
                VehicleClass = ReadNullTerminatedString(s.Slice(vo + 200, 32)),
                TimeBehindNext = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 232, 8)),
                LapsBehindNext = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(vo + 240, 4)),
                TimeBehindLeader = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 244, 8)),
                LapsBehindLeader = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(vo + 252, 4)),
                LapStartET = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 256, 8)),
                Pos = ReadVec3(s, vo + 264),
                Ori0 = ReadVec3(s, vo + 336),
                Ori1 = ReadVec3(s, vo + 360),
                Ori2 = ReadVec3(s, vo + 384),
                PitState = s[vo + 457],
                TimeIntoLap = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 464, 8)),
                EstimatedLapTime = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(vo + 472, 8)),
                Flag = s[vo + 504],
                UnderYellow = s[vo + 505] != 0,
                CountLapFlag = s[vo + 506],
                InGarageStall = s[vo + 507] != 0,
                FuelFractionByte = s[vo + 578]
            });
        }

        return new SmScoringSnapshot
        {
            TrackName = trackName,
            Session = session,
            CurrentET = currentET,
            EndET = endET,
            MaxLaps = maxLaps,
            LapDist = lapDist,
            GamePhase = gamePhase,
            YellowFlagState = yellowFlag,
            SectorFlags = sectorFlags,
            InRealtime = inRealtime,
            DarkCloud = darkCloud,
            Raining = raining,
            AmbientTempC = ambientTemp,
            TrackTempC = trackTemp,
            MinPathWetness = minWet,
            MaxPathWetness = maxWet,
            AvgPathWetness = avgWet,
            SessionTimeRemaining = sessionTimeRemaining,
            TrackGripLevel = trackGripLevel,
            TrackLimitsStepsPerPenalty = tlPerPenalty,
            TrackLimitsStepsPerPoint = tlPerPoint,
            Vehicles = vehicles
        };
    }

    private static SmVehicleTelemetry ParseVehicleTelemetryAt(ReadOnlySpan<byte> s, int o)
    {
        var dent = new byte[8];
        s.Slice(o + 544, 8).CopyTo(dent);

        var wheels = new SmWheelTelemetry[4];
        for (int w = 0; w < 4; w++)
        {
            int wo = o + 848 + w * WheelStride;
            double suspDefl = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 0, 8));
            double brakeTempRaw = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 24, 8));
            double tL = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 128, 8));
            double tC = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 136, 8));
            double tR = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 144, 8));
            double wear = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 152, 8));
            bool flat = s[wo + 177] != 0;
            bool detached = s[wo + 178] != 0;
            double carcassK = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 204, 8));
            double innerL = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 212, 8));
            double innerC = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 220, 8));
            double innerR = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(wo + 228, 8));

            double avgK = (tL + tC + tR) / 3.0;
            double surfaceC = avgK > 150.0 ? avgK - 273.15 : avgK;

            // LMU cockpit tyre temp displays core/carcass temperature (mTireCarcassTemperature, Kelvin)
            double carcassC;
            if (carcassK > 200.0 && carcassK < 600.0)
            {
                carcassC = carcassK - 273.15;
            }
            else
            {
                double innerAvgK = (innerL + innerC + innerR) / 3.0;
                carcassC = innerAvgK > 200.0 && innerAvgK < 600.0 ? innerAvgK - 273.15 : surfaceC;
            }

            // rF2/LMU brake temp is Kelvin in runtime (~293K ambient, ~700-1100K under braking)
            double brakeC = brakeTempRaw > 250.0 ? brakeTempRaw - 273.15 : brakeTempRaw;

            wheels[w] = new SmWheelTelemetry
            {
                SurfaceTempC = Math.Clamp(surfaceC, -20.0, 220.0),
                CarcassTempC = Math.Clamp(carcassC, -20.0, 220.0),
                BrakeTempC = Math.Clamp(brakeC, 0.0, 1400.0),
                Wear = Math.Clamp(wear, 0.0, 1.0),
                Flat = flat,
                Detached = detached,
                SuspensionDeflection = suspDefl
            };
        }

        return new SmVehicleTelemetry
        {
            Id = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 0, 4)),
            ElapsedTime = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 12, 8)),
            LapNumber = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 20, 4)),
            LapStartET = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 24, 8)),
            VehicleName = ReadNullTerminatedString(s.Slice(o + 32, 64)),
            TrackName = ReadNullTerminatedString(s.Slice(o + 96, 64)),
            Pos = ReadVec3(s, o + 160),
            LocalVel = ReadVec3(s, o + 184),
            Ori0 = ReadVec3(s, o + 232),
            Ori1 = ReadVec3(s, o + 256),
            Ori2 = ReadVec3(s, o + 280),
            Gear = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 352, 4)),
            EngineRpm = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 356, 8)),
            UnfilteredThrottle = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 388, 8)), 0.0, 1.0),
            UnfilteredBrake = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 396, 8)), 0.0, 1.0),
            UnfilteredSteering = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 404, 8)), -1.0, 1.0),
            UnfilteredClutch = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 412, 8)), 0.0, 1.0),
            FilteredThrottle = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 420, 8)), 0.0, 1.0),
            FilteredBrake = Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 428, 8)), 0.0, 1.0),
            Fuel = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 524, 8)),
            EngineMaxRpm = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 532, 8)),
            Overheating = s[o + 541] != 0,
            Detached = s[o + 542] != 0,
            DentSeverity = dent,
            CurrentSector = BinaryPrimitives.ReadInt32LittleEndian(s.Slice(o + 600, 4)),
            SpeedLimiterOn = s[o + 604] != 0,
            FuelCapacity = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 608, 8)),
            FrontTireCompoundName = ReadNullTerminatedString(s.Slice(o + 620, 18)),
            RearTireCompoundName = ReadNullTerminatedString(s.Slice(o + 638, 18)),
            DeltaBest = BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(o + 696, 8)),
            LapInvalidated = s[o + 745] != 0,
            NativeAbsActive = s[o + 746] != 0,
            NativeTcActive = s[o + 747] != 0,
            NativeSpeedLimiterActive = s[o + 748] != 0,
            TrackLimitsSteps = s[o + 767],
            VirtualEnergy = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o + 776, 4)),
            TimeGapCarAhead = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o + 780, 4)),
            TimeGapCarBehind = BinaryPrimitives.ReadSingleLittleEndian(s.Slice(o + 784, 4)),
            Wheels = wheels
        };
    }

    private static SmVec3 ReadVec3(ReadOnlySpan<byte> s, int offset) =>
        new(
            BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(offset, 8)),
            BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(offset + 8, 8)),
            BinaryPrimitives.ReadDoubleLittleEndian(s.Slice(offset + 16, 8)));

    private static string ReadNullTerminatedString(ReadOnlySpan<byte> span)
    {
        int len = span.IndexOf((byte)0);
        if (len < 0) len = span.Length;
        if (len == 0) return string.Empty;
        return Encoding.UTF8.GetString(span[..len]).Trim();
    }

    private void DisconnectNative()
    {
        try { _nativeView?.Dispose(); } catch { }
        try { _nativeMmf?.Dispose(); } catch { }
        try { _nativeLockView?.Dispose(); } catch { }
        try { _nativeLockMmf?.Dispose(); } catch { }
        _nativeView = null;
        _nativeMmf = null;
        _nativeLockView = null;
        _nativeLockMmf = null;
        _nativeAppBuf = null;
        _nativeScoringBuf = null;
        _nativeTelemBuf = null;
    }

    private void DisconnectSmmp()
    {
        try { _smmpTelemetryView?.Dispose(); } catch { }
        try { _smmpTelemetryMmf?.Dispose(); } catch { }
        try { _smmpScoringView?.Dispose(); } catch { }
        try { _smmpScoringMmf?.Dispose(); } catch { }
        _smmpTelemetryView = null;
        _smmpTelemetryMmf = null;
        _smmpScoringView = null;
        _smmpScoringMmf = null;
        _smmpTelemetryBuf = null;
        _smmpScoringBuf = null;
    }

    public void Dispose()
    {
        DisconnectNative();
        DisconnectSmmp();
    }
}
