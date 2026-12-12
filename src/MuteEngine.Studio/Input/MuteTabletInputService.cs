using System.Runtime.InteropServices;
using Brutal.GlfwApi;
using Brutal.Numerics;
using MuteEngine.Studio.Settings;

namespace MuteEngine.Studio.Input;

public readonly record struct MuteTabletSample(
    float Pressure,
    bool IsPenActive,
    bool IsEraserInverted);

public readonly record struct MuteStrokeInputEvent(
    float2 ScreenPos,
    float Pressure,
    bool IsPenActive,
    bool IsEraserInverted,
    double Timestamp);

/// <summary>
/// Provides dual-API stylus pressure and coalesced sub-frame stroke sampling on Windows matching Krita's Tablet Input API:
/// 1. <see cref="MuteTabletInputApi.WindowsInk"/>: Queries Windows 8+ Pointer Input (<c>GetPointerPenInfo</c> / <c>GetPointerPenInfoHistory</c>).
/// 2. <see cref="MuteTabletInputApi.WinTab"/>: Dynamically loads <c>wintab32.dll</c> (<c>WTInfoW</c> / <c>WTOpenW</c> / <c>WTPacketsGet</c>).
/// Also subscribes to <see cref="GlfwWindow.OnCursorPos"/> to preserve high-rate (240–1000 Hz) sub-frame mouse/pen motion events.
/// </summary>
public unsafe sealed class MuteTabletInputService : IDisposable
{
    private const int MaxCoalescedEvents = 128;

    private readonly GlfwWindow? _window;
    private readonly bool _hasWindow;
    private nint _hwnd;

    // Coalesced GLFW cursor motion events pumped during Glfw.PollEvents()
    private readonly List<(float2 Pos, double Timestamp)> _coalescedCursorMoves = new(MaxCoalescedEvents);

    // Windows Ink cached pointer discovery (eliminates 32 GetPointerType syscalls/frame when using a standard mouse)
    private uint _cachedPenPointerId;
    private long _lastFullPenScanTickMs = -10_000;

    // WinTab dynamic state
    private nint _winTabLib;
    private bool _winTabProbed;
    private nint _hCtx;
    private int _winTabMaxPressure = 1024;
    private float _lastWinTabPressure = 1.0f;
    private bool _lastWinTabEraser;

    // Test override seam
    public float? SimulatedPressureForTesting { get; set; }

    public MuteTabletInputService(GlfwWindow? window)
    {
        _window = window;
        _hasWindow = window != null;
        if (_window != null)
        {
            _window.OnCursorPos += OnGlfwCursorPos;
        }

        if (_hasWindow && OperatingSystem.IsWindows())
        {
            try
            {
                _hwnd = GetActiveWindow();
            }
            catch
            {
                _hwnd = 0;
            }
        }
    }

    private void OnGlfwCursorPos(GlfwWindow window, double2 pos)
    {
        float2 p = new((float)pos.X, (float)pos.Y);
        if (_coalescedCursorMoves.Count > 0)
        {
            var prev = _coalescedCursorMoves[^1].Pos;
            if (float2.DistanceSquared(prev, p) < 0.04f)
                return;
        }

        if (_coalescedCursorMoves.Count >= MaxCoalescedEvents)
        {
            _coalescedCursorMoves.RemoveAt(0);
        }

        double ts;
        try
        {
            ts = Glfw.Time;
        }
        catch
        {
            ts = Environment.TickCount64 * 0.001;
        }

        _coalescedCursorMoves.Add((p, ts));
    }

    public void ClearCoalescedEvents()
    {
        _coalescedCursorMoves.Clear();
    }

