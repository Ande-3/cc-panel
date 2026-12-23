using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MyClaudeLauncher;

/// <summary>
/// 程序内置回收站窗口：查看已删除的会话，支持还原到原位置或永久删除。
/// </summary>
internal sealed class RecycleBinForm : Form
{
    private static readonly Color PageBack = UiTheme.PageBack;
    private static readonly Color PrimaryText = UiTheme.PrimaryText;
    private static readonly Color MutedText = UiTheme.MutedText;

    private readonly DataGridView _grid = new BufferedDataGridView();
    private readonly Label _lblStatus = new();
    private readonly ModernButton _btnRestore = new(ButtonVariant.Primary);
    private readonly ModernButton _btnDelete = new(ButtonVariant.Danger);
    private readonly ModernButton _btnEmpty = new(ButtonVariant.Danger);
    private readonly ModernButton _btnOpenFolder = new(ButtonVariant.Secondary);
    private readonly ModernButton _btnClose = new(ButtonVariant.Secondary);
    private readonly BindingList<RecycleBinEntry> _rows = new();
    private readonly List<RecycleBinEntry> _entries = new();

    /// <summary>本次窗口打开期间成功还原的数量，主窗口据此决定是否刷新列表。</summary>
    public int RestoredCount { get; private set; }

    public RecycleBinForm()
    {
        InitializeUi();
        ReloadEntries();
    }

