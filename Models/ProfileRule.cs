using System.Text.Json.Serialization;

namespace DisplayProfileSwitcher.Models;

/// <summary>
/// Root portable configuration serialized to profiles.json next to the executable.
/// </summary>
public sealed class ProfilesDocument
{
    public bool AutoRestoreOnCrash { get; set; } = true;

    public List<ProfileRule> Profiles { get; set; } = new();
}

/// <summary>
/// Defines an application-triggered or manually-activated system/display profile.
/// Any null override property is left completely untouched when the profile is applied.
/// </summary>
public sealed class ProfileRule
{
    [JsonIgnore]
    public Guid RuntimeId { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "New Profile";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Higher numbers take precedence when multiple matched processes run simultaneously.
    /// </summary>
    public int Priority { get; set; } = 10;

    /// <summary>
    /// Executable names (with or without .exe, case-insensitive) that activate this rule.
    /// </summary>
    public string[] ProcessNames { get; set; } = Array.Empty<string>();

    /// <summary>
    /// Optional GDI display identifier (e.g., "\\.\DISPLAY1"). Null or empty targets the primary display.
    /// </summary>
    public string? TargetMonitor { get; set; }

    /// <summary>
    /// Target refresh rate in Hz, or null to leave untouched.
    /// </summary>
    public int? RefreshRateHz { get; set; }

    /// <summary>
    /// Target Windows power plan GUID, or null to leave untouched.
    /// </summary>
    public Guid? PowerPlanGuid { get; set; }

    /// <summary>
    /// True for Dark Mode, false for Light Mode, or null to leave untouched.
    /// </summary>
    public bool? DarkMode { get; set; }

    /// <summary>
    /// Target DDC/CI hardware monitor brightness (0-100), or null to leave untouched.
    /// </summary>
    public int? Brightness { get; set; }

    public ProfileRule Clone()
    {
        return new ProfileRule
        {
            RuntimeId = RuntimeId,
            Name = Name,
            Enabled = Enabled,
            Priority = Priority,
            ProcessNames = ProcessNames is null
                ? Array.Empty<string>()
                : (string[])ProcessNames.Clone(),
            TargetMonitor = TargetMonitor,
            RefreshRateHz = RefreshRateHz,
            PowerPlanGuid = PowerPlanGuid,
            DarkMode = DarkMode,
            Brightness = Brightness.HasValue ? Math.Clamp(Brightness.Value, 0, 100) : null
        };
    }

    /// <summary>
    /// Normalizes a process identifier by removing surrounding quotes, directory paths, and trailing ".exe".
    /// </summary>
    public static string NormalizeProcessName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        string cleaned = rawName.Trim().Trim('"', '\'');
        int slashIdx = cleaned.LastIndexOfAny(['\\', '/']);
        if (slashIdx >= 0 && slashIdx < cleaned.Length - 1)
        {
            cleaned = cleaned[(slashIdx + 1)..];
        }

        if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^4];
        }

        return cleaned.Trim();
    }

    public IReadOnlyList<string> GetNormalizedProcessNames()
    {
        if (ProcessNames is null || ProcessNames.Length == 0)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>(ProcessNames.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string entry in ProcessNames)
        {
            string normalized = NormalizeProcessName(entry);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    public string BuildOverrideSummary(Func<Guid, string?>? powerPlanNameResolver = null)
    {
        var parts = new List<string>(4);

        if (RefreshRateHz.HasValue)
        {
            parts.Add($"{RefreshRateHz.Value} Hz");
        }

        if (DarkMode.HasValue)
        {
            parts.Add(DarkMode.Value ? "Dark" : "Light");
        }

        if (Brightness.HasValue)
        {
            parts.Add($"{Math.Clamp(Brightness.Value, 0, 100)}% Bri");
        }

        if (PowerPlanGuid.HasValue)
        {
            string? planName = powerPlanNameResolver?.Invoke(PowerPlanGuid.Value);
            parts.Add(string.IsNullOrWhiteSpace(planName) ? "Power Plan" : planName);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "No overrides";
    }
}
