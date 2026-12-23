using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MyClaudeLauncher;

/// <summary>
/// 会话内容阅读器：在程序内显示完整对话，而不是把 .jsonl 丢给记事本。
///
/// 展示内容由 <see cref="SessionContentLoader"/> 解析：
/// 用户 / 助手文本、工具调用、工具结果；跳过后台子智能体（isSidechain）的内部消息。
/// 默认滚动到最新一条，方便直接看最近的对话。
/// </summary>
internal sealed class SessionViewerForm : Form
{
    private static readonly Color PageBack = UiTheme.PageBack;
    private static readonly Color PrimaryText = UiTheme.PrimaryText;
    private static readonly Color MutedText = UiTheme.SecondaryText;
    private static readonly Color BorderColor = UiTheme.Border;

    // 用户自己的话：正文用蓝色 + 浅蓝底色，和助手回复一眼区分
    private static readonly Color UserText = Color.FromArgb(29, 78, 216);
    private static readonly Color UserBack = Color.FromArgb(239, 246, 255);
    private static readonly Color ToolText = Color.FromArgb(194, 65, 12);
    private static readonly Color ToolResultText = Color.FromArgb(71, 85, 105);

    /// <summary>简洁模式下单条消息的最大字数。</summary>
    private const int ConciseTextLimit = 800;

    private const int WM_SETREDRAW = 0x000B;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private readonly SessionRecord _record;
    private readonly RichTextBox _content = new();
    private readonly Label _lblInfo = new();
    private readonly Label _lblStatus = new();
    private readonly ModernComboBox _cmbMode = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Font _headerFont;
    private readonly Font _bodyFont;
    private readonly Font _noteFont;
    private SessionContent? _loadedContent;
    private bool _detailed;

    public SessionViewerForm(SessionRecord record)
    {
        _record = record;
        _detailed = !string.Equals(
            SessionConfigStore.LoadViewMode(), ViewModes.Concise, StringComparison.OrdinalIgnoreCase);
        _headerFont = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
        _bodyFont = new Font("Microsoft YaHei UI", 10F, FontStyle.Regular);
        _noteFont = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Italic);

