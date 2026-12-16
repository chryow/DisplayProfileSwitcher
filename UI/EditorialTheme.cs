using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Drawing.Drawing2D;
using System.Reflection;

namespace DisplayProfileSwitcher.UI;

/// <summary>
/// Editorial E-Ink visual design tokens and bespoke flat, hairline-bordered WinForms controls.
/// Palette: Warm paper canvas (#F7F5F0), deep ink charcoal (#1A1A1A), muted slate (#5C5C5C), 1px hairline (#D8D4CC).
/// </summary>
public static class EditorialTheme
{
    // Core Editorial E-Ink Palette
    public static readonly Color PaperCanvas = Color.FromArgb(247, 245, 240);      // #F7F5F0
    public static readonly Color SurfaceElevated = Color.FromArgb(253, 252, 249);  // #FDFCF9
    public static readonly Color SurfaceHover = Color.FromArgb(239, 236, 228);     // #EFECE4
    public static readonly Color SurfacePressed = Color.FromArgb(229, 225, 215);   // #E5E1D7
    public static readonly Color InkPrimary = Color.FromArgb(26, 26, 26);          // #1A1A1A
    public static readonly Color InkHover = Color.FromArgb(50, 50, 50);            // #323232
    public static readonly Color SlateMuted = Color.FromArgb(92, 92, 92);          // #5C5C5C
    public static readonly Color SlateSubtle = Color.FromArgb(130, 126, 117);      // #827E75
    public static readonly Color HairlineBorder = Color.FromArgb(216, 212, 204);   // #D8D4CC
    public static readonly Color DisabledInk = Color.FromArgb(168, 164, 156);      // #A8A49C
    public static readonly Color DangerInk = Color.FromArgb(140, 45, 45);          // #8C2D2D
    public static readonly Color DangerHoverFill = Color.FromArgb(248, 238, 236);  // #F8EEEC

