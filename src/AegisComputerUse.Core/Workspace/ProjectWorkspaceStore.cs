using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AegisComputerUse.Core.Gemini;

namespace AegisComputerUse.Core.Workspace;

public sealed class SavedChatMessageRecord
{
    public string Role { get; set; } = "user";
    public string Header { get; set; } = string.Empty;
    public string MarkdownText { get; set; } = string.Empty;
    public string TimeText { get; set; } = string.Empty;
}

public sealed class SavedConversationRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProjectId { get; set; } = string.Empty;
    public string Title { get; set; } = "New Conversation";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string? CompactedSummary { get; set; }
    public long CumulativeTokens { get; set; }
    public int LastPromptTokens { get; set; }
    public int LastCandidatesTokens { get; set; }
    public int LastTotalTokens { get; set; }
    public List<SavedChatMessageRecord> Messages { get; set; } = [];
    public List<string> HistoryJson { get; set; } = [];
}

public sealed class SavedProjectRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Основной проект";
    public string FolderPath { get; set; } = string.Empty;
    public bool IsExpanded { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public sealed class WorkspacePersistenceSnapshot
{
    public int Version { get; set; } = 1;
    public string? ActiveProjectId { get; set; }
    public string? ActiveConversationId { get; set; }
    public List<SavedProjectRecord> Projects { get; set; } = [];
    public List<SavedConversationRecord> Conversations { get; set; } = [];
}

public sealed record ChatCompactionResult(
    string SummaryText,
    List<JsonNode> CompactedHistory,
    int PreviousTokensEstimate,
    int NewTokensEstimate);

public static class ProjectWorkspaceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void SaveSnapshot(string filePath, WorkspacePersistenceSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(snapshot);

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = filePath + ".tmp";
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, filePath, overwrite: true);
    }

    public static WorkspacePersistenceSnapshot? LoadSnapshot(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            var snapshot = JsonSerializer.Deserialize<WorkspacePersistenceSnapshot>(json, JsonOptions);
            if (snapshot is null || (snapshot.Projects.Count == 0 && snapshot.Conversations.Count == 0))
                return null;
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    public static string BuildSafeProjectFolderName(string projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
            return "Project";

        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(projectName.Length);
        foreach (char c in projectName.Trim())
        {
            if (Array.IndexOf(invalid, c) >= 0 || c is ':' or '/' or '\\')
                sb.Append('_');
            else
                sb.Append(c);
        }

        string cleaned = sb.ToString().Trim('.', ' ', '_');
        return string.IsNullOrWhiteSpace(cleaned) ? "Project" : cleaned;
    }

    public static List<string> SerializeHistoryForDisk(IReadOnlyList<JsonNode> history)
    {
        var list = new List<string>(history.Count);
        foreach (JsonNode node in history)
        {
            JsonNode sanitized = SanitizeHistoryNode(node.DeepClone());
            list.Add(sanitized.ToJsonString());
        }
        return list;
    }

    public static List<JsonNode> DeserializeHistoryFromDisk(IEnumerable<string>? serializedNodes)
    {
        var list = new List<JsonNode>();
        if (serializedNodes is null) return list;

        foreach (string raw in serializedNodes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                JsonNode? parsed = JsonNode.Parse(raw);
                if (parsed is not null)
                {
                    if (parsed is JsonObject pobj)
                    {
                        string? r = pobj["role"]?.GetValue<string>();
                        if (string.Equals(r, "function", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(r, "tool", StringComparison.OrdinalIgnoreCase))
                        {
                            pobj["role"] = "user";
                        }
                        else if (string.Equals(r, "assistant", StringComparison.OrdinalIgnoreCase))
                        {
                            pobj["role"] = "model";
                        }
                    }
                    list.Add(parsed);
                }
            }
            catch
            {
                // Skip malformed entry safely
            }
        }
        return list;
    }

    private static JsonNode SanitizeHistoryNode(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            string? role = obj["role"]?.GetValue<string>();
            if (string.Equals(role, "function", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                obj["role"] = "user";
            }
            else if (string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                obj["role"] = "model";
            }
        }

        if (node is JsonObject objParts && objParts["parts"] is JsonArray parts)
        {
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                if (parts[i] is not JsonObject partObj) continue;

                if (partObj["inlineData"] is JsonObject inlineObj)
                {
                    string mime = inlineObj["mimeType"]?.GetValue<string>() ?? string.Empty;
                    if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                        (inlineObj["data"]?.GetValue<string>()?.Length ?? 0) > 4096)
                    {
                        parts[i] = new JsonObject { ["text"] = "[Saved screenshot omitted from disk]" };
                        continue;
                    }
                }

                if (partObj["functionResponse"] is JsonObject fnResp && fnResp["parts"] is JsonArray fnParts)
                {
                    fnResp.Remove("parts");
                }
            }
        }
        return node;
    }
}

