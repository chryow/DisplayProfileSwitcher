namespace DisplayProfileSwitcher.Models;

/// <summary>
/// Represents an installed Windows power scheme queried via powrprof.dll.
/// </summary>
public sealed class PowerPlanInfo
{
    public required Guid SchemeGuid { get; init; }

    public required string FriendlyName { get; init; }

    public bool IsActive { get; init; }

    public string DisplayLabel => IsActive ? $"{FriendlyName} (Active)" : FriendlyName;

    public override string ToString() => DisplayLabel;
}
