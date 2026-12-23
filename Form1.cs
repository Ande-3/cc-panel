using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MyClaudeLauncher;

/// <summary>
/// Claude Code 会话管理器主窗口。
///
/// 设计目标：只做一件事——把本机的 Claude Code 会话记录管好。
/// - 自动扫描全局目录 %USERPROFILE%\.claude\projects；
/// - 可添加工作区隔离目录（&lt;工作区&gt;\.myclaude_config\projects）等额外目录；
/// - 支持搜索、项目筛选、列排序、详情预览、回收站删除。
///
/// 所有文件读取都在后台线程完成，UI 只负责展示；单个 .jsonl 损坏不会影响其它会话。
/// </summary>
public sealed class Form1 : Form
{
    // ───────────────────────── 颜色 ─────────────────────────
    private static readonly Color PageBack = UiTheme.PageBack;
    private static readonly Color PrimaryText = UiTheme.PrimaryText;
    private static readonly Color MutedText = UiTheme.MutedText;
    private static readonly Color Accent = UiTheme.Accent;
    private static readonly Color Danger = UiTheme.Danger;
    private static readonly Color BorderColor = UiTheme.Border;

    // ───────────────────────── 控件 ─────────────────────────
    private readonly TextBox _txtSearch = new();
    private readonly ModernComboBox _cboProject = new();
    private readonly ModernButton _btnRefresh = new(ButtonVariant.Secondary);
    private readonly ModernButton _btnView = new(ButtonVariant.Primary);
    private readonly ModernButton _btnAddRoot = new(ButtonVariant.Secondary);
    private readonly ModernButton _btnOpenFolder = new(ButtonVariant.Secondary);
    private readonly ModernButton _btnDelete = new(ButtonVariant.Danger);
    private readonly ModernButton _btnRecycleBin = new(ButtonVariant.Secondary);
    private readonly ToggleCheckBox _chkAutoRefresh = new();
    private readonly DataGridView _grid = new BufferedDataGridView();
    private readonly TextBox _txtDetail = new();
    private readonly Label _lblStatus = new();
    private readonly SplitContainer _split = new();
    private readonly BindingList<SessionRecord> _visible = new();
    private readonly List<SessionRecord> _all = new();
    private readonly System.Windows.Forms.Timer _searchTimer = new();
    private readonly System.Windows.Forms.Timer _autoRefreshTimer = new();
    private readonly ToolTip _toolTip = new();
    private readonly ContextMenuStrip _gridMenu = new();
    private readonly ContextMenuStrip _rootMenu = new();

    // ───────────────────────── 状态 ─────────────────────────
    private SessionManagerConfig _config;
    private string _sortProperty;
    private bool _sortAscending;
    private bool _scanning;
    private int _scanVersion;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _detailCts;
    private int _detailVersion;
    private bool _updatingProjectFilter;
    private SessionScanResult? _lastScan;

    public Form1()
    {
        _config = SessionConfigStore.Load(out string? configError);
        _sortProperty = _config.SortProperty;
        _sortAscending = _config.SortAscending;

        InitializeUi();
        UpdateRecycleBinButton();
        RestoreWindowState();

        if (!string.IsNullOrEmpty(configError))
        {
            _lblStatus.Text = "设置文件读取失败，已使用默认值：" + configError;
        }

        _searchTimer.Interval = 250;
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplyFilter();
        };

        _autoRefreshTimer.Interval = 30_000;
        _autoRefreshTimer.Tick += (_, _) =>
        {
            if (_chkAutoRefresh.Checked && !_scanning && !IsDisposed && ContainsFocus)
            {
                _ = RefreshSessionsAsync();
            }
        };
        _autoRefreshTimer.Start();