public static class ChatContextCompactor
{
    public static int EstimateHistoryTokens(IReadOnlyList<JsonNode> history, int? reportedTotalTokens = null)
    {
        int totalChars = 0;
        int imageCount = 0;

        foreach (JsonNode node in history)
        {
            if (node is not JsonObject obj || obj["parts"] is not JsonArray parts)
                continue;

            foreach (JsonNode? p in parts)
            {
                if (p is not JsonObject po) continue;
                if (po["text"]?.GetValue<string>() is string txt)
                {
                    totalChars += txt.Length;
                }
                else if (po["inlineData"] is not null)
                {
                    imageCount++;
                }
                else if (po["functionCall"] is JsonObject fc)
                {
                    totalChars += fc.ToJsonString().Length;
                }
                else if (po["functionResponse"] is JsonObject fr)
                {
                    totalChars += (fr["response"]?.ToJsonString().Length ?? 32);
                    if (fr["parts"] is JsonArray fp && fp.Count > 0)
                        imageCount++;
                }
            }
        }

        int heuristic = Math.Max(1, (int)Math.Ceiling(totalChars / 3.4) + (imageCount * 520));
        if (reportedTotalTokens.HasValue && reportedTotalTokens.Value > heuristic)
        {
            return reportedTotalTokens.Value;
        }
        return heuristic;
    }

