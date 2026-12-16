using System.Runtime.InteropServices;
using DisplayProfileSwitcher.Models;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Queries connected displays and switches refresh rates dynamically via user32.dll
/// without altering screen resolution, multi-monitor positioning, or DPI scaling.
/// </summary>
public sealed class DisplayService
{
    private const int ENUM_CURRENT_SETTINGS = -1;

    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;
    private const uint DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;

    private const uint DM_DISPLAYFREQUENCY = 0x00400000;
    private const uint DM_INTERLACED = 0x00000002;

    private const uint CDS_UPDATEREGISTRY = 0x00000001;
    private const uint CDS_TEST = 0x00000002;
    private const int DISP_CHANGE_SUCCESSFUL = 0;

    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    private static readonly HashSet<int> KnownCanonicalRefreshRates =
    [
        30, 50, 60, 72, 75, 90, 100, 120, 144, 165, 170, 175, 180, 200, 240, 280, 300, 360, 480, 500, 540
    ];

    /// <summary>
    /// Enumerates all active desktop monitors and their supported refresh rates at their current resolution.
    /// </summary>
    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        Dictionary<string, string> edidNames = TryQueryEdidFriendlyNames();
        var monitors = new List<MonitorInfo>();

        for (uint adapterIdx = 0; adapterIdx < 64; adapterIdx++)
        {
            var adapter = CreateDisplayDevice();
            if (!EnumDisplayDevices(null, adapterIdx, ref adapter, 0))
            {
                break;
            }

            if ((adapter.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0)
            {
                continue;
            }

            string deviceName = adapter.DeviceName?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(deviceName))
            {
                continue;
            }

            var currentMode = CreateDevMode();
            if (!EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref currentMode))
            {
                continue;
            }

            string friendlyName = ResolveFriendlyMonitorName(deviceName, adapter.DeviceString, edidNames);
            bool isPrimary = (adapter.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
            int currentWidth = (int)currentMode.dmPelsWidth;
            int currentHeight = (int)currentMode.dmPelsHeight;
            uint currentBpp = currentMode.dmBitsPerPel;
            int currentHz = (int)currentMode.dmDisplayFrequency;

            List<int> rawRates = QueryRawRefreshRates(deviceName, currentWidth, currentHeight, currentBpp, currentHz);
            List<int> uiRates = BuildCanonicalRefreshRateList(rawRates);
            int displayCurrentHz = CanonicalizeRate(currentHz, rawRates);

            monitors.Add(new MonitorInfo
            {
                DeviceName = deviceName,
                FriendlyName = friendlyName,
                AdapterName = adapter.DeviceString?.Trim() ?? string.Empty,
                IsPrimary = isPrimary,
                Width = currentWidth,
                Height = currentHeight,
                CurrentRefreshRateHz = currentHz,
                DisplayCurrentRefreshRateHz = displayCurrentHz,
                RawSupportedRefreshRates = rawRates,
                SupportedRefreshRates = uiRates
            });
        }

        return monitors
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Resolves a target monitor identifier (null/empty = primary monitor) to an active MonitorInfo,
    /// returning null if the requested monitor is currently disconnected.
    /// </summary>
    public MonitorInfo? ResolveTargetMonitor(string? targetMonitor)
    {
        IReadOnlyList<MonitorInfo> monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(targetMonitor))
        {
            return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        }

