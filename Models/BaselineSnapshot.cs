namespace DisplayProfileSwitcher.Models;

/// <summary>
/// Captures the exact live system state immediately before any profile override is applied,
/// enabling lossless revert on process exit, application shutdown, or post-crash recovery.
/// </summary>
public sealed class BaselineSnapshot
{
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public string? ActiveProfileName { get; set; }

    public Guid? PowerPlanGuid { get; set; }

    public bool ModifiedPowerPlan { get; set; }

    public bool? AppsUseLightTheme { get; set; }

    public bool? SystemUsesLightTheme { get; set; }

    public bool ModifiedTheme { get; set; }

    public List<MonitorBaselineState> Monitors { get; set; } = new();

    public MonitorBaselineState? FindMonitor(string deviceName)
    {
        return Monitors.FirstOrDefault(m =>
            string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
    }

    public MonitorBaselineState GetOrAddMonitor(string deviceName, bool isPrimary = false)
    {
        MonitorBaselineState? existing = FindMonitor(deviceName);
        if (existing is not null)
        {
            return existing;
        }

        var created = new MonitorBaselineState
        {
            DeviceName = deviceName,
            IsPrimary = isPrimary
        };
        Monitors.Add(created);
        return created;
    }

    public bool HasAnyModifications =>
        ModifiedPowerPlan ||
        ModifiedTheme ||
        Monitors.Any(m => m.ModifiedRefreshRate || m.ModifiedBrightness);
}

/// <summary>
/// Per-display baseline state captured prior to refresh rate or DDC/CI brightness changes.
/// </summary>
public sealed class MonitorBaselineState
{
    public string DeviceName { get; set; } = string.Empty;

    public bool IsPrimary { get; set; }

    /// <summary>
    /// Exact raw dmDisplayFrequency captured from EnumDisplaySettings(ENUM_CURRENT_SETTINGS).
    /// </summary>
    public int? RefreshRateHz { get; set; }

    public bool ModifiedRefreshRate { get; set; }

    /// <summary>
    /// Normalized 0-100 brightness percentage captured before applying DDC/CI brightness.
    /// </summary>
    public int? BrightnessPercent { get; set; }

    /// <summary>
    /// Exact hardware DDC/CI raw brightness value within the monitor's [min, max] range.
    /// </summary>
    public uint? RawBrightnessValue { get; set; }

    public bool ModifiedBrightness { get; set; }
}
