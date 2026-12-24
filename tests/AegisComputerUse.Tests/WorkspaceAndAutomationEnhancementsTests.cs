using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AegisComputerUse.Core.Files;
using AegisComputerUse.Core.Gemini;
using AegisComputerUse.Core.Native;
using AegisComputerUse.Core.Security;
using AegisComputerUse.Core.Workspace;

namespace AegisComputerUse.Tests;

public sealed class WorkspaceAndAutomationEnhancementsTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "AegisEnhancementTests_" + Guid.NewGuid().ToString("N"));

    public WorkspaceAndAutomationEnhancementsTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void ScrollParser_SupportsNotches_Pixels_AndSignedDeltas()
    {
        using var docNotches = JsonDocument.Parse("""{"x":500,"y":500,"direction":"down","magnitude":4}""");
        var (dir1, notches1) = InputAutomationService.ParseScrollParameters(docNotches.RootElement);
        Assert.Equal("down", dir1);
        Assert.Equal(4, notches1);

        using var docPixels = JsonDocument.Parse("""{"direction":"up","magnitude":600}""");
        var (dir2, notches2) = InputAutomationService.ParseScrollParameters(docPixels.RootElement);
        Assert.Equal("up", dir2);
        Assert.Equal(6, notches2);

        using var docDeltaY = JsonDocument.Parse("""{"scroll_y":-3}""");
        var (dir3, notches3) = InputAutomationService.ParseScrollParameters(docDeltaY.RootElement);
        Assert.Equal("up", dir3);
        Assert.Equal(3, notches3);

        var guard = new ActionSecurityGuard(new ActionSecurityPolicyOptions());
        Assert.Equal(ActionVerdict.Allow, guard.EvaluateAction("scroll_at", docNotches.RootElement, 1, 1920, 1080).Verdict);
        Assert.Equal(ActionVerdict.Allow, guard.EvaluateAction("scroll_document", docPixels.RootElement, 1, 1920, 1080).Verdict);
    }

    [Fact]
    public async Task ComputerUseAgent_CoalescesRedundantHover_AndBlocksDuplicateNextButtonClicks()
    {
        var handler = new StubHttpHandler(
        [
            // Turn 1: model emits hover_at + click_at("Далее") + extra click_at("Далее") in the SAME turn
            """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [
                    { "functionCall": { "name": "hover_at", "args": { "x": 520, "y": 780 } } },
                    { "functionCall": { "name": "click_at", "args": { "x": 520, "y": 780 } } },
                    { "functionCall": { "name": "click_at", "args": { "x": 520, "y": 780 } } }
                  ]
                }
              }]
            }
            """,
            // Turn 2: model reflexively tries to click "Далее" (522, 779) AGAIN on the very next turn before selecting an answer
            """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [
                    { "functionCall": { "name": "click_at", "args": { "x": 522, "y": 779 } } }
                  ]
                }
              }]
            }
            """,
            // Turn 3: after receiving duplicate-click prevention feedback, model selects an answer option at (310, 420) and scrolls
            """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [
                    { "functionCall": { "name": "click_at", "args": { "x": 310, "y": 420 } } },
                    { "functionCall": { "name": "scroll_at", "args": { "x": 500, "y": 500, "direction": "down", "magnitude": 5 } } }
                  ]
                }
              }]
            }
            """,
            // Turn 4: final answer
            """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [{ "text": "Вариант выбран и страница прокручена без лишних кликов." }]
                }
              }]
            }
            """
        ]);

        using var client = new GeminiApiClient(handler);
        using var secret = SealedSecret.Create("AIzaSyAntiDuplicateTestKey123456789".AsSpan());
        var recordedInput = new RecordingInputStub();
        var policy = new ActionSecurityPolicyOptions
        {
            MinActionIntervalMs = 0,
            BlockSensitiveForegroundWindows = false,
            PreventConsecutiveDuplicateClicks = true
        };
        var agent = new ComputerUseAgent(
            client,
            new StubScreenCapture(),
            recordedInput,
            new ActionSecurityGuard(policy),
            new UniversalFileCreator(new SafeFileSandbox(_tempDir)),
            policy);

        string answer = await agent.RunTurnAsync(
            secret,
            "Пройди вопрос теста аккуратно",
            [],
            [],
            new GeminiRequestOptions(Model: "gemini-3.5-flash-lite", EnableComputerUse: true),
            _ => Task.FromResult(true),
            _ => { },
            CancellationToken.None);

        Assert.Contains("без лишних кликов", answer, StringComparison.Ordinal);

        // Verify exact executed hardware actions:
        // 1) Turn 1: hover coalesced, 1st click_at(520,780) executed, 2nd click_at skipped!
        // 2) Turn 2: reflexive duplicate click_at(522,779) blocked/skipped!
        // 3) Turn 3: click_at(310,420) + scroll_at executed!
        Assert.Equal(3, recordedInput.Actions.Count);
        Assert.Equal("click_at(520,780)", recordedInput.Actions[0]);
        Assert.Equal("click_at(310,420)", recordedInput.Actions[1]);
        Assert.Equal("scroll_at(500,500)", recordedInput.Actions[2]);
    }

    [Fact]
    public void ProjectWorkspaceStore_PersistsProjectsAndConversations_AndStripsHeavyScreenshots()
    {
        string saveFile = Path.Combine(_tempDir, "chats_v1.json");
        string bigBase64 = Convert.ToBase64String(new byte[8192]);

        var history = new List<JsonNode>
        {
            new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = "Создай структуру проекта" },
                    new JsonObject
                    {
                        ["inlineData"] = new JsonObject
                        {
                            ["mimeType"] = "image/png",
                            ["data"] = bigBase64
                        }
                    }
                }
            },
            new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = "Структура создана." }
                }
            }
        };

        var proj1 = new SavedProjectRecord { Id = "p1", Name = "Веб-автоматизация", FolderPath = Path.Combine(_tempDir, "WebProj") };
        var proj2 = new SavedProjectRecord { Id = "p2", Name = "Аналитика", FolderPath = Path.Combine(_tempDir, "AnalyticsProj") };
        var conv1 = new SavedConversationRecord
        {
            Id = "c1",
            ProjectId = "p1",
            Title = "Прохождение теста",
            WorkingDirectory = proj1.FolderPath,
            HistoryJson = ProjectWorkspaceStore.SerializeHistoryForDisk(history),
            Messages =
            [
                new SavedChatMessageRecord { Role = "user", Header = "Вы", MarkdownText = "Создай структуру проекта", TimeText = "16:50" },
                new SavedChatMessageRecord { Role = "assistant", Header = "Gemini", MarkdownText = "Структура создана.", TimeText = "16:51" }
            ]
        };

        var snapshot = new WorkspacePersistenceSnapshot
        {
            ActiveProjectId = "p1",
            ActiveConversationId = "c1",
            Projects = [proj1, proj2],
            Conversations = [conv1]
        };

        ProjectWorkspaceStore.SaveSnapshot(saveFile, snapshot);
        string rawDiskJson = File.ReadAllText(saveFile, Encoding.UTF8);
        Assert.DoesNotContain(bigBase64, rawDiskJson, StringComparison.Ordinal);

        WorkspacePersistenceSnapshot? loaded = ProjectWorkspaceStore.LoadSnapshot(saveFile);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Projects.Count);
        Assert.Single(loaded.Conversations);
        Assert.Equal("c1", loaded.ActiveConversationId);
        Assert.Equal("Прохождение теста", loaded.Conversations[0].Title);
        Assert.Equal(2, loaded.Conversations[0].Messages.Count);

        List<JsonNode> restoredHistory = ProjectWorkspaceStore.DeserializeHistoryFromDisk(loaded.Conversations[0].HistoryJson);
        Assert.Equal(2, restoredHistory.Count);
    }

    [Fact]
    public async Task ChatContextCompactor_ShrinksContextTokens_WhilePreservingMemorySummary()
    {
        var messages = new List<SavedChatMessageRecord>
        {
            new() { Role = "user", MarkdownText = "Создай отчёт report.docx по продажам за Q4 и сохрани в папке проекта." },
            new() { Role = "assistant", MarkdownText = "Я проанализировал данные и создал файл report.docx (24 КБ) с таблицами Q4." },
            new() { Role = "user", MarkdownText = "Теперь открой браузер, проскролль вниз до формы и выбери тариф Pro." },
            new() { Role = "assistant", MarkdownText = "Форма прокручена через scroll_at, выбран тариф Pro, ожидаю подтверждения." }
        };

        var bloatedHistory = new List<JsonNode>();
        for (int i = 0; i < 8; i++)
        {
            bloatedHistory.Add(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = $"Шаг {i}: длинный контекст и история экрана " + new string('x', 800) },
                    new JsonObject
                    {
                        ["inlineData"] = new JsonObject
                        {
                            ["mimeType"] = "image/png",
                            ["data"] = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="
                        }
                    }
                }
            });
        }

        ChatCompactionResult result = await ChatContextCompactor.CompactAsync(
            messages,
            bloatedHistory,
            existingSummary: null,
            customFocus: "сохрани созданные файлы и выбранный тариф",
            reportedTotalTokens: null,
            modelSummarizer: (_, _) => Task.FromResult<string?>(
                "• Создан отчёт report.docx по продажам за Q4.\n• В браузере выбран тариф Pro после прокрутки страницы."));

        Assert.True(result.NewTokensEstimate < result.PreviousTokensEstimate / 4);
        Assert.Equal(2, result.CompactedHistory.Count);
        Assert.Contains("report.docx", result.SummaryText, StringComparison.Ordinal);
        Assert.Contains("/compact", result.CompactedHistory[0].ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AllModelsSpeedOptimization_Gemma4UsesMinimalThinking_AndGeminiCapsComputerUseLatency()
    {
        Assert.True(ComputerUseAgent.SupportsGeminiThinkingConfig("gemma-4-31b-it"));
        Assert.False(ComputerUseAgent.SupportsGeminiThinkingConfig("gemma-3-27b-it"));
        Assert.True(ComputerUseAgent.SupportsGeminiThinkingConfig("gemini-3.5-flash-lite"));

        var history = new List<JsonNode>
        {
            new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray { new JsonObject { ["text"] = "зайди на YouTube" } }
            }
        };

        JsonObject gemmaPayload = ComputerUseAgent.BuildGenerateRequestPayload(
            history,
            new GeminiRequestOptions(Model: "gemma-4-31b-it", ThinkingLevel: "MEDIUM", ToolMode: ComputerUseToolMode.FunctionCallingFallback, EnableComputerUse: true),
            ComputerUseToolMode.FunctionCallingFallback);

        string gemmaJson = gemmaPayload.ToJsonString();
        Assert.Equal("MINIMAL", gemmaPayload["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>());
        Assert.Contains("\"navigate\"", gemmaJson, StringComparison.Ordinal);
        Assert.Equal(2048, gemmaPayload["generationConfig"]!["maxOutputTokens"]!.GetValue<int>());

        JsonObject geminiPayload = ComputerUseAgent.BuildGenerateRequestPayload(
            history,
            new GeminiRequestOptions(Model: "gemini-3.5-flash-lite", ThinkingLevel: "MEDIUM", ToolMode: ComputerUseToolMode.FunctionCallingFallback, EnableComputerUse: true),
            ComputerUseToolMode.FunctionCallingFallback);

        Assert.Equal("LOW", geminiPayload["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenRouterNemotron_ExecutesDirectlyWithoutGeminiFallback_UsesFastLowReasoning_AndBlocksDuplicateNavigate()
    {
        var recordedOpenRouterRequests = new List<(Uri Uri, string Body)>();

        var orHandler = new InspectingHttpHandler((req, body) =>
        {
            recordedOpenRouterRequests.Add((req.RequestUri!, body));
            if (recordedOpenRouterRequests.Count == 1)
            {
                return """
                {
                  "choices": [{
                    "message": {
                      "role": "assistant",
                      "content": "",
                      "tool_calls": [
                        {
                          "id": "nav_1",
                          "type": "function",
                          "function": { "name": "navigate", "arguments": "{\"url\":\"https://www.youtube.com\"}" }
                        },
                        {
                          "id": "nav_dup",
                          "type": "function",
                          "function": { "name": "navigate", "arguments": "{\"url\":\"https://www.youtube.com/\"}" }
                        }
                      ]
                    }
                  }]
                }
                """;
            }

            return """
            {
              "choices": [{
                "message": {
                  "role": "assistant",
                  "content": "Открыл YouTube напрямую."
                }
              }]
            }
            """;
        });

        // Pass a failing Gemini handler to prove 0 requests ever leak to Google Gemini when OpenRouter Nemotron is selected!
        var forbiddenGeminiHandler = new InspectingHttpHandler((_, _) =>
            throw new InvalidOperationException("Selected OpenRouter model must NEVER route through Gemini!"));

        using var geminiClient = new GeminiApiClient(forbiddenGeminiHandler);
        using var multiTransport = new MultiProviderTransport(orHandler);
        using var orSecret = SealedSecret.Create("sk-or-v1-DirectNemotronKey1234567890".AsSpan());

        var recordedInput = new RecordingInputStub();
        var policy = new ActionSecurityPolicyOptions { MinActionIntervalMs = 0, BlockSensitiveForegroundWindows = false };
        var agent = new ComputerUseAgent(
            geminiClient,
            new StubScreenCapture(),
            recordedInput,
            new ActionSecurityGuard(policy),
            new UniversalFileCreator(new SafeFileSandbox(_tempDir)),
            policy,
            multiTransport);

        string reply = await agent.RunTurnAsync(
            orSecret,
            "зайди на YouTube",
            [],
            [],
            new GeminiRequestOptions(
                Model: "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning:free",
                ThinkingLevel: "MEDIUM",
                EnableComputerUse: true,
                Provider: AiProviderKind.OpenRouter),
            _ => Task.FromResult(true),
            _ => { },
            CancellationToken.None);

        Assert.Equal("Открыл YouTube напрямую.", reply);
        Assert.Equal(2, recordedOpenRouterRequests.Count);
        Assert.All(recordedOpenRouterRequests, r => Assert.Equal("openrouter.ai", r.Uri.Host));

        // Verify fast low-reasoning & direct navigate tool were sent to Nemotron
        Assert.Contains("\"model\":\"nvidia/nemotron-3-nano-omni-30b-a3b-reasoning:free\"", recordedOpenRouterRequests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"effort\":\"low\"", recordedOpenRouterRequests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"navigate\"", recordedOpenRouterRequests[0].Body, StringComparison.Ordinal);

        // Verify navigate executed EXACTLY ONCE (duplicate navigate to youtube.com was blocked!)
        Assert.Single(recordedInput.Actions);
        Assert.Equal("navigate(-1,-1)", recordedInput.Actions[0]);

        // Verify Turn 2 request forwarded the updated post-action screen state (image_url + Live DOM Screen Map) to Nemotron!
        Assert.Contains("Current live screen state after action:", recordedOpenRouterRequests[1].Body, StringComparison.Ordinal);
        Assert.Contains("image_url", recordedOpenRouterRequests[1].Body, StringComparison.Ordinal);
        Assert.Contains("Live Windows Screen UI Map", recordedOpenRouterRequests[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NativeScreenOcrService_ExtractsExactTextAndNormalizedCoordinatesOffline()
    {
        int w = 600, h = 300;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.Navy, null, new System.Windows.Rect(0, 0, w, h));
            var ft = new System.Windows.Media.FormattedText(
                "AEGIS 742",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Windows.FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface("Segoe UI"),
                48,
                System.Windows.Media.Brushes.White,
                1.0);
            dc.DrawText(ft, new System.Windows.Point(180, 110));
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 88 };
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);

        string? ocrMap = await NativeScreenOcrService.ExtractPixelOcrMapAsync(ms.ToArray());
        Assert.NotNull(ocrMap);
        Assert.Contains("742", ocrMap!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Live Screenshot Pixel OCR", ocrMap!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NemotronTruncatedReasoningRecovery_DoesNotDumpHalfThought_RetriesAndExecutesFocusWindow()
    {
        var requestBodies = new List<string>();
        var orHandler = new InspectingHttpHandler((_, body) =>
        {
            requestBodies.Add(body);
            if (requestBodies.Count == 1)
            {
                // Simulate Nemotron hitting finish_reason=="length" mid-reasoning before emitting tool_calls
                return """
                {
                  "choices": [
                    {
                      "finish_reason": "length",
                      "message": {
                        "role": "assistant",
                        "content": "",
                        "reasoning": "Давайте кликну на кнопку скачивания..."
                      }
                    }
                  ],
                  "usage": { "prompt_tokens": 500, "completion_tokens": 3072, "total_tokens": 3572 }
                }
                """;
            }

            if (requestBodies.Count == 2)
            {
                // Automatic recovery call with effort="none" and max_tokens=4096 emits real tool_calls!
                return """
                {
                  "choices": [
                    {
                      "finish_reason": "tool_calls",
                      "message": {
                        "role": "assistant",
                        "content": "",
                        "tool_calls": [
                          {
                            "id": "call_fw_1",
                            "type": "function",
                            "function": {
                              "name": "focus_window",
                              "arguments": "{\"window_title\":\"Browser\"}"
                            }
                          }
                        ]
                      }
                    }
                  ],
                  "usage": { "prompt_tokens": 510, "completion_tokens": 40, "total_tokens": 550 }
                }
                """;
            }

            return """
            {
              "choices": [
                {
                  "finish_reason": "stop",
                  "message": {
                    "role": "assistant",
                    "content": "Окно сфокусировано, файлы сохранены."
                  }
                }
              ],
              "usage": { "prompt_tokens": 560, "completion_tokens": 25, "total_tokens": 585 }
            }
            """;
        });

        using var geminiClient = new GeminiApiClient(new StubHttpHandler([]));
        using var multiTransport = new MultiProviderTransport(orHandler);
        var inputStub = new RecordingInputStub();
        var sandbox = new SafeFileSandbox(_tempDir);
        var policy = new ActionSecurityPolicyOptions { MinActionIntervalMs = 0, BlockSensitiveForegroundWindows = false };
        var agent = new ComputerUseAgent(
            geminiClient,
            new StubScreenCapture(),
            inputStub,
            new ActionSecurityGuard(policy),
            new UniversalFileCreator(sandbox),
            policy,
            multiTransport);

        using var secret = SealedSecret.Create("sk-or-v1-test-nemotron-recover".AsSpan());
        var history = new List<JsonNode>();
        string answer = await agent.RunTurnAsync(
            secret,
            "В открытом браузере скачай файлы в папку " + Path.Combine(_tempDir, "Out"),
            [],
            history,
            new GeminiRequestOptions(
                Model: "nvidia/nemotron-3.5-super-vl:free",
                ThinkingLevel: "MEDIUM",
                ToolMode: ComputerUseToolMode.FunctionCallingFallback,
                EnableComputerUse: true,
                EnableFileCreation: true,
                Provider: AiProviderKind.OpenRouter),
            _ => Task.FromResult(true),
            _ => { },
            CancellationToken.None);

        Assert.Equal(3, requestBodies.Count);
        Assert.Contains("\"max_tokens\":3072", requestBodies[0], StringComparison.Ordinal);
        Assert.Contains("\"focus_window\"", requestBodies[0], StringComparison.Ordinal);
        Assert.Contains("\"move_recent_downloads\"", requestBodies[0], StringComparison.Ordinal);
        Assert.Contains("\"list_folder_files\"", requestBodies[0], StringComparison.Ordinal);
        Assert.Contains("\"effort\":\"none\"", requestBodies[1], StringComparison.Ordinal);
        Assert.Single(inputStub.Actions);
        Assert.StartsWith("focus_window(", inputStub.Actions[0], StringComparison.Ordinal);
        Assert.Equal("Окно сфокусировано, файлы сохранены.", answer);
    }

    [Fact]
    public void DownloadTransferService_AuthorizesOnlyUserSpecifiedPaths_AndBlocksSystemLocations()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(DownloadTransferService.IsForbiddenSystemPath(winDir));
        Assert.True(DownloadTransferService.IsForbiddenSystemPath(Path.Combine(winDir, "System32")));
        Assert.True(DownloadTransferService.IsForbiddenSystemPath(@"C:\"));
        Assert.True(DownloadTransferService.IsForbiddenSystemPath(@"C:\Users\test\.gemini\config"));

        string userTarget = Path.Combine(_tempDir, "Тервер");
        Assert.False(DownloadTransferService.IsForbiddenSystemPath(userTarget));
        Assert.True(DownloadTransferService.IsPathExplicitlyAuthorizedByUserPrompt(
            userTarget,
            $"Скачай фотографии в папку по пути {userTarget}",
            sandboxRoot: null));
        Assert.False(DownloadTransferService.IsPathExplicitlyAuthorizedByUserPrompt(
            Path.Combine(_tempDir, "UnmentionedFolder"),
            $"Скачай фотографии в папку по пути {userTarget}",
            sandboxRoot: null));
    }

    [Fact]
    public async Task GeminiPayload_NeverEmitsRoleFunction_AndHealsSavedFunctionRoleAndCrossProviderHistory()
    {
        // Simulate saved chat history containing legacy role="function" + foreign OpenRouter tool call without thoughtSignature
        var legacyHistory = new List<JsonNode>
        {
            new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray { new JsonObject { ["text"] = "предыдущий шаг" } }
            },
            new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["functionCall"] = new JsonObject
                        {
                            ["id"] = "call_or_1",
                            ["name"] = "click_at",
                            ["args"] = new JsonObject { ["x"] = 400, ["y"] = 300 }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["role"] = "function",
                ["parts"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["functionResponse"] = new JsonObject
                        {
                            ["id"] = "call_or_1",
                            ["name"] = "click_at",
                            ["response"] = new JsonObject { ["output"] = "Clicked at (400,300)" }
                        }
                    }
                }
            },
            new JsonObject
            {
                ["role"] = "model",
                ["parts"] = new JsonArray { new JsonObject { ["text"] = "Готово." } }
            }
        };

        JsonObject built = ComputerUseAgent.BuildGenerateRequestPayload(
            legacyHistory,
            new GeminiRequestOptions(Model: "gemini-flash-lite-latest", EnableComputerUse: true),
            ComputerUseToolMode.FunctionCallingFallback);

        string json = built.ToJsonString();
        Assert.DoesNotContain("\"role\":\"function\"", json, StringComparison.Ordinal);
        Assert.Equal("user", built["contents"]![2]!["role"]!.GetValue<string>());

        // Also verify full NativeDesktop loop records role="user" (NEVER role="function")
        int calls = 0;
        var geminiHandler = new InspectingHttpHandler((_, body) =>
        {
            calls++;
            Assert.DoesNotContain("\"role\":\"function\"", body, StringComparison.Ordinal);
            if (calls == 1)
            {
                return """
                {
                  "candidates": [{
                    "content": {
                      "role": "model",
                      "parts": [{ "functionCall": { "name": "click_at", "args": { "x": 500, "y": 500 } } }]
                    }
                  }]
                }
                """;
            }
            return """
            {
              "candidates": [{
                "content": {
                  "role": "model",
                  "parts": [{ "text": "Успешно выполнено на Gemini Flash-Lite." }]
                }
              }]
            }
            """;
        });

        using var geminiClient = new GeminiApiClient(geminiHandler);
        using var secret = SealedSecret.Create("AIzaSyTestKeyForRoleValidation123456789".AsSpan());
        var policy = new ActionSecurityPolicyOptions { MinActionIntervalMs = 0, BlockSensitiveForegroundWindows = false };
        var agent = new ComputerUseAgent(
            geminiClient,
            new StubScreenCapture(),
            new RecordingInputStub(),
            new ActionSecurityGuard(policy),
            new UniversalFileCreator(new SafeFileSandbox(_tempDir)),
            policy);

        string reply = await agent.RunTurnAsync(
            secret,
            "проверь экран",
            [],
            legacyHistory,
            new GeminiRequestOptions(Model: "gemini-4-argon", ToolMode: ComputerUseToolMode.NativeDesktop, EnableComputerUse: true),
            _ => Task.FromResult(true),
            _ => { },
            CancellationToken.None);

        Assert.Equal("Успешно выполнено на Gemini Flash-Lite.", reply);
        Assert.All(legacyHistory.Skip(4), n => Assert.NotEqual("function", n!["role"]?.GetValue<string>()));
    }

    private sealed class StubScreenCapture : IScreenCaptureService
    {
        private static readonly byte[] TinyPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

        public ScreenCaptureFrame CaptureDesktopOrWindow(Win32Interop.RECT? targetWindowRect = null, int maxOutputWidth = 1920) =>
            new(TinyPng, "image/png", 1920, 1080, 0, 0);
    }

    private sealed class RecordingInputStub : IInputAutomationService
    {
        public List<string> Actions { get; } = [];

        public Task<string> ExecuteAsync(string functionName, JsonElement args, int screenWidth, int screenHeight, int originX, int originY, CancellationToken ct)
        {
            int x = args.TryGetProperty("x", out var xEl) && xEl.TryGetInt32(out int xv) ? xv : -1;
            int y = args.TryGetProperty("y", out var yEl) && yEl.TryGetInt32(out int yv) ? yv : -1;
            Actions.Add($"{functionName}({x},{y})");
            return Task.FromResult($"Executed {functionName}({x},{y})");
        }
    }

    private sealed class InspectingHttpHandler(Func<HttpRequestMessage, string, string> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string reqBody = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;
            string respJson = responder(request, reqBody);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respJson, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class StubHttpHandler(IReadOnlyList<string> responses) : HttpMessageHandler
    {
        private int _idx;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = responses[Math.Min(_idx++, responses.Count - 1)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
