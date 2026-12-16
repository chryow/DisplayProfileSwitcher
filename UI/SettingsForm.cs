using System.ComponentModel;
using System.Diagnostics;
using DisplayProfileSwitcher.Models;
using DisplayProfileSwitcher.Services;

namespace DisplayProfileSwitcher.UI;

/// <summary>
/// Minimalist Editorial E-Ink profile editor and hardware configuration window.
/// Dynamically populates monitors, per-display refresh rates, power schemes, and DDC/CI brightness capabilities.
/// </summary>
public sealed class SettingsForm : Form
{
    private readonly ProfileManager _profileManager;
    private readonly ConfigService _configService;
    private readonly DisplayService _displayService;
    private readonly PowerPlanService _powerPlanService;
    private readonly BrightnessService _brightnessService;

    // Typography & Icon resources owned by this form
    private readonly Icon _appIcon;
    private readonly Font _mastheadFont;
    private readonly Font _sectionFont;
    private readonly Font _bodyFont;
    private readonly Font _bodyBoldFont;
    private readonly Font _captionFont;
    private readonly Font _monoFont;

    // Live hardware caches
    private IReadOnlyList<MonitorInfo> _monitors = Array.Empty<MonitorInfo>();
    private IReadOnlyList<PowerPlanInfo> _powerPlans = Array.Empty<PowerPlanInfo>();
    private Dictionary<Guid, string> _powerPlanNames = new();

    // Working document & editor state
    private ProfilesDocument _workingDoc = new();
    private ProfileRule? _selectedProfile;
    private bool _suppressEditorEvents;
    private bool _isDirty;
    private int _ddcProbeGeneration;

    // Masthead controls
    private readonly EditorialStatusBadge _statusBadge;
    private readonly Label _statusDetailLabel;

    // Left sidebar controls
    private readonly ListBox _profileListBox;
    private readonly EditorialButton _newProfileButton;
    private readonly EditorialButton _duplicateButton;
    private readonly EditorialButton _deleteButton;
    private readonly EditorialButton _testProfileButton;

    // Right editor controls
    private readonly Panel _emptyStatePanel;
    private readonly Panel _editorContentPanel;
    private readonly EditorialCheckBox _enabledCheckBox;
    private readonly EditorialTextBox _nameTextBox;
    private readonly EditorialPrioritySpinner _prioritySpinner;
    private readonly EditorialTextBox _processesTextBox;
    private readonly EditorialButton _pickProcessButton;
    private readonly ContextMenuStrip _processPickerMenu;

    private readonly EditorialComboBox _monitorComboBox;
    private readonly EditorialComboBox _refreshRateComboBox;
    private readonly EditorialComboBox _powerPlanComboBox;
    private readonly EditorialComboBox _themeComboBox;

    private readonly EditorialCheckBox _brightnessCheckBox;
    private readonly Label _brightnessValueLabel;
    private readonly EditorialSlider _brightnessSlider;
    private readonly Label _ddcCapabilityLabel;

    private readonly Label _dirtyStateLabel;
    private readonly EditorialButton _discardButton;
    private readonly EditorialButton _saveButton;

    // Footer controls
    private readonly EditorialCheckBox _startWithWindowsCheckBox;
    private readonly EditorialCheckBox _pauseAutoSwitchCheckBox;
    private readonly EditorialCheckBox _autoRestoreCrashCheckBox;

    public SettingsForm(
        ProfileManager profileManager,
        ConfigService configService,
        DisplayService displayService,
        PowerPlanService powerPlanService,
        BrightnessService brightnessService)
    {
        _profileManager = profileManager;
        _configService = configService;
        _displayService = displayService;
        _powerPlanService = powerPlanService;
        _brightnessService = brightnessService;

        _appIcon = EditorialTheme.LoadApplicationIcon();
        _mastheadFont = EditorialTheme.CreateMastheadFont(14.5f);
        _sectionFont = EditorialTheme.CreateSectionFont(8.25f);
        _bodyFont = EditorialTheme.CreateBodyFont(9.5f, FontStyle.Regular);
        _bodyBoldFont = EditorialTheme.CreateBodyFont(9.5f, FontStyle.Bold);
        _captionFont = EditorialTheme.CreateBodyFont(8.25f, FontStyle.Regular);
        _monoFont = EditorialTheme.CreateMonoFont(9.25f);

        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Display & Profile Switcher";
        Icon = _appIcon;
        BackColor = EditorialTheme.PaperCanvas;
        ForeColor = EditorialTheme.InkPrimary;
        Font = _bodyFont;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(900, 650);
        ClientSize = new Size(980, 690);
        DoubleBuffered = true;

        _processPickerMenu = new ContextMenuStrip
        {
            Renderer = new EditorialContextMenuRenderer(),
            Font = _monoFont,
            ShowImageMargin = false
        };

        // Instantiate controls
        _statusBadge = new EditorialStatusBadge { Font = _sectionFont };
        _statusDetailLabel = CreateLabel(string.Empty, _captionFont, EditorialTheme.SlateMuted);

        _profileListBox = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = EditorialTheme.SurfaceElevated,
            ForeColor = EditorialTheme.InkPrimary,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 58,
            IntegralHeight = false
        };
        _profileListBox.DrawItem += OnDrawProfileListItem;
        _profileListBox.SelectedIndexChanged += OnSelectedProfileChanged;

        _newProfileButton = CreateButton("+ New Rule", EditorialButtonVariant.Primary);
        _newProfileButton.Click += (_, _) => CreateNewProfile();

        _duplicateButton = CreateButton("Duplicate");
        _duplicateButton.Click += (_, _) => DuplicateSelectedProfile();

        _deleteButton = CreateButton("Delete", EditorialButtonVariant.Danger);
        _deleteButton.Click += (_, _) => DeleteSelectedProfile();

        _testProfileButton = CreateButton("Pin Manual");
        _testProfileButton.Click += (_, _) => ToggleManualPinForSelected();

        _emptyStatePanel = BuildEmptyStatePanel();

        _enabledCheckBox = new EditorialCheckBox { Text = "Rule Enabled", Font = _bodyFont, Checked = true };
        _nameTextBox = new EditorialTextBox { PlaceholderText = "e.g. Competitive Gaming", InputFont = _bodyFont };
        _prioritySpinner = new EditorialPrioritySpinner(_bodyFont, _bodyBoldFont);
        _processesTextBox = new EditorialTextBox
        {
            PlaceholderText = "cs2.exe, valorant-win64-shipping.exe",
            InputFont = _monoFont
        };

        _pickProcessButton = CreateButton("Pick Running App ▾");
        _pickProcessButton.Font = _captionFont;
        _pickProcessButton.Click += OnPickRunningProcessClicked;

        _monitorComboBox = new EditorialComboBox { Font = _bodyFont, Dock = DockStyle.Fill };
        _refreshRateComboBox = new EditorialComboBox { Font = _bodyFont, Dock = DockStyle.Fill };
        _powerPlanComboBox = new EditorialComboBox { Font = _bodyFont, Dock = DockStyle.Fill };
        _themeComboBox = new EditorialComboBox { Font = _bodyFont, Dock = DockStyle.Fill };

