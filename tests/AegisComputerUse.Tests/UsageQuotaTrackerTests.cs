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

    [Fact]
    public void GoogleOAuthService_BuildsPkceUrl_AndPersistsEncryptedDpapiSession()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "aegis_oauth_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            string verifier = GoogleOAuthService.GeneratePkceVerifier();
            string challenge = GoogleOAuthService.ComputePkceChallenge(verifier);
            Assert.True(verifier.Length >= 40);
            Assert.True(challenge.Length >= 40);
            Assert.NotEqual(verifier, challenge);

            string url = GoogleOAuthService.BuildAuthorizationUrl("test-client-id.apps.googleusercontent.com", "http://127.0.0.1:51234/callback/", challenge, "state123");
            Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url, StringComparison.Ordinal);
            Assert.Contains("code_challenge_method=S256", url, StringComparison.Ordinal);
            Assert.Contains("state=state123", url, StringComparison.Ordinal);

            var service = new GoogleOAuthService(tempDir);
            var session = new GoogleOAuthSession(
                "user@gmail.com",
                "Test User",
                "ya29.test_access_token",
                "1//test_refresh",
                DateTimeOffset.UtcNow.AddHours(1),
                "test-client-id.apps.googleusercontent.com",
                null);

            service.SaveSession(session);
            var loaded = service.LoadSession();
            Assert.NotNull(loaded);
            Assert.Equal("user@gmail.com", loaded!.Email);
            Assert.Equal("ya29.test_access_token", loaded.AccessToken);
            Assert.False(loaded.IsExpired);

            using var bearer = loaded.CreateBearerSealedSecret();
            string raw = bearer.UseSecret(chars => new string(chars));
            Assert.StartsWith("oauth2:ya29.", raw, StringComparison.Ordinal);

            service.ClearSession();
            Assert.Null(service.LoadSession());
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ActionSecurityGuard_AllowsUnlimitedSteps_WhenUnlimitedStepsEnabled()
    {
        var guard = new AegisComputerUse.Core.Security.ActionSecurityGuard(
            new AegisComputerUse.Core.Security.ActionSecurityPolicyOptions
            {
                MaxStepsPerRun = 5,
                UnlimitedSteps = true
            });

        using var doc = System.Text.Json.JsonDocument.Parse("{\"x\": 500, \"y\": 500}");
        var decision = guard.EvaluateAction("click_at", doc.RootElement, currentStepNumber: 250, screenWidth: 1920, screenHeight: 1080);
        Assert.Equal(AegisComputerUse.Core.Security.ActionVerdict.Allow, decision.Verdict);
    }

    [Fact]
    public void OpenRouter_ValidatesFreeModelIdsAndCatalog()
    {
        Assert.Equal("deepseek/deepseek-r1:free",
            MultiProviderTransport.ValidateProviderModelId(AiProviderKind.OpenRouter, "deepseek/deepseek-r1:free"));
        Assert.Equal("deepseek/deepseek-chat-v3-0324:free",
            MultiProviderTransport.ValidateProviderModelId(AiProviderKind.OpenRouter, "deepseek/deepseek-chat-v3-0324:free"));
        Assert.Throws<ArgumentException>(() =>
            MultiProviderTransport.ValidateProviderModelId(AiProviderKind.OpenRouter, "../etc/passwd"));

        var models = AiProviderCatalog.GetModelsForProvider(AiProviderKind.OpenRouter);
        Assert.Contains(models, m => m.ModelId == "deepseek/deepseek-r1:free");
        Assert.Contains(models, m => m.ModelId == "nvidia/nemotron-3.5-super-vl:free");
        Assert.Equal("~z-ai/glm-latest:free",
            MultiProviderTransport.ValidateProviderModelId(AiProviderKind.OpenRouter, "~z-ai/glm-latest:free"));
        Assert.Equal("openrouter.ai", MultiProviderTransport.GetExpectedHost(AiProviderKind.OpenRouter));
    }

    [Fact]
    public void FailoverPriority_ExcludesDeadAndUtilityModels_AndRanksVerifiedWorkingModelsFirst()
    {
        // Utility / zero-free-quota / broken models must be excluded from failover
        Assert.True(AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.GoogleGemini, "gemini-3.8-flash-tts"));
        Assert.True(AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.GoogleGemini, "gemini-transcribe-1"));
        Assert.True(AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.OpenRouter, "google/lyria-4"));
        Assert.True(AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.OpenRouter, "nvidia/nemotron-3-ultra-550b-a55b:free"));
        Assert.True(AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.OpenRouter, "scaledown/toolcall-fast:free"));
        Assert.True(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.GoogleGemini, "gemini-2.5-computer-use-preview-10-2025"));
        Assert.True(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.GoogleGemini, "gemini-4-argon"));

        // Verified working models must rank high (> 850) and not be excluded
        Assert.False(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.GoogleGemini, "gemini-3.5-flash-lite"));
        Assert.False(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.GoogleGemini, "gemini-flash-lite-latest"));
        Assert.False(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.GoogleGemini, "gemma-4-31b-it"));
        Assert.False(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.OpenRouter, "nvidia/nemotron-3.5-super-vl:free"));
        Assert.False(AiProviderCatalog.IsKnownRetiredOrZeroFreeQuotaModel(AiProviderKind.OpenRouter, "liquid/lfm-3-1.7b:free"));

        Assert.True(AiProviderCatalog.GetFreeTierPriorityScore(AiProviderKind.GoogleGemini, "gemini-3.5-flash-lite") >
                    AiProviderCatalog.GetFreeTierPriorityScore(AiProviderKind.GoogleGemini, "gemini-3.8-flash"));
        Assert.True(AiProviderCatalog.GetFreeTierPriorityScore(AiProviderKind.OpenRouter, "nvidia/nemotron-3.5-super-vl:free") > 900);
    }
}
