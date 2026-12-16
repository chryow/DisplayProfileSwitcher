using System.Runtime.InteropServices;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Queries and sets hardware monitor brightness over DDC/CI using dxva2.dll.
/// Always releases PHYSICAL_MONITOR handles and fails gracefully when DDC/CI is unsupported or disabled.
/// </summary>
public sealed class BrightnessService
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    public readonly record struct BrightnessInfo(
        int BrightnessPercent,
        uint RawValue,
        uint MinValue,
        uint MaxValue);

    /// <summary>
    /// Reads current DDC/CI brightness for the specified display (or primary display when targetMonitor is null/empty).
    /// Returns null if the display is disconnected, is an internal laptop panel without DDC/CI, or has DDC/CI disabled.
    /// </summary>
    public BrightnessInfo? GetBrightness(string? targetMonitor)
    {
        IntPtr hMonitor = FindMonitorHandle(targetMonitor);
        if (hMonitor == IntPtr.Zero)
        {
            return null;
        }

        return WithPhysicalMonitors(hMonitor, physicalMonitors =>
        {
            foreach (PHYSICAL_MONITOR pm in physicalMonitors)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero)
                {
                    continue;
                }

                if (GetMonitorBrightness(
                        pm.hPhysicalMonitor,
                        out uint min,
                        out uint current,
                        out uint max) &&
                    max > min)
                {
                    uint clampedRaw = Math.Clamp(current, min, max);
                    int percent = (int)Math.Round((clampedRaw - min) * 100.0 / (max - min));
                    return new BrightnessInfo(Math.Clamp(percent, 0, 100), clampedRaw, min, max);
                }
            }

            return (BrightnessInfo?)null;
        });
    }

    /// <summary>
    /// Applies a 0-100 brightness percentage via DDC/CI to the specified display (or primary display when null/empty).
    /// </summary>
    public bool SetBrightness(string? targetMonitor, int brightnessPercent)
    {
        int clampedPercent = Math.Clamp(brightnessPercent, 0, 100);
        IntPtr hMonitor = FindMonitorHandle(targetMonitor);
        if (hMonitor == IntPtr.Zero)
        {
            return false;
        }

        return WithPhysicalMonitors(hMonitor, physicalMonitors =>
        {
            bool anySucceeded = false;

            foreach (PHYSICAL_MONITOR pm in physicalMonitors)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero)
                {
                    continue;
                }

                uint targetRaw = (uint)clampedPercent;

                if (GetMonitorBrightness(
                        pm.hPhysicalMonitor,
                        out uint min,
                        out uint current,
                        out uint max) &&
                    max > min)
                {
                    targetRaw = min + (uint)Math.Round((max - min) * (clampedPercent / 100.0));
                    targetRaw = Math.Clamp(targetRaw, min, max);

                    if (current == targetRaw)
                    {
                        anySucceeded = true;
                        continue;
                    }
                }

                if (SetMonitorBrightness(pm.hPhysicalMonitor, targetRaw))
                {
                    anySucceeded = true;
                }
            }

            return anySucceeded;
        });
    }

    /// <summary>
    /// Restores an exact raw DDC/CI brightness value captured in a BaselineSnapshot, falling back to percentage mapping.
    /// </summary>
    public bool RestoreBaselineBrightness(string? targetMonitor, uint? rawValue, int? fallbackPercent)
    {
        if (!rawValue.HasValue && !fallbackPercent.HasValue)
        {
            return false;
        }

        if (!rawValue.HasValue)
        {
            return SetBrightness(targetMonitor, fallbackPercent!.Value);
        }

        IntPtr hMonitor = FindMonitorHandle(targetMonitor);
        if (hMonitor == IntPtr.Zero)
        {
            return false;
        }

        return WithPhysicalMonitors(hMonitor, physicalMonitors =>
        {
            bool anySucceeded = false;

            foreach (PHYSICAL_MONITOR pm in physicalMonitors)
            {
                if (pm.hPhysicalMonitor == IntPtr.Zero)
                {
                    continue;
                }

                uint desiredRaw = rawValue.Value;
                if (GetMonitorBrightness(
                        pm.hPhysicalMonitor,
                        out uint min,
                        out uint current,
                        out uint max) &&
                    max > min)
                {
                    desiredRaw = Math.Clamp(desiredRaw, min, max);
                    if (current == desiredRaw)
                    {
                        anySucceeded = true;
                        continue;
                    }
                }

                if (SetMonitorBrightness(pm.hPhysicalMonitor, desiredRaw))
                {
                    anySucceeded = true;
                }
            }

            return anySucceeded;
        });
    }

    private static T WithPhysicalMonitors<T>(IntPtr hMonitor, Func<PHYSICAL_MONITOR[], T> action)
    {
        try
        {
            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
            {
                return default!;
            }

            var physicalMonitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physicalMonitors))
            {
                return default!;
            }

            try
            {
                return action(physicalMonitors);
            }
            finally
            {
                _ = DestroyPhysicalMonitors(count, physicalMonitors);
            }
        }
        catch
        {
            return default!;
        }
    }

    private static IntPtr FindMonitorHandle(string? targetMonitor)
    {
        IntPtr matchedHandle = IntPtr.Zero;
        IntPtr primaryHandle = IntPtr.Zero;
        IntPtr firstHandle = IntPtr.Zero;
        string? requested = string.IsNullOrWhiteSpace(targetMonitor) ? null : targetMonitor.Trim();

        bool Callback(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData)
        {
            if (firstHandle == IntPtr.Zero)
            {
                firstHandle = hMonitor;
            }

            var info = new MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<MONITORINFOEX>(),
                szDevice = string.Empty
            };

            if (!GetMonitorInfo(hMonitor, ref info))
            {
                return true;
            }

            if ((info.dwFlags & MONITORINFOF_PRIMARY) != 0)
            {
                primaryHandle = hMonitor;
            }

            if (requested is not null)
            {
                string device = info.szDevice?.Trim() ?? string.Empty;
                string shortTag = device.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase)
                    ? device[4..]
                    : device;

                if (string.Equals(device, requested, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(shortTag, requested, StringComparison.OrdinalIgnoreCase))
                {
                    matchedHandle = hMonitor;
                    return false; // Stop enumeration early on exact match
                }
            }

            return true;
        }

        try
        {
            MonitorEnumProc proc = Callback;
            _ = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
        }
        catch
        {
            return IntPtr.Zero;
        }

        if (requested is not null)
        {
            // Strictly return matchedHandle (or Zero if disconnected) so we never dim the wrong monitor.
            return matchedHandle;
        }

        return primaryHandle != IntPtr.Zero ? primaryHandle : firstHandle;
    }

    #region Win32 P/Invoke (dxva2.dll & user32.dll)

    private delegate bool MonitorEnumProc(
        IntPtr hMonitor,
        IntPtr hdcMonitor,
        ref RECT lprcMonitor,
        IntPtr dwData);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfnEnum,
        IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(
        IntPtr hMonitor,
        ref MONITORINFOEX lpmi);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetMonitorBrightness(
        IntPtr hMonitor,
        out uint pdwMinimumBrightness,
        out uint pdwCurrentBrightness,
        out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetMonitorBrightness(
        IntPtr hMonitor,
        uint dwNewBrightness);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(
        uint dwPhysicalMonitorArraySize,
        [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    #endregion
}
