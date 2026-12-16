namespace DisplayProfileSwitcher.Models;

/// <summary>
/// Represents an active Windows display and its dynamically queried refresh rate capabilities.
/// </summary>
public sealed class MonitorInfo
{
    /// <summary>
    /// Win32 GDI display identifier (e.g., "\\.\DISPLAY1").
    /// </summary>
    public required string DeviceName { get; init; }

    /// <summary>
    /// Monitor model or friendly name resolved via DisplayConfig / EnumDisplayDevices.
    /// </summary>
    public required string FriendlyName { get; init; }

    /// <summary>
    /// GPU adapter description string.
    /// </summary>
    public string AdapterName { get; init; } = string.Empty;

    public bool IsPrimary { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>
    /// Exact raw dmDisplayFrequency reported by Windows for the current display mode.
    /// </summary>
    public int CurrentRefreshRateHz { get; init; }

    /// <summary>
    /// Canonical user-facing refresh rate (e.g., mapping standalone 59 Hz fractional mode to 60 Hz when appropriate).
    /// </summary>
    public int DisplayCurrentRefreshRateHz { get; init; }

    /// <summary>
    /// Exact raw dmDisplayFrequency values supported at the current resolution and bit depth.
    /// </summary>
    public IReadOnlyList<int> RawSupportedRefreshRates { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Clean, deduplicated refresh rates sorted ascending for UI presentation.
    /// </summary>
    public IReadOnlyList<int> SupportedRefreshRates { get; init; } = Array.Empty<int>();

    public string ShortDeviceTag
    {
        get
        {
            const string prefix = @"\\.\";
            return DeviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? DeviceName[prefix.Length..]
                : DeviceName;
        }
    }

    public string DisplayLabel
    {
        get
        {
            string primaryTag = IsPrimary ? " · Primary" : string.Empty;
            string resTag = Width > 0 && Height > 0 ? $" ({Width}×{Height})" : string.Empty;
            return $"{FriendlyName} [{ShortDeviceTag}]{resTag}{primaryTag}";
        }
    }

    public override string ToString() => DisplayLabel;
}