        string requested = targetMonitor.Trim();
        return monitors.FirstOrDefault(m =>
            string.Equals(m.DeviceName, requested, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.ShortDeviceTag, requested, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Reads the exact live raw dmDisplayFrequency of a specific display.
    /// </summary>
    public int? GetCurrentRefreshRate(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        var currentMode = CreateDevMode();
        if (!EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref currentMode))
        {
            return null;
        }

        int hz = (int)currentMode.dmDisplayFrequency;
        return hz > 1 ? hz : null;
    }

    /// <summary>
    /// Updates only dmDisplayFrequency on the target monitor while keeping resolution, bit depth,
    /// orientation, and scaling intact. Gracefully resolves fractional refresh rates (e.g. 59 Hz vs 60 Hz).
    /// </summary>
    public bool SetRefreshRate(string? targetMonitor, int requestedHz, out string? resolvedDeviceName)
    {
        resolvedDeviceName = null;
        if (requestedHz <= 1)
        {
            return false;
        }

        MonitorInfo? monitor = ResolveTargetMonitor(targetMonitor);
        if (monitor is null)
        {
            return false;
        }

        resolvedDeviceName = monitor.DeviceName;

        var baseMode = CreateDevMode();
        if (!EnumDisplaySettings(monitor.DeviceName, ENUM_CURRENT_SETTINGS, ref baseMode))
        {
            return false;
        }

        List<int> candidates = BuildCandidateFrequencies(requestedHz, monitor.RawSupportedRefreshRates);

        foreach (int candidateHz in candidates)
        {
            if ((int)baseMode.dmDisplayFrequency == candidateHz)
            {
                // Already operating at this exact hardware refresh rate; avoid unnecessary screen blanking.
                return true;
            }

            DEVMODE testMode = baseMode;
            testMode.dmDisplayFrequency = (uint)candidateHz;
            testMode.dmFields |= DM_DISPLAYFREQUENCY;

            int testResult = ChangeDisplaySettingsEx(
                monitor.DeviceName,
                ref testMode,
                IntPtr.Zero,
                CDS_TEST,
                IntPtr.Zero);

            if (testResult != DISP_CHANGE_SUCCESSFUL)
            {
                continue;
            }

            DEVMODE applyMode = testMode;
            int applyResult = ChangeDisplaySettingsEx(
                monitor.DeviceName,
                ref applyMode,
                IntPtr.Zero,
                CDS_UPDATEREGISTRY,
                IntPtr.Zero);

            if (applyResult == DISP_CHANGE_SUCCESSFUL)
            {
                return true;
            }

            // Fallback to dynamic runtime switch if registry update was declined by driver
            DEVMODE dynamicMode = testMode;
            applyResult = ChangeDisplaySettingsEx(
                monitor.DeviceName,
                ref dynamicMode,
                IntPtr.Zero,
                0,
                IntPtr.Zero);

            if (applyResult == DISP_CHANGE_SUCCESSFUL)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds an ordered list of hardware frequencies to attempt for a requested Hz value,
    /// handling NTSC fractional rates (e.g., 59 Hz vs 60 Hz, 119 Hz vs 120 Hz, 239 Hz vs 240 Hz).
    /// </summary>
    public static List<int> BuildCandidateFrequencies(int requestedHz, IReadOnlyCollection<int> rawSupportedRates)
    {
        var candidates = new List<int>(3);

        void AddCandidate(int hz)
        {
            if (hz > 1 && !candidates.Contains(hz))
            {
                candidates.Add(hz);
            }
        }

        bool hasExact = rawSupportedRates.Contains(requestedHz);
        bool hasMinusOne = rawSupportedRates.Contains(requestedHz - 1);
        bool hasPlusOne = rawSupportedRates.Contains(requestedHz + 1);

        if (hasExact)
        {
            AddCandidate(requestedHz);
        }

        if (hasMinusOne)
        {
            AddCandidate(requestedHz - 1);
        }

        if (hasPlusOne)
        {
            AddCandidate(requestedHz + 1);
        }

        // Always keep fallbacks even if driver mode table was incomplete
        AddCandidate(requestedHz);
        AddCandidate(requestedHz - 1);
        AddCandidate(requestedHz + 1);

        return candidates;
    }

    /// <summary>
    /// Deduplicates raw refresh rates by folding fractional N-1 counterparts (e.g., 59 into 60, 239 into 240)
    /// into clean user-facing refresh rates sorted ascending.
    /// </summary>
    public static List<int> BuildCanonicalRefreshRateList(IReadOnlyCollection<int> rawRates)
    {
        if (rawRates.Count == 0)
        {
            return new List<int>();
        }

        var rawSet = new HashSet<int>(rawRates);
        var canonicalSet = new HashSet<int>();

        foreach (int hz in rawRates)
        {
            if (hz <= 1)
            {
                continue;
            }

            canonicalSet.Add(CanonicalizeRate(hz, rawSet));
        }

        List<int> sorted = canonicalSet.ToList();
        sorted.Sort();
        return sorted;
    }

    public static int CanonicalizeRate(int hz, IReadOnlyCollection<int> rawRates)
    {
        if (rawRates.Contains(hz + 1))
        {
            return hz + 1;
        }

        if (!rawRates.Contains(hz) && rawRates.Contains(hz - 1))
        {
            return hz;
        }

        if (KnownCanonicalRefreshRates.Contains(hz + 1))
        {
            return hz + 1;
        }

        return hz;
    }

    private static List<int> QueryRawRefreshRates(
        string deviceName,
        int targetWidth,
        int targetHeight,
        uint targetBpp,
        int currentHz)
    {
        var progressiveRates = new HashSet<int>();
        var allMatchingResRates = new HashSet<int>();

        for (int modeIdx = 0; modeIdx < 4096; modeIdx++)
        {
            var mode = CreateDevMode();
            if (!EnumDisplaySettings(deviceName, modeIdx, ref mode))
            {
                break;
            }

            if ((int)mode.dmPelsWidth != targetWidth || (int)mode.dmPelsHeight != targetHeight)
            {
                continue;
            }

            int hz = (int)mode.dmDisplayFrequency;
            if (hz <= 1)
            {
                continue;
            }

            if (targetBpp > 0 && mode.dmBitsPerPel != targetBpp)
            {
                continue;
            }

            allMatchingResRates.Add(hz);
            if ((mode.dmDisplayFlags & DM_INTERLACED) == 0)
            {
                progressiveRates.Add(hz);
            }
        }

        HashSet<int> chosen = progressiveRates.Count > 0 ? progressiveRates : allMatchingResRates;
        if (currentHz > 1)
        {
            chosen.Add(currentHz);
        }

        List<int> sorted = chosen.ToList();
        sorted.Sort();
        return sorted;
    }

    private static string ResolveFriendlyMonitorName(
        string deviceName,
        string? adapterDeviceString,
        Dictionary<string, string> edidNames)
    {
        if (edidNames.TryGetValue(deviceName, out string? edidName) &&
            !string.IsNullOrWhiteSpace(edidName))
        {
            return edidName.Trim();
        }

        var monitorDevice = CreateDisplayDevice();
        if (EnumDisplayDevices(deviceName, 0, ref monitorDevice, 0) &&
            !string.IsNullOrWhiteSpace(monitorDevice.DeviceString))
        {
            return monitorDevice.DeviceString.Trim();
        }

        if (!string.IsNullOrWhiteSpace(adapterDeviceString))
        {
            return adapterDeviceString.Trim();
        }

        return "Display";
    }

    private static Dictionary<string, string> TryQueryEdidFriendlyNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            int err = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount);
            if (err != 0 || pathCount == 0)
            {
                return map;
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];

            err = QueryDisplayConfig(
                QDC_ONLY_ACTIVE_PATHS,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                IntPtr.Zero);

            if (err != 0)
            {
                return map;
            }

            for (int i = 0; i < pathCount; i++)
            {
                DISPLAYCONFIG_PATH_INFO path = paths[i];

                var sourceName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = path.sourceInfo.adapterId,
                        id = path.sourceInfo.id
                    },
                    viewGdiDeviceName = string.Empty
                };

                if (DisplayConfigGetDeviceInfo(ref sourceName) != 0 ||
                    string.IsNullOrWhiteSpace(sourceName.viewGdiDeviceName))
                {
                    continue;
                }

                var targetName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    },
                    monitorFriendlyDeviceName = string.Empty,
                    monitorDevicePath = string.Empty
                };

                if (DisplayConfigGetDeviceInfo(ref targetName) == 0 &&
                    !string.IsNullOrWhiteSpace(targetName.monitorFriendlyDeviceName))
                {
                    map[sourceName.viewGdiDeviceName.Trim()] = targetName.monitorFriendlyDeviceName.Trim();
                }
            }
        }
        catch
        {
            // Non-critical enrichment; fallback to EnumDisplayDevices DeviceString.
        }

        return map;
    }

    private static DISPLAY_DEVICE CreateDisplayDevice()
    {
        return new DISPLAY_DEVICE
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>(),
            DeviceName = string.Empty,
            DeviceString = string.Empty,
            DeviceID = string.Empty,
            DeviceKey = string.Empty
        };
    }

    private static DEVMODE CreateDevMode()
    {
        return new DEVMODE
        {
            dmDeviceName = string.Empty,
            dmFormName = string.Empty,
            dmSize = (ushort)Marshal.SizeOf<DEVMODE>()
        };
    }

    #region Win32 P/Invoke (user32.dll)

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(
        string? lpDevice,
        uint iDevNum,
        ref DISPLAY_DEVICE lpDisplayDevice,
        uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(
        string? lpszDeviceName,
        int iModeNum,
        ref DEVMODE lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(
        string? lpszDeviceName,
        ref DEVMODE lpDevMode,
        IntPtr hwnd,
        uint dwflags,
        IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements,
        [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DisplayConfigGetDeviceInfo(
        ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        // 48-byte mode payload aligned to 8 bytes (DISPLAYCONFIG_TARGET_MODE contains UINT64 pixelRate)
        public ulong payload0;
        public ulong payload1;
        public ulong payload2;
        public ulong payload3;
        public ulong payload4;
        public ulong payload5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    #endregion
}