        InitializeUi();
        Shown += async (_, _) => await LoadContentAsync();
    }

    private void InitializeUi()
    {
        Text = "会话内容 · " + Shorten(_record.Summary, 48);
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(960, 720);
        MinimumSize = new Size(680, 440);
        BackColor = PageBack;
        Font = UiTheme.BaseFont;
        ShowInTaskbar = false;
        DoubleBuffered = true;

        try
        {
            Icon? icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (icon != null)
            {
                Icon = icon;
            }
        }
        catch
        {
            // 图标读取失败不影响功能
        }

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(18, 12, 18, 10),
            BackColor = Color.Transparent,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));

        root.Controls.Add(BuildToolbar(), 0, 0);

        var contentPanel = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 12,
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0),
        };

        _content.Dock = DockStyle.Fill;
        _content.ReadOnly = true;
        _content.BackColor = UiTheme.Surface;
        _content.ForeColor = PrimaryText;
        _content.BorderStyle = BorderStyle.None;
        _content.Font = _bodyFont;
        _content.WordWrap = true;
        _content.ScrollBars = RichTextBoxScrollBars.Vertical;
        _content.DetectUrls = true;
        _content.LinkClicked += OnLinkClicked;
        _content.Text = "正在读取会话内容...";
        contentPanel.Controls.Add(_content);
        root.Controls.Add(contentPanel, 0, 1);

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoSize = false;
        _lblStatus.AutoEllipsis = true;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Font = UiTheme.SmallFont;
        _lblStatus.ForeColor = MutedText;
        _lblStatus.Margin = new Padding(2, 0, 0, 0);
        _lblStatus.Text = _record.FullPath;
        root.Controls.Add(_lblStatus, 0, 2);

        Controls.Add(root);
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyWindowChrome(this);
    }

    private Control BuildToolbar()
    {
        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122F));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84F));
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _lblInfo.Dock = DockStyle.Fill;
        _lblInfo.AutoSize = false;
        _lblInfo.AutoEllipsis = true;
        _lblInfo.TextAlign = ContentAlignment.MiddleLeft;
        _lblInfo.Font = UiTheme.SmallFont;
        _lblInfo.ForeColor = MutedText;
        _lblInfo.Margin = new Padding(0);
        _lblInfo.Text = "正在读取...";
        toolbar.Controls.Add(_lblInfo, 0, 0);

        _cmbMode.Dock = DockStyle.Fill;
        _cmbMode.Margin = new Padding(4, 9, 8, 9);
        _cmbMode.Items.AddRange(new object[] { "详细", "简洁" });
        _cmbMode.SelectedIndex = _detailed ? 0 : 1;
        _cmbMode.SelectedIndexChanged += (_, _) => OnModeChanged();
        toolbar.Controls.Add(_cmbMode, 1, 0);

        ModernButton rawButton = CreateButton("原始文件");
        rawButton.Click += (_, _) => OpenPath(_record.FullPath);
        toolbar.Controls.Add(rawButton, 2, 0);

        ModernButton folderButton = CreateButton("所在文件夹");
        folderButton.Click += (_, _) => RevealFile(_record.FullPath);
        toolbar.Controls.Add(folderButton, 3, 0);

        ModernButton copyButton = CreateButton("复制全部");
        copyButton.Click += (_, _) => CopyAll();
        toolbar.Controls.Add(copyButton, 4, 0);

        ModernButton closeButton = CreateButton("关闭");
        closeButton.Click += (_, _) => Close();
        toolbar.Controls.Add(closeButton, 5, 0);

        return toolbar;
    }

    private static ModernButton CreateButton(string text)
    {
        return new ModernButton(ButtonVariant.Secondary)
        {
            Text = text,
            Dock = DockStyle.Fill,
            Margin = new Padding(4, 3, 0, 3),
        };
    }

    private async Task LoadContentAsync()
    {
        try
        {
            SessionContent content = await Task.Run(
                () => SessionContentLoader.Load(_record, _cts.Token), _cts.Token);

            if (IsDisposed)
            {
                return;
            }

            _loadedContent = content;
            RenderContent();
            UpdateInfoLabel();
        }
        catch (OperationCanceledException)
        {
            // 窗口已关闭
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                _content.Text = "读取会话内容失败：" + ex.Message;
            }
        }
    }

    private void RenderContent(bool scrollToEnd = true)
    {
        if (_loadedContent is null)
        {
            return;
        }

        SessionContent content = _loadedContent;
        int hidden = 0;
        bool truncatedAny = false;

        SendMessage(_content.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);

        try
        {
            _content.Clear();

            if (content.Messages.Count == 0)
            {
                AppendBody("（没有可显示的对话内容）", MutedText, Color.White);
                return;
            }

            if (!_detailed)
            {
                AppendNote("简洁模式：只显示你和助手的文字消息，工具调用 / 结果已隐藏。" + Environment.NewLine);
            }

            foreach (SessionMessage message in content.Messages)
            {
                if (!_detailed && message.Kind != "text")
                {
                    hidden++;
                    continue;
                }

                (string label, Color color) = Describe(message);
                string time = message.Timestamp?.ToString("MM-dd HH:mm") ?? "";
                string header = string.IsNullOrEmpty(time)
                    ? $"── {label} ──"
                    : $"── {label}  {time} ──";

                AppendHeader(header, color);

                string text = message.Text;
                if (!_detailed && text.Length > ConciseTextLimit)
                {
                    text = text[..ConciseTextLimit] + Environment.NewLine + "…（简洁模式下已截断，切换到「详细」查看全文）";
                    truncatedAny = true;
                }

                Color bodyColor = message.Kind switch
                {
                    "tool_use" => ToolText,
                    "tool_result" => ToolResultText,
                    _ when message.Role == "user" => UserText,
                    _ => PrimaryText,
                };

                // 用户自己的话加浅蓝底色，扫读时一眼能找到
                Color bodyBack = message.Role == "user" && message.Kind == "text" ? UserBack : Color.White;

                AppendBody(text + Environment.NewLine + Environment.NewLine, bodyColor, bodyBack);
            }

            if (!_detailed && (hidden > 0 || truncatedAny))
            {
                string note = "── 简洁模式小结 ──" + Environment.NewLine
                    + (hidden > 0 ? $"已隐藏 {hidden} 条工具调用 / 工具结果。" : "")
                    + (truncatedAny ? "部分长消息已截断。" : "")
                    + "切换到「详细」可查看全部内容。";
                AppendNote(note + Environment.NewLine);
            }
        }
        finally
        {
            SendMessage(_content.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            _content.Invalidate();
        }

        if (scrollToEnd)
        {
            // 默认滚到最新一条：阅读会话时通常最关心最近发生了什么
            _content.SelectionStart = _content.TextLength;
            _content.SelectionLength = 0;
            _content.ScrollToCaret();
        }
    }

    private void OnModeChanged()
    {
        bool detailed = _cmbMode.SelectedIndex <= 0;
        if (detailed == _detailed)
        {
            return;
        }

        _detailed = detailed;
        SessionConfigStore.SaveViewMode(_detailed ? ViewModes.Detailed : ViewModes.Concise);

        int caret = _content.SelectionStart;
        RenderContent(scrollToEnd: false);
        _content.SelectionStart = Math.Min(caret, _content.TextLength);
        _content.SelectionLength = 0;
        _content.ScrollToCaret();

        UpdateInfoLabel();
    }

    private void UpdateInfoLabel()
    {
        if (_loadedContent is null)
        {
            return;
        }

        string info = $"{_loadedContent.Messages.Count} 条内容";
        if (_loadedContent.Truncated)
        {
            info += "（内容过长，已截断）";
        }

        if (!string.IsNullOrEmpty(_loadedContent.Model))
        {
            info += " · " + _loadedContent.Model;
        }

        _lblInfo.Text = info + (_detailed ? " · 详细" : " · 简洁");
    }

    private void AppendHeader(string text, Color color)
    {
        _content.SelectionStart = _content.TextLength;
        _content.SelectionLength = 0;
        _content.SelectionFont = _headerFont;
        _content.SelectionColor = color;
        _content.SelectionBackColor = Color.White;
        _content.AppendText(text + Environment.NewLine);
    }

    private void AppendBody(string text, Color color, Color backColor)
    {
        _content.SelectionStart = _content.TextLength;
        _content.SelectionLength = 0;
        _content.SelectionFont = _bodyFont;
        _content.SelectionColor = color;
        _content.SelectionBackColor = backColor;
        _content.AppendText(text);
    }

    private void AppendNote(string text)
    {
        _content.SelectionStart = _content.TextLength;
        _content.SelectionLength = 0;
        _content.SelectionFont = _noteFont;
        _content.SelectionColor = MutedText;
        _content.SelectionBackColor = Color.White;
        _content.AppendText(text);
    }

    private static (string Label, Color Color) Describe(SessionMessage message)
    {
        return message.Kind switch
        {
            "tool_use" => ("助手 · 工具调用", Color.FromArgb(194, 65, 12)),
            "tool_result" => ("工具结果", Color.FromArgb(107, 114, 128)),
            _ when message.Role == "user" => ("用户", Color.FromArgb(37, 99, 235)),
            _ => ("助手", Color.FromArgb(22, 163, 74)),
        };
    }

    private void OnLinkClicked(object? sender, LinkClickedEventArgs e)
    {
        if (Uri.TryCreate(e.LinkText, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true,
                });
            }
            catch
            {
                // 打开链接失败不影响阅读
            }
        }
    }

    private void CopyAll()
    {
        try
        {
            Clipboard.SetText(_content.Text);
            _lblStatus.Text = "已复制全部会话内容（" + _content.TextLength + " 字）";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "复制到剪贴板失败：\n\n" + ex.Message,
                "复制失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "无法打开文件：\n\n" + ex.Message,
                "打开失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void RevealFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + path + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "无法打开所在文件夹：\n\n" + ex.Message,
                "打开失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static string Shorten(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _cts.Cancel();
            _cts.Dispose();
            _headerFont.Dispose();
            _bodyFont.Dispose();
            _noteFont.Dispose();
        }
    }
}
