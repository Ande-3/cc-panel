using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MyClaudeLauncher;

/// <summary>按钮视觉样式。</summary>
internal enum ButtonVariant
{
    Primary,
    Secondary,
    Danger,
}

/// <summary>
/// 统一界面主题：配色、字体、圆角绘制工具与窗口圆角设置。
/// 只影响外观，不改变任何业务功能。
/// </summary>
internal static class UiTheme
{
    // ───────────────────────── 配色 ─────────────────────────
    public static readonly Color PageBack = Color.FromArgb(243, 245, 249);
    public static readonly Color Surface = Color.White;
    public static readonly Color SurfaceMuted = Color.FromArgb(248, 250, 252);
    public static readonly Color PrimaryText = Color.FromArgb(15, 23, 42);
    public static readonly Color SecondaryText = Color.FromArgb(90, 103, 122);
    public static readonly Color MutedText = Color.FromArgb(148, 163, 184);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
    public static readonly Color AccentSoft = Color.FromArgb(239, 246, 255);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color DangerSoft = Color.FromArgb(254, 242, 242);
    public static readonly Color DangerSoftHover = Color.FromArgb(254, 226, 226);
    public static readonly Color DangerSoftPressed = Color.FromArgb(254, 202, 202);
    public static readonly Color DangerBorder = Color.FromArgb(254, 202, 202);
    public static readonly Color Border = Color.FromArgb(226, 232, 240);
    public static readonly Color BorderStrong = Color.FromArgb(203, 213, 225);
    public static readonly Color RowAlt = Color.FromArgb(250, 251, 253);
    public static readonly Color SelectionBack = Color.FromArgb(224, 236, 255);
    public static readonly Color HeaderBack = Color.FromArgb(248, 250, 252);
    public static readonly Color GridLine = Color.FromArgb(238, 242, 247);
    public static readonly Color HoverBack = Color.FromArgb(241, 245, 249);

    // ───────────────────────── 字体 ─────────────────────────
    public const string FontFamilyName = "Microsoft YaHei UI";

    public static readonly Font BaseFont = new(FontFamilyName, 9.5F);
    public static readonly Font SmallFont = new(FontFamilyName, 8.5F);
    public static readonly Font BoldFont = new(FontFamilyName, 9.5F, FontStyle.Bold);
    public static readonly Font TitleFont = new(FontFamilyName, 14F, FontStyle.Bold);
    public static readonly Font CardTitleFont = new(FontFamilyName, 10F, FontStyle.Bold);