    public static string ExtractReadableTranscript(
        IReadOnlyList<SavedChatMessageRecord> visibleMessages,
        IReadOnlyList<JsonNode> history,
        string? existingSummary = null)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(existingSummary))
        {
            sb.AppendLine("Предыдущая сжатая сводка:");
            sb.AppendLine(existingSummary.Trim());
            sb.AppendLine();
        }

        if (visibleMessages.Count > 0)
        {
            foreach (var msg in visibleMessages.TakeLast(40))
            {
                if (msg.Role == "compact") continue;
                string tag = msg.Role == "user" ? "Пользователь" : "Ассистент";
                string text = msg.MarkdownText.Trim();
                if (text.Length > 1400) text = text[..1400] + "…";
                sb.AppendLine($"[{tag}]: {text}");
            }
            return sb.ToString().Trim();
        }

        foreach (JsonNode node in history.TakeLast(40))
        {
            if (node is not JsonObject obj || obj["parts"] is not JsonArray parts) continue;
            string role = obj["role"]?.GetValue<string>() == "model" ? "Ассистент" : "Пользователь";
            foreach (JsonNode? p in parts)
            {
                if (p is not JsonObject po) continue;
                if (po["thought"]?.GetValue<bool>() == true) continue;
                if (po["text"]?.GetValue<string>() is string txt &&
                    !string.IsNullOrWhiteSpace(txt) &&
                    !txt.StartsWith("[Previous screenshot", StringComparison.Ordinal) &&
                    !txt.StartsWith("[Saved screenshot", StringComparison.Ordinal))
                {
                    string clean = txt.Trim();
                    if (clean.Length > 1200) clean = clean[..1200] + "…";
                    sb.AppendLine($"[{role}]: {clean}");
                }
            }
        }

        return sb.ToString().Trim();
    }

    public static string BuildDeterministicLocalSummary(
        IReadOnlyList<SavedChatMessageRecord> visibleMessages,
        IReadOnlyList<JsonNode> history,
        string? existingSummary = null,
        string? customFocus = null)
    {
        var userGoals = new List<string>();
        var assistantOutcomes = new List<string>();

        foreach (var m in visibleMessages)
        {
            if (string.IsNullOrWhiteSpace(m.MarkdownText) || m.Role == "compact") continue;
            string line = m.MarkdownText.Replace("\r", " ").Replace("\n", " ").Trim();
            if (line.Length > 220) line = line[..218] + "…";

            if (m.Role == "user")
                userGoals.Add(line);
            else if (m.Role == "assistant")
                assistantOutcomes.Add(line);
        }

        if (userGoals.Count == 0 && assistantOutcomes.Count == 0)
        {
            foreach (JsonNode node in history)
            {
                if (node is not JsonObject obj || obj["parts"] is not JsonArray parts) continue;
                bool isModel = obj["role"]?.GetValue<string>() == "model";
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["thought"]?.GetValue<bool>() == true) continue;
                    if (po["text"]?.GetValue<string>() is string txt &&
                        !string.IsNullOrWhiteSpace(txt) &&
                        !txt.StartsWith("[", StringComparison.Ordinal))
                    {
                        string line = txt.Replace("\r", " ").Replace("\n", " ").Trim();
                        if (line.Length > 220) line = line[..218] + "…";
                        if (isModel) assistantOutcomes.Add(line);
                        else userGoals.Add(line);
                    }
                }
            }
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(customFocus))
        {
            sb.AppendLine($"• Фокус сжатия: {customFocus.Trim()}");
        }
        if (!string.IsNullOrWhiteSpace(existingSummary))
        {
            string prev = existingSummary.Trim();
            if (prev.Length > 450) prev = prev[..448] + "…";
            sb.AppendLine($"• Ранее в сессии: {prev}");
        }
        if (userGoals.Count > 0)
        {
            sb.AppendLine("• Запросы пользователя:");
            foreach (string g in userGoals.TakeLast(6))
                sb.AppendLine($"  - {g}");
        }
        if (assistantOutcomes.Count > 0)
        {
            sb.AppendLine("• Ключевые ответы и результаты:");
            foreach (string a in assistantOutcomes.TakeLast(5))
                sb.AppendLine($"  - {a}");
        }

        string result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result)
            ? "• История диалога сжата; активный контекст готов к новым задачам."
            : result;
    }

    public static List<JsonNode> BuildCompactedHistoryNodes(string summaryText)
    {
        string safeSummary = string.IsNullOrWhiteSpace(summaryText)
            ? "Контекст предыдущих сообщений сжат."
            : summaryText.Trim();

        return
        [
            new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["text"] = $"[СЖАТЫЙ КОНТЕКСТ ДИАЛОГА (/compact)]\nНиже сохранена сжатая память предыдущих сообщений этой сессии. Используй её как контекст и помни все детали:\n\n{safeSummary}"
                    }
                }
            },
            new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["text"] = "Память диалога сжата и принята. Я помню контекст предыдущих шагов и готов продолжать."
                    }
                }
            }
        ];
    }

    public static async Task<ChatCompactionResult> CompactAsync(
        IReadOnlyList<SavedChatMessageRecord> visibleMessages,
        IReadOnlyList<JsonNode> currentHistory,
        string? existingSummary,
        string? customFocus,
        int? reportedTotalTokens,
        Func<string, CancellationToken, Task<string?>>? modelSummarizer,
        CancellationToken ct = default)
    {
        int beforeTokens = EstimateHistoryTokens(currentHistory, reportedTotalTokens);
        string transcript = ExtractReadableTranscript(visibleMessages, currentHistory, existingSummary);

        string? summary = null;
        if (modelSummarizer is not null && !string.IsNullOrWhiteSpace(transcript))
        {
            string focusClause = string.IsNullOrWhiteSpace(customFocus)
                ? string.Empty
                : $"\nОсобый акцент пользователя: {customFocus.Trim()}";

            string prompt =
                "Сожми историю диалога в краткую, плотную структурированную сводку памяти (на русском языке, до 10-12 пунктов без воды): " +
                "цели пользователя, выполненные действия, созданные файлы/пути, важные решения и текущий статус задачи." +
                focusClause + "\n\nИСТОРИЯ ДИАЛОГА:\n" + transcript;

            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(14));
                summary = await modelSummarizer(prompt, timeoutCts.Token).ConfigureAwait(false);
            }
            catch
            {
                summary = null;
            }
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = BuildDeterministicLocalSummary(visibleMessages, currentHistory, existingSummary, customFocus);
        }

        List<JsonNode> compactedNodes = BuildCompactedHistoryNodes(summary);
        int afterTokens = EstimateHistoryTokens(compactedNodes);

        return new ChatCompactionResult(summary.Trim(), compactedNodes, beforeTokens, afterTokens);
    }
}
