using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AegisComputerUse.Core.Gemini;

public sealed record UsageEventRecord(
    DateTimeOffset TimestampUtc,
    AiProviderKind Provider,
    string ModelId,
    int PromptTokens,
    int CandidatesTokens,
    int ThoughtsTokens,
    int CachedTokens,
    int TotalTokens);

public sealed record ModelQuotaLimits(
    int FiveHourRequestLimit,
    int FiveHourTokenLimit,
    int WeeklyRequestLimit,
    int WeeklyTokenLimit);

public sealed record ModelQuotaSnapshot(
    AiProviderKind Provider,
    string ModelId,
    string DisplayName,
    int FiveHourRequests,
    int FiveHourRequestLimit,
    long FiveHourTokens,
    int FiveHourTokenLimit,
    TimeSpan? FiveHourResetIn,
    int WeeklyRequests,
    int WeeklyRequestLimit,
    long WeeklyTokens,
    int WeeklyTokenLimit,
    TimeSpan? WeeklyResetIn)
{
    public double FiveHourPercent => Math.Clamp(
        Math.Max(
            FiveHourRequestLimit > 0 ? (double)FiveHourRequests * 100.0 / FiveHourRequestLimit : 0,
            FiveHourTokenLimit > 0 ? (double)FiveHourTokens * 100.0 / FiveHourTokenLimit : 0),
        0.0, 100.0);

    public double WeeklyPercent => Math.Clamp(
        Math.Max(
            WeeklyRequestLimit > 0 ? (double)WeeklyRequests * 100.0 / WeeklyRequestLimit : 0,
            WeeklyTokenLimit > 0 ? (double)WeeklyTokens * 100.0 / WeeklyTokenLimit : 0),
        0.0, 100.0);
}

/// <summary>
/// Persistent rolling usage and quota ledger (5-hour window + 7-day weekly window)
/// across Gemini and non-Gemini (OpenAI, Anthropic) models. Stores only numeric counters and model IDs.
/// </summary>
public sealed class UsageQuotaTracker
{
    public static readonly TimeSpan FiveHourWindow = TimeSpan.FromHours(5);
    public static readonly TimeSpan WeeklyWindow = TimeSpan.FromDays(7);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly string _ledgerPath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<UsageEventRecord> _events = [];

    public UsageQuotaTracker(string? customDirectory = null, Func<DateTimeOffset>? clock = null)
    {
        string dir = string.IsNullOrWhiteSpace(customDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisComputerUse")
            : Path.GetFullPath(customDirectory);
        _ledgerPath = Path.Combine(dir, "usage_ledger.json");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        LoadFromDisk();
    }

    public void RecordUsage(AiProviderKind provider, string modelId, GeminiUsageMetadata? usage)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return;

        int prompt = Math.Max(0, usage?.PromptTokens ?? 0);
        int output = Math.Max(0, usage?.CandidatesTokens ?? 0);
        int thoughts = Math.Max(0, usage?.ThoughtsTokens ?? 0);
        int cached = Math.Max(0, usage?.CachedTokens ?? 0);
        int total = (usage?.TotalTokens ?? 0) > 0
            ? usage!.TotalTokens
            : prompt + output + thoughts;

        var rec = new UsageEventRecord(
            _clock(),
            provider,
            modelId.Trim(),
            prompt,
            output,
            thoughts,
            cached,
            total);

        lock (_sync)
        {
            _events.Add(rec);
            PruneOldEventsLocked();
            SaveToDiskLocked();
        }
    }

