using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace MyClaudeLauncher;

/// <summary>阅读器里的一条消息。</summary>
internal sealed class SessionMessage
{
    /// <summary>user / assistant / tool。</summary>
    public string Role { get; init; } = "";

    /// <summary>text / tool_use / tool_result。</summary>
    public string Kind { get; init; } = "text";

    public string Text { get; init; } = "";
    public DateTime? Timestamp { get; init; }
}

/// <summary>一个会话文件的完整内容（已按上限截断）。</summary>
internal sealed class SessionContent
{
    public List<SessionMessage> Messages { get; } = new();
    public bool Truncated { get; set; }
    public string? Model { get; set; }
}

/// <summary>
/// 把 .jsonl 会话文件解析成“可读对话”。
///
/// 展示规则：
/// - 用户 / 助手的文本消息原样展示；
/// - 助手发起的工具调用展示为「助手 · 工具调用 + 参数 JSON」；
/// - 工具执行结果展示为「工具结果」，单条最多 2000 字，避免刷屏；
/// - thinking / redacted_thinking 不展示；
/// - 跳过 isSidechain 的子智能体内部消息，只保留主对话；
/// - 超过 3000 条或 300 万字符时截断，并在阅读器顶部提示。
/// </summary>
internal static class SessionContentLoader
{
    private const int MaxMessages = 3000;
    private const int MaxCharacters = 3_000_000;
    private const int MaxToolInputLength = 1200;
    private const int MaxToolResultLength = 2000;