    private void InitializeUi()
    {
        Text = "回收站 · Claude Code 会话管理器";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(960, 600);
        MinimumSize = new Size(760, 440);
        BackColor = PageBack;
        Font = UiTheme.BaseFont;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        KeyPreview = true;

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
            RowCount = 4,
            Padding = new Padding(18, 12, 18, 10),
            BackColor = Color.Transparent,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26F));

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildToolbar(), 0, 1);
        root.Controls.Add(BuildGrid(), 0, 2);

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoSize = false;
        _lblStatus.AutoEllipsis = true;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.ForeColor = UiTheme.SecondaryText;
        _lblStatus.Font = UiTheme.SmallFont;
        _lblStatus.Margin = new Padding(2, 0, 0, 0);
        root.Controls.Add(_lblStatus, 0, 3);

        Controls.Add(root);

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.KeyCode == Keys.Delete && _grid.ContainsFocus)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                DeleteSelectedPermanently();
            }
            else if (e.KeyCode == Keys.F5)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                ReloadEntries();
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UiTheme.ApplyWindowChrome(this);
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
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var title = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Width = 120,
            Text = "回收站",
            Font = UiTheme.TitleFont,
            ForeColor = PrimaryText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 12, 0),
        };
        panel.Controls.Add(title, 0, 0);

        var hint = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Text = "已删除的会话会保留在这里，可还原到原位置",
            Font = UiTheme.SmallFont,
            ForeColor = MutedText,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
        };
        panel.Controls.Add(hint, 1, 0);

        return panel;
    }

    private Control BuildToolbar()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 1,
            Margin = new Padding(0),
            BackColor = Color.Transparent,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 206F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92F));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        _btnRestore.Text = "还原选中";
        _btnRestore.Dock = DockStyle.Fill;
        _btnRestore.Margin = new Padding(0, 3, 8, 3);
        _btnRestore.Click += (_, _) => RestoreSelected();
        panel.Controls.Add(_btnRestore, 0, 0);

        _btnDelete.Text = "永久删除";
        _btnDelete.Dock = DockStyle.Fill;
        _btnDelete.Margin = new Padding(0, 3, 8, 3);
        _btnDelete.Click += (_, _) => DeleteSelectedPermanently();
        panel.Controls.Add(_btnDelete, 1, 0);

        _btnEmpty.Text = "清空回收站";
        _btnEmpty.Dock = DockStyle.Fill;
        _btnEmpty.Margin = new Padding(0, 3, 8, 3);
        _btnEmpty.Click += (_, _) => EmptyRecycleBin();
        panel.Controls.Add(_btnEmpty, 2, 0);

        _btnOpenFolder.Text = "打开回收站文件夹";
        _btnOpenFolder.Dock = DockStyle.Fill;
        _btnOpenFolder.Margin = new Padding(0, 3, 8, 3);
        _btnOpenFolder.Click += (_, _) => OpenRecycleBinFolder();
        panel.Controls.Add(_btnOpenFolder, 3, 0);

        _btnClose.Text = "关闭";
        _btnClose.Dock = DockStyle.Fill;
        _btnClose.Margin = new Padding(0, 3, 0, 3);
        _btnClose.Click += (_, _) => Close();
        panel.Controls.Add(_btnClose, 5, 0);

        return panel;
    }

    private Control BuildGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.Margin = new Padding(0);
        UiTheme.StyleGrid(_grid);

        _grid.Columns.Add(CreateColumn("摘要", nameof(RecycleBinEntry.Summary), 40));
        _grid.Columns.Add(CreateColumn("项目", nameof(RecycleBinEntry.ProjectDisplay), 26));
        _grid.Columns.Add(CreateColumn("删除时间", nameof(RecycleBinEntry.DeletedAtText), 16));

        DataGridViewTextBoxColumn sizeColumn =
            CreateColumn("大小", nameof(RecycleBinEntry.SizeText), 8);
        sizeColumn.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        sizeColumn.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.Columns.Add(sizeColumn);

        _grid.Columns.Add(CreateColumn("文件", nameof(RecycleBinEntry.FileName), 12));

        _grid.DataSource = _rows;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                RestoreSelected();
            }
        };
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _grid.Rows.Count ||
                _grid.Rows[e.RowIndex].DataBoundItem is not RecycleBinEntry entry)
            {
                return;
            }

            e.ToolTipText = "原路径：" + entry.OriginalPath;
        };

        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Surface,
            BorderColor = UiTheme.Border,
            CornerRadius = 12,
            Padding = new Padding(1),
            Margin = new Padding(0),
        };
        card.Controls.Add(_grid);
        return card;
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
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
    }

    // ════════════════════════════════════════════════════════════════
    //  数据与操作
    // ════════════════════════════════════════════════════════════════

    private void ReloadEntries(string? statusOverride = null)
    {
        _entries.Clear();
        _entries.AddRange(SessionRecycleBin.GetAll());

        _rows.RaiseListChangedEvents = false;
        try
        {
            _rows.Clear();
            foreach (RecycleBinEntry entry in _entries)
            {
                _rows.Add(entry);
            }
        }
        finally
        {
            _rows.RaiseListChangedEvents = true;
            _rows.ResetBindings();
        }

        bool empty = _entries.Count == 0;
        _btnRestore.Enabled = !empty;
        _btnDelete.Enabled = !empty;
        _btnEmpty.Enabled = !empty;
        _grid.ClearSelection();

        if (statusOverride != null)
        {
            _lblStatus.Text = statusOverride;
            return;
        }

        if (empty)
        {
            _lblStatus.Text = "回收站是空的。在主窗口删除的会话会出现在这里，可随时还原。";
            return;
        }

        long totalBytes = _entries.Sum(entry => entry.SizeBytes);
        _lblStatus.Text =
            $"回收站里有 {_entries.Count} 个会话，共 {totalBytes / 1024d / 1024d:F2} MB · " +
            "双击或点「还原选中」放回原路径；永久删除不可恢复";
    }

    private List<RecycleBinEntry> GetSelectedEntries()
    {
        var selected = new List<RecycleBinEntry>();
        foreach (DataGridViewRow row in _grid.SelectedRows)
        {
            if (row.DataBoundItem is RecycleBinEntry entry && !selected.Contains(entry))
            {
                selected.Add(entry);
            }
        }

        return selected;
    }

    private void RestoreSelected()
    {
        List<RecycleBinEntry> selected = GetSelectedEntries();
        if (selected.Count == 0)
        {
            MessageBox.Show(
                this,
                "请先选择要还原的会话。",
                "还原会话",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        int restored = 0;
        var failures = new List<string>();

        foreach (RecycleBinEntry entry in selected)
        {
            try
            {
                SessionRecycleBin.Restore(entry);
                restored++;
                RestoredCount++;
            }
            catch (Exception ex)
            {
                failures.Add(entry.FileName + "：" + ex.Message);
            }
        }

        string status = $"已还原 {restored} 个会话到原位置。";
        ReloadEntries(status);

        if (failures.Count > 0)
        {
            string detail = string.Join(Environment.NewLine, failures.Take(5));
            if (failures.Count > 5)
            {
                detail += Environment.NewLine + "...";
            }

            MessageBox.Show(
                this,
                $"成功还原 {restored} 个，失败 {failures.Count} 个：\n\n{detail}",
                "还原结果",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void DeleteSelectedPermanently()
    {
        List<RecycleBinEntry> selected = GetSelectedEntries();
        if (selected.Count == 0)
        {
            MessageBox.Show(
                this,
                "请先选择要永久删除的会话。",
                "永久删除",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        DialogResult confirm = MessageBox.Show(
            this,
            $"确定永久删除选中的 {selected.Count} 个会话吗？\n\n" +
            "此操作无法恢复，也不会进入 Windows 回收站。",
            "永久删除",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        int deleted = 0;
        var failures = new List<string>();

        foreach (RecycleBinEntry entry in selected)
        {
            try
            {
                SessionRecycleBin.DeletePermanently(entry);
                deleted++;
            }
            catch (Exception ex)
            {
                failures.Add(entry.FileName + "：" + ex.Message);
            }
        }

        ReloadEntries($"已永久删除 {deleted} 个会话。");

        if (failures.Count > 0)
        {
            MessageBox.Show(
                this,
                $"成功删除 {deleted} 个，失败 {failures.Count} 个：\n\n" +
                string.Join(Environment.NewLine, failures.Take(5)),
                "删除结果",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void EmptyRecycleBin()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        DialogResult confirm = MessageBox.Show(
            this,
            $"确定清空回收站吗？\n\n" +
            $"将永久删除全部 {_entries.Count} 个会话，此操作无法恢复。",
            "清空回收站",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.Yes)
        {
            return;
        }

        try
        {
            SessionRecycleBin.Empty();
            ReloadEntries("回收站已清空。");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "清空回收站失败：\n\n" + ex.Message,
                "清空失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void OpenRecycleBinFolder()
    {
        try
        {
            string directory = SessionRecycleBin.EnsureDirectory();
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + directory + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "无法打开回收站文件夹：\n\n" + ex.Message,
                "打开失败",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
