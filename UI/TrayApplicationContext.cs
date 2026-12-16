using DisplayProfileSwitcher.Models;
using DisplayProfileSwitcher.Services;
using Microsoft.Win32;

namespace DisplayProfileSwitcher.UI;

/// <summary>
/// Background system-tray ApplicationContext managing NotifyIcon lifecycle, manual profile overrides,
/// settings window instantiation on demand, second-instance activation, and shutdown baseline restoration.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly ConfigService _configService;
    private readonly DisplayService _displayService;
    private readonly PowerPlanService _powerPlanService;
    private readonly ThemeService _themeService;
    private readonly BrightnessService _brightnessService;
    private readonly ProcessWatcherService _processWatcherService;
    private readonly ProfileManager _profileManager;

    private readonly SynchronizationContext _uiSyncContext;
    private readonly Icon _trayIcon;
    private readonly Font _menuFont;
    private readonly Font _menuBoldFont;
    private readonly ContextMenuStrip _trayMenu;
    private readonly NotifyIcon _notifyIcon;

    private readonly EventWaitHandle? _showSettingsSignal;
    private readonly RegisteredWaitHandle? _registeredSignalWait;

    private SettingsForm? _settingsForm;
    private bool _exiting;

    public TrayApplicationContext(EventWaitHandle? showSettingsSignal = null)
    {
        if (SynchronizationContext.Current is null)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }
        _uiSyncContext = SynchronizationContext.Current!;

        _configService = new ConfigService();
        _displayService = new DisplayService();
        _powerPlanService = new PowerPlanService();
        _themeService = new ThemeService();
        _brightnessService = new BrightnessService();
        _processWatcherService = new ProcessWatcherService();

        _profileManager = new ProfileManager(
            _configService,
            _displayService,
            _powerPlanService,
            _themeService,
            _brightnessService,
            _processWatcherService);

        _trayIcon = EditorialTheme.LoadApplicationIcon();
        _menuFont = EditorialTheme.CreateBodyFont(9.25f, FontStyle.Regular);
        _menuBoldFont = EditorialTheme.CreateBodyFont(9.25f, FontStyle.Bold);

        _trayMenu = new ContextMenuStrip
        {
            Renderer = new EditorialContextMenuRenderer(),
            Font = _menuFont,
            BackColor = EditorialTheme.PaperCanvas,
            ForeColor = EditorialTheme.InkPrimary
        };
        _trayMenu.Opening += (_, _) => RebuildTrayMenu();

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Display & Profile Switcher",
            ContextMenuStrip = _trayMenu,
            Visible = true
        };
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;

        Application.ApplicationExit += OnApplicationExit;
        SystemEvents.SessionEnding += OnSessionEnding;

        _profileManager.StatusChanged += OnProfileStatusChanged;
        _profileManager.NotificationMessage += OnNotificationMessage;

        _showSettingsSignal = showSettingsSignal;
        if (_showSettingsSignal is not null)
        {
            _registeredSignalWait = ThreadPool.RegisterWaitForSingleObject(
                _showSettingsSignal,
                (_, _) => MarshalToUi(ShowSettingsWindow),
                state: null,
                millisecondsTimeOutInterval: -1,
                executeOnlyOnce: false);
        }

        bool recoveredFromCrash = _profileManager.Start(PromptCrashRecovery);
        UpdateTrayTooltip(_profileManager.CurrentStatus);

        if (recoveredFromCrash)
        {
            ShowBalloon(
                "Baseline Restored",
                "Recovered your previous display, power, and theme settings after an unexpected exit.");
        }
    }

    public void ShowSettingsWindow()
    {
        if (_exiting)
        {
            return;
        }

        if (_settingsForm is null || _settingsForm.IsDisposed)
        {
            _settingsForm = new SettingsForm(
                _profileManager,
                _configService,
                _displayService,
                _powerPlanService,
                _brightnessService);

            _settingsForm.FormClosed += (_, _) =>
            {
                _settingsForm?.Dispose();
                _settingsForm = null;
            };

            _settingsForm.Show();
        }
        else
        {
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }

            _settingsForm.Show();
            _settingsForm.BringToFront();
            _settingsForm.Activate();
        }
    }

    private void RebuildTrayMenu()
    {
        _trayMenu.Items.Clear();

        ProfileStatusSnapshot status = _profileManager.CurrentStatus;
        ProfilesDocument doc = _profileManager.CurrentDocument;

        // 1. Live active status header
        string statusPrefix = status.ActiveProfile is not null ? "● " : "○ ";
        var statusHeader = new ToolStripMenuItem($"{statusPrefix}{status.StatusHeadline}")
        {
            Enabled = false,
            Font = _menuBoldFont
        };
        _trayMenu.Items.Add(statusHeader);

        if (!string.IsNullOrWhiteSpace(status.StatusDetail))
        {
            var detailItem = new ToolStripMenuItem($"   {status.StatusDetail}")
            {
                Enabled = false
            };
            _trayMenu.Items.Add(detailItem);
        }

        _trayMenu.Items.Add(new ToolStripSeparator());

        // 2. Manual Profile Override list
        var overrideMenu = new ToolStripMenuItem("Manual Profile Override")
        {
            Font = _menuFont
        };

        var autoItem = new ToolStripMenuItem("Automatic (Process Watcher)")
        {
            Checked = status.Mode == OverrideMode.Automatic
        };
        autoItem.Click += (_, _) => _profileManager.SetAutomaticMode();
        overrideMenu.DropDownItems.Add(autoItem);

        var baselineItem = new ToolStripMenuItem("Pin Baseline (Force Idle)")
        {
            Checked = status.Mode == OverrideMode.ManualBaseline
        };
        baselineItem.Click += (_, _) => _profileManager.SetManualBaselineOverride();
        overrideMenu.DropDownItems.Add(baselineItem);

        List<ProfileRule> sortedProfiles = doc.Profiles
            .OrderByDescending(p => p.Priority)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (sortedProfiles.Count > 0)
        {
            overrideMenu.DropDownItems.Add(new ToolStripSeparator());

            foreach (ProfileRule rule in sortedProfiles)
            {
                ProfileRule captured = rule.Clone();
                bool isPinned = status.Mode == OverrideMode.ManualProfile &&
                                status.ActiveProfile is not null &&
                                string.Equals(status.ActiveProfile.Name, captured.Name, StringComparison.OrdinalIgnoreCase);

                var profileItem = new ToolStripMenuItem(captured.Name)
                {
                    Checked = isPinned
                };
                profileItem.Click += (_, _) =>
                {
                    if (isPinned)
                    {
                        _profileManager.SetAutomaticMode();
                    }
                    else
                    {
                        _profileManager.SetManualProfileOverride(captured);
                    }
                };

                overrideMenu.DropDownItems.Add(profileItem);
            }
        }

        _trayMenu.Items.Add(overrideMenu);

        // 3. Pause Auto-Switching toggle
        var pauseItem = new ToolStripMenuItem("Pause Auto-Switching")
        {
            Checked = status.IsAutoSwitchPaused
        };
        pauseItem.Click += (_, _) => _profileManager.SetAutoSwitchPaused(!status.IsAutoSwitchPaused);
        _trayMenu.Items.Add(pauseItem);

        _trayMenu.Items.Add(new ToolStripSeparator());

        // 4. Open Settings
        var settingsItem = new ToolStripMenuItem("Open Settings...")
        {
            Font = _menuBoldFont
        };
        settingsItem.Click += (_, _) => ShowSettingsWindow();
        _trayMenu.Items.Add(settingsItem);

        // 5. Exit (restores baseline cleanly before closing)
        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitCleanly();
        _trayMenu.Items.Add(exitItem);
    }

    private void OnNotifyIconMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            ShowSettingsWindow();
        }
    }

    private void OnProfileStatusChanged(object? sender, ProfileStatusSnapshot snapshot)
    {
        MarshalToUi(() => UpdateTrayTooltip(snapshot));
    }

    private void OnNotificationMessage(object? sender, string message)
    {
        MarshalToUi(() => ShowBalloon("Display & Profile Switcher", message));
    }

    private void UpdateTrayTooltip(ProfileStatusSnapshot status)
    {
        if (_exiting)
        {
            return;
        }

        string raw = $"Display Switcher — {status.StatusHeadline}";
        // NotifyIcon.Text strictly enforces a 63-character ceiling in Win32 shell APIs
        _notifyIcon.Text = raw.Length <= 63 ? raw : raw[..62] + "…";
    }

    private void ShowBalloon(string title, string body)
    {
        if (_exiting || !_notifyIcon.Visible)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(3000, title, body, ToolTipIcon.None);
        }
        catch
        {
        }
    }

    private static bool PromptCrashRecovery(BaselineSnapshot snapshot)
    {
        string profileLabel = string.IsNullOrWhiteSpace(snapshot.ActiveProfileName)
            ? "an active profile"
            : $"profile \"{snapshot.ActiveProfileName}\"";

        DialogResult choice = MessageBox.Show(
            $"Display & Profile Switcher detected an unrecovered session ({profileLabel} from {snapshot.CapturedAtUtc.ToLocalTime():g}).\n\nRestore your baseline display, power plan, and theme settings now?",
            "Display & Profile Switcher — Crash Recovery",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        return choice == DialogResult.Yes;
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        _profileManager.RestoreBaselineOnShutdown();
    }

    private void OnApplicationExit(object? sender, EventArgs e)
    {
        _profileManager.RestoreBaselineOnShutdown();
    }

    private void ExitCleanly()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _profileManager.RestoreBaselineOnShutdown();
        _notifyIcon.Visible = false;

        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.Close();
        }

        ExitThread();
    }

    private void MarshalToUi(Action action)
    {
        if (_exiting)
        {
            return;
        }

        _uiSyncContext.Post(_ =>
        {
            if (!_exiting)
            {
                action();
            }
        }, null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _exiting = true;

            Application.ApplicationExit -= OnApplicationExit;
            SystemEvents.SessionEnding -= OnSessionEnding;
            _profileManager.StatusChanged -= OnProfileStatusChanged;
            _profileManager.NotificationMessage -= OnNotificationMessage;

            _registeredSignalWait?.Unregister(null);

            if (_settingsForm is not null && !_settingsForm.IsDisposed)
            {
                _settingsForm.Dispose();
                _settingsForm = null;
            }

            _profileManager.RestoreBaselineOnShutdown();
            _profileManager.Dispose();

            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _trayMenu.Dispose();
            _menuFont.Dispose();
            _menuBoldFont.Dispose();
            _trayIcon.Dispose();
        }

        base.Dispose(disposing);
    }
}