    public static SessionContent Load(SessionRecord record, CancellationToken cancellationToken)
    {
        var content = new SessionContent();
        int characters = 0;

        try
        {
            using var stream = new FileStream(
                record.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(
                stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            int lineNumber = 0;
            string? line;

            while ((line = reader.ReadLine()) != null)
            {
                if (++lineNumber % 200 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (line.Length == 0)
                {
                    continue;
                }

                if (!TryAppendLine(line, content, ref characters))
                {
                    content.Truncated = true;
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
            // 文件损坏 / 被占用：返回已经读到的部分
        }

        return content;
    }

    private static bool TryAppendLine(string line, SessionContent content, ref int characters)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            if (!root.TryGetProperty("type", out JsonElement typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return true;
            }

            string? type = typeElement.GetString();
            if (type != "user" && type != "assistant")
            {
                return true;
            }

            // 子智能体的内部对话不放进主对话阅读器
            if (root.TryGetProperty("isSidechain", out JsonElement sidechain) &&
                sidechain.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            DateTime? timestamp = null;
            if (root.TryGetProperty("timestamp", out JsonElement timestampElement) &&
                timestampElement.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(timestampElement.GetString(), out DateTimeOffset parsed))
            {
                timestamp = parsed.LocalDateTime;
            }

            string role = type;

            if (!root.TryGetProperty("message", out JsonElement message) ||
                message.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            // 用最后一条真实模型消息的 model；<synthetic> 是 Claude Code 合成的提示消息，忽略
            if (role == "assistant" &&
                message.TryGetProperty("model", out JsonElement modelElement) &&
                modelElement.ValueKind == JsonValueKind.String)
            {
                string? model = modelElement.GetString();
                if (!string.IsNullOrWhiteSpace(model) &&
                    !model.StartsWith("<", StringComparison.Ordinal))
                {
                    content.Model = model;
                }
            }

            if (!message.TryGetProperty("content", out JsonElement body))
            {
                return true;
            }

            if (body.ValueKind == JsonValueKind.String)
            {
                string? text = body.GetString();
                return SessionScanner.IsSystemInjectedText(text) ||
                       AddMessage(content, role, "text", text ?? "", timestamp, ref characters);
            }

            if (body.ValueKind != JsonValueKind.Array)
            {
                return true;
            }

            foreach (JsonElement block in body.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string blockType = block.TryGetProperty("type", out JsonElement blockTypeElement) &&
                                   blockTypeElement.ValueKind == JsonValueKind.String
                    ? blockTypeElement.GetString() ?? ""
                    : "";

                switch (blockType)
                {
                    case "text":
                    {
                        string? text = block.TryGetProperty("text", out JsonElement textElement) &&
                                       textElement.ValueKind == JsonValueKind.String
                            ? textElement.GetString()
                            : null;

                        if (!SessionScanner.IsSystemInjectedText(text) &&
                            !AddMessage(content, role, "text", text ?? "", timestamp, ref characters))
                        {
                            return false;
                        }

                        break;
                    }

                    case "tool_use":
                    {
                        string name = block.TryGetProperty("name", out JsonElement nameElement) &&
                                      nameElement.ValueKind == JsonValueKind.String
                            ? nameElement.GetString() ?? "unknown"
                            : "unknown";

                        string input = block.TryGetProperty("input", out JsonElement inputElement)
                            ? inputElement.GetRawText()
                            : "{}";

                        input = Truncate(input, MaxToolInputLength);

                        if (!AddMessage(
                                content, "assistant", "tool_use",
                                $"调用工具：{name}{Environment.NewLine}{input}",
                                timestamp, ref characters))
                        {
                            return false;
                        }

                        break;
                    }

                    case "tool_result":
                    {
                        string result = ExtractToolResult(block);
                        if (!AddMessage(content, "tool", "tool_result", result, timestamp, ref characters))
                        {
                            return false;
                        }

                        break;
                    }

                    case "image":
                    {
                        if (!AddMessage(content, role, "text", "[图片]", timestamp, ref characters))
                        {
                            return false;
                        }

                        break;
                    }

                    // thinking / redacted_thinking / server_tool_use 等不展示
                }
            }
        }
        catch
        {
            // 损坏行：跳过
        }

        return true;
    }

    private static bool AddMessage(
        SessionContent content,
        string role,
        string kind,
        string text,
        DateTime? timestamp,
        ref int characters)
    {
        if (content.Messages.Count >= MaxMessages || characters >= MaxCharacters)
        {
            return false;
        }

        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        int remaining = MaxCharacters - characters;
        if (text.Length > remaining)
        {
            text = text[..Math.Max(0, remaining)] + "…";
        }

        characters += text.Length;

        content.Messages.Add(new SessionMessage
        {
            Role = role,
            Kind = kind,
            Text = text,
            Timestamp = timestamp,
        });

        return content.Messages.Count < MaxMessages && characters < MaxCharacters;
    }

    private static string ExtractToolResult(JsonElement block)
    {
        string prefix = block.TryGetProperty("is_error", out JsonElement errorElement) &&
                        errorElement.ValueKind == JsonValueKind.True
            ? "[工具错误]" + Environment.NewLine
            : "";

        if (!block.TryGetProperty("content", out JsonElement content))
        {
            return prefix + "（无输出）";
        }

        string text;

        if (content.ValueKind == JsonValueKind.String)
        {
            text = content.GetString() ?? "";
        }
        else if (content.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();

            foreach (JsonElement item in content.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string type = item.TryGetProperty("type", out JsonElement itemType) &&
                              itemType.ValueKind == JsonValueKind.String
                    ? itemType.GetString() ?? ""
                    : "";

                if (type == "text")
                {
                    string? part = item.TryGetProperty("text", out JsonElement textElement) &&
                                   textElement.ValueKind == JsonValueKind.String
                        ? textElement.GetString()
                        : null;

                    if (!string.IsNullOrEmpty(part))
                    {
                        parts.Add(part);
                    }
                }
                else if (type == "image")
                {
                    parts.Add("[图片]");
                }
                else
                {
                    parts.Add($"[{type}]");
                }
            }

            text = string.Join(Environment.NewLine, parts);
        }
        else
        {
            text = content.GetRawText();
        }

        return prefix + Truncate(text, MaxToolResultLength);
    }

    private static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        return text[..maxLength] + Environment.NewLine + "…（已截断）";
    }
}