    /// <summary>创建圆角矩形路径。</summary>
    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int diameter = Math.Max(1, Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height)));
        var arc = new Rectangle(bounds.Location, new Size(diameter, diameter));

        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>取控件实际生效的背景色（处理 Transparent 父容器）。</summary>
    public static Color GetEffectiveBackColor(Control? control)
    {
        Control? current = control;
        while (current != null)
        {
            Color color = current.BackColor;
            if (color.A == 255)
            {
                return color;
            }

            current = current.Parent;
        }

        return PageBack;
    }

    /// <summary>统一应用现代表格样式。</summary>
    public static void StyleGrid(DataGridView grid)
    {
        grid.AutoGenerateColumns = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToOrderColumns = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = true;
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = GridLine;
        grid.RowTemplate.Height = 36;
        grid.ShowCellToolTips = true;
        grid.DefaultCellStyle.Font = BaseFont;
        grid.DefaultCellStyle.ForeColor = PrimaryText;
        grid.DefaultCellStyle.BackColor = Surface;
        grid.DefaultCellStyle.SelectionBackColor = SelectionBack;
        grid.DefaultCellStyle.SelectionForeColor = PrimaryText;
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = RowAlt;
        grid.ColumnHeadersDefaultCellStyle.BackColor = HeaderBack;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = SecondaryText;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = HeaderBack;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = SecondaryText;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font(FontFamilyName, 9F, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
    }

    /// <summary>创建现代输入框容器（圆角白底 + 内嵌无边框 TextBox）。</summary>
    public static RoundedPanel WrapTextBox(TextBox textBox, int cornerRadius = 8)
    {
        var wrap = new RoundedPanel
        {
            BackColor = Surface,
            BorderColor = BorderStrong,
            CornerRadius = cornerRadius,
            Padding = new Padding(10, 0, 10, 0),
            Margin = new Padding(0),
        };

        textBox.BorderStyle = BorderStyle.None;
        textBox.BackColor = Surface;
        textBox.ForeColor = PrimaryText;
        wrap.Controls.Add(textBox);

        wrap.Click += (_, _) => textBox.Focus();
        wrap.MouseEnter += (_, _) =>
        {
            wrap.BorderColor = Accent;
            wrap.Invalidate();
        };
        wrap.MouseLeave += (_, _) =>
        {
            wrap.BorderColor = textBox.Focused ? Accent : BorderStrong;
            wrap.Invalidate();
        };
        textBox.Enter += (_, _) =>
        {
            wrap.BorderColor = Accent;
            wrap.Invalidate();
        };
        textBox.Leave += (_, _) =>
        {
            wrap.BorderColor = BorderStrong;
            wrap.Invalidate();
        };

        // TextBox 自身不占满高度，用布局把它在容器里垂直居中
        wrap.Layout += (_, _) =>
        {
            int height = textBox.PreferredHeight > 0
                ? textBox.PreferredHeight
                : textBox.Font.Height + 8;
            int y = Math.Max(wrap.Padding.Top, (wrap.Height - height) / 2);
            int width = Math.Max(10, wrap.Width - wrap.Padding.Horizontal);
            textBox.Bounds = new Rectangle(wrap.Padding.Left, y, width, height);
        };

        return wrap;
    }

    /// <summary>通过 DWM 给窗口加 Win11 圆角与浅色标题栏（旧系统失败时静默忽略）。</summary>
    public static void ApplyWindowChrome(Form form)
    {
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWA_CAPTION_COLOR = 35;

        try
        {
            int light = 0;
            DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref light, sizeof(int));

            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

            // 标题栏颜色设为页面的浅灰白（COLORREF = 0x00BBGGRR）
            int caption = (PageBack.B << 16) | (PageBack.G << 8) | PageBack.R;
            DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        }
        catch
        {
            // 非 Win11 或调用失败：保持系统默认标题栏
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);
}

