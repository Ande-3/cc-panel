using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MyClaudeLauncher;

/// <summary>会话列表中的一行。</summary>
internal sealed class SessionRecord
{
    public string Summary { get; init; } = "";
    public string ProjectPath { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FullPath { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime LastActiveAt { get; init; }
    public long SizeBytes { get; init; }

    /// <summary>列表里显示的项目名：优先完整路径（列宽会自动省略），没解析到就用目录名。</summary>
    public string ProjectDisplay => string.IsNullOrWhiteSpace(ProjectPath) ? "未知项目" : ProjectPath;

    public string CreatedAtText => CreatedAt.ToString("yyyy-MM-dd HH:mm");

    /// <summary>
    /// 列表里的紧凑时间：今天的只显示时分，今年的显示月-日 时:分，更早的显示日期。
    /// 详情面板里仍显示完整时间。
    /// </summary>
    public string LastActiveText
    {
        get
        {
            DateTime now = DateTime.Now;

            if (LastActiveAt.Date == now.Date)
            {
                return LastActiveAt.ToString("HH:mm");
            }

            if (LastActiveAt.Year == now.Year)
            {
                return LastActiveAt.ToString("MM-dd HH:mm");
            }

            return LastActiveAt.ToString("yyyy-MM-dd");
        }
    }

    // 表格列较窄，用紧凑格式（如 4.6M / 218K）
    public string SizeText => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / 1024d / 1024d:F1}M"
        : $"{SizeBytes / 1024d:F0}K";
}

/// <summary>一次扫描的结果快照（后台线程产出，UI 线程消费）。</summary>
internal sealed class SessionScanResult
{
    public List<SessionRecord> Sessions { get; } = new();
    public int ScannedRoots { get; set; }
    public int MissingRoots { get; set; }
    public int FailedItems { get; set; }
    public long TotalBytes { get; set; }
    public TimeSpan Elapsed { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>选中会话的详情（按需异步读取）。</summary>
internal sealed class SessionDetail
{
    public int UserMessages { get; set; }
    public int AssistantMessages { get; set; }
    public bool CountsSkipped { get; set; }
    public string? LastUserText { get; set; }
    public string? LastAssistantText { get; set; }
    public string? Model { get; set; }
}

/// <summary>
/// 扫描 Claude Code 的 <c>projects</c> 目录，解析每个 .jsonl 会话文件的摘要和项目路径。
///
/// 性能取舍：
/// - 刷新列表时每个文件只读前 60 行找摘要 / cwd，不读全文；
/// - 会话详情只在选中某一行时读取，且大文件（>32MB）跳过逐行计数，只读尾部找最后消息；
/// - 多文件并行读取（4 线程），后台执行，不阻塞界面。
/// </summary>
internal static class SessionScanner
{
    private const int HeaderLineLimit = 60;
    private const int MaxSummaryLength = 120;
    private const int MaxDetailTextLength = 800;
    private const long DetailCountSizeLimit = 32L * 1024 * 1024;

    /// <summary>全局会话目录：%USERPROFILE%\.claude\projects</summary>
    public static string GlobalProjectsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    public static SessionScanResult Scan(IReadOnlyList<string> roots, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = new SessionScanResult();
        var files = new List<(string File, string ProjectDirectory)>();
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawRoot in roots)
        {
            if (string.IsNullOrWhiteSpace(rawRoot))
            {
                continue;
            }

            string root;
            try
            {
                root = Path.GetFullPath(rawRoot);
            }
            catch
            {
                continue;
            }

            if (!seenRoots.Add(root))
            {
                continue;
            }

            if (!Directory.Exists(root))
            {
                result.MissingRoots++;
                continue;
            }

            result.ScannedRoots++;

            try
            {
                foreach (string projectDirectory in Directory.EnumerateDirectories(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(
                                     projectDirectory, "*.jsonl", SearchOption.TopDirectoryOnly))
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (seenFiles.Add(file))
                            {
                                files.Add((file, Path.GetFileName(projectDirectory)));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        RecordError(result, projectDirectory, ex);
                    }
                }

                // 用户也可能直接选中某个项目目录（.jsonl 就在根下），一并支持
                foreach (string file in Directory.EnumerateFiles(
                             root, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (seenFiles.Add(file))
                    {
                        files.Add((file, Path.GetFileName(root)));
                    }
                }
            }
            catch (Exception ex)
            {
                RecordError(result, root, ex);
            }
        }

        var records = new ConcurrentBag<SessionRecord>();

        Parallel.ForEach(
            files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = 4,
                CancellationToken = cancellationToken,
            },
            item =>
            {
                try
                {
                    var info = new FileInfo(item.File);
                    if (!info.Exists)
                    {
                        return;
                    }

                    (string Summary, string ProjectPath) header =
                        ExtractHeader(item.File, item.ProjectDirectory, cancellationToken);

                    records.Add(new SessionRecord
                    {
                        Summary = header.Summary,
                        ProjectPath = header.ProjectPath,
                        FileName = info.Name,
                        FullPath = info.FullName,
                        CreatedAt = info.CreationTime,
                        LastActiveAt = info.LastWriteTime,
                        SizeBytes = info.Length,
                    });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    RecordError(result, item.File, ex);
                }
            });

        result.Sessions.AddRange(records);
        result.Sessions.Sort((left, right) => right.LastActiveAt.CompareTo(left.LastActiveAt));
        result.TotalBytes = result.Sessions.Sum(record => record.SizeBytes);
        result.Elapsed = stopwatch.Elapsed;
        return result;
    }

    private static void RecordError(SessionScanResult result, string path, Exception ex)
    {
        lock (result.Errors)
        {
            result.FailedItems++;
            if (result.Errors.Count < 20)
            {
                result.Errors.Add(path + "：" + ex.Message);
            }
        }
    }

    /// <summary>
    /// 读取文件头部的摘要和项目路径（cwd）。
    /// Claude Code 会在真实消息前写 mode / permission-mode / file-history-snapshot 等行，
    /// 所以不能只看第一行；通常前几行里就能同时找到 cwd 和第一条用户消息。
    /// </summary>
    private static (string Summary, string ProjectPath) ExtractHeader(
        string filePath, string projectDirectory, CancellationToken cancellationToken)
    {
        string? summary = null;
        string? projectPath = null;

        try
        {
            using var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            for (int i = 0; i < HeaderLineLimit; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string? line = reader.ReadLine();
                if (line == null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                TryParseHeaderLine(line, ref summary, ref projectPath);

                if (summary != null && projectPath != null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 单个文件读失败：回退为文件名 / 项目目录名
        }

        return (summary ?? Path.GetFileName(filePath), projectPath ?? projectDirectory);
    }

    private static void TryParseHeaderLine(string line, ref string? summary, ref string? projectPath)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (projectPath == null &&
                root.TryGetProperty("cwd", out JsonElement cwd) &&
                cwd.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(cwd.GetString()))
            {
                projectPath = cwd.GetString();
            }

            if (summary != null)
            {
                return;
            }

            // 有些会话文件带 {"type":"summary","summary":"..."} 行
            if (root.TryGetProperty("type", out JsonElement typeElement) &&
                typeElement.ValueKind == JsonValueKind.String &&
                string.Equals(typeElement.GetString(), "summary", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("summary", out JsonElement summaryElement) &&
                summaryElement.ValueKind == JsonValueKind.String)
            {
                summary = NormalizeSummary(summaryElement.GetString());
                return;
            }

            // 常规消息行：message.content 可能是字符串，也可能是内容块数组
            if (root.TryGetProperty("message", out JsonElement message) &&
                message.ValueKind == JsonValueKind.Object &&
                message.TryGetProperty("content", out JsonElement content))
            {
                string? text = ExtractContentText(content);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    summary = NormalizeSummary(text);
                }
            }
        }
        catch
        {
            // 元数据行或损坏行：跳过
        }
    }

    /// <summary>按需读取选中会话的详情：消息数、最后一条用户消息 / 助手回复、模型。</summary>
    public static SessionDetail LoadDetail(SessionRecord record, CancellationToken cancellationToken)
    {
        var detail = new SessionDetail();

        // 大文件跳过逐行计数，避免选中一个 100MB 会话时卡住
        if (record.SizeBytes <= DetailCountSizeLimit)
        {
            try
            {
                int user = 0;
                int assistant = 0;
                int lineNumber = 0;

                foreach (string line in File.ReadLines(record.FullPath))
                {
                    if (++lineNumber % 500 == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (line.Length == 0)
                    {
                        continue;
                    }

                    if (line.Contains("\"type\":\"user\"", StringComparison.Ordinal) ||
                        line.Contains("\"type\": \"user\"", StringComparison.Ordinal))
                    {
                        user++;
                    }
                    else if (line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal) ||
                             line.Contains("\"type\": \"assistant\"", StringComparison.Ordinal))
                    {
                        assistant++;
                    }
                }

                detail.UserMessages = user;
                detail.AssistantMessages = assistant;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                detail.CountsSkipped = true;
            }
        }
        else
        {
            detail.CountsSkipped = true;
        }

        // 从文件尾部往前找最后一条用户消息 / 助手回复；512KB 通常足够
        foreach (long tailBytes in new[] { 512L * 1024, 2L * 1024 * 1024, 8L * 1024 * 1024 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadTailMessages(record.FullPath, tailBytes, detail, cancellationToken);

            if (detail.LastUserText != null && detail.LastAssistantText != null)
            {
                break;
            }
        }

        return detail;
    }

    private static void ReadTailMessages(
        string filePath, long tailBytes, SessionDetail detail, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(
                filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            long start = Math.Max(0, stream.Length - tailBytes);
            stream.Seek(start, SeekOrigin.Begin);

            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            string text = reader.ReadToEnd();
            string[] lines = text.Split('\n');

            for (int i = lines.Length - 1; i >= 0; i--)
            {
                if ((i & 0x3FF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // 从中间开始读时第一行可能是不完整的
                if (start > 0 && i == 0)
                {
                    break;
                }

                string line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                TryParseTailLine(line, detail);

                if (detail.LastUserText != null && detail.LastAssistantText != null)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 尾部读取失败不影响其它详情
        }
    }

    private static void TryParseTailLine(string line, SessionDetail detail)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!root.TryGetProperty("type", out JsonElement typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            string? type = typeElement.GetString();
            if (type != "user" && type != "assistant")
            {
                return;
            }

            if (!root.TryGetProperty("message", out JsonElement message) ||
                message.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (type == "assistant" &&
                detail.Model == null &&
                message.TryGetProperty("model", out JsonElement modelElement) &&
                modelElement.ValueKind == JsonValueKind.String)
            {
                detail.Model = modelElement.GetString();
            }

            if (!message.TryGetProperty("content", out JsonElement content))
            {
                return;
            }

            string? text = ExtractContentText(content);
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            string normalized = NormalizeDetailText(text);
            if (type == "user" && detail.LastUserText == null)
            {
                detail.LastUserText = normalized;
            }
            else if (type == "assistant" && detail.LastAssistantText == null)
            {
                detail.LastAssistantText = normalized;
            }
        }
        catch
        {
            // 损坏行：跳过
        }
    }

    private static string? ExtractContentText(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String)
        {
            string? text = content.GetString();
            return IsSystemInjectedText(text) ? null : text;
        }

        // 有些记录直接是 {"type":"text","text":"..."} 对象
        if (content.ValueKind == JsonValueKind.Object &&
            content.TryGetProperty("text", out JsonElement directText) &&
            directText.ValueKind == JsonValueKind.String)
        {
            string? text = directText.GetString();
            return IsSystemInjectedText(text) ? null : text;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (JsonElement block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!block.TryGetProperty("type", out JsonElement blockType) ||
                blockType.ValueKind != JsonValueKind.String ||
                !string.Equals(blockType.GetString(), "text", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (block.TryGetProperty("text", out JsonElement textElement) &&
                textElement.ValueKind == JsonValueKind.String)
            {
                string? part = textElement.GetString();
                if (!string.IsNullOrWhiteSpace(part) && !IsSystemInjectedText(part))
                {
                    parts.Add(part.Trim());
                }
            }
        }

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    internal static bool IsSystemInjectedText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        string trimmed = text.TrimStart();
        return trimmed.StartsWith("<ide_opened_file>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<ide_selection>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<system-reminder>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<command-name>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<command-message>", StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith("<local-command-", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string normalized = WhitespacePattern.Replace(text, " ").Trim();
        return normalized.Length <= MaxSummaryLength
            ? normalized
            : normalized[..MaxSummaryLength] + "…";
    }

    private static string NormalizeDetailText(string text)
    {
        string normalized = WhitespacePattern.Replace(text, " ").Trim();
        return normalized.Length <= MaxDetailTextLength
            ? normalized
            : normalized[..MaxDetailTextLength] + "…";
    }
}