        _brightnessCheckBox = new EditorialCheckBox
        {
            Text = "Override Hardware Brightness (DDC/CI)",
            Font = _bodyFont
        };
        _brightnessValueLabel = CreateLabel("Leave Untouched", _monoFont, EditorialTheme.SlateMuted);
        _brightnessSlider = new EditorialSlider { Dock = DockStyle.Fill, Minimum = 0, Maximum = 100, Value = 80, Enabled = false };
        _ddcCapabilityLabel = CreateLabel("Select a monitor to inspect DDC/CI capability.", _captionFont, EditorialTheme.SlateMuted);

        _dirtyStateLabel = CreateLabel("Saved to profiles.json", _captionFont, EditorialTheme.SlateMuted);
        _discardButton = CreateButton("Discard");
        _discardButton.Click += (_, _) => DiscardUnsavedChanges();

        _saveButton = CreateButton("Save Profile", EditorialButtonVariant.Primary);
        _saveButton.Click += (_, _) => CommitAndSaveCurrentProfile();

        _editorContentPanel = BuildEditorContentPanel();

        _startWithWindowsCheckBox = new EditorialCheckBox
        {
            Text = "Start with Windows",
            Font = _captionFont
        };
        _startWithWindowsCheckBox.CheckedChanged += OnStartWithWindowsToggled;

        _pauseAutoSwitchCheckBox = new EditorialCheckBox
        {
            Text = "Pause Auto-Switching",
            Font = _captionFont
        };
        _pauseAutoSwitchCheckBox.CheckedChanged += OnPauseAutoSwitchToggled;

        _autoRestoreCrashCheckBox = new EditorialCheckBox
        {
            Text = "Auto-Restore on Crash",
            Font = _captionFont
        };
        _autoRestoreCrashCheckBox.CheckedChanged += OnAutoRestoreCrashToggled;

        BuildRootLayout();
        WireEditorChangeTracking();