/// <summary>现代下拉框：自绘选中项，去掉 Flat 风格下的系统蓝色焦点块。</summary>
internal sealed class ModernComboBox : ComboBox
{
    public ModernComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = UiTheme.Surface;
        ForeColor = UiTheme.PrimaryText;
        Font = UiTheme.BaseFont;
        ItemHeight = Math.Max(20, Font.Height + 8);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count)
        {
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool editing = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;

        Color back = editing
            ? UiTheme.Surface
            : (selected ? UiTheme.SelectionBack : UiTheme.Surface);

        using (var brush = new SolidBrush(back))
        {
            e.Graphics.FillRectangle(brush, e.Bounds);
        }

        Rectangle textRect = new(e.Bounds.Left + 6, e.Bounds.Top, Math.Max(1, e.Bounds.Width - 10), e.Bounds.Height);
        TextRenderer.DrawText(
            e.Graphics,
            GetItemText(Items[e.Index]),
            Font,
            textRect,
            UiTheme.PrimaryText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// <summary>开启双缓冲的表格，滚动和刷新更流畅不闪烁。</summary>
internal sealed class BufferedDataGridView : DataGridView
{
    public BufferedDataGridView()
    {
        DoubleBuffered = true;
    }
}

/// <summary>右键菜单的现代配色方案。</summary>
internal sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
{
    public ModernMenuRenderer() : base(new ModernColorTable())
    {
        RoundedEdges = false;
    }
}

internal sealed class ModernColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => UiTheme.Surface;
    public override Color MenuBorder => UiTheme.Border;
    public override Color MenuItemBorder => UiTheme.Border;
    public override Color MenuItemSelected => UiTheme.HoverBack;
    public override Color MenuItemSelectedGradientBegin => UiTheme.HoverBack;
    public override Color MenuItemSelectedGradientEnd => UiTheme.HoverBack;
    public override Color MenuItemPressedGradientBegin => UiTheme.SurfaceMuted;
    public override Color MenuItemPressedGradientEnd => UiTheme.SurfaceMuted;
    public override Color ImageMarginGradientBegin => UiTheme.Surface;
    public override Color ImageMarginGradientMiddle => UiTheme.Surface;
    public override Color ImageMarginGradientEnd => UiTheme.Surface;
    public override Color SeparatorDark => UiTheme.Border;
    public override Color SeparatorLight => UiTheme.Border;
    public override Color CheckBackground => UiTheme.AccentSoft;
    public override Color CheckSelectedBackground => UiTheme.AccentSoft;
}

/// <summary>圆角卡片容器：白底、细边框、圆角。</summary>
internal sealed class RoundedPanel : Panel
{
    private Color _borderColor = UiTheme.Border;
    private int _cornerRadius = 10;
    private int _borderWidth = 1;

    public RoundedPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = UiTheme.Surface;
    }

    public Color BorderColor
    {
        get => _borderColor;
        set
        {
            _borderColor = value;
            Invalidate();
        }
    }

    public int CornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = value;
            UpdateRegion();
            Invalidate();
        }
    }

    public int BorderWidth
    {
        get => _borderWidth;
        set
        {
            _borderWidth = value;
            Invalidate();
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateRegion();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateRegion();
    }

    /// <summary>用圆角区域裁剪子控件，避免表格等直角子控件盖住圆角。</summary>
    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using GraphicsPath path = UiTheme.RoundedRect(new Rectangle(0, 0, Width, Height), CornerRadius);
        Region? old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(UiTheme.GetEffectiveBackColor(Parent));

        Rectangle bounds = new(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using GraphicsPath path = UiTheme.RoundedRect(bounds, CornerRadius);
        using var brush = new SolidBrush(BackColor);
        graphics.FillPath(brush, path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        if (BorderWidth <= 0)
        {
            return;
        }

        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.5F, 0.5F, Width - 1.5F, Height - 1.5F);
        using GraphicsPath path = UiTheme.RoundedRect(
            Rectangle.Round(bounds), CornerRadius);
        using var pen = new Pen(BorderColor, BorderWidth);
        graphics.DrawPath(pen, path);
    }
}

/// <summary>自绘圆角按钮，支持 Primary / Secondary / Danger 三种样式。</summary>
internal sealed class ModernButton : Button
{
    private ButtonVariant _variant;
    private int _cornerRadius = 8;
    private bool _hovered;
    private bool _pressed;

    public ModernButton() : this(ButtonVariant.Secondary)
    {
    }

    public ModernButton(ButtonVariant variant)
    {
        _variant = variant;
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);

        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        BackColor = Color.Transparent;
        Font = variant == ButtonVariant.Primary ? UiTheme.BoldFont : UiTheme.BaseFont;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public ButtonVariant Variant
    {
        get => _variant;
        set
        {
            _variant = value;
            Invalidate();
        }
    }

    public int CornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(UiTheme.GetEffectiveBackColor(Parent));