    public static Icon LoadApplicationIcon()
    {
        try
        {
            Assembly asm = typeof(EditorialTheme).Assembly;
            using Stream? stream = asm.GetManifestResourceStream("DisplayProfileSwitcher.Assets.app.ico");
            if (stream is not null)
            {
                return new Icon(stream);
            }
        }
        catch
        {
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    public static Font CreateMastheadFont(float sizePt = 15f)
    {
        return TryCreateFont("Georgia", sizePt, FontStyle.Bold);
    }

    public static Font CreateSectionFont(float sizePt = 8.25f)
    {
        return TryCreateFont("Segoe UI Semibold", sizePt, FontStyle.Bold);
    }

    public static Font CreateBodyFont(float sizePt = 9.5f, FontStyle style = FontStyle.Regular)
    {
        return TryCreateFont("Segoe UI", sizePt, style);
    }

    public static Font CreateMonoFont(float sizePt = 9.25f)
    {
        return TryCreateFont("Consolas", sizePt, FontStyle.Regular);
    }

    private static Font TryCreateFont(string familyName, float sizePt, FontStyle style)
    {
        try
        {
            return new Font(familyName, sizePt, style, GraphicsUnit.Point);
        }
        catch
        {
            return new Font(SystemFonts.DefaultFont.FontFamily, sizePt, style, GraphicsUnit.Point);
        }
    }
}

public enum EditorialButtonVariant
{
    Secondary,
    Primary,
    Danger
}

/// <summary>
/// Tactile flat button rendered in the Editorial E-Ink palette with 1px hairline borders.
/// </summary>
public sealed class EditorialButton : Button
{
    private EditorialButtonVariant _variant = EditorialButtonVariant.Secondary;
    private bool _isHovered;
    private bool _isPressed;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public EditorialButtonVariant Variant
    {
        get => _variant;
        set
        {
            _variant = value;
            Invalidate();
        }
    }

    public EditorialButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        BackColor = EditorialTheme.SurfaceElevated;
        ForeColor = EditorialTheme.InkPrimary;
        Padding = new Padding(12, 5, 12, 5);
        MinimumSize = new Size(0, 30);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _isHovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _isHovered = false;
        _isPressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        base.OnMouseDown(mevent);
        if (mevent.Button == MouseButtons.Left)
        {
            _isPressed = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        base.OnMouseUp(mevent);
        _isPressed = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        Color fill;
        Color border;
        Color text;

        if (!Enabled)
        {
            fill = EditorialTheme.PaperCanvas;
            border = EditorialTheme.HairlineBorder;
            text = EditorialTheme.DisabledInk;
        }
        else
        {
            switch (_variant)
            {
                case EditorialButtonVariant.Primary:
                    fill = _isPressed
                        ? Color.Black
                        : (_isHovered ? EditorialTheme.InkHover : EditorialTheme.InkPrimary);
                    border = EditorialTheme.InkPrimary;
                    text = EditorialTheme.PaperCanvas;
                    break;

                case EditorialButtonVariant.Danger:
                    fill = _isPressed || _isHovered
                        ? EditorialTheme.DangerHoverFill
                        : EditorialTheme.SurfaceElevated;
                    border = _isHovered || _isPressed
                        ? EditorialTheme.DangerInk
                        : EditorialTheme.HairlineBorder;
                    text = EditorialTheme.DangerInk;
                    break;

                case EditorialButtonVariant.Secondary:
                default:
                    fill = _isPressed
                        ? EditorialTheme.SurfacePressed
                        : (_isHovered ? EditorialTheme.SurfaceHover : EditorialTheme.SurfaceElevated);
                    border = _isHovered || Focused
                        ? EditorialTheme.InkPrimary
                        : EditorialTheme.HairlineBorder;
                    text = EditorialTheme.InkPrimary;
                    break;
            }
        }

        using (var fillBrush = new SolidBrush(fill))
        {
            g.FillRectangle(fillBrush, ClientRectangle);
        }

        using (var borderPen = new Pen(border, 1f))
        {
            g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        }

        if (Focused && ShowFocusCues && Enabled)
        {
            Color cueColor = _variant == EditorialButtonVariant.Primary
                ? EditorialTheme.PaperCanvas
                : EditorialTheme.SlateMuted;
            using var focusPen = new Pen(cueColor, 1f) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(focusPen, 3, 3, Math.Max(1, Width - 7), Math.Max(1, Height - 7));
        }

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            ClientRectangle,
            text,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);
    }
}

[Flags]
public enum HairlineBorders
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    All = Left | Top | Right | Bottom
}

/// <summary>
/// Paper card or structural divider panel with crisp 1px #D8D4CC hairline borders.
/// </summary>
public sealed class EditorialCardPanel : Panel
{
    private HairlineBorders _borders = HairlineBorders.All;
    private Color _borderColor = EditorialTheme.HairlineBorder;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public HairlineBorders Borders
    {
        get => _borders;
        set
        {
            _borders = value;
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            _borderColor = value;
            Invalidate();
        }
    }

    public EditorialCardPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        BackColor = EditorialTheme.SurfaceElevated;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_borders == HairlineBorders.None || Width <= 0 || Height <= 0)
        {
            return;
        }

        using var pen = new Pen(_borderColor, 1f);
        if (_borders == HairlineBorders.All)
        {
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            return;
        }

        if ((_borders & HairlineBorders.Top) != 0)
        {
            e.Graphics.DrawLine(pen, 0, 0, Width - 1, 0);
        }

        if ((_borders & HairlineBorders.Bottom) != 0)
        {
            e.Graphics.DrawLine(pen, 0, Height - 1, Width - 1, Height - 1);
        }

        if ((_borders & HairlineBorders.Left) != 0)
        {
            e.Graphics.DrawLine(pen, 0, 0, 0, Height - 1);
        }

        if ((_borders & HairlineBorders.Right) != 0)
        {
            e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height - 1);
        }
    }
}