        _profileManager.StatusChanged += OnManagerStatusChanged;
        _profileManager.ProfilesUpdated += OnManagerProfilesUpdated;
        _profileManager.NotificationMessage += OnManagerNotification;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ScaleOwnerDrawnMetrics();
        RefreshLiveHardwareQueries();
        LoadDocumentIntoUi(_profileManager.CurrentDocument, preserveSelectionId: null);
        SyncGlobalToggles();
        ApplyLiveStatus(_profileManager.CurrentStatus);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ScaleOwnerDrawnMetrics();
        _profileListBox.Invalidate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_isDirty && e.CloseReason == CloseReason.UserClosing)
        {
            DialogResult answer = MessageBox.Show(
                this,
                "You have unsaved edits to the selected profile. Save changes to profiles.json before closing?",
                "Unsaved Profile Changes",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);

            if (answer == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }

            if (answer == DialogResult.Yes)
            {
                CommitAndSaveCurrentProfile();
            }
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _profileManager.StatusChanged -= OnManagerStatusChanged;
            _profileManager.ProfilesUpdated -= OnManagerProfilesUpdated;
            _profileManager.NotificationMessage -= OnManagerNotification;

            _processPickerMenu.Dispose();
            _mastheadFont.Dispose();
            _sectionFont.Dispose();
            _bodyFont.Dispose();
            _bodyBoldFont.Dispose();
            _captionFont.Dispose();
            _monoFont.Dispose();
            _appIcon.Dispose();
        }

        base.Dispose(disposing);
    }

    #region Layout Construction

    private void BuildRootLayout()
    {
        var rootGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = EditorialTheme.PaperCanvas,
            Padding = new Padding(0)
        };
        rootGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        rootGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        rootGrid.Controls.Add(BuildMastheadBar(), 0, 0);
        rootGrid.Controls.Add(BuildMainSplitWorkspace(), 0, 1);
        rootGrid.Controls.Add(BuildFooterBar(), 0, 2);

        Controls.Add(rootGrid);
    }

    private Control BuildMastheadBar()
    {
        var masthead = new EditorialCardPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = EditorialTheme.PaperCanvas,
            Borders = HairlineBorders.Bottom,
            Padding = new Padding(22, 15, 22, 14)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        var leftStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0)
        };

        Label titleLabel = CreateLabel("Display & Profile Switcher", _mastheadFont, EditorialTheme.InkPrimary);
        Label subtitleLabel = CreateLabel(
            "Automatic per-application refresh rate, power scheme, theme & DDC/CI brightness switcher",
            _captionFont,
            EditorialTheme.SlateMuted);
        subtitleLabel.Margin = new Padding(1, 2, 0, 0);

        leftStack.Controls.Add(titleLabel);
        leftStack.Controls.Add(subtitleLabel);

        var rightStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Anchor = AnchorStyles.Right | AnchorStyles.Top,
            Margin = new Padding(0)
        };

        var badgeRow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Dock = DockStyle.Top,
            Margin = new Padding(0)
        };

        EditorialButton refreshHwBtn = CreateButton("Refresh Hardware");
        refreshHwBtn.Font = _captionFont;
        refreshHwBtn.MinimumSize = new Size(0, 26);
        refreshHwBtn.Padding = new Padding(10, 3, 10, 3);
        refreshHwBtn.Margin = new Padding(8, 0, 0, 0);
        refreshHwBtn.Click += (_, _) =>
        {
            RefreshLiveHardwareQueries();
            if (_selectedProfile is not null)
            {
                PopulateEditorFromProfile(_selectedProfile, preserveDirtyFlag: _isDirty);
            }
            _dirtyStateLabel.Text = $"Queried {_monitors.Count} display(s) and {_powerPlans.Count} power plan(s).";
        };

        _statusBadge.Margin = new Padding(0);
        badgeRow.Controls.Add(refreshHwBtn);
        badgeRow.Controls.Add(_statusBadge);

        _statusDetailLabel.AutoSize = true;
        _statusDetailLabel.Anchor = AnchorStyles.Right;
        _statusDetailLabel.Margin = new Padding(0, 4, 2, 0);

        rightStack.Controls.Add(badgeRow);
        rightStack.Controls.Add(_statusDetailLabel);

        grid.Controls.Add(leftStack, 0, 0);
        grid.Controls.Add(rightStack, 1, 0);
        masthead.Controls.Add(grid);
        return masthead;
    }

    private Control BuildMainSplitWorkspace()
    {
        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = EditorialTheme.PaperCanvas,
            Padding = new Padding(22, 16, 22, 16)
        };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        split.Controls.Add(BuildLeftProfilesPane(), 0, 0);
        split.Controls.Add(BuildRightEditorHost(), 1, 0);
        return split;
    }

    private Control BuildLeftProfilesPane()
    {
        var leftGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0, 0, 16, 0),
            BackColor = EditorialTheme.PaperCanvas
        };
        leftGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        leftGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Top section header + New button
        var headerBar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 8)
        };
        headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Label sectionLabel = CreateLabel("PROFILE INDEX", _sectionFont, EditorialTheme.SlateMuted);
        sectionLabel.Anchor = AnchorStyles.Left;
        _newProfileButton.Font = _captionFont;
        _newProfileButton.MinimumSize = new Size(92, 27);
        _newProfileButton.Margin = new Padding(0);

        headerBar.Controls.Add(sectionLabel, 0, 0);
        headerBar.Controls.Add(_newProfileButton, 1, 0);

        // Framed profile list card
        var listFrame = new EditorialCardPanel
        {
            Dock = DockStyle.Fill,
            Borders = HairlineBorders.All,
            BackColor = EditorialTheme.SurfaceElevated,
            Padding = new Padding(1),
            Margin = new Padding(0)
        };
        listFrame.Controls.Add(_profileListBox);

        // Bottom actions under list
        var actionBar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Margin = new Padding(0, 8, 0, 0)
        };
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        actionBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));

        ConfigureSmallBarButton(_duplicateButton, new Padding(0, 0, 4, 0));
        ConfigureSmallBarButton(_testProfileButton, new Padding(2, 0, 2, 0));
        ConfigureSmallBarButton(_deleteButton, new Padding(4, 0, 0, 0));

        actionBar.Controls.Add(_duplicateButton, 0, 0);
        actionBar.Controls.Add(_testProfileButton, 1, 0);
        actionBar.Controls.Add(_deleteButton, 2, 0);

        leftGrid.Controls.Add(headerBar, 0, 0);
        leftGrid.Controls.Add(listFrame, 0, 1);
        leftGrid.Controls.Add(actionBar, 0, 2);

        return leftGrid;
    }

    private Control BuildRightEditorHost()
    {
        var card = new EditorialCardPanel
        {
            Dock = DockStyle.Fill,
            BackColor = EditorialTheme.SurfaceElevated,
            Borders = HairlineBorders.All,
            Padding = new Padding(22, 18, 22, 16),
            Margin = new Padding(0)
        };

        _emptyStatePanel.Dock = DockStyle.Fill;
        _editorContentPanel.Dock = DockStyle.Fill;

        card.Controls.Add(_editorContentPanel);
        card.Controls.Add(_emptyStatePanel);
        return card;
    }

    private Panel BuildEmptyStatePanel()
    {
        var panel = new Panel
        {
            BackColor = EditorialTheme.SurfaceElevated,
            Visible = false
        };

        var centerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3
        };
        centerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 45f));
        centerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        centerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 55f));

        var stack = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Anchor = AnchorStyles.None
        };

        Label heading = CreateLabel("No Profile Rules Configured", _mastheadFont, EditorialTheme.InkPrimary);
        heading.Anchor = AnchorStyles.None;
        heading.Margin = new Padding(0, 0, 0, 6);

        Label body = CreateLabel(
            "Create a rule to automatically adjust refresh rate, power plan, Windows 11 theme, or DDC/CI brightness when an app launches.",
            _bodyFont,
            EditorialTheme.SlateMuted);
        body.MaximumSize = new Size(460, 0);
        body.TextAlign = ContentAlignment.MiddleCenter;
        body.Anchor = AnchorStyles.None;
        body.Margin = new Padding(0, 0, 0, 16);

        EditorialButton createFirstBtn = CreateButton("+ Create First Profile Rule", EditorialButtonVariant.Primary);
        createFirstBtn.MinimumSize = new Size(200, 34);
        createFirstBtn.Anchor = AnchorStyles.None;
        createFirstBtn.Click += (_, _) => CreateNewProfile();

        stack.Controls.Add(heading);
        stack.Controls.Add(body);
        stack.Controls.Add(createFirstBtn);

        centerLayout.Controls.Add(stack, 0, 1);
        panel.Controls.Add(centerLayout);
        return panel;
    }

    private Panel BuildEditorContentPanel()
    {
        var container = new Panel
        {
            BackColor = EditorialTheme.SurfaceElevated
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            BackColor = EditorialTheme.SurfaceElevated
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 0: Header + Enabled
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 1: Name & Priority
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 2: Processes
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 3: Divider + Overrides Overline
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 4: 2x2 Dropdowns
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f)); // 5: DDC/CI Brightness section
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // 6: Save / Discard bar

        // Row 0: Header + Enabled toggle
        var topRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 10)
        };
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Label identityOverline = CreateLabel("RULE IDENTITY & TRIGGERS", _sectionFont, EditorialTheme.SlateMuted);
        identityOverline.Anchor = AnchorStyles.Left;
        _enabledCheckBox.Anchor = AnchorStyles.Right;

        topRow.Controls.Add(identityOverline, 0, 0);
        topRow.Controls.Add(_enabledCheckBox, 1, 0);

        // Row 1: Name & Priority
        var namePriorityGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 12)
        };
        namePriorityGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72f));
        namePriorityGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));

        namePriorityGrid.Controls.Add(WrapField("Profile Name", _nameTextBox, new Padding(0, 0, 12, 0)), 0, 0);
        namePriorityGrid.Controls.Add(WrapField("Priority (higher wins)", _prioritySpinner, new Padding(0)), 1, 0);

        // Row 2: Trigger Processes + Pick Running App
        var procWrapper = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            Margin = new Padding(0, 0, 0, 14)
        };

        var procHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 4)
        };
        procHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        procHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        Label procLabel = CreateLabel("Target Executables (comma-separated, with or without .exe)", _captionFont, EditorialTheme.SlateMuted);
        procLabel.Anchor = AnchorStyles.Left;
        _pickProcessButton.MinimumSize = new Size(0, 24);
        _pickProcessButton.Padding = new Padding(8, 2, 8, 2);
        _pickProcessButton.Margin = new Padding(0);

        procHeader.Controls.Add(procLabel, 0, 0);
        procHeader.Controls.Add(_pickProcessButton, 1, 0);

        _processesTextBox.Dock = DockStyle.Top;
        procWrapper.Controls.Add(procHeader, 0, 0);
        procWrapper.Controls.Add(_processesTextBox, 0, 1);

        // Row 3: Hairline Divider + Section Overline
        var dividerSection = new EditorialCardPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = EditorialTheme.SurfaceElevated,
            Borders = HairlineBorders.Top,
            Padding = new Padding(0, 12, 0, 8),
            Margin = new Padding(0)
        };
        Label overridesOverline = CreateLabel(
            "DISPLAY & SYSTEM OVERRIDES  ·  \"LEAVE UNTOUCHED\" PRESERVES CURRENT STATE",
            _sectionFont,
            EditorialTheme.SlateMuted);
        dividerSection.Controls.Add(overridesOverline);

        // Row 4: 2x2 Grid of Dropdown Overrides
        var overridesGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 12)
        };
        overridesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        overridesGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));

        overridesGrid.Controls.Add(WrapField("Target Monitor", _monitorComboBox, new Padding(0, 0, 12, 10)), 0, 0);
        overridesGrid.Controls.Add(WrapField("Refresh Rate", _refreshRateComboBox, new Padding(0, 0, 0, 10)), 1, 0);
        overridesGrid.Controls.Add(WrapField("Windows Power Plan", _powerPlanComboBox, new Padding(0, 0, 12, 0)), 0, 1);
        overridesGrid.Controls.Add(WrapField("Windows 11 Theme", _themeComboBox, new Padding(0)), 1, 1);

        // Row 5: DDC/CI Brightness Block
        var brightnessPanel = new EditorialCardPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = EditorialTheme.PaperCanvas,
            Borders = HairlineBorders.All,
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 2, 0, 8)
        };

        var briGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent
        };

        var briTopRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, 4)
        };
        briTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        briTopRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _brightnessCheckBox.Anchor = AnchorStyles.Left;
        _brightnessValueLabel.Anchor = AnchorStyles.Right;
        briTopRow.Controls.Add(_brightnessCheckBox, 0, 0);
        briTopRow.Controls.Add(_brightnessValueLabel, 1, 0);

        _brightnessSlider.Margin = new Padding(0, 2, 0, 4);
        _ddcCapabilityLabel.Margin = new Padding(0);

        briGrid.Controls.Add(briTopRow, 0, 0);
        briGrid.Controls.Add(_brightnessSlider, 0, 1);
        briGrid.Controls.Add(_ddcCapabilityLabel, 0, 2);
        brightnessPanel.Controls.Add(briGrid);

        // Row 6: Bottom Save/Discard Bar
        var bottomActionPanel = new EditorialCardPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            BackColor = EditorialTheme.SurfaceElevated,
            Borders = HairlineBorders.Top,
            Padding = new Padding(0, 12, 0, 0),
            Margin = new Padding(0)
        };

        var saveBarGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3
        };
        saveBarGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        saveBarGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        saveBarGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _dirtyStateLabel.Anchor = AnchorStyles.Left;
        _discardButton.MinimumSize = new Size(92, 32);
        _discardButton.Margin = new Padding(0, 0, 8, 0);
        _saveButton.MinimumSize = new Size(124, 32);
        _saveButton.Margin = new Padding(0);

        saveBarGrid.Controls.Add(_dirtyStateLabel, 0, 0);
        saveBarGrid.Controls.Add(_discardButton, 1, 0);
        saveBarGrid.Controls.Add(_saveButton, 2, 0);
        bottomActionPanel.Controls.Add(saveBarGrid);

        layout.Controls.Add(topRow, 0, 0);
        layout.Controls.Add(namePriorityGrid, 0, 1);
        layout.Controls.Add(procWrapper, 0, 2);
        layout.Controls.Add(dividerSection, 0, 3);
        layout.Controls.Add(overridesGrid, 0, 4);
        layout.Controls.Add(brightnessPanel, 0, 5);
        layout.Controls.Add(bottomActionPanel, 0, 6);

        container.Controls.Add(layout);
        return container;
    }

    private Control BuildFooterBar()
    {
        var footer = new EditorialCardPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            BackColor = EditorialTheme.PaperCanvas,
            Borders = HairlineBorders.Top,
            Padding = new Padding(22, 10, 22, 10)
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));

        var leftFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };

        _startWithWindowsCheckBox.Margin = new Padding(0, 3, 14, 0);
        _pauseAutoSwitchCheckBox.Margin = new Padding(0, 3, 14, 0);
        _autoRestoreCrashCheckBox.Margin = new Padding(0, 3, 14, 0);

        EditorialButton openJsonBtn = CreateButton("Open profiles.json");
        openJsonBtn.Font = _captionFont;
        openJsonBtn.MinimumSize = new Size(0, 24);
        openJsonBtn.Padding = new Padding(8, 2, 8, 2);
        openJsonBtn.Margin = new Padding(0);
        openJsonBtn.Click += (_, _) => OpenProfilesJsonInEditor();

        leftFlow.Controls.Add(_startWithWindowsCheckBox);
        leftFlow.Controls.Add(_pauseAutoSwitchCheckBox);
        leftFlow.Controls.Add(_autoRestoreCrashCheckBox);
        leftFlow.Controls.Add(openJsonBtn);

        Label creditLabel = CreateLabel(
            "Display & Profile Switcher · Editorial E-Ink · Pure Win32 & .NET 8",
            _captionFont,
            EditorialTheme.SlateSubtle);
        creditLabel.Anchor = AnchorStyles.Right;
        creditLabel.TextAlign = ContentAlignment.MiddleRight;

        grid.Controls.Add(leftFlow, 0, 0);
        grid.Controls.Add(creditLabel, 1, 0);
        footer.Controls.Add(grid);
        return footer;
    }

    private Control WrapField(string labelText, Control input, Padding margin)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            Margin = margin
        };

        Label lbl = CreateLabel(labelText, _captionFont, EditorialTheme.SlateMuted);
        lbl.Margin = new Padding(0, 0, 0, 4);
        input.Dock = DockStyle.Top;
        input.Margin = new Padding(0);

        panel.Controls.Add(lbl, 0, 0);
        panel.Controls.Add(input, 0, 1);
        return panel;
    }

    private void ConfigureSmallBarButton(EditorialButton button, Padding margin)
    {
        button.Dock = DockStyle.Fill;
        button.Font = _captionFont;
        button.MinimumSize = new Size(0, 28);
        button.Padding = new Padding(6, 3, 6, 3);
        button.Margin = margin;
    }

    private static Label CreateLabel(string text, Font font, Color color)
    {
        return new Label
        {
            Text = text,
            Font = font,
            ForeColor = color,
            AutoSize = true,
            BackColor = Color.Transparent
        };
    }

    private EditorialButton CreateButton(string text, EditorialButtonVariant variant = EditorialButtonVariant.Secondary)
    {
        return new EditorialButton
        {
            Text = text,
            Font = _bodyFont,
            Variant = variant,
            AutoSize = true
        };
    }

    private void ScaleOwnerDrawnMetrics()
    {
        float scale = DeviceDpi / 96f;
        _profileListBox.ItemHeight = Math.Max(52, (int)Math.Round(58 * scale));
        int comboItemHeight = Math.Max(22, (int)Math.Round(24 * scale));
        _monitorComboBox.ItemHeight = comboItemHeight;
        _refreshRateComboBox.ItemHeight = comboItemHeight;
        _powerPlanComboBox.ItemHeight = comboItemHeight;
        _themeComboBox.ItemHeight = comboItemHeight;
    }

    #endregion

    #region Hardware Discovery & Dynamic Dropdowns

    private void RefreshLiveHardwareQueries()
    {
        _monitors = _displayService.GetMonitors();
        _powerPlans = _powerPlanService.GetPowerPlans();
        _powerPlanNames = _powerPlans.ToDictionary(p => p.SchemeGuid, p => p.FriendlyName);

        PopulateThemeDropdown();
    }

    private void PopulateThemeDropdown()
    {
        _themeComboBox.Items.Clear();
        _themeComboBox.Items.Add(new OptionItem<bool?>(null, "Leave Untouched"));
        _themeComboBox.Items.Add(new OptionItem<bool?>(true, "Dark Mode (System & Apps)"));
        _themeComboBox.Items.Add(new OptionItem<bool?>(false, "Light Mode (System & Apps)"));
        _themeComboBox.SelectedIndex = 0;
    }

    private void PopulateMonitorDropdown(string? savedMonitorDevice)
    {
        _monitorComboBox.BeginUpdate();
        try
        {
            _monitorComboBox.Items.Clear();

            MonitorInfo? primary = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
            string primaryLabel = primary is not null
                ? $"Primary Display — {primary.FriendlyName} [{primary.ShortDeviceTag}]"
                : "Primary Display (Automatic)";

            _monitorComboBox.Items.Add(new OptionItem<string?>(null, primaryLabel));

            int selectedIndex = 0;
            bool matchedSaved = string.IsNullOrWhiteSpace(savedMonitorDevice);

            foreach (MonitorInfo mon in _monitors)
            {
                int idx = _monitorComboBox.Items.Add(new OptionItem<string?>(mon.DeviceName, mon.DisplayLabel));
                if (!matchedSaved &&
                    (string.Equals(mon.DeviceName, savedMonitorDevice, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(mon.ShortDeviceTag, savedMonitorDevice, StringComparison.OrdinalIgnoreCase)))
                {
                    selectedIndex = idx;
                    matchedSaved = true;
                }
            }

            // Preserve reference to a currently unplugged monitor without data loss
            if (!matchedSaved && !string.IsNullOrWhiteSpace(savedMonitorDevice))
            {
                selectedIndex = _monitorComboBox.Items.Add(
                    new OptionItem<string?>(savedMonitorDevice, $"{savedMonitorDevice} (Disconnected)"));
            }

            _monitorComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _monitorComboBox.EndUpdate();
        }
    }

    private void PopulateRefreshRateDropdown(string? selectedMonitorDevice, int? savedRefreshRateHz)
    {
        _refreshRateComboBox.BeginUpdate();
        try
        {
            _refreshRateComboBox.Items.Clear();
            _refreshRateComboBox.Items.Add(new OptionItem<int?>(null, "Leave Untouched"));

            MonitorInfo? targetMonitor = ResolveUiMonitor(selectedMonitorDevice);
            int selectedIndex = 0;
            bool matchedSaved = !savedRefreshRateHz.HasValue;

            if (targetMonitor is not null)
            {
                foreach (int hz in targetMonitor.SupportedRefreshRates)
                {
                    bool isCurrent = hz == targetMonitor.DisplayCurrentRefreshRateHz ||
                                     hz == targetMonitor.CurrentRefreshRateHz;
                    string label = isCurrent ? $"{hz} Hz (Current)" : $"{hz} Hz";

                    int idx = _refreshRateComboBox.Items.Add(new OptionItem<int?>(hz, label));
                    if (!matchedSaved && savedRefreshRateHz.HasValue && savedRefreshRateHz.Value == hz)
                    {
                        selectedIndex = idx;
                        matchedSaved = true;
                    }
                }
            }

            if (!matchedSaved && savedRefreshRateHz.HasValue)
            {
                selectedIndex = _refreshRateComboBox.Items.Add(
                    new OptionItem<int?>(savedRefreshRateHz.Value, $"{savedRefreshRateHz.Value} Hz (Saved)"));
            }

            _refreshRateComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _refreshRateComboBox.EndUpdate();
        }
    }

    private void PopulatePowerPlanDropdown(Guid? savedPlanGuid)
    {
        _powerPlanComboBox.BeginUpdate();
        try
        {
            _powerPlanComboBox.Items.Clear();
            _powerPlanComboBox.Items.Add(new OptionItem<Guid?>(null, "Leave Untouched"));

            int selectedIndex = 0;
            bool matchedSaved = !savedPlanGuid.HasValue;

            foreach (PowerPlanInfo plan in _powerPlans)
            {
                int idx = _powerPlanComboBox.Items.Add(new OptionItem<Guid?>(plan.SchemeGuid, plan.DisplayLabel));
                if (!matchedSaved && savedPlanGuid.HasValue && savedPlanGuid.Value == plan.SchemeGuid)
                {
                    selectedIndex = idx;
                    matchedSaved = true;
                }
            }

            if (!matchedSaved && savedPlanGuid.HasValue)
            {
                selectedIndex = _powerPlanComboBox.Items.Add(
                    new OptionItem<Guid?>(savedPlanGuid.Value, $"{savedPlanGuid.Value:D} (Not Installed)"));
            }

            _powerPlanComboBox.SelectedIndex = selectedIndex;
        }
        finally
        {
            _powerPlanComboBox.EndUpdate();
        }
    }

    private MonitorInfo? ResolveUiMonitor(string? monitorDevice)
    {
        if (string.IsNullOrWhiteSpace(monitorDevice))
        {
            return _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
        }

        return _monitors.FirstOrDefault(m =>
            string.Equals(m.DeviceName, monitorDevice, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.ShortDeviceTag, monitorDevice, StringComparison.OrdinalIgnoreCase));
    }

    private void ProbeSelectedMonitorDdcAsync(string? targetMonitorDevice)
    {
        int probeId = Interlocked.Increment(ref _ddcProbeGeneration);
        MonitorInfo? resolved = ResolveUiMonitor(targetMonitorDevice);

        if (resolved is null)
        {
            _ddcCapabilityLabel.Text = "Selected display is currently disconnected; DDC/CI brightness will apply once connected.";
            return;
        }

        string deviceName = resolved.DeviceName;
        string friendlyName = resolved.FriendlyName;
        _ddcCapabilityLabel.Text = $"Inspecting DDC/CI support on {friendlyName}...";

        _ = Task.Run(() =>
        {
            BrightnessService.BrightnessInfo? info = _brightnessService.GetBrightness(deviceName);

            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }

            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || probeId != _ddcProbeGeneration)
                    {
                        return;
                    }

                    _ddcCapabilityLabel.Text = info.HasValue
                        ? $"DDC/CI supported on {friendlyName} · Current hardware brightness: {info.Value.BrightnessPercent}%"
                        : $"DDC/CI unavailable on {friendlyName} (internal panel or disabled in monitor OSD; safely skipped)";
                });
            }
            catch (ObjectDisposedException)
            {
            }
        });
    }

    #endregion

    #region Profile Selection, Editing & Persistence

    private void WireEditorChangeTracking()
    {
        _enabledCheckBox.CheckedChanged += (_, _) => MarkEditorDirty();
        _nameTextBox.TextChanged += (_, _) => MarkEditorDirty();
        _prioritySpinner.ValueChanged += (_, _) => MarkEditorDirty();
        _processesTextBox.TextChanged += (_, _) => MarkEditorDirty();
        _refreshRateComboBox.SelectedIndexChanged += (_, _) => MarkEditorDirty();
        _powerPlanComboBox.SelectedIndexChanged += (_, _) => MarkEditorDirty();
        _themeComboBox.SelectedIndexChanged += (_, _) => MarkEditorDirty();

        _monitorComboBox.SelectedIndexChanged += (_, _) =>
        {
            string? selectedMonitor = GetSelectedOptionValue<string?>(_monitorComboBox);
            int? currentHzChoice = GetSelectedOptionValue<int?>(_refreshRateComboBox);

            bool prevSuppress = _suppressEditorEvents;
            _suppressEditorEvents = true;
            try
            {
                PopulateRefreshRateDropdown(selectedMonitor, currentHzChoice);
            }
            finally
            {
                _suppressEditorEvents = prevSuppress;
            }

            ProbeSelectedMonitorDdcAsync(selectedMonitor);
            MarkEditorDirty();
        };

        _brightnessCheckBox.CheckedChanged += (_, _) =>
        {
            bool active = _brightnessCheckBox.Checked;
            _brightnessSlider.Enabled = active;
            UpdateBrightnessReadout();
            MarkEditorDirty();
        };

        _brightnessSlider.ValueChanged += (_, _) =>
        {
            UpdateBrightnessReadout();
            MarkEditorDirty();
        };
    }

    private void UpdateBrightnessReadout()
    {
        _brightnessValueLabel.Text = _brightnessCheckBox.Checked
            ? $"{_brightnessSlider.Value}%"
            : "Leave Untouched";
        _brightnessValueLabel.ForeColor = _brightnessCheckBox.Checked
            ? EditorialTheme.InkPrimary
            : EditorialTheme.SlateMuted;
    }

    private void MarkEditorDirty()
    {
        if (_suppressEditorEvents || _selectedProfile is null)
        {
            return;
        }

        _isDirty = true;
        _dirtyStateLabel.Text = "Unsaved edits — click Save Profile to write profiles.json";
        _dirtyStateLabel.ForeColor = EditorialTheme.InkPrimary;
        UpdateActionButtonsState();
    }

    private void LoadDocumentIntoUi(ProfilesDocument doc, Guid? preserveSelectionId)
    {
        _workingDoc = new ProfilesDocument
        {
            AutoRestoreOnCrash = doc.AutoRestoreOnCrash,
            Profiles = doc.Profiles
                .Select(p => p.Clone())
                .OrderByDescending(p => p.Priority)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList()
        };

        _profileListBox.BeginUpdate();
        try
        {
            _profileListBox.Items.Clear();
            foreach (ProfileRule rule in _workingDoc.Profiles)
            {
                _profileListBox.Items.Add(rule);
            }
        }
        finally
        {
            _profileListBox.EndUpdate();
        }

        if (_workingDoc.Profiles.Count == 0)
        {
            _selectedProfile = null;
            _isDirty = false;
            ShowEmptyOrEditorPane();
            UpdateActionButtonsState();
            return;
        }

        int indexToSelect = 0;
        if (preserveSelectionId.HasValue)
        {
            int idx = _workingDoc.Profiles.FindIndex(p => p.RuntimeId == preserveSelectionId.Value);
            if (idx >= 0)
            {
                indexToSelect = idx;
            }
        }

        _profileListBox.SelectedIndex = indexToSelect;
        ShowEmptyOrEditorPane();
        UpdateActionButtonsState();
    }

    private void ShowEmptyOrEditorPane()
    {
        bool hasProfiles = _workingDoc.Profiles.Count > 0 && _selectedProfile is not null;
        _emptyStatePanel.Visible = !hasProfiles;
        _editorContentPanel.Visible = hasProfiles;
    }

    private void OnSelectedProfileChanged(object? sender, EventArgs e)
    {
        if (_profileListBox.SelectedItem is not ProfileRule chosen)
        {
            _selectedProfile = null;
            ShowEmptyOrEditorPane();
            UpdateActionButtonsState();
            return;
        }

        if (_selectedProfile is not null &&
            _selectedProfile.RuntimeId != chosen.RuntimeId &&
            _isDirty)
        {
            ApplyEditorFieldsToRule(_selectedProfile);
        }

        _selectedProfile = chosen;
        PopulateEditorFromProfile(chosen, preserveDirtyFlag: _isDirty);
        ShowEmptyOrEditorPane();
        UpdateActionButtonsState();
        _profileListBox.Invalidate();
    }

    private void PopulateEditorFromProfile(ProfileRule rule, bool preserveDirtyFlag)
    {
        _suppressEditorEvents = true;
        try
        {
            _enabledCheckBox.Checked = rule.Enabled;
            _nameTextBox.Text = rule.Name;
            _prioritySpinner.Value = rule.Priority;
            _processesTextBox.Text = string.Join(", ", rule.ProcessNames ?? Array.Empty<string>());

            PopulateMonitorDropdown(rule.TargetMonitor);
            PopulateRefreshRateDropdown(rule.TargetMonitor, rule.RefreshRateHz);
            PopulatePowerPlanDropdown(rule.PowerPlanGuid);
            SelectOptionValue(_themeComboBox, rule.DarkMode);

            if (rule.Brightness.HasValue)
            {
                _brightnessCheckBox.Checked = true;
                _brightnessSlider.Enabled = true;
                _brightnessSlider.Value = Math.Clamp(rule.Brightness.Value, 0, 100);
            }
            else
            {
                _brightnessCheckBox.Checked = false;
                _brightnessSlider.Enabled = false;
                _brightnessSlider.Value = 80;
            }

            UpdateBrightnessReadout();
            ProbeSelectedMonitorDdcAsync(rule.TargetMonitor);

            _isDirty = preserveDirtyFlag;
            _dirtyStateLabel.Text = _isDirty
                ? "Unsaved edits — click Save Profile to write profiles.json"
                : "All changes saved to profiles.json";
            _dirtyStateLabel.ForeColor = _isDirty ? EditorialTheme.InkPrimary : EditorialTheme.SlateMuted;
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    private void ApplyEditorFieldsToRule(ProfileRule target)
    {
        target.Enabled = _enabledCheckBox.Checked;
        target.Name = string.IsNullOrWhiteSpace(_nameTextBox.Text)
            ? "Unnamed Profile"
            : _nameTextBox.Text.Trim();
        target.Priority = _prioritySpinner.Value;

        target.ProcessNames = (_processesTextBox.Text ?? string.Empty)
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        target.TargetMonitor = GetSelectedOptionValue<string?>(_monitorComboBox);
        target.RefreshRateHz = GetSelectedOptionValue<int?>(_refreshRateComboBox);
        target.PowerPlanGuid = GetSelectedOptionValue<Guid?>(_powerPlanComboBox);
        target.DarkMode = GetSelectedOptionValue<bool?>(_themeComboBox);
        target.Brightness = _brightnessCheckBox.Checked ? _brightnessSlider.Value : null;
    }

    private void CommitAndSaveCurrentProfile()
    {
        if (_selectedProfile is not null)
        {
            ApplyEditorFieldsToRule(_selectedProfile);
        }

        Guid? selectedId = _selectedProfile?.RuntimeId;
        _isDirty = false;
        _profileManager.SaveProfiles(_workingDoc);

        LoadDocumentIntoUi(_workingDoc, selectedId);
        _dirtyStateLabel.Text = $"Saved to profiles.json at {DateTime.Now:HH:mm:ss}";
        _dirtyStateLabel.ForeColor = EditorialTheme.SlateMuted;
        UpdateActionButtonsState();
    }

    private void DiscardUnsavedChanges()
    {
        Guid? selectedId = _selectedProfile?.RuntimeId;
        _isDirty = false;
        LoadDocumentIntoUi(_profileManager.CurrentDocument, selectedId);
        _dirtyStateLabel.Text = "Reverted unsaved edits";
        _dirtyStateLabel.ForeColor = EditorialTheme.SlateMuted;
        UpdateActionButtonsState();
    }

    private void CreateNewProfile()
    {
        if (_selectedProfile is not null && _isDirty)
        {
            ApplyEditorFieldsToRule(_selectedProfile);
        }

        int nextPriority = _workingDoc.Profiles.Count > 0
            ? _workingDoc.Profiles.Max(p => p.Priority) + 10
            : 100;

        var created = new ProfileRule
        {
            Name = $"Profile {_workingDoc.Profiles.Count + 1}",
            Enabled = true,
            Priority = nextPriority,
            ProcessNames = Array.Empty<string>()
        };

        _workingDoc.Profiles.Add(created);
        _isDirty = false;
        _profileManager.SaveProfiles(_workingDoc);
        LoadDocumentIntoUi(_workingDoc, created.RuntimeId);
        _nameTextBox.Focus();
    }

    private void DuplicateSelectedProfile()
    {
        if (_selectedProfile is null)
        {
            return;
        }

        ApplyEditorFieldsToRule(_selectedProfile);
        ProfileRule copy = _selectedProfile.Clone();
        copy.RuntimeId = Guid.NewGuid();
        copy.Name = $"{copy.Name} (Copy)";

        _workingDoc.Profiles.Add(copy);
        _isDirty = false;
        _profileManager.SaveProfiles(_workingDoc);
        LoadDocumentIntoUi(_workingDoc, copy.RuntimeId);
    }

    private void DeleteSelectedProfile()
    {
        if (_selectedProfile is null)
        {
            return;
        }

        DialogResult confirm = MessageBox.Show(
            this,
            $"Delete profile \"{_selectedProfile.Name}\"?",
            "Delete Profile Rule",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        _workingDoc.Profiles.RemoveAll(p => p.RuntimeId == _selectedProfile.RuntimeId);
        _selectedProfile = null;
        _isDirty = false;
        _profileManager.SaveProfiles(_workingDoc);
        LoadDocumentIntoUi(_workingDoc, preserveSelectionId: null);
    }

    private void ToggleManualPinForSelected()
    {
        if (_selectedProfile is null)
        {
            return;
        }

        if (_isDirty)
        {
            CommitAndSaveCurrentProfile();
        }

        if (_selectedProfile is null)
        {
            return;
        }

        ProfileStatusSnapshot status = _profileManager.CurrentStatus;
        bool isAlreadyPinned = status.Mode == OverrideMode.ManualProfile &&
                               status.ActiveProfile is not null &&
                               string.Equals(status.ActiveProfile.Name, _selectedProfile.Name, StringComparison.OrdinalIgnoreCase);

        if (isAlreadyPinned)
        {
            _profileManager.SetAutomaticMode();
        }
        else
        {
            _profileManager.SetManualProfileOverride(_selectedProfile);
        }

        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        bool hasSelection = _selectedProfile is not null;
        _duplicateButton.Enabled = hasSelection;
        _deleteButton.Enabled = hasSelection;
        _testProfileButton.Enabled = hasSelection;
        _discardButton.Enabled = _isDirty;
        _saveButton.Enabled = hasSelection;

        if (hasSelection && _selectedProfile is not null)
        {
            ProfileStatusSnapshot status = _profileManager.CurrentStatus;
            bool isPinned = status.Mode == OverrideMode.ManualProfile &&
                            status.ActiveProfile is not null &&
                            string.Equals(status.ActiveProfile.Name, _selectedProfile.Name, StringComparison.OrdinalIgnoreCase);
            _testProfileButton.Text = isPinned ? "Unpin Manual" : "Pin Manual";
        }
        else
        {
            _testProfileButton.Text = "Pin Manual";
        }
    }

    #endregion

    #region Process Picker, List Owner-Draw & Live Events

    private void OnPickRunningProcessClicked(object? sender, EventArgs e)
    {
        _processPickerMenu.Items.Clear();

        IReadOnlyList<string> candidates = ProcessWatcherService.GetRunningCandidateExecutables();
        if (candidates.Count == 0)
        {
            var emptyItem = new ToolStripMenuItem("No user processes detected") { Enabled = false };
            _processPickerMenu.Items.Add(emptyItem);
        }
        else
        {
            int shown = 0;
            foreach (string exe in candidates)
            {
                if (shown++ >= 28)
                {
                    break;
                }

                var item = new ToolStripMenuItem(exe);
                item.Click += (_, _) => AppendExecutableToInput(exe);
                _processPickerMenu.Items.Add(item);
            }
        }

        _processPickerMenu.Show(_pickProcessButton, new Point(0, _pickProcessButton.Height));
    }

    private void AppendExecutableToInput(string exeName)
    {
        List<string> existing = (_processesTextBox.Text ?? string.Empty)
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        string normTarget = ProfileRule.NormalizeProcessName(exeName);
        bool alreadyListed = existing.Any(e =>
            string.Equals(ProfileRule.NormalizeProcessName(e), normTarget, StringComparison.OrdinalIgnoreCase));

        if (!alreadyListed)
        {
            existing.Add(exeName);
            _processesTextBox.Text = string.Join(", ", existing);
        }
    }

    private void OnDrawProfileListItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _profileListBox.Items.Count)
        {
            return;
        }

        if (_profileListBox.Items[e.Index] is not ProfileRule rule)
        {
            return;
        }

        Graphics g = e.Graphics;
        Rectangle bounds = e.Bounds;
        bool isSelected = (e.State & DrawItemState.Selected) != 0;

        ProfileStatusSnapshot liveStatus = _profileManager.CurrentStatus;
        bool isLiveActive = liveStatus.ActiveProfile is not null &&
                            string.Equals(liveStatus.ActiveProfile.Name, rule.Name, StringComparison.OrdinalIgnoreCase);

        Color fill = isSelected ? EditorialTheme.SurfaceHover : EditorialTheme.SurfaceElevated;
        using (var bgBrush = new SolidBrush(fill))
        {
            g.FillRectangle(bgBrush, bounds);
        }

        // Left selection accent bar in deep ink
        if (isSelected)
        {
            using var accentBrush = new SolidBrush(EditorialTheme.InkPrimary);
            g.FillRectangle(accentBrush, bounds.X, bounds.Y, 3, bounds.Height);
        }

        // Bottom 1px hairline rule
        using (var sepPen = new Pen(EditorialTheme.HairlineBorder, 1f))
        {
            g.DrawLine(sepPen, bounds.X + 10, bounds.Bottom - 1, bounds.Right - 10, bounds.Bottom - 1);
        }

        int padX = bounds.X + 14;
        int rightEdge = bounds.Right - 12;

        string badgeText = isLiveActive ? $"● ACTIVE · P{rule.Priority}" : $"P{rule.Priority}";
        Size badgeSize = TextRenderer.MeasureText(g, badgeText, _captionFont);
        Rectangle badgeRect = new(rightEdge - badgeSize.Width, bounds.Y + 9, badgeSize.Width + 2, badgeSize.Height);

        TextRenderer.DrawText(
            g,
            badgeText,
            _captionFont,
            badgeRect,
            isLiveActive ? EditorialTheme.InkPrimary : EditorialTheme.SlateSubtle,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        string displayTitle = rule.Enabled ? rule.Name : $"{rule.Name} (Disabled)";
        Color titleColor = rule.Enabled ? EditorialTheme.InkPrimary : EditorialTheme.SlateSubtle;
        Rectangle titleRect = new(padX, bounds.Y + 8, Math.Max(40, badgeRect.Left - padX - 8), 22);

        TextRenderer.DrawText(
            g,
            displayTitle,
            _bodyBoldFont,
            titleRect,
            titleColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        int procCount = rule.GetNormalizedProcessNames().Count;
        string procSuffix = procCount == 1 ? "1 app" : $"{procCount} apps";
        string summary = $"{rule.BuildOverrideSummary(id => _powerPlanNames.GetValueOrDefault(id))}  ·  {procSuffix}";
        Rectangle subRect = new(padX, bounds.Y + 30, Math.Max(40, rightEdge - padX), 20);

        TextRenderer.DrawText(
            g,
            summary,
            _captionFont,
            subRect,
            EditorialTheme.SlateMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void SyncGlobalToggles()
    {
        _suppressEditorEvents = true;
        try
        {
            _startWithWindowsCheckBox.Checked = _configService.IsStartWithWindowsEnabled();
            _pauseAutoSwitchCheckBox.Checked = _profileManager.CurrentStatus.IsAutoSwitchPaused;
            _autoRestoreCrashCheckBox.Checked = _workingDoc.AutoRestoreOnCrash;
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    private void OnStartWithWindowsToggled(object? sender, EventArgs e)
    {
        if (_suppressEditorEvents)
        {
            return;
        }

        bool ok = _configService.SetStartWithWindows(_startWithWindowsCheckBox.Checked);
        if (!ok)
        {
            _dirtyStateLabel.Text = "Could not update HKCU Run startup registry key.";
        }
    }

    private void OnPauseAutoSwitchToggled(object? sender, EventArgs e)
    {
        if (_suppressEditorEvents)
        {
            return;
        }

        _profileManager.SetAutoSwitchPaused(_pauseAutoSwitchCheckBox.Checked);
    }

    private void OnAutoRestoreCrashToggled(object? sender, EventArgs e)
    {
        if (_suppressEditorEvents)
        {
            return;
        }

        _workingDoc.AutoRestoreOnCrash = _autoRestoreCrashCheckBox.Checked;
        if (!_isDirty)
        {
            _profileManager.SaveProfiles(_workingDoc);
        }
    }

    private void OpenProfilesJsonInEditor()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _configService.ProfilesFilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"Unable to open {_configService.ProfilesFilePath}:\n{ex.Message}",
                "Open Configuration",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private void OnManagerStatusChanged(object? sender, ProfileStatusSnapshot snapshot)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    ApplyLiveStatus(snapshot);
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnManagerProfilesUpdated(object? sender, ProfilesDocument updatedDoc)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                if (_isDirty)
                {
                    _dirtyStateLabel.Text = "External changes detected in profiles.json (click Discard to load them).";
                    return;
                }

                Guid? currentId = _selectedProfile?.RuntimeId;
                LoadDocumentIntoUi(updatedDoc, currentId);
                SyncGlobalToggles();
                _dirtyStateLabel.Text = "Live-reloaded profiles.json";
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnManagerNotification(object? sender, string message)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed)
                {
                    _dirtyStateLabel.Text = message;
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ApplyLiveStatus(ProfileStatusSnapshot status)
    {
        bool isActive = status.ActiveProfile is not null;
        _statusBadge.UpdateStatus(status.StatusHeadline, isActive);
        _statusDetailLabel.Text = status.StatusDetail;

        bool prev = _suppressEditorEvents;
        _suppressEditorEvents = true;
        try
        {
            _pauseAutoSwitchCheckBox.Checked = status.IsAutoSwitchPaused;
        }
        finally
        {
            _suppressEditorEvents = prev;
        }

        UpdateActionButtonsState();
        _profileListBox.Invalidate();
    }

    #endregion

    #region Helpers & Nested Editorial Controls

    private static T GetSelectedOptionValue<T>(ComboBox comboBox)
    {
        if (comboBox.SelectedItem is OptionItem<T> opt)
        {
            return opt.Value;
        }

        return default!;
    }

    private static void SelectOptionValue<T>(ComboBox comboBox, T targetValue)
    {
        for (int i = 0; i < comboBox.Items.Count; i++)
        {
            if (comboBox.Items[i] is OptionItem<T> opt &&
                EqualityComparer<T>.Default.Equals(opt.Value, targetValue))
            {
                comboBox.SelectedIndex = i;
                return;
            }
        }

        if (comboBox.Items.Count > 0)
        {
            comboBox.SelectedIndex = 0;
        }
    }

    private sealed record OptionItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// Flat Editorial E-Ink integer priority control (- / value / +) replacing Win32 NumericUpDown.
    /// </summary>
    private sealed class EditorialPrioritySpinner : UserControl
    {
        private readonly TextBox _input;
        private int _value = 100;
        private bool _hasFocus;
        private bool _updatingText;

        public event EventHandler? ValueChanged;

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Clamp(value, -999, 9999);
                _value = clamped;
                _updatingText = true;
                _input.Text = clamped.ToString();
                _updatingText = false;
            }
        }

        public EditorialPrioritySpinner(Font inputFont, Font buttonFont)
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            Height = 31;
            BackColor = EditorialTheme.SurfaceElevated;
            Padding = new Padding(1);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28f));

            var minusBtn = new EditorialButton
            {
                Text = "−",
                Font = buttonFont,
                Dock = DockStyle.Fill,
                MinimumSize = Size.Empty,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            minusBtn.Click += (_, _) => StepValue(-10);

            var plusBtn = new EditorialButton
            {
                Text = "+",
                Font = buttonFont,
                Dock = DockStyle.Fill,
                MinimumSize = Size.Empty,
                Padding = Padding.Empty,
                Margin = Padding.Empty
            };
            plusBtn.Click += (_, _) => StepValue(10);

            _input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = EditorialTheme.SurfaceElevated,
                ForeColor = EditorialTheme.InkPrimary,
                Font = inputFont,
                TextAlign = HorizontalAlignment.Center,
                Text = "100",
                Anchor = AnchorStyles.Left | AnchorStyles.Right
            };

            _input.GotFocus += (_, _) =>
            {
                _hasFocus = true;
                Invalidate();
            };

            _input.LostFocus += (_, _) =>
            {
                _hasFocus = false;
                if (!int.TryParse(_input.Text.Trim(), out int parsed))
                {
                    Value = _value;
                }
                else
                {
                    SetAndNotify(parsed);
                }
                Invalidate();
            };

            _input.TextChanged += (_, _) =>
            {
                if (_updatingText)
                {
                    return;
                }

                if (int.TryParse(_input.Text.Trim(), out int parsed))
                {
                    int clamped = Math.Clamp(parsed, -999, 9999);
                    if (clamped != _value)
                    {
                        _value = clamped;
                        ValueChanged?.Invoke(this, EventArgs.Empty);
                    }
                }
            };

            grid.Controls.Add(minusBtn, 0, 0);
            grid.Controls.Add(_input, 1, 0);
            grid.Controls.Add(plusBtn, 2, 0);
            Controls.Add(grid);
        }

        private void StepValue(int delta)
        {
            SetAndNotify(_value + delta);
        }

        private void SetAndNotify(int next)
        {
            int clamped = Math.Clamp(next, -999, 9999);
            bool changed = clamped != _value;
            Value = clamped;
            if (changed)
            {
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Color border = _hasFocus ? EditorialTheme.InkPrimary : EditorialTheme.HairlineBorder;
            using var pen = new Pen(border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    #endregion
}