        Rectangle bounds = new(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));

        Color fill;
        Color border;
        Color textColor;

        if (!Enabled)
        {
            fill = UiTheme.SurfaceMuted;
            border = UiTheme.Border;
            textColor = UiTheme.MutedText;
        }
        else
        {
            switch (Variant)
            {
                case ButtonVariant.Primary:
                    fill = _pressed ? UiTheme.AccentPressed : (_hovered ? UiTheme.AccentHover : UiTheme.Accent);
                    border = Color.Transparent;
                    textColor = Color.White;
                    break;
                case ButtonVariant.Danger:
                    fill = _pressed ? UiTheme.DangerSoftPressed : (_hovered ? UiTheme.DangerSoftHover : UiTheme.DangerSoft);
                    border = UiTheme.DangerBorder;
                    textColor = UiTheme.Danger;
                    break;
                default:
                    fill = _pressed ? UiTheme.HoverBack : (_hovered ? UiTheme.SurfaceMuted : UiTheme.Surface);
                    border = _hovered ? UiTheme.BorderStrong : UiTheme.BorderStrong;
                    textColor = UiTheme.PrimaryText;
                    break;
            }
        }

        using (GraphicsPath path = UiTheme.RoundedRect(bounds, CornerRadius))
        using (var brush = new SolidBrush(fill))
        {
            graphics.FillPath(brush, path);
        }

        if (border != Color.Transparent)
        {
            using GraphicsPath path = UiTheme.RoundedRect(bounds, CornerRadius);
            using var pen = new Pen(border, 1F);
            graphics.DrawPath(pen, path);
        }

        var textRect = new Rectangle(6, 0, Math.Max(1, Width - 12), Height);
        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            textRect,
            textColor,
            TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            Rectangle focusRect = Rectangle.Inflate(bounds, -3, -3);
            using GraphicsPath path = UiTheme.RoundedRect(focusRect, Math.Max(2, CornerRadius - 2));
            using var pen = new Pen(Color.FromArgb(120, Variant == ButtonVariant.Primary ? Color.White : UiTheme.Accent), 1.5F);
            graphics.DrawPath(pen, path);
        }
    }
}

/// <summary>现代开关式复选框（胶囊轨道 + 圆点），保留 CheckBox 原有行为。</summary>
internal sealed class ToggleCheckBox : CheckBox
{
    private bool _hovered;

    public ToggleCheckBox()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        AutoSize = true;
        Cursor = Cursors.Hand;
        Font = UiTheme.BaseFont;
        ForeColor = UiTheme.SecondaryText;
        BackColor = Color.Transparent;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        Size textSize = TextRenderer.MeasureText(Text, Font);
        return new Size(38 + 8 + textSize.Width + 6, Math.Max(24, textSize.Height));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnCheckedChanged(EventArgs e)
    {
        Invalidate();
        base.OnCheckedChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(UiTheme.GetEffectiveBackColor(Parent));

        const int trackWidth = 38;
        const int trackHeight = 20;
        int trackY = Math.Max(0, (Height - trackHeight) / 2);
        var track = new Rectangle(0, trackY + 1, trackWidth, trackHeight - 2);

        Color trackColor = Checked
            ? (_hovered ? UiTheme.AccentHover : UiTheme.Accent)
            : (_hovered ? Color.FromArgb(203, 213, 225) : Color.FromArgb(203, 213, 225));

        using (GraphicsPath path = UiTheme.RoundedRect(track, track.Height / 2))
        using (var brush = new SolidBrush(trackColor))
        {
            graphics.FillPath(brush, path);
        }

        int knobSize = trackHeight - 2;
        int knobX = Checked ? track.Right - knobSize - 2 : track.Left + 2;
        var knob = new Rectangle(knobX, track.Top + 1, knobSize, knobSize);
        using (var brush = new SolidBrush(Color.White))
        {
            graphics.FillEllipse(brush, knob);
        }

        var textRect = new Rectangle(trackWidth + 8, 0, Math.Max(1, Width - trackWidth - 8), Height);
        TextRenderer.DrawText(
            graphics,
            Text,
            Font,
            textRect,
            Enabled ? UiTheme.SecondaryText : UiTheme.MutedText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(UiTheme.Accent, 1F) { DashStyle = DashStyle.Dot };
            graphics.DrawRectangle(pen, track.X - 2, track.Y - 2, track.Width + 4, track.Height + 4);
        }
    }
}