/// <summary>
/// Wraps a borderless TextBox in a 1px hairline-bordered elevated paper container that highlights on focus.
/// </summary>
public sealed class EditorialTextBox : UserControl
{
    private readonly TextBox _innerTextBox;
    private bool _hasFocus;

    [AllowNull]
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public override string Text
    {
        get => _innerTextBox.Text;
        set => _innerTextBox.Text = value ?? string.Empty;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _innerTextBox.PlaceholderText;
        set => _innerTextBox.PlaceholderText = value;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Font InputFont
    {
        get => _innerTextBox.Font;
        set
        {
            _innerTextBox.Font = value;
            AdjustHeight();
        }
    }

    public new event EventHandler? TextChanged
    {
        add => _innerTextBox.TextChanged += value;
        remove => _innerTextBox.TextChanged -= value;
    }

    public EditorialTextBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        BackColor = EditorialTheme.SurfaceElevated;
        Padding = new Padding(8, 6, 8, 5);
        Height = 31;

        _innerTextBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = EditorialTheme.SurfaceElevated,
            ForeColor = EditorialTheme.InkPrimary,
            Dock = DockStyle.Fill
        };

        _innerTextBox.GotFocus += (_, _) =>
        {
            _hasFocus = true;
            Invalidate();
        };

        _innerTextBox.LostFocus += (_, _) =>
        {
            _hasFocus = false;
            Invalidate();
        };

