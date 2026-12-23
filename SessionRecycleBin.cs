using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MyClaudeLauncher;

/// <summary>回收站里的一条记录（已删除的会话）。</summary>
internal sealed class RecycleBinEntry
{
    /// <summary>回收站内的唯一标识，对应存储文件名。</summary>
    public string Id { get; set; } = "";

    /// <summary>删除前的原始完整路径，还原时放回这里。</summary>
    public string OriginalPath { get; set; } = "";

    public string FileName { get; set; } = "";
    public string ProjectPath { get; set; } = "";
    public string Summary { get; set; } = "";
    public DateTime DeletedAt { get; set; }

    /// <summary>删除前文件的最后修改时间，还原时恢复。</summary>
    public DateTime OriginalLastWriteTime { get; set; }

    public long SizeBytes { get; set; }

    public string ProjectDisplay => string.IsNullOrWhiteSpace(ProjectPath) ? "未知项目" : ProjectPath;

    public string DeletedAtText => DeletedAt.ToString("yyyy-MM-dd HH:mm");

    public string SizeText => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024d:F1}M"
        : $"{SizeBytes / 1024d:F0}K";
}

/// <summary>
/// 程序内置回收站：把删除的会话文件移动到
/// %APPDATA%\MyClaudeLauncher\RecycleBin 下，并在 index.json 里记录原路径等信息，
/// 支持在程序内还原或永久删除（不依赖 Windows 回收站，跨盘符也能用）。
/// </summary>
internal static class SessionRecycleBin
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string RecycleBinDirectory =>
        Path.Combine(SessionConfigStore.ConfigDirectory, "RecycleBin");

    private static string IndexFilePath => Path.Combine(RecycleBinDirectory, "index.json");

    private static string StoredFilePath(RecycleBinEntry entry) =>
        Path.Combine(RecycleBinDirectory, entry.Id + ".jsonl");

    /// <summary>读取回收站里的所有有效条目（最新的在前）。</summary>
    public static List<RecycleBinEntry> GetAll()
    {
        List<RecycleBinEntry> entries = LoadEntries();
        entries.RemoveAll(entry =>
            string.IsNullOrWhiteSpace(entry.Id) || !File.Exists(StoredFilePath(entry)));
        entries.Sort((left, right) => right.DeletedAt.CompareTo(left.DeletedAt));
        return entries;
    }

    public static int Count()
    {
        try
        {
            return GetAll().Count;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>把会话文件移入程序回收站。</summary>
    public static RecycleBinEntry MoveToBin(SessionRecord record)
    {
        Directory.CreateDirectory(RecycleBinDirectory);

        var sourceInfo = new FileInfo(record.FullPath);
        if (!sourceInfo.Exists)
        {
            throw new FileNotFoundException("会话文件不存在或已被移动", record.FullPath);
        }

        string id = Guid.NewGuid().ToString("N");
        string storedPath = Path.Combine(RecycleBinDirectory, id + ".jsonl");

        // 先复制（源文件可能正被 Claude Code 写入，需共享打开），确认落盘后再从索引和原位置移除
        CopyFileShared(record.FullPath, storedPath);

        var entry = new RecycleBinEntry
        {
            Id = id,
            OriginalPath = record.FullPath,
            FileName = record.FileName,
            ProjectPath = record.ProjectPath,
            Summary = record.Summary,
            DeletedAt = DateTime.Now,
            OriginalLastWriteTime = sourceInfo.LastWriteTime,
            SizeBytes = new FileInfo(storedPath).Length,
        };

        List<RecycleBinEntry> entries = LoadEntries();
        entries.Insert(0, entry);
        SaveEntries(entries);

        try
        {
            File.Delete(record.FullPath);
        }
        catch
        {
            // 删除原文件失败：撤销这次回收站记录，避免同一文件出现两份
            entries.RemoveAll(existing => existing.Id == id);
            TrySaveEntries(entries);
            TryDeleteFile(storedPath);
            throw;
        }

        return entry;
    }

    /// <summary>
    /// 把回收站里的会话还原到原路径。若原路径已有同名文件，
    /// 自动改用「文件名 (1).jsonl」这类不冲突的名字，并返回实际路径。
    /// </summary>
    public static string Restore(RecycleBinEntry entry)
    {
        string storedPath = StoredFilePath(entry);
        if (!File.Exists(storedPath))
        {
            throw new FileNotFoundException("回收站里的文件已不存在", storedPath);
        }

        string target = GetUniqueTargetPath(entry.OriginalPath);
        string? directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        CopyFileShared(storedPath, target);

        try
        {
            if (entry.OriginalLastWriteTime > DateTime.MinValue)
            {
                File.SetLastWriteTime(target, entry.OriginalLastWriteTime);
            }
        }
        catch
        {
            // 恢复时间戳失败不影响还原
        }

        TryDeleteFile(storedPath);

        List<RecycleBinEntry> entries = LoadEntries();
        entries.RemoveAll(existing => existing.Id == entry.Id);
        SaveEntries(entries);

        return target;
    }

    /// <summary>永久删除回收站里的某一条记录。</summary>
    public static void DeletePermanently(RecycleBinEntry entry)
    {
        TryDeleteFile(StoredFilePath(entry));

        List<RecycleBinEntry> entries = LoadEntries();
        entries.RemoveAll(existing => existing.Id == entry.Id);
        SaveEntries(entries);
    }

    /// <summary>清空回收站（永久删除所有条目）。</summary>
    public static void Empty()
    {
        List<RecycleBinEntry> entries = LoadEntries();
        foreach (RecycleBinEntry entry in entries)
        {
            TryDeleteFile(StoredFilePath(entry));
        }

        SaveEntries(new List<RecycleBinEntry>());
    }

    /// <summary>打开回收站对应的磁盘目录（资源管理器）。</summary>
    public static string EnsureDirectory()
    {
        Directory.CreateDirectory(RecycleBinDirectory);
        return RecycleBinDirectory;
    }

    private static string GetUniqueTargetPath(string originalPath)
    {
        if (!File.Exists(originalPath))
        {
            return originalPath;
        }

        string directory = Path.GetDirectoryName(originalPath) ?? "";
        string name = Path.GetFileNameWithoutExtension(originalPath);
        string extension = Path.GetExtension(originalPath);

        for (int i = 1; i < 10000; i++)
        {
            string candidate = Path.Combine(directory, $"{name} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{name} ({Guid.NewGuid():N}){extension}");
    }

    private static void CopyFileShared(string sourcePath, string destinationPath)
    {
        using var source = new FileStream(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var destination = new FileStream(
            destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        source.CopyTo(destination);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理失败不阻断其它条目
        }
    }

    private static List<RecycleBinEntry> LoadEntries()
    {
        if (!File.Exists(IndexFilePath))
        {
            return new List<RecycleBinEntry>();
        }

        try
        {
            List<RecycleBinEntry>? entries =
                JsonSerializer.Deserialize<List<RecycleBinEntry>>(
                    File.ReadAllText(IndexFilePath), JsonOptions);
            return entries ?? new List<RecycleBinEntry>();
        }
        catch
        {
            // 索引损坏：当作空回收站，不删除磁盘上的文件
            return new List<RecycleBinEntry>();
        }
    }

    private static void SaveEntries(List<RecycleBinEntry> entries)
    {
        string json = JsonSerializer.Serialize(entries, JsonOptions);
        AtomicFile.WriteAllText(IndexFilePath, json, IndexFilePath + ".bak");
    }

    private static void TrySaveEntries(List<RecycleBinEntry> entries)
    {
        try
        {
            SaveEntries(entries);
        }
        catch
        {
            // 回滚索引失败时忽略，后续清理孤儿文件即可
        }
    }
}
