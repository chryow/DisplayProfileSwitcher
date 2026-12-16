using DisplayProfileSwitcher.Models;

namespace DisplayProfileSwitcher.Services;

public enum OverrideMode
{
    Automatic,
    ManualProfile,
    ManualBaseline
}

public sealed record ProfileStatusSnapshot(
    ProfileRule? ActiveProfile,
    string? MatchedProcessName,
    OverrideMode Mode,
    bool IsAutoSwitchPaused,
    bool HasActiveBaseline,
    string StatusHeadline,
    string StatusDetail);

/// <summary>
/// Orchestrates baseline snapshotting, profile application, priority transitions, manual overrides,
/// pause control, clean process-exit revert, and crash recovery persistence (recovery.json).
/// </summary>
public sealed class ProfileManager : IDisposable
{
    private readonly object _stateLock = new();
    private readonly ConfigService _configService;
    private readonly DisplayService _displayService;
    private readonly PowerPlanService _powerPlanService;
    private readonly ThemeService _themeService;
    private readonly BrightnessService _brightnessService;
    private readonly ProcessWatcherService _processWatcher;

    private ProfilesDocument _document = new();
    private BaselineSnapshot? _activeBaseline;
    private ProfileRule? _appliedProfile;
    private ProfileRule? _lastAutoMatchedProfile;
    private string? _lastMatchedProcessName;

    private OverrideMode _overrideMode = OverrideMode.Automatic;
    private Guid? _manualProfileRuntimeId;
    private string? _manualProfileName;
    private bool _isAutoSwitchPaused;
    private bool _isShuttingDown;
    private bool _disposed;

    public ProfileStatusSnapshot CurrentStatus { get; private set; }

    public ProfilesDocument CurrentDocument
    {
        get
        {
            lock (_stateLock)
            {
                return new ProfilesDocument
                {
                    AutoRestoreOnCrash = _document.AutoRestoreOnCrash,
                    Profiles = _document.Profiles.Select(p => p.Clone()).ToList()
                };
            }
        }
    }

    public event EventHandler<ProfileStatusSnapshot>? StatusChanged;

    public event EventHandler<ProfilesDocument>? ProfilesUpdated;

    public event EventHandler<string>? NotificationMessage;

    public ProfileManager(
        ConfigService configService,
        DisplayService displayService,
        PowerPlanService powerPlanService,
        ThemeService themeService,
        BrightnessService brightnessService,
        ProcessWatcherService processWatcher)
    {
        _configService = configService;
        _displayService = displayService;
        _powerPlanService = powerPlanService;
        _themeService = themeService;
        _brightnessService = brightnessService;
        _processWatcher = processWatcher;

        CurrentStatus = BuildStatusSnapshot();

        _configService.ConfigReloaded += OnConfigReloaded;
        _configService.ConfigLoadError += OnConfigLoadError;
        _processWatcher.MatchEvaluated += OnProcessMatchEvaluated;
    }

    /// <summary>
    /// Loads configuration, handles any post-crash recovery.json snapshot, and starts background process watching.
    /// </summary>
    public bool Start(Func<BaselineSnapshot, bool>? confirmRecoveryPrompt = null)
    {
        ProfilesDocument doc = _configService.Initialize();
        bool recoveredCrashState = false;

        lock (_stateLock)
        {
            _document = doc;
        }

        BaselineSnapshot? crashedSnapshot = _configService.TryLoadRecoverySnapshot();
        if (crashedSnapshot is not null)
        {
            bool shouldRestore = doc.AutoRestoreOnCrash ||
                                 (confirmRecoveryPrompt?.Invoke(crashedSnapshot) ?? true);

            if (shouldRestore)
            {
                lock (_stateLock)
                {
                    RestoreBaselineInternal(crashedSnapshot);
                }

                recoveredCrashState = true;
            }

            _configService.DeleteRecoverySnapshot();
        }

        _processWatcher.UpdateRules(doc.Profiles);
        _processWatcher.Start();
        PublishStatusOutsideLock();

        return recoveredCrashState;
    }