        Controls.Add(_innerTextBox);
        Click += (_, _) => _innerTextBox.Focus();
    }

    private void AdjustHeight()
    {
        int preferred = _innerTextBox.PreferredHeight + Padding.Vertical + 2;
        if (Height < preferred)
        {
            Height = preferred;
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Color bg = Enabled ? EditorialTheme.SurfaceElevated : EditorialTheme.PaperCanvas;
        BackColor = bg;
        _innerTextBox.BackColor = bg;
        _innerTextBox.Enabled = Enabled;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Color border = _hasFocus ? EditorialTheme.InkPrimary : EditorialTheme.HairlineBorder;
        using var pen = new Pen(border, 1f);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>
/// Custom flat owner-drawn ComboBox without classic Win32 3D gray borders or neon blue selection bars.
/// </summary>
public sealed class EditorialComboBox : ComboBox
{
    private const int WM_PAINT = 0x000F;
    private bool _isHovered;

    public EditorialComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = EditorialTheme.SurfaceElevated;
        ForeColor = EditorialTheme.InkPrimary;
        ItemHeight = 24;
        DropDownHeight = 260;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _isHovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _isHovered = false;
        Invalidate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count)
        {
            return;
        }

        bool isSelectedDropdownItem = (e.State & DrawItemState.Selected) != 0 &&
                                      (e.State & DrawItemState.ComboBoxEdit) == 0;

        Color bg = isSelectedDropdownItem
            ? EditorialTheme.InkPrimary
            : EditorialTheme.SurfaceElevated;

        Color fg = isSelectedDropdownItem
            ? EditorialTheme.PaperCanvas
            : (Enabled ? EditorialTheme.InkPrimary : EditorialTheme.DisabledInk);

        using (var bgBrush = new SolidBrush(bg))
        {
            e.Graphics.FillRectangle(bgBrush, e.Bounds);
        }

        string text = GetItemText(Items[e.Index]) ?? string.Empty;
        Rectangle textRect = new(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 16), e.Bounds.Height);

        TextRenderer.DrawText(
            e.Graphics,
            text,
            Font,
            textRect,
            fg,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        if (m.Msg == WM_PAINT)
        {
            using Graphics g = Graphics.FromHwnd(Handle);
            Color bg = Enabled
                ? (_isHovered ? EditorialTheme.SurfaceHover : EditorialTheme.SurfaceElevated)
                : EditorialTheme.PaperCanvas;
            Color border = (Focused || DroppedDown || _isHovered) && Enabled
                ? EditorialTheme.InkPrimary
                : EditorialTheme.HairlineBorder;
            Color fg = Enabled ? EditorialTheme.InkPrimary : EditorialTheme.DisabledInk;

            using (var bgBrush = new SolidBrush(bg))
            {
                g.FillRectangle(bgBrush, ClientRectangle);
            }

            using (var borderPen = new Pen(border, 1f))
            {
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }

            string selectedText = SelectedIndex >= 0 && SelectedIndex < Items.Count
                ? (GetItemText(Items[SelectedIndex]) ?? string.Empty)
                : string.Empty;

            int arrowZoneWidth = 26;
            Rectangle textRect = new(8, 1, Math.Max(1, Width - arrowZoneWidth - 10), Height - 2);
            TextRenderer.DrawText(
                g,
                selectedText,
                Font,
                textRect,
                fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

            // Crisp vector chevron
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int cx = Width - (arrowZoneWidth / 2) - 1;
            int cy = Height / 2;
            using var chevronPen = new Pen(Enabled ? EditorialTheme.SlateMuted : EditorialTheme.DisabledInk, 1.5f);
            g.DrawLines(chevronPen, new Point[]
            {
                new(cx - 4, cy - 2),
                new(cx, cy + 2),
                new(cx + 4, cy - 2)
            });
        }
    }
}

/// <summary>
/// Custom flat E-Ink checkbox with crisp ink fill and geometric checkmark.
/// </summary>
public sealed class EditorialCheckBox : CheckBox
{
    private bool _isHovered;

    public EditorialCheckBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
        ForeColor = EditorialTheme.InkPrimary;
        AutoSize = true;
    }

    protected override void OnMouseEnter(EventArgs eventargs)
    {
        base.OnMouseEnter(eventargs);
        _isHovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs eventargs)
    {
        base.OnMouseLeave(eventargs);
        _isHovered = false;
        Invalidate();
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        int boxSize = (int)Math.Round(15 * (DeviceDpi / 96f));
        int gap = (int)Math.Round(8 * (DeviceDpi / 96f));
        Size textSize = TextRenderer.MeasureText(Text, Font);
        return new Size(boxSize + gap + textSize.Width + 4, Math.Max(boxSize + 4, textSize.Height + 4));
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        Graphics g = pevent.Graphics;
        Color parentBg = Parent?.BackColor ?? EditorialTheme.PaperCanvas;
        using (var clearBrush = new SolidBrush(parentBg))
        {
            g.FillRectangle(clearBrush, ClientRectangle);
        }

        float scale = DeviceDpi / 96f;
        int boxSize = Math.Max(14, (int)Math.Round(15 * scale));
        int gap = Math.Max(6, (int)Math.Round(8 * scale));
        int boxY = (Height - boxSize) / 2;
        Rectangle boxRect = new(1, boxY, boxSize, boxSize);

        Color boxFill = !Enabled
            ? EditorialTheme.PaperCanvas
            : (Checked ? EditorialTheme.InkPrimary : (_isHovered ? EditorialTheme.SurfaceHover : EditorialTheme.SurfaceElevated));
        Color boxBorder = !Enabled
            ? EditorialTheme.HairlineBorder
            : (Checked || _isHovered || Focused ? EditorialTheme.InkPrimary : EditorialTheme.SlateMuted);

        using (var fillBrush = new SolidBrush(boxFill))
        {
            g.FillRectangle(fillBrush, boxRect);
        }

        using (var borderPen = new Pen(boxBorder, 1f))
        {
            g.DrawRectangle(borderPen, boxRect);
        }

        if (Checked)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color checkColor = Enabled ? EditorialTheme.PaperCanvas : EditorialTheme.DisabledInk;
            using var checkPen = new Pen(checkColor, Math.Max(1.6f, 1.6f * scale))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLines(checkPen,
            [
                new PointF(boxRect.Left + boxSize * 0.22f, boxRect.Top + boxSize * 0.52f),
                new PointF(boxRect.Left + boxSize * 0.43f, boxRect.Top + boxSize * 0.74f),
                new PointF(boxRect.Left + boxSize * 0.78f, boxRect.Top + boxSize * 0.26f)
            ]);
            g.SmoothingMode = SmoothingMode.Default;
        }

        Rectangle textRect = new(
            boxRect.Right + gap,
            0,
            Math.Max(1, Width - boxRect.Right - gap),
            Height);

        Color textColor = Enabled ? ForeColor : EditorialTheme.DisabledInk;
        TextRenderer.DrawText(
            g,
            Text,
            Font,
            textRect,
            textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

/// <summary>
/// Minimalist hairline slider control (0-100%) replacing the legacy Win32 TrackBar.
/// </summary>
public sealed class EditorialSlider : Control
{
    private int _minimum;
    private int _maximum = 100;
    private int _value = 75;
    private bool _isDragging;

    public event EventHandler? ValueChanged;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum
    {
        get => _minimum;
        set
        {
            _minimum = value;
            if (_value < _minimum)
            {
                Value = _minimum;
            }
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set
        {
            _maximum = Math.Max(_minimum + 1, value);
            if (_value > _maximum)
            {
                Value = _maximum;
            }
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped)
            {
                return;
            }

            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public EditorialSlider()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);

        Height = 28;
        Cursor = Cursors.Hand;
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End
               || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled)
        {
            return;
        }

        switch (e.KeyCode)
        {
            case Keys.Left:
            case Keys.Down:
                Value -= 1;
                e.Handled = true;
                break;
            case Keys.Right:
            case Keys.Up:
                Value += 1;
                e.Handled = true;
                break;
            case Keys.PageDown:
                Value -= 10;
                e.Handled = true;
                break;
            case Keys.PageUp:
                Value += 10;
                e.Handled = true;
                break;
            case Keys.Home:
                Value = Minimum;
                e.Handled = true;
                break;
            case Keys.End:
                Value = Maximum;
                e.Handled = true;
                break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!Enabled)
        {
            return;
        }

        Value += e.Delta > 0 ? 2 : -2;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Enabled || e.Button != MouseButtons.Left)
        {
            return;
        }

        Focus();
        _isDragging = true;
        Capture = true;
        UpdateValueFromX(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_isDragging && Enabled)
        {
            UpdateValueFromX(e.X);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_isDragging)
        {
            _isDragging = false;
            Capture = false;
        }
    }

    private void UpdateValueFromX(int mouseX)
    {
        int pad = 8;
        int trackWidth = Math.Max(1, Width - (pad * 2));
        double ratio = Math.Clamp((mouseX - pad) / (double)trackWidth, 0.0, 1.0);
        Value = _minimum + (int)Math.Round(ratio * (_maximum - _minimum));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        Color bg = Parent?.BackColor ?? EditorialTheme.SurfaceElevated;
        using (var bgBrush = new SolidBrush(bg))
        {
            g.FillRectangle(bgBrush, ClientRectangle);
        }

        int pad = 8;
        int trackWidth = Math.Max(1, Width - (pad * 2));
        int cy = Height / 2;
        double ratio = (_value - _minimum) / (double)Math.Max(1, _maximum - _minimum);
        int thumbX = pad + (int)Math.Round(ratio * trackWidth);

        Color inactiveTrack = EditorialTheme.HairlineBorder;
        Color activeTrack = Enabled ? EditorialTheme.InkPrimary : EditorialTheme.DisabledInk;

        using (var basePen = new Pen(inactiveTrack, 2f))
        {
            g.DrawLine(basePen, pad, cy, pad + trackWidth, cy);
        }

        using (var activePen = new Pen(activeTrack, 2f))
        {
            g.DrawLine(activePen, pad, cy, thumbX, cy);
        }

        // Tactile square-ink editorial thumb
        int thumbSize = 12;
        Rectangle thumbRect = new(thumbX - (thumbSize / 2), cy - (thumbSize / 2), thumbSize, thumbSize);
        using (var thumbBrush = new SolidBrush(activeTrack))
        {
            g.FillRectangle(thumbBrush, thumbRect);
        }

        if (Focused && Enabled)
        {
            using var focusPen = new Pen(EditorialTheme.PaperCanvas, 1f);
            g.DrawRectangle(focusPen, thumbRect.X + 2, thumbRect.Y + 2, thumbSize - 5, thumbSize - 5);
        }
    }
}