    public void DrainStrokeEvents(
        MuteTabletInputApi api,
        bool isMouseDown,
        float2 currentMousePos,
        double currentTimeSeconds,
        List<MuteStrokeInputEvent> outEvents)
    {
        outEvents.Clear();

        if (!isMouseDown)
        {
            _coalescedCursorMoves.Clear();
            return;
        }

        if (SimulatedPressureForTesting.HasValue)
        {
            float simP = Math.Clamp(SimulatedPressureForTesting.Value, 0.01f, 1.0f);
            AppendCursorMovesWithPressure(outEvents, currentMousePos, currentTimeSeconds, simP, isPenActive: true, isEraserInverted: false);
            return;
        }

        if (!_hasWindow || !OperatingSystem.IsWindows())
        {
            AppendCursorMovesWithPressure(outEvents, currentMousePos, currentTimeSeconds, 1.0f, isPenActive: false, isEraserInverted: false);
            return;
        }

        if (_hwnd == 0)
        {
            try
            {
                _hwnd = GetActiveWindow();
            }
            catch
            {
                _hwnd = 0;
            }
        }

        if (api == MuteTabletInputApi.WindowsInk)
        {
            if (TryDrainWindowsInkHistory(currentMousePos, currentTimeSeconds, outEvents))
            {
                _coalescedCursorMoves.Clear();
                return;
            }
        }
        else if (api == MuteTabletInputApi.WinTab)
        {
            if (TryDrainWinTabPackets(currentMousePos, currentTimeSeconds, outEvents))
            {
                return;
            }
        }

        var fallback = SampleCurrentStroke(api, isMouseDown: true);
        AppendCursorMovesWithPressure(
            outEvents,
            currentMousePos,
            currentTimeSeconds,
            fallback.Pressure,
            fallback.IsPenActive,
            fallback.IsEraserInverted);
    }

    private void AppendCursorMovesWithPressure(
        List<MuteStrokeInputEvent> outEvents,
        float2 currentMousePos,
        double currentTimeSeconds,
        float pressure,
        bool isPenActive,
        bool isEraserInverted)
    {
        for (int i = 0; i < _coalescedCursorMoves.Count; i++)
        {
            var (pos, ts) = _coalescedCursorMoves[i];
            outEvents.Add(new MuteStrokeInputEvent(pos, pressure, isPenActive, isEraserInverted, ts));
        }
        _coalescedCursorMoves.Clear();

        if (outEvents.Count == 0 || float2.DistanceSquared(outEvents[^1].ScreenPos, currentMousePos) > 0.01f)
        {
            outEvents.Add(new MuteStrokeInputEvent(currentMousePos, pressure, isPenActive, isEraserInverted, currentTimeSeconds));
        }
    }

    public MuteTabletSample SampleCurrentStroke(MuteTabletInputApi api, bool isMouseDown)
    {
        if (SimulatedPressureForTesting.HasValue)
        {
            return new MuteTabletSample(
                Math.Clamp(SimulatedPressureForTesting.Value, 0.01f, 1.0f),
                IsPenActive: true,
                IsEraserInverted: false);
        }

        if (!_hasWindow || !isMouseDown || !OperatingSystem.IsWindows())
        {
            return new MuteTabletSample(1.0f, IsPenActive: false, IsEraserInverted: false);
        }

        if (_hwnd == 0)
        {
            try
            {
                _hwnd = GetActiveWindow();
            }
            catch
            {
                _hwnd = 0;
            }
        }

        if (api == MuteTabletInputApi.WindowsInk)
        {
            if (TrySampleWindowsInk(out var inkSample, out _))
                return inkSample;
        }
        else if (api == MuteTabletInputApi.WinTab)
        {
            if (TrySampleWinTab(out var wtSample))
                return wtSample;
        }

        return new MuteTabletSample(1.0f, IsPenActive: false, IsEraserInverted: false);
    }

    // =========================================================================
    // 1. Windows 8+ Pointer Input (Windows Ink) via user32.dll
    // =========================================================================

    [DllImport("user32.dll")]
    private static extern nint GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern nint GetMessageExtraInfo();

    [DllImport("user32.dll")]
    private static extern bool GetPointerType(uint pointerId, out uint pointerType);

    [DllImport("user32.dll")]
    private static extern bool GetPointerPenInfo(uint pointerId, out POINTER_PEN_INFO penInfo);

