using System.IO;
using AegisComputerUse.Core.Gemini;

namespace AegisComputerUse.Tests;

public sealed class UsageQuotaTrackerTests
{
    [Fact]
    public void UsageQuotaTracker_TracksFiveHourAndWeeklyRollingWindowsAndPersistence()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "aegis_quota_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
            var tracker = new UsageQuotaTracker(tempDir, () => now);

            // Event 1: 6 hours ago (inside weekly window, outside 5-hour window)
            now = new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.Zero);
            tracker.RecordUsage(AiProviderKind.GoogleGemini, "gemini-flash-lite-latest",
                new GeminiUsageMetadata(1000, 500, 1500, 0, 0));

            // Event 2: 1 hour ago (inside both 5-hour and weekly windows)
            now = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
            tracker.RecordUsage(AiProviderKind.GoogleGemini, "gemini-flash-lite-latest",
                new GeminiUsageMetadata(2000, 1000, 3000, 200, 300));

            // Event 3: non-Gemini model (Claude)
            tracker.RecordUsage(AiProviderKind.Anthropic, "claude-sonnet-4-6",
                new GeminiUsageMetadata(4000, 1500, 5500, 0, 0));

            // Evaluate at 12:00 UTC
            now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
            var geminiSnap = tracker.GetModelSnapshot(AiProviderKind.GoogleGemini, "gemini-flash-lite-latest", "Gemini Flash-Lite");

            Assert.Equal(1, geminiSnap.FiveHourRequests);
            Assert.Equal(3000, geminiSnap.FiveHourTokens);
            Assert.Equal(2, geminiSnap.WeeklyRequests);
            Assert.Equal(4500, geminiSnap.WeeklyTokens);
            Assert.NotNull(geminiSnap.FiveHourResetIn);
            Assert.Equal(4, (int)Math.Round(geminiSnap.FiveHourResetIn!.Value.TotalHours));

            // Reload from disk in a fresh tracker instance to verify persistence
            var reloaded = new UsageQuotaTracker(tempDir, () => now);
            var all = reloaded.GetAllTrackedSnapshots(
            [
                (AiProviderKind.GoogleGemini, "gemini-flash-lite-latest", "Gemini Flash-Lite"),
                (AiProviderKind.Anthropic, "claude-sonnet-4-6", "Claude Sonnet 4.6"),
                (AiProviderKind.OpenAI, "gpt-5.4", "GPT-5.4")
            ]);

            Assert.Equal(3, all.Count);
            var claudeSnap = Assert.Single(all, s => s.Provider == AiProviderKind.Anthropic);
            Assert.Equal(5500, claudeSnap.FiveHourTokens);
            Assert.Equal(1, claudeSnap.WeeklyRequests);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UsageQuotaTracker_FormatsResetCountdownCleanly()
    {
        Assert.Equal("активен", UsageQuotaTracker.FormatResetCountdown(null));
        Assert.Equal("2д 3ч", UsageQuotaTracker.FormatResetCountdown(new TimeSpan(2, 3, 15, 0)));
        Assert.Equal("4ч 20м", UsageQuotaTracker.FormatResetCountdown(new TimeSpan(4, 20, 0)));
        Assert.Equal("15м", UsageQuotaTracker.FormatResetCountdown(TimeSpan.FromMinutes(15)));
    }
}
