using System.Runtime.InteropServices;
using DisplayProfileSwitcher.Models;

namespace DisplayProfileSwitcher.Services;

/// <summary>
/// Enumerates and switches Windows power plans via powrprof.dll without Administrator privileges.
/// </summary>
public sealed class PowerPlanService
{
    private const uint ACCESS_SCHEME = 16;
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_MORE_DATA = 234;
    private const uint ERROR_NO_MORE_ITEMS = 259;

    /// <summary>
    /// Queries all installed Windows power schemes and marks the currently active scheme.
    /// </summary>
    public IReadOnlyList<PowerPlanInfo> GetPowerPlans()
    {
        Guid? activeGuid = GetActivePowerPlanGuid();
        var plans = new List<PowerPlanInfo>();
        var seen = new HashSet<Guid>();

        for (uint index = 0; index < 256; index++)
        {
            uint bufferSize = (uint)Marshal.SizeOf<Guid>();
            Guid schemeGuid = Guid.Empty;

            uint result = PowerEnumerate(
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                ACCESS_SCHEME,
                index,
                ref schemeGuid,
                ref bufferSize);

            if (result == ERROR_NO_MORE_ITEMS)
            {
                break;
            }

            if (result != ERROR_SUCCESS || schemeGuid == Guid.Empty || !seen.Add(schemeGuid))
            {
                continue;
            }

            string friendlyName = ReadFriendlyName(schemeGuid) ?? schemeGuid.ToString("D");

            plans.Add(new PowerPlanInfo
            {
                SchemeGuid = schemeGuid,
                FriendlyName = friendlyName,
                IsActive = activeGuid.HasValue && activeGuid.Value == schemeGuid
            });
        }

        return plans
            .OrderByDescending(p => p.IsActive)
            .ThenBy(p => p.FriendlyName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Reads the currently active Windows power scheme GUID and frees the unmanaged LocalAlloc pointer.
    /// </summary>
    public Guid? GetActivePowerPlanGuid()
    {
        IntPtr activeGuidPtr = IntPtr.Zero;
        try
        {
            uint result = PowerGetActiveScheme(IntPtr.Zero, out activeGuidPtr);
            if (result != ERROR_SUCCESS || activeGuidPtr == IntPtr.Zero)
            {
                return null;
            }

            return Marshal.PtrToStructure<Guid>(activeGuidPtr);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (activeGuidPtr != IntPtr.Zero)
            {
                LocalFree(activeGuidPtr);
            }
        }
    }

    /// <summary>
    /// Switches the active Windows power scheme to the specified GUID.
    /// </summary>
    public bool SetActivePowerPlan(Guid schemeGuid)
    {
        if (schemeGuid == Guid.Empty)
        {
            return false;
        }

        Guid? current = GetActivePowerPlanGuid();
        if (current.HasValue && current.Value == schemeGuid)
        {
            return true;
        }

        try
        {
            uint result = PowerSetActiveScheme(IntPtr.Zero, ref schemeGuid);
            return result == ERROR_SUCCESS;
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadFriendlyName(Guid schemeGuid)
    {
        uint bufferSize = 0;
        uint sizeResult = PowerReadFriendlyName(
            IntPtr.Zero,
            ref schemeGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            ref bufferSize);

        if ((sizeResult != ERROR_SUCCESS && sizeResult != ERROR_MORE_DATA) || bufferSize == 0)
        {
            return null;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            buffer = Marshal.AllocHGlobal((int)bufferSize);
            uint readResult = PowerReadFriendlyName(
                IntPtr.Zero,
                ref schemeGuid,
                IntPtr.Zero,
                IntPtr.Zero,
                buffer,
                ref bufferSize);

            if (readResult != ERROR_SUCCESS)
            {
                return null;
            }

            string? name = Marshal.PtrToStringUni(buffer)?.Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    #region Win32 P/Invoke (powrprof.dll & kernel32.dll)

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerEnumerate(
        IntPtr RootPowerKey,
        IntPtr SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        uint AccessFlags,
        uint Index,
        ref Guid Buffer,
        ref uint BufferSize);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerReadFriendlyName(
        IntPtr RootPowerKey,
        ref Guid SchemeGuid,
        IntPtr SubGroupOfPowerSettingsGuid,
        IntPtr PowerSettingGuid,
        IntPtr Buffer,
        ref uint BufferSize);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(
        IntPtr UserRootPowerKey,
        out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(
        IntPtr UserRootPowerKey,
        ref Guid SchemeGuid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    #endregion
}