        Shown += async (_, _) =>
        {
            RestoreSplitter();
            await RefreshSessionsAsync();

            // 把焦点交给表格：搜索框的占位提示才会显示出来
            _grid.Focus();
        };
    }

    // ════════════════════════════════════════════════════════════════
    //  界面构建
    // ════════════════════════════════════════════════════════════════

    private void InitializeUi()
    {
        Text = "Claude Code 会话管理器";
        StartPosition = FormStartPosition.Manual;
        Size = new Size(1080, 700);
        MinimumSize = new Size(900, 560);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        BackColor = PageBack;
        Font = UiTheme.BaseFont;
        DoubleBuffered = true;

        try
        {
            Icon? exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (exeIcon != null)
            {
                Icon = exeIcon;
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
            RowCount = 5,
            Padding = new Padding(18, 12, 18, 10),
            BackColor = Color.Transparent,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildSearchBar(), 0, 1);
        root.Controls.Add(BuildActionBar(), 0, 2);
        root.Controls.Add(BuildSplitter(), 0, 3);

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoSize = false;
        _lblStatus.AutoEllipsis = true;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Font = UiTheme.SmallFont;
        _lblStatus.ForeColor = UiTheme.SecondaryText;
        _lblStatus.Margin = new Padding(2, 0, 0, 0);
        _lblStatus.Text = "正在准备...";
        root.Controls.Add(_lblStatus, 0, 4);

        Controls.Add(root);

        KeyPreview = true;
        KeyDown += OnFormKeyDown;

        RebuildRootMenu();
        UpdateSortGlyphs();
    }

    private Control BuildHeader()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var title = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Text = "Claude Code 会话管理器",
            Font = UiTheme.TitleFont,
            ForeColor = PrimaryText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
        };
        panel.Controls.Add(title, 0, 0);

        _chkAutoRefresh.Text = "自动刷新（30 秒）";
        _chkAutoRefresh.Anchor = AnchorStyles.Right;
        _chkAutoRefresh.Margin = new Padding(0);
        _chkAutoRefresh.Checked = _config.AutoRefresh;
        _chkAutoRefresh.CheckedChanged += OnAutoRefreshChanged;
        panel.Controls.Add(_chkAutoRefresh, 1, 0);

        return panel;
    }

    private Control BuildSearchBar()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 196F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96F));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _txtSearch.AutoSize = false;
        _txtSearch.Font = new Font(UiTheme.FontFamilyName, 10F);
        _txtSearch.PlaceholderText = "搜索摘要 / 项目 / 文件名（Ctrl+F）";
        _txtSearch.TextChanged += OnSearchTextChanged;
        _toolTip.SetToolTip(_txtSearch, "搜索摘要 / 项目路径 / 文件名（Ctrl+F）");

        RoundedPanel searchWrap = UiTheme.WrapTextBox(_txtSearch);
        searchWrap.Dock = DockStyle.Fill;
        searchWrap.Margin = new Padding(0, 3, 10, 3);
        panel.Controls.Add(searchWrap, 0, 0);

        _cboProject.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _cboProject.Margin = new Padding(0, 9, 10, 9);
        _cboProject.DropDownWidth = 640;
        _cboProject.SelectedIndexChanged += OnProjectFilterChanged;
        _toolTip.SetToolTip(_cboProject, "按项目筛选会话。列表里显示完整的项目路径。");
        panel.Controls.Add(_cboProject, 1, 0);

        _btnRefresh.Text = "刷新";
        _btnRefresh.Dock = DockStyle.Fill;
        _btnRefresh.Margin = new Padding(0, 3, 0, 3);
        _btnRefresh.Click += async (_, _) => await RefreshSessionsAsync();
        _toolTip.SetToolTip(_btnRefresh, "重新扫描所有会话目录（F5）");
        panel.Controls.Add(_btnRefresh, 2, 0);

        return panel;
    }

    private Control BuildActionBar()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 164F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 152F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _btnView.Text = "查看内容";
        _btnView.Dock = DockStyle.Fill;
        _btnView.Margin = new Padding(0, 3, 8, 3);
        _btnView.Click += (_, _) => ViewSelectedSession();
        _toolTip.SetToolTip(
            _btnView,
            "在程序内阅读完整对话（双击行 / 回车也可以）。\n" +
            "包含用户、助手、工具调用与工具结果。");
        panel.Controls.Add(_btnView, 0, 0);

        _btnAddRoot.Text = "📂  添加扫描目录";
        _btnAddRoot.Dock = DockStyle.Fill;
        _btnAddRoot.Margin = new Padding(0, 3, 8, 3);
        _btnAddRoot.Click += (_, _) => AddScanRoot();
        _btnAddRoot.ContextMenuStrip = _rootMenu;
        _toolTip.SetToolTip(
            _btnAddRoot,
            "添加工作区、.myclaude_config 或 projects 目录。\n" +
            "右键可移除已添加的目录。");
        panel.Controls.Add(_btnAddRoot, 1, 0);

        _btnOpenFolder.Text = "打开所在文件夹";
        _btnOpenFolder.Dock = DockStyle.Fill;
        _btnOpenFolder.Margin = new Padding(0, 3, 8, 3);
        _btnOpenFolder.Click += (_, _) => OpenSelectedFolder();
        _toolTip.SetToolTip(
            _btnOpenFolder,
            "有选中会话时在资源管理器中定位该文件；\n没有选中时打开第一个扫描目录。");
        panel.Controls.Add(_btnOpenFolder, 2, 0);

        _btnDelete.Text = "🗑️  移到回收站";
        _btnDelete.Dock = DockStyle.Fill;
        _btnDelete.Margin = new Padding(0, 3, 8, 3);
        _btnDelete.Click += (_, _) => DeleteSelectedSessions();
        _toolTip.SetToolTip(_btnDelete, "把选中的会话移入程序内置回收站，可在「回收站」里还原或永久删除（Delete）");
        panel.Controls.Add(_btnDelete, 3, 0);

        _btnRecycleBin.Text = "♻️  回收站";
        _btnRecycleBin.Dock = DockStyle.Fill;
        _btnRecycleBin.Margin = new Padding(0, 3, 8, 3);
        _btnRecycleBin.Click += (_, _) => OpenRecycleBin();
        _toolTip.SetToolTip(_btnRecycleBin, "查看已删除的会话，可还原到原位置或永久删除");
        panel.Controls.Add(_btnRecycleBin, 4, 0);

        return panel;
    }

    private Control BuildSplitter()
    {
        _split.Dock = DockStyle.Fill;
        _split.Orientation = Orientation.Horizontal;
        _split.Panel1MinSize = 160;
        _split.Panel2MinSize = 150;
        _split.SplitterWidth = 10;
        _split.Margin = new Padding(0);
        _split.BackColor = PageBack;
        _split.Panel1.BackColor = PageBack;
        _split.Panel2.BackColor = PageBack;

        BuildGrid();
        _grid.Dock = DockStyle.Fill;

        var gridCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 12,
            Padding = new Padding(1),
            Margin = new Padding(0),
        };
        gridCard.Controls.Add(_grid);
        _split.Panel1.Controls.Add(gridCard);

        var detailCard = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 12,
            Padding = new Padding(14, 8, 14, 12),
            Margin = new Padding(0),
        };

        var detailLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        detailLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        detailLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
        detailLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var detailHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        detailHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        detailHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        detailHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var detailTitle = new Label
        {
            AutoSize = true,
            Text = "会话详情",
            Font = UiTheme.CardTitleFont,
            ForeColor = PrimaryText,
            Margin = new Padding(0, 0, 10, 0),
            TextAlign = ContentAlignment.MiddleLeft,
        };
        detailHeader.Controls.Add(detailTitle, 0, 0);

        var detailHint = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Text = "双击行查看完整对话",
            Font = UiTheme.SmallFont,
            ForeColor = MutedText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
        };
        detailHeader.Controls.Add(detailHint, 1, 0);
        detailLayout.Controls.Add(detailHeader, 0, 0);

        _txtDetail.Dock = DockStyle.Fill;
        _txtDetail.Multiline = true;
        _txtDetail.ReadOnly = true;
        _txtDetail.ScrollBars = ScrollBars.Vertical;
        _txtDetail.BorderStyle = BorderStyle.None;
        _txtDetail.BackColor = UiTheme.Surface;
        _txtDetail.ForeColor = PrimaryText;
        _txtDetail.Font = UiTheme.BaseFont;
        _txtDetail.Margin = new Padding(0, 4, 0, 0);
        _txtDetail.Text = "选择一个会话查看详情。";
        detailLayout.Controls.Add(_txtDetail, 0, 1);

        detailCard.Controls.Add(detailLayout);

        _split.Panel2.Padding = new Padding(0, 8, 0, 0);
        _split.Panel2.Controls.Add(detailCard);

        return _split;
    }

    private void BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.Margin = new Padding(0);
        UiTheme.StyleGrid(_grid);

        _grid.Columns.Add(CreateColumn("摘要", nameof(SessionRecord.Summary), 42));
        _grid.Columns.Add(CreateColumn("项目", nameof(SessionRecord.ProjectDisplay), 26));
        _grid.Columns.Add(CreateColumn("最后活动", nameof(SessionRecord.LastActiveText), 14));

        DataGridViewTextBoxColumn sizeColumn =
            CreateColumn("大小", nameof(SessionRecord.SizeText), 8);
        sizeColumn.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        sizeColumn.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.Columns.Add(sizeColumn);

        _grid.Columns.Add(CreateColumn("文件", nameof(SessionRecord.FileName), 12));

        _grid.DataSource = _visible;
        _grid.ColumnHeaderMouseClick += OnColumnHeaderClick;
        _grid.SelectionChanged += OnGridSelectionChanged;
        _grid.CellDoubleClick += OnGridDoubleClick;
        _grid.CellMouseDown += OnGridCellMouseDown;
        _grid.CellToolTipTextNeeded += OnCellToolTipTextNeeded;
        _grid.ContextMenuStrip = _gridMenu;

        BuildGridMenu();
    }

    private static DataGridViewTextBoxColumn CreateColumn(
        string headerText, string propertyName, int fillWeight)
    {
        return new DataGridViewTextBoxColumn
        {
            HeaderText = headerText,
            DataPropertyName = propertyName,
            FillWeight = fillWeight,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Programmatic,
        };
    }

    private static void StyleMenu(ContextMenuStrip menu)
    {
        menu.Font = UiTheme.BaseFont;
        menu.BackColor = UiTheme.Surface;
        menu.ShowImageMargin = false;
        menu.Padding = new Padding(4);
        menu.Renderer = new ModernMenuRenderer();
    }

    private void BuildGridMenu()
    {
        StyleMenu(_gridMenu);
        _gridMenu.Items.Clear();

        var viewItem = new ToolStripMenuItem("查看会话内容", null, (_, _) => ViewSelectedSession())
        {
            Font = UiTheme.BoldFont,
        };
        _gridMenu.Items.Add(viewItem);
        _gridMenu.Items.Add("用默认程序打开原始文件", null, (_, _) => OpenRawSelectedSession());
        _gridMenu.Items.Add("打开所在文件夹", null, (_, _) => OpenSelectedFolder());
        _gridMenu.Items.Add(new ToolStripSeparator());
        _gridMenu.Items.Add("复制文件路径", null, (_, _) => CopySelectedPath(fullPath: true));
        _gridMenu.Items.Add("复制项目路径", null, (_, _) => CopySelectedPath(fullPath: false));
        _gridMenu.Items.Add(new ToolStripSeparator());
        _gridMenu.Items.Add("移到回收站", null, (_, _) => DeleteSelectedSessions());
        _gridMenu.Items.Add(new ToolStripSeparator());
        _gridMenu.Items.Add("打开回收站", null, (_, _) => OpenRecycleBin());
    }

    private void RebuildRootMenu()
    {
        StyleMenu(_rootMenu);
        _rootMenu.Items.Clear();

        var globalItem = new ToolStripMenuItem("全局目录：" + SessionScanner.GlobalProjectsDirectory)
        {
            Enabled = false,
        };
        _rootMenu.Items.Add(globalItem);
        _rootMenu.Items.Add(new ToolStripSeparator());
        _rootMenu.Items.Add("添加扫描目录...", null, (_, _) => AddScanRoot());

        if (_config.ExtraRoots.Count > 0)
        {
            _rootMenu.Items.Add(new ToolStripSeparator());

            foreach (string root in _config.ExtraRoots.ToList())
            {
                var item = new ToolStripMenuItem("移除：" + root)
                {
                    Tag = root,
                };
                item.Click += (_, _) => RemoveScanRoot((string)item.Tag!);
                _rootMenu.Items.Add(item);
            }
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  扫描与筛选
    // ════════════════════════════════════════════════════════════════

    private async Task RefreshSessionsAsync()
    {
        if (_scanning || IsDisposed)
        {
            return;
        }

        _scanning = true;
        int version = ++_scanVersion;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        List<string> roots = BuildRoots();
        _btnRefresh.Enabled = false;
        _lblStatus.Text = "正在扫描会话记录...";
        _lblStatus.Refresh();

        try
        {
            SessionScanResult result = await Task.Run(
                () => SessionScanner.Scan(roots, cts.Token), cts.Token);

            if (IsDisposed || version != _scanVersion)
            {
                return;
            }

            string? selectedPath = GetSelectedRecord()?.FullPath;
            _lastScan = result;
            _all.Clear();
            _all.AddRange(result.Sessions);

            RebuildProjectFilter();
            ApplyFilter(selectedPath);
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭 / 新的扫描替代了旧的
        }
        catch (Exception ex)
        {
            if (!IsDisposed && version == _scanVersion)
            {
                _lblStatus.Text = "扫描失败：" + ex.Message;
            }
        }
        finally
        {
            if (version == _scanVersion)
            {
                _scanning = false;
                if (!IsDisposed)
                {
                    _btnRefresh.Enabled = true;
                }
            }
        }
    }

    private List<string> BuildRoots()
    {
        var roots = new List<string> { SessionScanner.GlobalProjectsDirectory };
        roots.AddRange(_config.ExtraRoots);
        return roots;
    }

    private void ApplyFilter(string? preferredSelection = null)
    {
        preferredSelection ??= GetSelectedRecord()?.FullPath;

        IEnumerable<SessionRecord> query = _all;

        string search = _txtSearch.Text.Trim();
        if (search.Length > 0)
        {
            query = query.Where(record =>
                record.Summary.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                record.ProjectDisplay.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                record.FileName.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        if (_cboProject.SelectedItem is ProjectFilterItem filter && filter.Path != null)
        {
            query = query.Where(record =>
                string.Equals(record.ProjectPath, filter.Path, StringComparison.OrdinalIgnoreCase));
        }

        var list = query.ToList();
        list.Sort(GetComparison());

        _visible.RaiseListChangedEvents = false;
        try
        {
            _visible.Clear();
            foreach (SessionRecord record in list)
            {
                _visible.Add(record);
            }
        }
        finally
        {
            _visible.RaiseListChangedEvents = true;
            _visible.ResetBindings();
        }

        SelectSession(preferredSelection);
        UpdateSortGlyphs();
        UpdateStatus();
    }

    private void SelectSession(string? fullPath)
    {
        if (_visible.Count == 0)
        {
            _grid.ClearSelection();
            _txtDetail.Text = "没有匹配的会话。";
            return;
        }

        int index = 0;
        if (!string.IsNullOrEmpty(fullPath))
        {
            for (int i = 0; i < _visible.Count; i++)
            {
                if (string.Equals(_visible[i].FullPath, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        _grid.ClearSelection();
        _grid.Rows[index].Selected = true;
        _grid.CurrentCell = _grid.Rows[index].Cells[0];
    }

    private Comparison<SessionRecord> GetComparison()
    {
        Comparison<SessionRecord> comparison = _sortProperty switch
        {
            nameof(SessionRecord.Summary) =>
                (left, right) => string.Compare(left.Summary, right.Summary, StringComparison.OrdinalIgnoreCase),
            nameof(SessionRecord.ProjectDisplay) =>
                (left, right) => string.Compare(left.ProjectDisplay, right.ProjectDisplay, StringComparison.OrdinalIgnoreCase),
            nameof(SessionRecord.FileName) =>
                (left, right) => string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase),
            nameof(SessionRecord.SizeBytes) =>
                (left, right) => left.SizeBytes.CompareTo(right.SizeBytes),
            nameof(SessionRecord.CreatedAt) =>
                (left, right) => left.CreatedAt.CompareTo(right.CreatedAt),
            _ => (left, right) => left.LastActiveAt.CompareTo(right.LastActiveAt),
        };

        if (!_sortAscending)
        {
            Comparison<SessionRecord> ascending = comparison;
            comparison = (left, right) => ascending(right, left);
        }

        return comparison;
    }

    private static string MapSortProperty(string dataPropertyName)
    {
        return dataPropertyName switch
        {
            nameof(SessionRecord.LastActiveText) => nameof(SessionRecord.LastActiveAt),
            nameof(SessionRecord.SizeText) => nameof(SessionRecord.SizeBytes),
            _ => dataPropertyName,
        };
    }

    private void OnColumnHeaderClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.ColumnIndex >= _grid.Columns.Count)
        {
            return;
        }

        string property = MapSortProperty(_grid.Columns[e.ColumnIndex].DataPropertyName);

        if (string.Equals(property, _sortProperty, StringComparison.Ordinal))
        {
            _sortAscending = !_sortAscending;
        }
        else
        {
            _sortProperty = property;
            // 文本列默认升序，时间/大小列默认降序（最新的/最大的在前）
            _sortAscending =
                property == nameof(SessionRecord.Summary) ||
                property == nameof(SessionRecord.ProjectDisplay) ||
                property == nameof(SessionRecord.FileName);
        }

        ApplyFilter();
    }

    private void UpdateSortGlyphs()
    {
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            string property = MapSortProperty(column.DataPropertyName);
            column.HeaderCell.SortGlyphDirection =
                string.Equals(property, _sortProperty, StringComparison.Ordinal)
                    ? (_sortAscending ? SortOrder.Ascending : SortOrder.Descending)
                    : SortOrder.None;
        }
    }

    private void RebuildProjectFilter()
    {
        string? previousPath = (_cboProject.SelectedItem as ProjectFilterItem)?.Path;

        var projects = _all
            .Select(record => record.ProjectPath)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _updatingProjectFilter = true;
        try
        {
            _cboProject.Items.Clear();
            _cboProject.Items.Add(new ProjectFilterItem("全部项目", null));

            foreach (string project in projects)
            {
                _cboProject.Items.Add(new ProjectFilterItem(project, project));
            }

            int index = 0;
            if (!string.IsNullOrEmpty(previousPath))
            {
                for (int i = 1; i < _cboProject.Items.Count; i++)
                {
                    if (_cboProject.Items[i] is ProjectFilterItem item &&
                        string.Equals(item.Path, previousPath, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
            }

            _cboProject.SelectedIndex = index;
        }
        finally
        {
            _updatingProjectFilter = false;
        }
    }

    private void UpdateStatus()
    {
        if (_lastScan == null)
        {
            return;
        }

        long visibleBytes = _visible.Sum(record => record.SizeBytes);

        string text = _all.Count == 0
            ? $"没有找到会话记录。已扫描 {_lastScan.ScannedRoots} 个目录" +
              (_lastScan.MissingRoots > 0 ? $"（{_lastScan.MissingRoots} 个目录不存在）" : "") +
              "。可点「添加扫描目录」加入工作区的会话目录。"
            : $"显示 {_visible.Count} / {_all.Count} 个会话 · " +
              $"占用 {visibleBytes / 1024d / 1024d:F2} MB · " +
              $"扫描 {_lastScan.ScannedRoots} 个目录 · {_lastScan.Elapsed.TotalSeconds:F2}s";

        if (_lastScan.FailedItems > 0)
        {
            text += $" · {_lastScan.FailedItems} 个文件/目录读取失败";
        }

        _lblStatus.Text = text;

        _toolTip.SetToolTip(
            _lblStatus,
            _lastScan.Errors.Count > 0
                ? string.Join(Environment.NewLine, _lastScan.Errors)
                : "扫描正常");
    }

    private void OnSearchTextChanged(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void OnProjectFilterChanged(object? sender, EventArgs e)
    {
        if (_updatingProjectFilter)
        {
            return;
        }

        ApplyFilter();
    }

    private void OnAutoRefreshChanged(object? sender, EventArgs e)
    {
        _config.AutoRefresh = _chkAutoRefresh.Checked;
        SessionConfigStore.Save(_config);
        _lblStatus.Text = _chkAutoRefresh.Checked
            ? "已开启自动刷新（30 秒）"
            : "已关闭自动刷新";
    }

    // ════════════════════════════════════════════════════════════════
    //  会话详情
    // ════════════════════════════════════════════════════════════════

    private void OnGridSelectionChanged(object? sender, EventArgs e)
    {
        SessionRecord? record = GetSelectedRecord();
        if (record == null)
        {
            CancelDetailLoad();
            _txtDetail.Text = "选择一个会话查看详情。";
            return;
        }

        _ = LoadDetailAsync(record);
    }

    private async Task LoadDetailAsync(SessionRecord record)
    {
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        var cts = new CancellationTokenSource();
        _detailCts = cts;
        int version = ++_detailVersion;

        _txtDetail.Text = "正在读取会话详情...";

        try
        {
            SessionDetail detail = await Task.Run(
                () => SessionScanner.LoadDetail(record, cts.Token), cts.Token);

            if (IsDisposed || version != _detailVersion)
            {
                return;
            }

            _txtDetail.Text = FormatDetail(record, detail);
            _txtDetail.SelectionStart = 0;
            _txtDetail.SelectionLength = 0;
        }
        catch (OperationCanceledException)
        {
            // 用户已经切到别的会话
        }
        catch (Exception ex)
        {
            if (!IsDisposed && version == _detailVersion)
            {
                _txtDetail.Text = "读取会话详情失败：" + ex.Message;
            }
        }
    }

    private void CancelDetailLoad()
    {
        _detailCts?.Cancel();
        _detailCts?.Dispose();
        _detailCts = null;
        _detailVersion++;
    }

    private static string FormatDetail(SessionRecord record, SessionDetail detail)
    {
        string counts = detail.CountsSkipped
            ? "消息数：文件较大，未统计"
            : $"消息：用户 {detail.UserMessages} · 助手 {detail.AssistantMessages}";

        var lines = new List<string>
        {
            "项目： " + record.ProjectDisplay,
            "文件： " + record.FullPath,
            "创建： " + record.CreatedAtText +
            "    最后活动： " + record.LastActiveAt.ToString("yyyy-MM-dd HH:mm"),
            "大小： " + record.SizeText + "    " + counts,
        };

        if (!string.IsNullOrEmpty(detail.Model))
        {
            lines.Add("模型： " + detail.Model);
        }

        lines.Add("");
        lines.Add("首条消息：");
        lines.Add(record.Summary);
        lines.Add("");
        lines.Add("最后一条用户消息：");
        lines.Add(detail.LastUserText ?? "（未找到）");
        lines.Add("");
        lines.Add("最后一条助手回复：");
        lines.Add(detail.LastAssistantText ?? "（未找到）");

        return string.Join(Environment.NewLine, lines);
    }

    // ════════════════════════════════════════════════════════════════
    //  打开 / 复制 / 删除
    // ════════════════════════════════════════════════════════════════

    private SessionRecord? GetSelectedRecord()
    {
        return _grid.CurrentRow?.DataBoundItem as SessionRecord;
    }

    private List<SessionRecord> GetSelectedRecords()
    {
        var records = new List<SessionRecord>();

        foreach (DataGridViewRow row in _grid.SelectedRows)
        {
            if (row.DataBoundItem is SessionRecord record && !records.Contains(record))
            {
                records.Add(record);
            }
        }

        return records;
    }

    private void ViewSelectedSession()
    {
        SessionRecord? record = GetSelectedRecord();
        if (record == null)
        {
            return;
        }

        var viewer = new SessionViewerForm(record) { Owner = this };
        viewer.Show(this);
        viewer.Activate();
    }

    /// <summary>用系统默认程序打开原始 .jsonl 文件（排障 / 需要完整原始数据时用）。</summary>
    private void OpenRawSelectedSession()
    {
        SessionRecord? record = GetSelectedRecord();
        if (record == null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = record.FullPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "无法打开会话文件：\n\n" + ex.Message +
                "\n\n请为 .jsonl 关联默认程序（记事本 / VS Code 等）。",
                "打开失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OpenSelectedFolder()
    {
        SessionRecord? record = GetSelectedRecord();
        if (record != null)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + record.FullPath + "\"",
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

            return;
        }

        string? root = _config.ExtraRoots.FirstOrDefault(Directory.Exists);
        if (root == null && Directory.Exists(SessionScanner.GlobalProjectsDirectory))
        {
            root = SessionScanner.GlobalProjectsDirectory;
        }

        if (root == null)
        {
            MessageBox.Show(
                this,
                "还没有可打开的扫描目录。\n\n请先点「添加扫描目录」。",
                "目录不存在",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + root + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "无法打开目录：\n\n" + ex.Message,
                "打开失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void CopySelectedPath(bool fullPath)
    {
        SessionRecord? record = GetSelectedRecord();
        if (record == null)
        {
            return;
        }

        string text = fullPath ? record.FullPath : record.ProjectDisplay;

        try
        {
            Clipboard.SetText(text);
            _lblStatus.Text = "已复制：" + text;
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

    private void DeleteSelectedSessions()
    {
        List<SessionRecord> selected = GetSelectedRecords();
        if (selected.Count == 0)
        {
            MessageBox.Show(
                this,
                "请先选择要删除的会话记录。",
                "删除会话",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        DialogResult confirm = MessageBox.Show(
            this,
            $"确定把选中的 {selected.Count} 个会话移到回收站吗？\n\n" +
            "可在工具栏「回收站」里还原或永久删除。",
            "删除会话",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        int moved = 0;
        var failures = new List<string>();

        foreach (SessionRecord record in selected)
        {
            try
            {
                SessionRecycleBin.MoveToBin(record);
                moved++;
            }
            catch (Exception ex)
            {
                failures.Add(record.FileName + "：" + ex.Message);
            }
        }

        if (failures.Count > 0)
        {
            string detail = string.Join(Environment.NewLine, failures.Take(5));
            if (failures.Count > 5)
            {
                detail += Environment.NewLine + "...";
            }

            MessageBox.Show(
                this,
                $"成功移到回收站 {moved} 个，失败 {failures.Count} 个：\n\n{detail}",
                "删除结果",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        UpdateRecycleBinButton();
        _ = RefreshSessionsAsync();
    }

    /// <summary>打开程序内置回收站窗口；有还原操作时刷新会话列表。</summary>
    private void OpenRecycleBin()
    {
        using var dialog = new RecycleBinForm { Owner = this };
        dialog.ShowDialog(this);

        UpdateRecycleBinButton();
        if (dialog.RestoredCount > 0)
        {
            _ = RefreshSessionsAsync();
        }
    }

    /// <summary>刷新「回收站」按钮上的条目数量。</summary>
    private void UpdateRecycleBinButton()
    {
        int count = SessionRecycleBin.Count();
        _btnRecycleBin.Text = count > 0 ? $"♻️  回收站 ({count})" : "♻️  回收站";
    }

    // ════════════════════════════════════════════════════════════════
    //  扫描目录管理
    // ════════════════════════════════════════════════════════════════

    private void AddScanRoot()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择工作区、.myclaude_config 或 projects 目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        string root = ResolveProjectsRoot(dialog.SelectedPath);
        string global = SessionScanner.GlobalProjectsDirectory;

        if (string.Equals(root, global, StringComparison.OrdinalIgnoreCase) ||
            _config.ExtraRoots.Any(existing =>
                string.Equals(existing, root, StringComparison.OrdinalIgnoreCase)))
        {
            _lblStatus.Text = "该目录已经在扫描列表中：" + root;
            return;
        }

        _config.ExtraRoots.Add(root);
        SessionConfigStore.Save(_config);
        RebuildRootMenu();
        _lblStatus.Text = "已添加扫描目录：" + root;
        _ = RefreshSessionsAsync();
    }

    /// <summary>
    /// 用户选中的目录可能是：工作区根目录、.myclaude_config 目录、projects 目录、
    /// 或单个会话项目目录。这里统一归一化成要扫描的根目录。
    /// </summary>
    private static string ResolveProjectsRoot(string selectedPath)
    {
        string trimmed = selectedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (string.Equals(Path.GetFileName(trimmed), "projects", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        string isolated = Path.Combine(trimmed, ".myclaude_config", "projects");
        if (Directory.Exists(isolated))
        {
            return isolated;
        }

        if (string.Equals(Path.GetFileName(trimmed), ".myclaude_config", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(trimmed, "projects");
        }

        string nested = Path.Combine(trimmed, "projects");
        if (Directory.Exists(nested))
        {
            return nested;
        }

        return trimmed;
    }

    private void RemoveScanRoot(string root)
    {
        int removed = _config.ExtraRoots.RemoveAll(existing =>
            string.Equals(existing, root, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
        {
            SessionConfigStore.Save(_config);
            RebuildRootMenu();
            _lblStatus.Text = "已移除扫描目录：" + root;
            _ = RefreshSessionsAsync();
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  鼠标 / 键盘
    // ════════════════════════════════════════════════════════════════

    private void OnGridDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex >= 0)
        {
            ViewSelectedSession();
        }
    }

    private void OnGridCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count)
        {
            return;
        }

        _grid.ClearSelection();
        _grid.Rows[e.RowIndex].Selected = true;
        int columnIndex = e.ColumnIndex >= 0 ? e.ColumnIndex : 0;
        _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[columnIndex];
    }

    private void OnCellToolTipTextNeeded(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count ||
            _grid.Rows[e.RowIndex].DataBoundItem is not SessionRecord record)
        {
            return;
        }

        e.ToolTipText = e.ColumnIndex >= 0 &&
                        _grid.Columns[e.ColumnIndex].DataPropertyName == nameof(SessionRecord.ProjectDisplay)
            ? record.ProjectDisplay
            : record.FullPath;
    }

    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _ = RefreshSessionsAsync();
        }
        else if (e.Control && e.KeyCode == Keys.F)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            _txtSearch.Focus();
            _txtSearch.SelectAll();
        }
        else if (e.KeyCode == Keys.Delete && !_txtSearch.Focused)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            DeleteSelectedSessions();
        }
        else if (e.Control && e.KeyCode == Keys.C && _grid.ContainsFocus)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            CopySelectedPath(fullPath: true);
        }
        else if (e.KeyCode == Keys.Enter && _grid.ContainsFocus)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            ViewSelectedSession();
        }
        else if (e.KeyCode == Keys.Escape && _txtSearch.Focused)
        {
            e.Handled = true;
            _txtSearch.Clear();
            _grid.Focus();
        }
    }

    // ════════════════════════════════════════════════════════════════
    //  窗口状态
    // ════════════════════════════════════════════════════════════════

    private void RestoreWindowState()
    {
        int width = Math.Max(MinimumSize.Width, _config.WindowWidth);
        int height = Math.Max(MinimumSize.Height, _config.WindowHeight);

        var bounds = new Rectangle(_config.WindowLeft, _config.WindowTop, width, height);
        bool onScreen = _config.WindowLeft != int.MinValue &&
                        _config.WindowTop != int.MinValue &&
                        Screen.AllScreens.Any(screen => screen.WorkingArea.IntersectsWith(bounds));

        if (onScreen)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(width, height);
        }

        if (_config.Maximized)
        {
            WindowState = FormWindowState.Maximized;
        }
    }

    private void RestoreSplitter()
    {
        try
        {
            int maximum = _split.Height - _split.Panel2MinSize - _split.SplitterWidth;
            int distance = Math.Clamp(
                _config.SplitterDistance,
                _split.Panel1MinSize,
                Math.Max(_split.Panel1MinSize, maximum));
            _split.SplitterDistance = distance;
        }
        catch
        {
            // 窗口太小时保持默认位置
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyWindowChrome(this);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _scanCts?.Cancel();
        _detailCts?.Cancel();
        _searchTimer.Stop();
        _autoRefreshTimer.Stop();

        try
        {
            Rectangle bounds = WindowState == FormWindowState.Normal
                ? Bounds
                : RestoreBounds;

            _config.WindowWidth = bounds.Width;
            _config.WindowHeight = bounds.Height;
            _config.WindowLeft = bounds.Left;
            _config.WindowTop = bounds.Top;
            _config.Maximized = WindowState == FormWindowState.Maximized;
            _config.SplitterDistance = _split.SplitterDistance;
            _config.SortProperty = _sortProperty;
            _config.SortAscending = _sortAscending;
            _config.AutoRefresh = _chkAutoRefresh.Checked;

            SessionConfigStore.Save(_config);
        }
        catch
        {
            // 关闭时保存失败不影响退出
        }

        base.OnFormClosing(e);
    }

    // ════════════════════════════════════════════════════════════════
    //  数据模型
    // ════════════════════════════════════════════════════════════════

    private sealed class ProjectFilterItem
    {
        public string Display { get; }
        public string? Path { get; }

        public ProjectFilterItem(string display, string? path)
        {
            Display = display;
            Path = path;
        }

        public override string ToString() => Display;
    }
}