    public ModelQuotaSnapshot GetModelSnapshot(AiProviderKind provider, string modelId, string? displayName = null)
    {
        DateTimeOffset now = _clock();
        DateTimeOffset fiveHourCutoff = now - FiveHourWindow;
        DateTimeOffset weeklyCutoff = now - WeeklyWindow;

        var limits = ResolveDefaultLimits(provider, modelId);

        int fhReq = 0;
        long fhTok = 0;
        DateTimeOffset? oldestFh = null;

        int wkReq = 0;
        long wkTok = 0;
        DateTimeOffset? oldestWk = null;

        lock (_sync)
        {
            foreach (var ev in _events)
            {
                if (ev.Provider != provider || !string.Equals(ev.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (ev.TimestampUtc >= weeklyCutoff)
                {
                    wkReq++;
                    wkTok += ev.TotalTokens;
                    if (oldestWk is null || ev.TimestampUtc < oldestWk.Value)
                        oldestWk = ev.TimestampUtc;
                }

                if (ev.TimestampUtc >= fiveHourCutoff)
                {
                    fhReq++;
                    fhTok += ev.TotalTokens;
                    if (oldestFh is null || ev.TimestampUtc < oldestFh.Value)
                        oldestFh = ev.TimestampUtc;
                }
            }
        }

        TimeSpan? fhReset = oldestFh.HasValue ? ClampPositive(oldestFh.Value + FiveHourWindow - now) : null;
        TimeSpan? wkReset = oldestWk.HasValue ? ClampPositive(oldestWk.Value + WeeklyWindow - now) : null;

        return new ModelQuotaSnapshot(
            provider,
            modelId,
            string.IsNullOrWhiteSpace(displayName) ? modelId : displayName,
            fhReq,
            limits.FiveHourRequestLimit,
            fhTok,
            limits.FiveHourTokenLimit,
            fhReset,
            wkReq,
            limits.WeeklyRequestLimit,
            wkTok,
            limits.WeeklyTokenLimit,
            wkReset);
    }

    public IReadOnlyList<ModelQuotaSnapshot> GetAllTrackedSnapshots(
        IEnumerable<(AiProviderKind Provider, string ModelId, string DisplayName)>? knownModels = null)
    {
        var seen = new Dictionary<string, (AiProviderKind Provider, string ModelId, string DisplayName)>(StringComparer.OrdinalIgnoreCase);

        if (knownModels is not null)
        {
            foreach (var item in knownModels)
            {
                string key = $"{item.Provider}:{item.ModelId}";
                seen.TryAdd(key, item);
            }
        }

        lock (_sync)
        {
            DateTimeOffset weeklyCutoff = _clock() - WeeklyWindow;
            foreach (var ev in _events)
            {
                if (ev.TimestampUtc < weeklyCutoff) continue;
                string key = $"{ev.Provider}:{ev.ModelId}";
                seen.TryAdd(key, (ev.Provider, ev.ModelId, ev.ModelId));
            }
        }

        var result = new List<ModelQuotaSnapshot>(seen.Count);
        foreach (var entry in seen.Values)
        {
            result.Add(GetModelSnapshot(entry.Provider, entry.ModelId, entry.DisplayName));
        }

        return result
            .OrderByDescending(s => s.FiveHourTokens)
            .ThenByDescending(s => s.WeeklyTokens)
            .ThenBy(s => s.Provider)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ModelQuotaLimits ResolveDefaultLimits(AiProviderKind provider, string modelId)
    {
        string id = modelId.ToLowerInvariant();
        return provider switch
        {
            AiProviderKind.GoogleGemini when id.Contains("3.8") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 20, FiveHourTokenLimit: 250_000, WeeklyRequestLimit: 140, WeeklyTokenLimit: 1_750_000),
            AiProviderKind.GoogleGemini when id.Contains("lite") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 300, FiveHourTokenLimit: 2_000_000, WeeklyRequestLimit: 2_000, WeeklyTokenLimit: 14_000_000),
            AiProviderKind.GoogleGemini when id.Contains("pro") || id.Contains("argon") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 50, FiveHourTokenLimit: 500_000, WeeklyRequestLimit: 350, WeeklyTokenLimit: 3_500_000),
            AiProviderKind.GoogleGemini =>
                new ModelQuotaLimits(FiveHourRequestLimit: 150, FiveHourTokenLimit: 1_000_000, WeeklyRequestLimit: 1_000, WeeklyTokenLimit: 7_000_000),
            AiProviderKind.Anthropic when id.Contains("opus") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 45, FiveHourTokenLimit: 400_000, WeeklyRequestLimit: 300, WeeklyTokenLimit: 2_800_000),
            AiProviderKind.Anthropic =>
                new ModelQuotaLimits(FiveHourRequestLimit: 100, FiveHourTokenLimit: 800_000, WeeklyRequestLimit: 700, WeeklyTokenLimit: 5_600_000),
            AiProviderKind.OpenAI when id.Contains("o3") || id.Contains("gpt-5") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 80, FiveHourTokenLimit: 800_000, WeeklyRequestLimit: 500, WeeklyTokenLimit: 5_000_000),
            AiProviderKind.OpenAI =>
                new ModelQuotaLimits(FiveHourRequestLimit: 160, FiveHourTokenLimit: 1_500_000, WeeklyRequestLimit: 1_000, WeeklyTokenLimit: 10_000_000),
            AiProviderKind.DeepSeek when id.Contains("reasoner") =>
                new ModelQuotaLimits(FiveHourRequestLimit: 120, FiveHourTokenLimit: 1_000_000, WeeklyRequestLimit: 800, WeeklyTokenLimit: 7_000_000),
            AiProviderKind.DeepSeek =>
                new ModelQuotaLimits(FiveHourRequestLimit: 250, FiveHourTokenLimit: 2_000_000, WeeklyRequestLimit: 1_500, WeeklyTokenLimit: 14_000_000),
            _ =>
                new ModelQuotaLimits(FiveHourRequestLimit: 100, FiveHourTokenLimit: 1_000_000, WeeklyRequestLimit: 700, WeeklyTokenLimit: 7_000_000)
        };
    }

    public static string FormatResetCountdown(TimeSpan? remaining)
    {
        if (remaining is null || remaining.Value <= TimeSpan.Zero)
            return "активен";

        var ts = remaining.Value;
        if (ts.TotalDays >= 1)
            return $"{(int)ts.TotalDays}д {ts.Hours}ч";
        if (ts.TotalHours >= 1)
            return $"{(int)ts.TotalHours}ч {ts.Minutes}м";
        return $"{Math.Max(1, ts.Minutes)}м";
    }

    private static TimeSpan ClampPositive(TimeSpan ts) => ts < TimeSpan.Zero ? TimeSpan.Zero : ts;

    private void PruneOldEventsLocked()
    {
        DateTimeOffset cutoff = _clock() - WeeklyWindow;
        _events.RemoveAll(e => e.TimestampUtc < cutoff);
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_ledgerPath)) return;
            string json = File.ReadAllText(_ledgerPath);
            var loaded = JsonSerializer.Deserialize<List<UsageEventRecord>>(json, JsonOpts);
            if (loaded is null) return;
            lock (_sync)
            {
                _events.Clear();
                _events.AddRange(loaded);
                PruneOldEventsLocked();
            }
        }
        catch
        {
            // Ignore malformed ledger on startup
        }
    }

    private void SaveToDiskLocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_ledgerPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(_events, JsonOpts);
            File.WriteAllText(_ledgerPath, json);
        }
        catch
        {
            // Never crash agent loop on ledger write errors
        }
    }
}