    [DllImport("user32.dll")]
    private static extern bool GetPointerPenInfoHistory(uint pointerId, ref uint entriesCount, POINTER_PEN_INFO* penInfo);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint hWnd, ref POINT lpPoint);

    private const uint PT_PEN = 3;
    private const uint PEN_FLAG_INVERTED = 0x00000002;
    private const uint PEN_FLAG_ERASER = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public uint pointerType;
        public uint pointerId;
        public uint frameId;
        public uint pointerFlags;
        public nint sourceDevice;
        public nint hwndTarget;
        public POINT ptPixelLocation;
        public POINT ptHimetricLocation;
        public POINT ptPixelLocationRaw;
        public POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_PEN_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint penFlags;
        public uint penMask;
        public uint pressure; // 0..1024
        public uint rotation;
        public int tiltX;
        public int tiltY;
    }

    private bool TrySampleWindowsInk(out MuteTabletSample sample, out uint resolvedPointerId)
    {
        sample = new MuteTabletSample(1.0f, false, false);
        resolvedPointerId = 0;
        try
        {
            // 1. Fast check: current Win32 mouse message extra info carries pointer ID in lower 16 bits
            nint extra = GetMessageExtraInfo();
            uint candidateId = (uint)(extra.ToInt64() & 0xFFFF);
            if (candidateId != 0 && TryReadPenPointerId(candidateId, out sample))
            {
                _cachedPenPointerId = candidateId;
                resolvedPointerId = candidateId;
                return true;
            }

            // 2. Fast check: reuse previously discovered active pen pointer ID (1 syscall instead of 32!)
            if (_cachedPenPointerId != 0)
            {
                if (TryReadPenPointerId(_cachedPenPointerId, out sample))
                {
                    resolvedPointerId = _cachedPenPointerId;
                    return true;
                }
                _cachedPenPointerId = 0;
            }

            // 3. Throttle full 1..32 pointer scan to once every 250ms when drawing with a normal mouse
            long nowMs = Environment.TickCount64;
            if (nowMs - _lastFullPenScanTickMs < 250)
                return false;
            _lastFullPenScanTickMs = nowMs;

            ulong bestPerfCount = 0;
            uint bestFrameId = 0;
            uint bestPid = 0;
            bool foundAny = false;
            MuteTabletSample bestSample = default;

            for (uint pid = 1; pid <= 32; pid++)
            {
                if (TryReadPenPointerIdWithTimestamp(pid, out var candidateSample, out ulong perfCount, out uint frameId))
                {
                    if (!foundAny || perfCount > bestPerfCount || (perfCount == bestPerfCount && frameId >= bestFrameId))
                    {
                        foundAny = true;
                        bestPerfCount = perfCount;
                        bestFrameId = frameId;
                        bestPid = pid;
                        bestSample = candidateSample;
                    }
                }
            }

            if (foundAny)
            {
                _cachedPenPointerId = bestPid;
                resolvedPointerId = bestPid;
                sample = bestSample;
                return true;
            }
        }
        catch
        {
            // Ignore on unsupported Windows editions
        }
        return false;
    }

    private bool TryDrainWindowsInkHistory(
        float2 currentMousePos,
        double currentTimeSeconds,
        List<MuteStrokeInputEvent> outEvents)
    {
        if (!TrySampleWindowsInk(out var latestSample, out uint pointerId) || pointerId == 0)
            return false;

        try
        {
            uint count = 64;
            POINTER_PEN_INFO* history = stackalloc POINTER_PEN_INFO[64];
            if (GetPointerPenInfoHistory(pointerId, ref count, history) && count > 1 && _hwnd != 0)
            {
                int validCount = (int)Math.Min(count, 64u);
                // GetPointerPenInfoHistory returns newest-first (index 0 = newest, index validCount-1 = oldest)
                double dtStep = 0.016 / validCount;
                for (int i = validCount - 1; i >= 0; i--)
                {
                    ref var item = ref history[i];
                    if (item.pressure == 0)
                        continue;

                    POINT pt = item.pointerInfo.ptPixelLocation;
                    if (!ScreenToClient(_hwnd, ref pt))
                        continue;

                    float p = Math.Clamp(item.pressure / 1024.0f, 0.01f, 1.0f);
                    bool inv = (item.penFlags & (PEN_FLAG_INVERTED | PEN_FLAG_ERASER)) != 0;
                    double ts = currentTimeSeconds - i * dtStep;
                    outEvents.Add(new MuteStrokeInputEvent(new float2(pt.X, pt.Y), p, true, inv, ts));
                }

                if (outEvents.Count > 0)
                    return true;
            }
        }
        catch
        {
            // Fallback to GLFW cursor moves + latestSample below
        }

        AppendCursorMovesWithPressure(
            outEvents,
            currentMousePos,
            currentTimeSeconds,
            latestSample.Pressure,
            latestSample.IsPenActive,
            latestSample.IsEraserInverted);
        return true;
    }

    private static bool TryReadPenPointerId(uint pointerId, out MuteTabletSample sample) =>
        TryReadPenPointerIdWithTimestamp(pointerId, out sample, out _, out _);

    private static bool TryReadPenPointerIdWithTimestamp(
        uint pointerId,
        out MuteTabletSample sample,
        out ulong performanceCount,
        out uint frameId)
    {
        sample = default;
        performanceCount = 0;
        frameId = 0;

        if (!GetPointerType(pointerId, out uint pType) || pType != PT_PEN)
            return false;

        if (!GetPointerPenInfo(pointerId, out var penInfo))
            return false;

        if (penInfo.pressure == 0)
            return false;

        performanceCount = penInfo.pointerInfo.PerformanceCount;
        frameId = penInfo.pointerInfo.frameId;
        float normPressure = Math.Clamp(penInfo.pressure / 1024.0f, 0.01f, 1.0f);
        bool inverted = (penInfo.penFlags & (PEN_FLAG_INVERTED | PEN_FLAG_ERASER)) != 0;
        sample = new MuteTabletSample(normPressure, IsPenActive: true, IsEraserInverted: inverted);
        return true;
    }

    // =========================================================================
    // 2. WinTab (wintab32.dll) Dynamic P/Invoke
    // =========================================================================

    private const uint WTI_DEFCONTEXT = 3;
    private const uint WTI_DEVICES = 100;
    private const uint DVC_NPRESSURE = 15;
    private const uint CXO_SYSTEM = 0x0001;
    private const uint CXO_MESSAGES = 0x0004;
    private const uint PK_CURSOR = 0x0020;
    private const uint PK_BUTTONS = 0x0040;
    private const uint PK_NORMAL_PRESSURE = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct AXIS
    {
        public int axMin;
        public int axMax;
        public uint axUnits;
        public int axResolution;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOGCONTEXTW
    {
        public fixed char lcName[40];
        public uint lcOptions;
        public uint lcStatus;
        public uint lcLocks;
        public uint lcMsgBase;
        public uint lcDevice;
        public uint lcPktRate;
        public uint lcPktData;
        public uint lcPktMode;
        public uint lcMoveMask;
        public int lcBtnDnMask;
        public int lcBtnUpMask;
        public int lcInOrgX;
        public int lcInOrgY;
        public int lcInOrgZ;
        public int lcInExtX;
        public int lcInExtY;
        public int lcInExtZ;
        public int lcOutOrgX;
        public int lcOutOrgY;
        public int lcOutOrgZ;
        public int lcOutExtX;
        public int lcOutExtY;
        public int lcOutExtZ;
        public uint lcSensX;
        public uint lcSensY;
        public uint lcSensZ;
        public int lcSysMode;
        public int lcSysOrgX;
        public int lcSysOrgY;
        public int lcSysExtX;
        public int lcSysExtY;
        public uint lcSysSensX;
        public uint lcSysSensY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTPACKET
    {
        public uint pkCursor;
        public uint pkButtons;
        public uint pkNormalPressure;
    }

    private delegate* unmanaged[Stdcall]<uint, uint, void*, uint> _wtInfoW;
    private delegate* unmanaged[Stdcall]<nint, LOGCONTEXTW*, int, nint> _wtOpenW;
    private delegate* unmanaged[Stdcall]<nint, int> _wtClose;
    private delegate* unmanaged[Stdcall]<nint, int, void*, int> _wtPacketsGet;

    private bool EnsureWinTabContext()
    {
        if (_hCtx != 0)
            return true;

        if (!_winTabProbed)
        {
            _winTabProbed = true;
            try
            {
                if (NativeLibrary.TryLoad("wintab32.dll", out _winTabLib))
                {
                    _wtInfoW = (delegate* unmanaged[Stdcall]<uint, uint, void*, uint>)NativeLibrary.GetExport(_winTabLib, "WTInfoW");
                    _wtOpenW = (delegate* unmanaged[Stdcall]<nint, LOGCONTEXTW*, int, nint>)NativeLibrary.GetExport(_winTabLib, "WTOpenW");
                    _wtClose = (delegate* unmanaged[Stdcall]<nint, int>)NativeLibrary.GetExport(_winTabLib, "WTClose");
                    _wtPacketsGet = (delegate* unmanaged[Stdcall]<nint, int, void*, int>)NativeLibrary.GetExport(_winTabLib, "WTPacketsGet");
                }
            }
            catch
            {
                if (_winTabLib != 0)
                {
                    NativeLibrary.Free(_winTabLib);
                    _winTabLib = 0;
                }
            }
        }

        if (_winTabLib == 0 || _hwnd == 0)
            return false;

        try
        {
            AXIS pressureAxis = default;
            if (_wtInfoW(WTI_DEVICES, DVC_NPRESSURE, &pressureAxis) != 0 && pressureAxis.axMax > pressureAxis.axMin)
            {
                _winTabMaxPressure = pressureAxis.axMax - pressureAxis.axMin;
            }

            LOGCONTEXTW lc = default;
            if (_wtInfoW(WTI_DEFCONTEXT, 0, &lc) == 0)
                return false;

            lc.lcOptions |= CXO_SYSTEM | CXO_MESSAGES;
            lc.lcPktData = PK_CURSOR | PK_BUTTONS | PK_NORMAL_PRESSURE;
            lc.lcPktMode = 0;
            lc.lcMoveMask = lc.lcPktData;

            _hCtx = _wtOpenW(_hwnd, &lc, 1);
            return _hCtx != 0;
        }
        catch
        {
            return false;
        }
    }

    private bool TryDrainWinTabPackets(
        float2 currentMousePos,
        double currentTimeSeconds,
        List<MuteStrokeInputEvent> outEvents)
    {
        if (!EnsureWinTabContext())
            return false;

        try
        {
            WTPACKET* packets = stackalloc WTPACKET[128];
            int count = _wtPacketsGet(_hCtx, 128, packets);
            if (count > 0)
            {
                var latest = packets[count - 1];
                _lastWinTabPressure = Math.Clamp((float)latest.pkNormalPressure / Math.Max(1, _winTabMaxPressure), 0.01f, 1.0f);
                _lastWinTabEraser = (latest.pkCursor == 2);

                if (_coalescedCursorMoves.Count > 0)
                {
                    int moves = _coalescedCursorMoves.Count;
                    for (int i = 0; i < moves; i++)
                    {
                        var (pos, ts) = _coalescedCursorMoves[i];
                        int pktIdx = Math.Clamp((i * count) / moves, 0, count - 1);
                        float p = Math.Clamp((float)packets[pktIdx].pkNormalPressure / Math.Max(1, _winTabMaxPressure), 0.01f, 1.0f);
                        bool er = (packets[pktIdx].pkCursor == 2);
                        outEvents.Add(new MuteStrokeInputEvent(pos, p, true, er, ts));
                    }
                    _coalescedCursorMoves.Clear();
                    if (float2.DistanceSquared(outEvents[^1].ScreenPos, currentMousePos) > 0.01f)
                    {
                        outEvents.Add(new MuteStrokeInputEvent(currentMousePos, _lastWinTabPressure, true, _lastWinTabEraser, currentTimeSeconds));
                    }
                    return true;
                }
            }

            AppendCursorMovesWithPressure(outEvents, currentMousePos, currentTimeSeconds, _lastWinTabPressure, true, _lastWinTabEraser);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TrySampleWinTab(out MuteTabletSample sample)
    {
        sample = new MuteTabletSample(1.0f, false, false);
        if (!EnsureWinTabContext())
            return false;

        try
        {
            WTPACKET* packets = stackalloc WTPACKET[128];
            int count = _wtPacketsGet(_hCtx, 128, packets);
            if (count > 0)
            {
                var latest = packets[count - 1];
                _lastWinTabPressure = Math.Clamp((float)latest.pkNormalPressure / Math.Max(1, _winTabMaxPressure), 0.01f, 1.0f);
                _lastWinTabEraser = (latest.pkCursor == 2);
            }

            sample = new MuteTabletSample(_lastWinTabPressure, IsPenActive: true, IsEraserInverted: _lastWinTabEraser);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_window != null)
        {
            _window.OnCursorPos -= OnGlfwCursorPos;
        }
        _coalescedCursorMoves.Clear();
        if (_hCtx != 0 && _wtClose != null)
        {
            try
            {
                _wtClose(_hCtx);
            }
            catch
            {
                // Ignore shutdown errors
            }
            _hCtx = 0;
        }

        if (_winTabLib != 0)
        {
            try
            {
                NativeLibrary.Free(_winTabLib);
            }
            catch
            {
                // Ignore
            }
            _winTabLib = 0;
        }
    }
}