    public void SaveProfiles(ProfilesDocument updatedDocument)
    {
        ArgumentNullException.ThrowIfNull(updatedDocument);

        _configService.Save(updatedDocument);

        lock (_stateLock)
        {
            _document = new ProfilesDocument
            {
                AutoRestoreOnCrash = updatedDocument.AutoRestoreOnCrash,
                Profiles = updatedDocument.Profiles.Select(p => p.Clone()).ToList()
            };
        }

        _processWatcher.UpdateRules(updatedDocument.Profiles);
        ProfilesUpdated?.Invoke(this, CurrentDocument);
        ReconcileNow(triggerImmediateProcessScan: true);
    }

    public void SetAutoSwitchPaused(bool paused)
    {
        lock (_stateLock)
        {
            if (_isAutoSwitchPaused == paused || _isShuttingDown)
            {
                return;
            }

            _isAutoSwitchPaused = paused;
            ReconcileLocked();
        }

        PublishStatusOutsideLock();
        if (!paused)
        {
            _processWatcher.RequestImmediateEvaluation();
        }
    }

    public void SetAutomaticMode()
    {
        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _overrideMode = OverrideMode.Automatic;
            _manualProfileRuntimeId = null;
            _manualProfileName = null;
            ReconcileLocked();
        }

        PublishStatusOutsideLock();
        _processWatcher.RequestImmediateEvaluation();
    }

    public void SetManualProfileOverride(ProfileRule profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _overrideMode = OverrideMode.ManualProfile;
            _manualProfileRuntimeId = profile.RuntimeId;
            _manualProfileName = profile.Name;
            ReconcileLocked();
        }

        PublishStatusOutsideLock();
    }

    public void SetManualBaselineOverride()
    {
        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _overrideMode = OverrideMode.ManualBaseline;
            _manualProfileRuntimeId = null;
            _manualProfileName = null;
            ReconcileLocked();
        }

        PublishStatusOutsideLock();
    }

    /// <summary>
    /// Idempotently stops process monitoring, restores any active baseline snapshot, and deletes recovery.json.
    /// Safe to invoke from Exit menu, Application.ApplicationExit, and SystemEvents.SessionEnding.
    /// </summary>
    public void RestoreBaselineOnShutdown()
    {
        _processWatcher.Stop();

        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _isShuttingDown = true;

            if (_activeBaseline is not null)
            {
                RestoreBaselineInternal(_activeBaseline);
                _activeBaseline = null;
            }

            _appliedProfile = null;
            _configService.DeleteRecoverySnapshot();
            CurrentStatus = BuildStatusSnapshot();
        }
    }

    private void OnConfigReloaded(object? sender, ProfilesDocument reloadedDoc)
    {
        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _document = reloadedDoc;
        }

        _processWatcher.UpdateRules(reloadedDoc.Profiles);
        ProfilesUpdated?.Invoke(this, CurrentDocument);
        ReconcileNow(triggerImmediateProcessScan: true);
    }

    private void OnConfigLoadError(object? sender, string message)
    {
        NotificationMessage?.Invoke(this, message);
    }

    private void OnProcessMatchEvaluated(object? sender, ProcessWatcherService.ProcessMatchResult match)
    {
        bool statusChanged;

        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            _lastAutoMatchedProfile = match.MatchedRule;
            _lastMatchedProcessName = match.MatchedProcessName;

            ProfileStatusSnapshot before = CurrentStatus;
            ReconcileLocked();
            statusChanged = !Equals(before, CurrentStatus);
        }

        if (statusChanged)
        {
            PublishStatusOutsideLock();
        }
    }

    private void ReconcileNow(bool triggerImmediateProcessScan)
    {
        lock (_stateLock)
        {
            if (_isShuttingDown)
            {
                return;
            }

            ReconcileLocked();
        }

        PublishStatusOutsideLock();

        if (triggerImmediateProcessScan)
        {
            _processWatcher.RequestImmediateEvaluation();
        }
    }

    private void ReconcileLocked()
    {
        ProfileRule? desired = ResolveDesiredProfileLocked();

        if (desired is null)
        {
            if (_activeBaseline is not null)
            {
                RestoreBaselineInternal(_activeBaseline);
                _activeBaseline = null;
                _configService.DeleteRecoverySnapshot();
            }

            _appliedProfile = null;
            CurrentStatus = BuildStatusSnapshot();
            return;
        }

        if (_appliedProfile is not null && AreRulesEffectivelyEqual(_appliedProfile, desired))
        {
            CurrentStatus = BuildStatusSnapshot();
            return;
        }

        if (_activeBaseline is null)
        {
            _activeBaseline = CaptureInitialBaseline(desired.Name);
        }
        else if (_appliedProfile is not null)
        {
            RevertUnclaimedOverridesBetweenProfiles(_activeBaseline, desired);
        }

        ApplyProfileOverrides(desired, _activeBaseline);
        _activeBaseline.ActiveProfileName = desired.Name;

        if (_activeBaseline.HasAnyModifications)
        {
            _configService.SaveRecoverySnapshot(_activeBaseline);
        }
        else
        {
            _configService.DeleteRecoverySnapshot();
        }

        _appliedProfile = desired.Clone();
        CurrentStatus = BuildStatusSnapshot();
    }

    private ProfileRule? ResolveDesiredProfileLocked()
    {
        switch (_overrideMode)
        {
            case OverrideMode.ManualBaseline:
                return null;

            case OverrideMode.ManualProfile:
                ProfileRule? manual = FindManualProfileLocked();
                if (manual is not null)
                {
                    return manual;
                }

                // Manual target was deleted from profiles.json; fall back cleanly to Automatic.
                _overrideMode = OverrideMode.Automatic;
                _manualProfileRuntimeId = null;
                _manualProfileName = null;
                return _isAutoSwitchPaused ? null : _lastAutoMatchedProfile;

            case OverrideMode.Automatic:
            default:
                return _isAutoSwitchPaused ? null : _lastAutoMatchedProfile;
        }
    }

    private ProfileRule? FindManualProfileLocked()
    {
        if (_manualProfileRuntimeId.HasValue)
        {
            ProfileRule? byId = _document.Profiles.FirstOrDefault(p => p.RuntimeId == _manualProfileRuntimeId.Value);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(_manualProfileName))
        {
            ProfileRule? byName = _document.Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, _manualProfileName, StringComparison.OrdinalIgnoreCase));
            if (byName is not null)
            {
                _manualProfileRuntimeId = byName.RuntimeId;
                return byName;
            }
        }

        return null;
    }

    private BaselineSnapshot CaptureInitialBaseline(string profileName)
    {
        ThemeService.ThemeState? theme = _themeService.GetCurrentTheme();
        Guid? activePowerPlan = _powerPlanService.GetActivePowerPlanGuid();
        IReadOnlyList<MonitorInfo> connectedMonitors = _displayService.GetMonitors();

        var snapshot = new BaselineSnapshot
        {
            CapturedAtUtc = DateTimeOffset.UtcNow,
            ActiveProfileName = profileName,
            PowerPlanGuid = activePowerPlan,
            AppsUseLightTheme = theme?.AppsUseLightTheme,
            SystemUsesLightTheme = theme?.SystemUsesLightTheme
        };

        foreach (MonitorInfo mon in connectedMonitors)
        {
            snapshot.Monitors.Add(new MonitorBaselineState
            {
                DeviceName = mon.DeviceName,
                IsPrimary = mon.IsPrimary,
                RefreshRateHz = mon.CurrentRefreshRateHz > 1 ? mon.CurrentRefreshRateHz : null
            });
        }

        return snapshot;
    }

    /// <summary>
    /// When transitioning directly from Profile A to Profile B without returning to Idle,
    /// restores any hardware setting that Profile A modified if Profile B leaves that field null (or targets another display).
    /// </summary>
    private void RevertUnclaimedOverridesBetweenProfiles(BaselineSnapshot baseline, ProfileRule nextProfile)
    {
        MonitorInfo? nextTargetMonitor = _displayService.ResolveTargetMonitor(nextProfile.TargetMonitor);
        string? nextDeviceName = nextTargetMonitor?.DeviceName;

        if (baseline.ModifiedPowerPlan && !nextProfile.PowerPlanGuid.HasValue)
        {
            if (baseline.PowerPlanGuid.HasValue)
            {
                _ = _powerPlanService.SetActivePowerPlan(baseline.PowerPlanGuid.Value);
            }

            baseline.ModifiedPowerPlan = false;
        }

        if (baseline.ModifiedTheme && !nextProfile.DarkMode.HasValue)
        {
            if (baseline.AppsUseLightTheme.HasValue && baseline.SystemUsesLightTheme.HasValue)
            {
                _ = _themeService.SetThemeState(
                    baseline.AppsUseLightTheme.Value,
                    baseline.SystemUsesLightTheme.Value);
            }

            baseline.ModifiedTheme = false;
        }

        foreach (MonitorBaselineState monState in baseline.Monitors)
        {
            bool sameMonitor = nextDeviceName is not null &&
                               string.Equals(monState.DeviceName, nextDeviceName, StringComparison.OrdinalIgnoreCase);

            if (monState.ModifiedRefreshRate && (!nextProfile.RefreshRateHz.HasValue || !sameMonitor))
            {
                if (monState.RefreshRateHz.HasValue)
                {
                    _ = _displayService.SetRefreshRate(monState.DeviceName, monState.RefreshRateHz.Value, out _);
                }

                monState.ModifiedRefreshRate = false;
            }

            if (monState.ModifiedBrightness && (!nextProfile.Brightness.HasValue || !sameMonitor))
            {
                _ = _brightnessService.RestoreBaselineBrightness(
                    monState.DeviceName,
                    monState.RawBrightnessValue,
                    monState.BrightnessPercent);

                monState.ModifiedBrightness = false;
            }
        }
    }

    private void ApplyProfileOverrides(ProfileRule profile, BaselineSnapshot baseline)
    {
        MonitorInfo? targetMonitor = _displayService.ResolveTargetMonitor(profile.TargetMonitor);

        // 1. Refresh Rate Override
        if (profile.RefreshRateHz.HasValue && targetMonitor is not null)
        {
            MonitorBaselineState monBaseline = baseline.GetOrAddMonitor(targetMonitor.DeviceName, targetMonitor.IsPrimary);
            monBaseline.RefreshRateHz ??= _displayService.GetCurrentRefreshRate(targetMonitor.DeviceName) ?? targetMonitor.CurrentRefreshRateHz;
            monBaseline.ModifiedRefreshRate = true;

            _configService.SaveRecoverySnapshot(baseline);
            _ = _displayService.SetRefreshRate(targetMonitor.DeviceName, profile.RefreshRateHz.Value, out _);
        }

        // 2. Power Plan Override
        if (profile.PowerPlanGuid.HasValue)
        {
            baseline.PowerPlanGuid ??= _powerPlanService.GetActivePowerPlanGuid();
            baseline.ModifiedPowerPlan = true;

            _configService.SaveRecoverySnapshot(baseline);
            _ = _powerPlanService.SetActivePowerPlan(profile.PowerPlanGuid.Value);
        }

        // 3. Dark / Light Theme Override
        if (profile.DarkMode.HasValue)
        {
            if (!baseline.AppsUseLightTheme.HasValue || !baseline.SystemUsesLightTheme.HasValue)
            {
                ThemeService.ThemeState? currentTheme = _themeService.GetCurrentTheme();
                if (currentTheme.HasValue)
                {
                    baseline.AppsUseLightTheme = currentTheme.Value.AppsUseLightTheme;
                    baseline.SystemUsesLightTheme = currentTheme.Value.SystemUsesLightTheme;
                }
            }

            baseline.ModifiedTheme = true;
            _configService.SaveRecoverySnapshot(baseline);
            _ = _themeService.SetDarkMode(profile.DarkMode.Value);
        }

        // 4. DDC/CI Brightness Override (lazy per-monitor DDC/CI baseline snapshot to avoid idle I2C traffic)
        if (profile.Brightness.HasValue && targetMonitor is not null)
        {
            MonitorBaselineState monBaseline = baseline.GetOrAddMonitor(targetMonitor.DeviceName, targetMonitor.IsPrimary);
            if (!monBaseline.RawBrightnessValue.HasValue && !monBaseline.BrightnessPercent.HasValue)
            {
                BrightnessService.BrightnessInfo? currentBri = _brightnessService.GetBrightness(targetMonitor.DeviceName);
                if (currentBri.HasValue)
                {
                    monBaseline.BrightnessPercent = currentBri.Value.BrightnessPercent;
                    monBaseline.RawBrightnessValue = currentBri.Value.RawValue;
                }
            }

            if (monBaseline.RawBrightnessValue.HasValue || monBaseline.BrightnessPercent.HasValue)
            {
                monBaseline.ModifiedBrightness = true;
                _configService.SaveRecoverySnapshot(baseline);
            }

            _ = _brightnessService.SetBrightness(targetMonitor.DeviceName, profile.Brightness.Value);
        }
    }

    private void RestoreBaselineInternal(BaselineSnapshot baseline)
    {
        if (baseline.ModifiedPowerPlan && baseline.PowerPlanGuid.HasValue)
        {
            _ = _powerPlanService.SetActivePowerPlan(baseline.PowerPlanGuid.Value);
        }

        if (baseline.ModifiedTheme &&
            baseline.AppsUseLightTheme.HasValue &&
            baseline.SystemUsesLightTheme.HasValue)
        {
            _ = _themeService.SetThemeState(
                baseline.AppsUseLightTheme.Value,
                baseline.SystemUsesLightTheme.Value);
        }

        foreach (MonitorBaselineState monState in baseline.Monitors)
        {
            if (monState.ModifiedRefreshRate && monState.RefreshRateHz.HasValue)
            {
                string? target = string.IsNullOrWhiteSpace(monState.DeviceName) ? null : monState.DeviceName;
                _ = _displayService.SetRefreshRate(target, monState.RefreshRateHz.Value, out _);
            }

            if (monState.ModifiedBrightness &&
                (monState.RawBrightnessValue.HasValue || monState.BrightnessPercent.HasValue))
            {
                string? target = string.IsNullOrWhiteSpace(monState.DeviceName) ? null : monState.DeviceName;
                _ = _brightnessService.RestoreBaselineBrightness(
                    target,
                    monState.RawBrightnessValue,
                    monState.BrightnessPercent);
            }
        }
    }

    private ProfileStatusSnapshot BuildStatusSnapshot()
    {
        if (_overrideMode == OverrideMode.ManualProfile && _appliedProfile is not null)
        {
            return new ProfileStatusSnapshot(
                _appliedProfile.Clone(),
                MatchedProcessName: null,
                OverrideMode.ManualProfile,
                _isAutoSwitchPaused,
                _activeBaseline is not null,
                $"ACTIVE · {_appliedProfile.Name}",
                "Manual override pinned from tray");
        }

        if (_overrideMode == OverrideMode.ManualBaseline)
        {
            return new ProfileStatusSnapshot(
                ActiveProfile: null,
                MatchedProcessName: null,
                OverrideMode.ManualBaseline,
                _isAutoSwitchPaused,
                _activeBaseline is not null,
                "BASELINE · Pinned",
                "Manual baseline override active");
        }

        if (_isAutoSwitchPaused)
        {
            return new ProfileStatusSnapshot(
                ActiveProfile: null,
                MatchedProcessName: null,
                OverrideMode.Automatic,
                IsAutoSwitchPaused: true,
                _activeBaseline is not null,
                "PAUSED · Auto-Switching Off",
                "Process watcher paused; baseline preserved");
        }

        if (_appliedProfile is not null)
        {
            string detail = string.IsNullOrWhiteSpace(_lastMatchedProcessName)
                ? "Automatic profile active"
                : $"Triggered by {_lastMatchedProcessName}";

            return new ProfileStatusSnapshot(
                _appliedProfile.Clone(),
                _lastMatchedProcessName,
                OverrideMode.Automatic,
                IsAutoSwitchPaused: false,
                _activeBaseline is not null,
                $"ACTIVE · {_appliedProfile.Name}",
                detail);
        }

        return new ProfileStatusSnapshot(
            ActiveProfile: null,
            MatchedProcessName: null,
            OverrideMode.Automatic,
            IsAutoSwitchPaused: false,
            HasActiveBaseline: false,
            "STANDBY · Watching",
            "Monitoring running processes every 1.5s");
    }

    private void PublishStatusOutsideLock()
    {
        ProfileStatusSnapshot snapshot = CurrentStatus;
        StatusChanged?.Invoke(this, snapshot);
    }

    private static bool AreRulesEffectivelyEqual(ProfileRule a, ProfileRule b)
    {
        return string.Equals(a.Name, b.Name, StringComparison.Ordinal) &&
               string.Equals(a.TargetMonitor ?? string.Empty, b.TargetMonitor ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
               a.RefreshRateHz == b.RefreshRateHz &&
               a.PowerPlanGuid == b.PowerPlanGuid &&
               a.DarkMode == b.DarkMode &&
               a.Brightness == b.Brightness;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _configService.ConfigReloaded -= OnConfigReloaded;
        _configService.ConfigLoadError -= OnConfigLoadError;
        _processWatcher.MatchEvaluated -= OnProcessMatchEvaluated;

        RestoreBaselineOnShutdown();
        _processWatcher.Dispose();
        _configService.Dispose();
    }
}