/// <summary>
/// Live Editorial E-Ink status badge (inverted ink fill when active; muted hairline pill when standby).
/// </summary>
public sealed class EditorialStatusBadge : Control
{
    private bool _isActive;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            Invalidate();
        }
    }

    public EditorialStatusBadge()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);

        Height = 26;
        Width = 220;
    }

    public void UpdateStatus(string text, bool isActive)
    {
        _isActive = isActive;
        Text = text;

        Size measured = TextRenderer.MeasureText(text, Font);
        Width = Math.Clamp(measured.Width + 24, 130, 340);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = _isActive ? EditorialTheme.InkPrimary : EditorialTheme.SurfaceHover;
        Color border = _isActive ? EditorialTheme.InkPrimary : EditorialTheme.HairlineBorder;
        Color fg = _isActive ? EditorialTheme.PaperCanvas : EditorialTheme.InkPrimary;

        using (var fillBrush = new SolidBrush(fill))
        {
            e.Graphics.FillRectangle(fillBrush, ClientRectangle);
        }

        using (var borderPen = new Pen(border, 1f))
        {
            e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Text,
            Font,
            ClientRectangle,
            fg,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);
    }
}

/// <summary>
/// Styles ContextMenuStrip (both System Tray menu and process quick-picker) in the Editorial E-Ink palette.
/// </summary>
public sealed class EditorialContextMenuRenderer : ToolStripProfessionalRenderer
{
    public EditorialContextMenuRenderer() : base(new EditorialColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (!e.Item.Enabled)
        {
            e.TextColor = EditorialTheme.SlateMuted;
        }
        else
        {
            e.TextColor = EditorialTheme.InkPrimary;
        }

        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(EditorialTheme.HairlineBorder, 1f);
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle r = e.ImageRectangle;

        using var pen = new Pen(EditorialTheme.InkPrimary, 1.8f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        g.DrawLines(pen,
        [
            new PointF(r.Left + r.Width * 0.20f, r.Top + r.Height * 0.54f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.26f)
        ]);
    }

    private sealed class EditorialColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => EditorialTheme.PaperCanvas;
        public override Color ImageMarginGradientBegin => EditorialTheme.PaperCanvas;
        public override Color ImageMarginGradientMiddle => EditorialTheme.PaperCanvas;
        public override Color ImageMarginGradientEnd => EditorialTheme.PaperCanvas;
        public override Color MenuBorder => EditorialTheme.InkPrimary;
        public override Color MenuItemBorder => EditorialTheme.HairlineBorder;
        public override Color MenuItemSelected => EditorialTheme.SurfaceHover;
        public override Color MenuItemSelectedGradientBegin => EditorialTheme.SurfaceHover;
        public override Color MenuItemSelectedGradientEnd => EditorialTheme.SurfaceHover;
        public override Color MenuItemPressedGradientBegin => EditorialTheme.SurfacePressed;
        public override Color MenuItemPressedGradientEnd => EditorialTheme.SurfacePressed;
        public override Color CheckBackground => EditorialTheme.SurfaceHover;
        public override Color CheckSelectedBackground => EditorialTheme.SurfacePressed;
        public override Color CheckPressedBackground => EditorialTheme.SurfacePressed;
        public override Color SeparatorDark => EditorialTheme.HairlineBorder;
        public override Color SeparatorLight => EditorialTheme.PaperCanvas;
    }
}
