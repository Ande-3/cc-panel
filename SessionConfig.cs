using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MyClaudeLauncher;

/// <summary>
/// 会话管理器的持久化设置。
///
/// 注意：它使用独立的 <c>session-manager.json</c>，不会覆盖旧版启动器的
/// <c>config.json</c>（里面可能有用户的服务商/密钥配置）。旧配置只做只读迁移。
/// </summary>
internal sealed class SessionManagerConfig
{
    /// <summary>额外扫描目录（工作区里的 .myclaude_config\projects 等）。全局目录始终扫描。</summary>
    public List<string> ExtraRoots { get; set; } = new();

    public int WindowWidth { get; set; } = 960;
    public int WindowHeight { get; set; } = 620;
    public int WindowLeft { get; set; } = int.MinValue;
    public int WindowTop { get; set; } = int.MinValue;
    public bool Maximized { get; set; }

    /// <summary>列表与详情面板的分隔位置。</summary>
    public int SplitterDistance { get; set; } = 340;

    public string SortProperty { get; set; } = nameof(SessionRecord.LastActiveAt);
    public bool SortAscending { get; set; }

    public bool AutoRefresh { get; set; }

    /// <summary>阅读器显示模式：detailed（详细，默认）或 concise（简洁）。</summary>
    public string ViewMode { get; set; } = ViewModes.Detailed;
}

/// <summary>阅读器的两种显示模式。</summary>
internal static class ViewModes
{
    public const string Detailed = "detailed";
    public const string Concise = "concise";

    public static string Normalize(string? mode) =>
        string.Equals(mode, Concise, StringComparison.OrdinalIgnoreCase) ? Concise : Detailed;
}

/// <summary>session-manager.json 的读写（原子写入 + .bak 恢复）。</summary>
internal static class SessionConfigStore
{
    public static string ConfigDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyClaudeLauncher");

    public static string ConfigFilePath => Path.Combine(ConfigDirectory, "session-manager.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static SessionManagerConfig Load(out string? error)
    {
        error = null;

        if (!File.Exists(ConfigFilePath))
        {
            var fresh = new SessionManagerConfig();
            MigrateFromLauncherConfig(fresh);
            Normalize(fresh);
            Save(fresh);
            return fresh;
        }

        SessionManagerConfig config;
        try
        {
            config = Deserialize(File.ReadAllText(ConfigFilePath)) ?? new SessionManagerConfig();
        }
        catch (Exception ex)
        {
            error = ex.Message;
            config = new SessionManagerConfig();

            string backupPath = ConfigFilePath + ".bak";
            if (File.Exists(backupPath))
            {
                try
                {
                    SessionManagerConfig? recovered = Deserialize(File.ReadAllText(backupPath));
                    if (recovered != null)
                    {
                        config = recovered;
                    }
                }
                catch
                {
                    // 备份也坏了：使用默认值
                }
            }
        }

        Normalize(config);
        return config;
    }

    public static void Save(SessionManagerConfig config)
    {
        string json = JsonSerializer.Serialize(config, JsonOptions);
        AtomicFile.WriteAllText(ConfigFilePath, json, ConfigFilePath + ".bak");
    }

    private static SessionManagerConfig? Deserialize(string json) =>
        JsonSerializer.Deserialize<SessionManagerConfig>(json, JsonOptions);

    private static void Normalize(SessionManagerConfig config)
    {
        config.ExtraRoots ??= new List<string>();

        string globalRoot = SessionScanner.GlobalProjectsDirectory;
        config.ExtraRoots = config.ExtraRoots
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Where(root => !string.Equals(root, globalRoot, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (config.WindowWidth < 640)
        {
            config.WindowWidth = 960;
        }

        if (config.WindowHeight < 420)
        {
            config.WindowHeight = 620;
        }

        if (config.SplitterDistance < 120)
        {
            config.SplitterDistance = 340;
        }

        if (string.IsNullOrWhiteSpace(config.SortProperty))
        {
            config.SortProperty = nameof(SessionRecord.LastActiveAt);
        }

        config.ViewMode = ViewModes.Normalize(config.ViewMode);
    }

    /// <summary>读取阅读器显示模式（读取失败时回落到「详细」）。</summary>
    public static string LoadViewMode()
    {
        try
        {
            return Load(out _).ViewMode;
        }
        catch
        {
            return ViewModes.Detailed;
        }
    }

    /// <summary>保存阅读器显示模式：先读最新配置再写，避免覆盖主窗口刚保存的其它设置。</summary>
    public static void SaveViewMode(string mode)
    {
        try
        {
            SessionManagerConfig config = Load(out _);
            config.ViewMode = ViewModes.Normalize(mode);
            Save(config);
        }
        catch
        {
            // 保存失败不影响阅读
        }
    }

    /// <summary>
    /// 首次运行时的只读迁移：旧版启动器会把隔离配置目录放在工作区下，
    /// 如果旧 config.json 里记录的工作区存在，就自动把它的 projects 目录加进扫描列表。
    /// 绝不修改旧 config.json。
    /// </summary>
    private static void MigrateFromLauncherConfig(SessionManagerConfig config)
    {
        try
        {
            string oldConfigPath = Path.Combine(ConfigDirectory, "config.json");
            if (!File.Exists(oldConfigPath))
            {
                return;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(oldConfigPath));
            if (!document.RootElement.TryGetProperty("ProjectDirectory", out JsonElement directory) ||
                directory.ValueKind != JsonValueKind.String)
            {
                return;
            }

            string? workDirectory = directory.GetString();
            if (string.IsNullOrWhiteSpace(workDirectory))
            {
                return;
            }

            string isolated = Path.Combine(workDirectory, ".myclaude_config", "projects");
            if (Directory.Exists(isolated))
            {
                config.ExtraRoots.Add(isolated);
            }

            string nested = Path.Combine(workDirectory, "projects");
            if (Directory.Exists(nested))
            {
                config.ExtraRoots.Add(nested);
            }
        }
        catch
        {
            // 迁移失败不影响正常使用
        }
    }
}

/// <summary>
/// 原子写文本文件：先写同目录 .tmp，再整体替换目标（旧文件留作 .bak）。
/// 避免写盘途中崩溃留下半截 JSON。
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string content, string? backupPath)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = path + ".tmp";

        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tempPath, path, backupPath);
                    return;
                }
                catch (IOException)
                {
                    // 某些文件系统不支持 Replace：退化为普通覆盖
                }
                catch (PlatformNotSupportedException)
                {
                }
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // 清理失败无所谓
            }
        }
    }
}
