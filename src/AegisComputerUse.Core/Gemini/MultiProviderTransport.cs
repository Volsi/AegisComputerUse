using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AegisComputerUse.Core.Native;
using AegisComputerUse.Core.Security;

namespace AegisComputerUse.Core.Gemini;

public sealed partial class MultiProviderTransport : IDisposable
{
    public const string OpenAiHost = "api.openai.com";
    public const string AnthropicHost = "api.anthropic.com";
    public const string DeepSeekHost = "api.deepseek.com";
    public const string OpenRouterHost = "openrouter.ai";
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    private static readonly ConcurrentDictionary<string, bool> OpenRouterImageCapableModels = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, DateTimeOffset> OpenRouterImageFilterCooldownUntil = new(StringComparer.OrdinalIgnoreCase);

    [System.Text.RegularExpressions.GeneratedRegex(@"^~?[a-zA-Z0-9._\-]{1,64}/[a-zA-Z0-9._\-]{1,96}(:[a-zA-Z0-9._\-]{1,32})?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex OpenRouterModelIdRegex();

    public static string ValidateProviderModelId(AiProviderKind provider, string model)
    {
        if (provider == AiProviderKind.OpenRouter)
        {
            string trimmed = model?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmed) ||
                trimmed.Contains("..", StringComparison.Ordinal) ||
                !OpenRouterModelIdRegex().IsMatch(trimmed))
            {
                throw new ArgumentException("Invalid OpenRouter model identifier.", nameof(model));
            }
            return trimmed;
        }

        return GeminiApiClient.ValidateModelId(model);
    }

    private static readonly JsonDocumentOptions SafeJsonDocOptions = new()
    {
        MaxDepth = 32,
        AllowTrailingCommas = false
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    internal bool EnableVisualPerceptionBridge { get; set; }

    public MultiProviderTransport(HttpMessageHandler? customHandler = null)
    {
        if (customHandler is not null)
        {
            _http = new HttpClient(customHandler, disposeHandler: false);
            _ownsHttp = false;
        }
        else
        {
            var handler = GeminiApiClient.CreateSocketsHttpHandler(ValidateProviderCertificate);
            _http = new HttpClient(handler, disposeHandler: true);
            _ownsHttp = true;
        }
        EnableVisualPerceptionBridge = _ownsHttp;

        _http.Timeout = TimeSpan.FromMinutes(3);
        _http.MaxResponseContentBufferSize = MaxResponseBytes;
    }

    public static void ValidateProviderEndpoint(Uri uri, AiProviderKind provider)
    {
        ArgumentNullException.ThrowIfNull(uri);
        string expectedHost = GetExpectedHost(provider);
        if (!uri.IsAbsoluteUri)
            throw new InvalidOperationException("Endpoint URI must be absolute.");
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only HTTPS endpoints are permitted.");
        if (uri.Port != 443)
            throw new InvalidOperationException("Only standard TLS port 443 is permitted.");
        if (!string.Equals(uri.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Untrusted endpoint host '{uri.Host}'. Expected '{expectedHost}'.");
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query))
            throw new InvalidOperationException("UserInfo and query parameters are forbidden on provider endpoints.");
    }

    public static string GetExpectedHost(AiProviderKind provider) => provider switch
    {
        AiProviderKind.GoogleGemini => GeminiApiClient.AllowedHost,
        AiProviderKind.OpenAI => OpenAiHost,
        AiProviderKind.Anthropic => AnthropicHost,
        AiProviderKind.DeepSeek => DeepSeekHost,
        AiProviderKind.OpenRouter => OpenRouterHost,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public static bool ValidateProviderCertificate(
        object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        if (sslPolicyErrors != SslPolicyErrors.None || certificate is null)
            return false;

        using var cert2 = new X509Certificate2(certificate);
        string? targetHost = (sender as SslStream)?.TargetHostName;
        if (!string.IsNullOrWhiteSpace(targetHost))
        {
            return (string.Equals(targetHost, OpenAiHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(targetHost, AnthropicHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(targetHost, DeepSeekHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(targetHost, OpenRouterHost, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(targetHost, GeminiApiClient.AllowedHost, StringComparison.OrdinalIgnoreCase))
                   && cert2.MatchesHostname(targetHost, allowWildcards: true, allowCommonName: false);
        }

        return cert2.MatchesHostname(OpenAiHost, allowWildcards: true, allowCommonName: false) ||
               cert2.MatchesHostname(AnthropicHost, allowWildcards: true, allowCommonName: false) ||
               cert2.MatchesHostname(DeepSeekHost, allowWildcards: true, allowCommonName: false) ||
               cert2.MatchesHostname(OpenRouterHost, allowWildcards: true, allowCommonName: false) ||
               cert2.MatchesHostname(GeminiApiClient.AllowedHost, allowWildcards: true, allowCommonName: false);
    }

    public Task<GeminiTurnResponse> SendTurnAsync(
        SealedSecret apiKey,
        IReadOnlyList<JsonNode> unifiedHistory,
        GeminiRequestOptions options,
        string systemInstruction,
        CancellationToken ct)
    {
        return options.Provider switch
        {
            AiProviderKind.OpenAI => SendOpenAiTurnAsync(apiKey, unifiedHistory, options, systemInstruction, ct),
            AiProviderKind.Anthropic => SendAnthropicTurnAsync(apiKey, unifiedHistory, options, systemInstruction, ct),
            AiProviderKind.DeepSeek => SendDeepSeekTurnAsync(apiKey, unifiedHistory, options, systemInstruction, ct),
            AiProviderKind.OpenRouter => SendOpenRouterTurnAsync(apiKey, unifiedHistory, options, systemInstruction, ct),
            _ => throw new InvalidOperationException($"Unsupported provider for MultiProviderTransport: {options.Provider}")
        };
    }

    public async Task<long> ProbeModelAsync(
        AiProviderKind provider,
        SealedSecret apiKey,
        string model,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        string safeModel = ValidateProviderModelId(provider, model);
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (provider == AiProviderKind.OpenAI)
        {
            var endpoint = new Uri($"https://{OpenAiHost}/v1/responses", UriKind.Absolute);
            ValidateProviderEndpoint(endpoint, AiProviderKind.OpenAI);
            var payload = new JsonObject
            {
                ["model"] = safeModel,
                ["input"] = "ping",
                ["max_output_tokens"] = 16
            };
            await PostOpenAiJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
            return Math.Max(1, sw.ElapsedMilliseconds);
        }

        if (provider == AiProviderKind.Anthropic)
        {
            var endpoint = new Uri($"https://{AnthropicHost}/v1/messages", UriKind.Absolute);
            ValidateProviderEndpoint(endpoint, AiProviderKind.Anthropic);
            var payload = new JsonObject
            {
                ["model"] = safeModel,
                ["max_tokens"] = 16,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = "ping" }
                }
            };
            await PostAnthropicJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
            return Math.Max(1, sw.ElapsedMilliseconds);
        }

        if (provider == AiProviderKind.DeepSeek)
        {
            var endpoint = new Uri($"https://{DeepSeekHost}/v1/chat/completions", UriKind.Absolute);
            ValidateProviderEndpoint(endpoint, AiProviderKind.DeepSeek);
            var payload = new JsonObject
            {
                ["model"] = safeModel,
                ["max_tokens"] = 16,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = "ping" }
                }
            };
            await PostDeepSeekJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
            return Math.Max(1, sw.ElapsedMilliseconds);
        }

        if (provider == AiProviderKind.OpenRouter)
        {
            var endpoint = new Uri($"https://{OpenRouterHost}/api/v1/chat/completions", UriKind.Absolute);
            ValidateProviderEndpoint(endpoint, AiProviderKind.OpenRouter);
            var payload = new JsonObject
            {
                ["model"] = safeModel,
                ["max_tokens"] = 16,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = "ping" }
                }
            };
            await PostOpenRouterJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
            return Math.Max(1, sw.ElapsedMilliseconds);
        }

        throw new InvalidOperationException($"Unsupported provider for ProbeModelAsync: {provider}");
    }

    public async Task<IReadOnlyList<ProviderModelCatalogItem>> ListModelsAsync(
        AiProviderKind provider,
        SealedSecret apiKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        return provider switch
        {
            AiProviderKind.OpenAI => await ListOpenAiModelsAsync(apiKey, ct).ConfigureAwait(false),
            AiProviderKind.Anthropic => await ListAnthropicModelsAsync(apiKey, ct).ConfigureAwait(false),
            AiProviderKind.DeepSeek => await ListDeepSeekModelsAsync(apiKey, ct).ConfigureAwait(false),
            AiProviderKind.OpenRouter => await ListOpenRouterModelsAsync(apiKey, ct).ConfigureAwait(false),
            _ => throw new InvalidOperationException($"Unsupported provider for MultiProviderTransport.ListModelsAsync: {provider}")
        };
    }

    private async Task<IReadOnlyList<ProviderModelCatalogItem>> ListOpenAiModelsAsync(SealedSecret apiKey, CancellationToken ct)
    {
        var endpoint = new Uri($"https://{OpenAiHost}/v1/models", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.OpenAI);

        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddBearerHeader(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from OpenAI endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var items = new List<(long Created, ProviderModelCatalogItem Item)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var mEl in dataEl.EnumerateArray())
            {
                string rawId = mEl.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
                if (IsExcludedOpenAiUtilityModel(rawId))
                    continue;

                string safeId;
                try { safeId = GeminiApiClient.ValidateModelId(rawId); }
                catch (ArgumentException) { continue; }

                if (!seen.Add(safeId))
                    continue;

                long created = mEl.TryGetProperty("created", out var crEl) && crEl.TryGetInt64(out long ts) ? ts : 0;
                int ctx = safeId.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
                          safeId.StartsWith("gpt-4.1", StringComparison.OrdinalIgnoreCase)
                    ? 1_000_000
                    : 200_000;

                items.Add((created, new ProviderModelCatalogItem(
                    AiProviderKind.OpenAI,
                    safeId,
                    safeId,
                    ctx,
                    "Доступна по вашему ключу OpenAI")));
            }
        }

        var sorted = items
            .OrderByDescending(x => x.Item.ModelId.Contains("computer-use", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Created)
            .ThenBy(x => x.Item.ModelId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Item)
            .ToList();

        AiProviderCatalog.RegisterDiscoveredContextLimits(sorted);
        return sorted;
    }

    private async Task<IReadOnlyList<ProviderModelCatalogItem>> ListAnthropicModelsAsync(SealedSecret apiKey, CancellationToken ct)
    {
        var endpoint = new Uri($"https://{AnthropicHost}/v1/models", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.Anthropic);

        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddAnthropicHeaders(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from Anthropic endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var items = new List<ProviderModelCatalogItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var mEl in dataEl.EnumerateArray())
            {
                string rawId = mEl.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
                string safeId;
                try { safeId = GeminiApiClient.ValidateModelId(rawId); }
                catch (ArgumentException) { continue; }

                if (!seen.Add(safeId))
                    continue;

                string displayName = mEl.TryGetProperty("display_name", out var dnEl) && dnEl.GetString() is string dn && !string.IsNullOrWhiteSpace(dn)
                    ? dn.Trim()
                    : safeId;

                items.Add(new ProviderModelCatalogItem(
                    AiProviderKind.Anthropic,
                    safeId,
                    displayName,
                    200_000,
                    "Доступна по вашему ключу Anthropic"));
            }
        }

        AiProviderCatalog.RegisterDiscoveredContextLimits(items);
        return items;
    }

    private static bool IsExcludedOpenAiUtilityModel(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return true;
        return id.Contains("embedding", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("whisper", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("tts", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("dall-e", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("moderation", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("babbage", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("davinci", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("gpt-image", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("sora", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("-transcribe", StringComparison.OrdinalIgnoreCase) ||
               id.Contains("-realtime", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> TranscribeAudioOpenAiAsync(SealedSecret apiKey, byte[] wavAudioBytes, CancellationToken ct)
    {
        if (wavAudioBytes.Length < 45) return string.Empty;

        var endpoint = new Uri($"https://{OpenAiHost}/v1/audio/transcriptions", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.OpenAI);

        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var form = new MultipartFormDataContent();
            var audioContent = new ByteArrayContent(wavAudioBytes);
            audioContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(audioContent, "file", "voice.wav");
            form.Add(new StringContent("gpt-4o-mini-transcribe"), "model");

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
            AddBearerHeader(req, secretBytes.Span);
            return await _http.SendAsync(req, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from OpenAI endpoint.");

        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        return doc.RootElement.TryGetProperty("text", out var tEl) ? (tEl.GetString() ?? string.Empty).Trim() : string.Empty;
    }

    // ==================== OpenAI Responses API (/v1/responses) ====================

    private async Task<GeminiTurnResponse> SendOpenAiTurnAsync(
        SealedSecret apiKey,
        IReadOnlyList<JsonNode> history,
        GeminiRequestOptions options,
        string systemInstruction,
        CancellationToken ct)
    {
        string safeModel = GeminiApiClient.ValidateModelId(options.Model);
        var endpoint = new Uri($"https://{OpenAiHost}/v1/responses", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.OpenAI);

        JsonObject payload = BuildOpenAiPayload(history, safeModel, options, systemInstruction, includeReasoning: true);
        try
        {
            return await PostOpenAiJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 400)
        {
            // Retry cleanly without reasoning parameter if selected model doesn't support reasoning effort
            JsonObject fallbackPayload = BuildOpenAiPayload(history, safeModel, options, systemInstruction, includeReasoning: false);
            return await PostOpenAiJsonAsync(apiKey, endpoint, fallbackPayload, ct).ConfigureAwait(false);
        }
    }

    private async Task<GeminiTurnResponse> PostOpenAiJsonAsync(SealedSecret apiKey, Uri endpoint, JsonObject payload, CancellationToken ct)
    {
        string json = payload.ToJsonString();
        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            AddBearerHeader(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from OpenAI endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        return ParseOpenAiResponse(body);
    }

    private static JsonObject BuildOpenAiPayload(
        IReadOnlyList<JsonNode> history,
        string safeModel,
        GeminiRequestOptions options,
        string systemInstruction,
        bool includeReasoning)
    {
        var inputArr = new JsonArray();

        foreach (JsonNode node in history)
        {
            if (node is not JsonObject obj) continue;
            string role = obj["role"]?.GetValue<string>() ?? "user";
            var parts = obj["parts"] as JsonArray;
            if (parts is null) continue;

            if (role == "user")
            {
                var contentArr = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    if (po["functionResponse"] is JsonObject fr)
                    {
                        string callId = fr["id"]?.GetValue<string>() ?? "call_0";
                        string outputText = fr["response"]?.ToJsonString() ?? "{}";
                        inputArr.Add(new JsonObject
                        {
                            ["type"] = "function_call_output",
                            ["call_id"] = callId,
                            ["output"] = outputText
                        });
                        if (fr["parts"] is JsonArray fParts)
                        {
                            foreach (JsonNode? fp in fParts)
                            {
                                if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject nestedImg)
                                {
                                    string nmime = nestedImg["mimeType"]?.GetValue<string>() ?? "image/png";
                                    string nb64 = nestedImg["data"]?.GetValue<string>() ?? string.Empty;
                                    if (nmime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(nb64))
                                    {
                                        contentArr.Add(new JsonObject
                                        {
                                            ["type"] = "input_image",
                                            ["image_url"] = $"data:{nmime};base64,{nb64}"
                                        });
                                    }
                                }
                            }
                        }
                        continue;
                    }
                    if (po["text"]?.GetValue<string>() is string txt)
                    {
                        contentArr.Add(new JsonObject { ["type"] = "input_text", ["text"] = txt });
                    }
                    else if (po["inlineData"] is JsonObject idObj)
                    {
                        string mime = idObj["mimeType"]?.GetValue<string>() ?? "application/octet-stream";
                        string b64 = idObj["data"]?.GetValue<string>() ?? string.Empty;
                        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            contentArr.Add(new JsonObject
                            {
                                ["type"] = "input_image",
                                ["image_url"] = $"data:{mime};base64,{b64}"
                            });
                        }
                        else if (string.Equals(mime, "application/pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            contentArr.Add(new JsonObject
                            {
                                ["type"] = "input_file",
                                ["filename"] = "attachment.pdf",
                                ["file_data"] = $"data:{mime};base64,{b64}"
                            });
                        }
                        else
                        {
                            contentArr.Add(new JsonObject
                            {
                                ["type"] = "input_text",
                                ["text"] = $"[Binary attachment: {mime} ({b64.Length * 3 / 4} bytes)]"
                            });
                        }
                    }
                }
                if (contentArr.Count > 0)
                {
                    inputArr.Add(new JsonObject
                    {
                        ["type"] = "message",
                        ["role"] = "user",
                        ["content"] = contentArr
                    });
                }
            }
            else if (role == "model")
            {
                var outContent = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    bool isThought = po["thought"]?.GetValue<bool>() ?? false;
                    if (!isThought && po["text"]?.GetValue<string>() is string txt && !string.IsNullOrWhiteSpace(txt))
                    {
                        outContent.Add(new JsonObject { ["type"] = "output_text", ["text"] = txt });
                    }
                    else if (po["functionCall"] is JsonObject fc)
                    {
                        if (outContent.Count > 0)
                        {
                            inputArr.Add(new JsonObject
                            {
                                ["type"] = "message",
                                ["role"] = "assistant",
                                ["content"] = outContent
                            });
                            outContent = new JsonArray();
                        }

                        string callId = fc["id"]?.GetValue<string>() ?? ("call_" + Guid.NewGuid().ToString("N")[..12]);
                        string name = fc["name"]?.GetValue<string>() ?? string.Empty;
                        string argsJson = fc["args"]?.ToJsonString() ?? "{}";
                        inputArr.Add(new JsonObject
                        {
                            ["type"] = "function_call",
                            ["call_id"] = callId,
                            ["name"] = name,
                            ["arguments"] = argsJson
                        });
                    }
                }
                if (outContent.Count > 0)
                {
                    inputArr.Add(new JsonObject
                    {
                        ["type"] = "message",
                        ["role"] = "assistant",
                        ["content"] = outContent
                    });
                }
            }
            else if (role == "function")
            {
                var pendingImages = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not JsonObject fr) continue;
                    string callId = fr["id"]?.GetValue<string>() ?? "call_0";
                    string outputText = fr["response"]?.ToJsonString() ?? "{}";
                    inputArr.Add(new JsonObject
                    {
                        ["type"] = "function_call_output",
                        ["call_id"] = callId,
                        ["output"] = outputText
                    });

                    if (fr["parts"] is JsonArray fParts)
                    {
                        foreach (JsonNode? fp in fParts)
                        {
                            if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject idObj)
                            {
                                string mime = idObj["mimeType"]?.GetValue<string>() ?? "image/png";
                                string b64 = idObj["data"]?.GetValue<string>() ?? string.Empty;
                                pendingImages.Add(new JsonObject
                                {
                                    ["type"] = "input_image",
                                    ["image_url"] = $"data:{mime};base64,{b64}"
                                });
                            }
                        }
                    }
                }

                if (pendingImages.Count > 0)
                {
                    var imgMsgContent = new JsonArray
                    {
                        new JsonObject { ["type"] = "input_text", ["text"] = "Updated screen capture after action:" }
                    };
                    foreach (JsonNode? img in pendingImages)
                    {
                        if (img is not null) imgMsgContent.Add(img.DeepClone());
                    }
                    inputArr.Add(new JsonObject
                    {
                        ["type"] = "message",
                        ["role"] = "user",
                        ["content"] = imgMsgContent
                    });
                }
            }
        }

        var payload = new JsonObject
        {
            ["model"] = safeModel,
            ["instructions"] = systemInstruction,
            ["input"] = inputArr,
            ["max_output_tokens"] = options.EnableComputerUse ? 1536 : 16384
        };

        if (includeReasoning)
        {
            string effort = options.EnableComputerUse && !string.Equals(options.ThinkingLevel, "HIGH", StringComparison.OrdinalIgnoreCase)
                ? "low"
                : options.ThinkingLevel.ToUpperInvariant() switch
                {
                    "LOW" => "low",
                    "HIGH" => "high",
                    _ => "medium"
                };
            payload["reasoning"] = new JsonObject { ["effort"] = effort };
        }

        var tools = BuildOpenAiTools(options);
        if (tools.Count > 0)
            payload["tools"] = tools;

        return payload;
    }

    private static GeminiTurnResponse ParseOpenAiResponse(string json)
    {
        using var doc = JsonDocument.Parse(json, SafeJsonDocOptions);
        JsonElement root = doc.RootElement;

        var textParts = new List<string>();
        var thoughtParts = new List<string>();
        var calls = new List<GeminiFunctionCall>();
        var modelParts = new JsonArray();

        if (root.TryGetProperty("output", out var outputEl) && outputEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in outputEl.EnumerateArray())
            {
                string type = item.TryGetProperty("type", out var tyEl) ? tyEl.GetString() ?? string.Empty : string.Empty;
                if (type == "reasoning" && item.TryGetProperty("summary", out var sumEl) && sumEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var s in sumEl.EnumerateArray())
                    {
                        if (s.TryGetProperty("text", out var st) && st.GetString() is string rtxt && !string.IsNullOrWhiteSpace(rtxt))
                        {
                            thoughtParts.Add(rtxt);
                            modelParts.Add(new JsonObject { ["thought"] = true, ["text"] = rtxt });
                        }
                    }
                }
                else if (type == "message" && item.TryGetProperty("content", out var contEl) && contEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in contEl.EnumerateArray())
                    {
                        if (c.TryGetProperty("text", out var tEl) && tEl.GetString() is string msg && !string.IsNullOrWhiteSpace(msg))
                        {
                            textParts.Add(msg);
                            modelParts.Add(new JsonObject { ["text"] = msg });
                        }
                    }
                }
                else if (type == "function_call")
                {
                    string name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                    string callId = item.TryGetProperty("call_id", out var cidEl) ? cidEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    string argsRaw = item.TryGetProperty("arguments", out var aEl) ? aEl.GetString() ?? "{}" : "{}";
                    JsonNode argsNode;
                    try { argsNode = JsonNode.Parse(argsRaw) ?? new JsonObject(); }
                    catch { argsNode = new JsonObject(); }

                    calls.Add(new GeminiFunctionCall(name, argsNode, callId));
                    modelParts.Add(new JsonObject
                    {
                        ["functionCall"] = new JsonObject
                        {
                            ["id"] = callId,
                            ["name"] = name,
                            ["args"] = argsNode.DeepClone()
                        }
                    });
                }
            }
        }

        GeminiUsageMetadata? usage = null;
        if (root.TryGetProperty("usage", out var uEl) && uEl.ValueKind == JsonValueKind.Object)
        {
            int inp = uEl.TryGetProperty("input_tokens", out var p1) && p1.TryGetInt32(out int v1) ? v1 : 0;
            int outp = uEl.TryGetProperty("output_tokens", out var p2) && p2.TryGetInt32(out int v2) ? v2 : 0;
            int tot = uEl.TryGetProperty("total_tokens", out var p3) && p3.TryGetInt32(out int v3) ? v3 : (inp + outp);
            int cached = uEl.TryGetProperty("input_tokens_details", out var idet) && idet.TryGetProperty("cached_tokens", out var pc) && pc.TryGetInt32(out int vc) ? vc : 0;
            int rTok = uEl.TryGetProperty("output_tokens_details", out var odet) && odet.TryGetProperty("reasoning_tokens", out var pr) && pr.TryGetInt32(out int vr) ? vr : 0;
            usage = new GeminiUsageMetadata(inp, outp, tot, cached, rTok);
        }

        var rawModelContent = new JsonObject
        {
            ["role"] = "model",
            ["parts"] = modelParts
        };

        return new GeminiTurnResponse(
            string.Join("\n", textParts),
            calls,
            rawModelContent,
            string.Join("\n", thoughtParts),
            usage);
    }

    // ==================== Anthropic Messages API (/v1/messages) ====================

    private async Task<GeminiTurnResponse> SendAnthropicTurnAsync(
        SealedSecret apiKey,
        IReadOnlyList<JsonNode> history,
        GeminiRequestOptions options,
        string systemInstruction,
        CancellationToken ct)
    {
        string safeModel = GeminiApiClient.ValidateModelId(options.Model);
        var endpoint = new Uri($"https://{AnthropicHost}/v1/messages", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.Anthropic);

        JsonObject payload = BuildAnthropicPayload(history, safeModel, options, systemInstruction, includeThinking: true);
        try
        {
            return await PostAnthropicJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 400)
        {
            // Fallback without thinking parameter if model rejects extended thinking config
            JsonObject fallback = BuildAnthropicPayload(history, safeModel, options, systemInstruction, includeThinking: false);
            return await PostAnthropicJsonAsync(apiKey, endpoint, fallback, ct).ConfigureAwait(false);
        }
    }

    private async Task<GeminiTurnResponse> PostAnthropicJsonAsync(SealedSecret apiKey, Uri endpoint, JsonObject payload, CancellationToken ct)
    {
        string json = payload.ToJsonString();
        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            AddAnthropicHeaders(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from Anthropic endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        return ParseAnthropicResponse(body);
    }

    private static JsonObject BuildAnthropicPayload(
        IReadOnlyList<JsonNode> history,
        string safeModel,
        GeminiRequestOptions options,
        string systemInstruction,
        bool includeThinking)
    {
        var messagesArr = new JsonArray();

        foreach (JsonNode node in history)
        {
            if (node is not JsonObject obj) continue;
            string role = obj["role"]?.GetValue<string>() ?? "user";
            var parts = obj["parts"] as JsonArray;
            if (parts is null) continue;

            if (role == "user")
            {
                var contentBlocks = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    if (po["functionResponse"] is JsonObject fr)
                    {
                        string callId = fr["id"]?.GetValue<string>() ?? "toolu_0";
                        string outText = fr["response"]?.ToJsonString() ?? "{}";
                        var nested = new JsonArray
                        {
                            new JsonObject { ["type"] = "text", ["text"] = outText }
                        };
                        if (fr["parts"] is JsonArray fParts)
                        {
                            foreach (JsonNode? fp in fParts)
                            {
                                if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject nestedImg)
                                {
                                    string nmime = nestedImg["mimeType"]?.GetValue<string>() ?? "image/png";
                                    string nb64 = nestedImg["data"]?.GetValue<string>() ?? string.Empty;
                                    if (nmime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(nb64))
                                    {
                                        nested.Add(new JsonObject
                                        {
                                            ["type"] = "image",
                                            ["source"] = new JsonObject
                                            {
                                                ["type"] = "base64",
                                                ["media_type"] = nmime,
                                                ["data"] = nb64
                                            }
                                        });
                                    }
                                }
                            }
                        }
                        contentBlocks.Add(new JsonObject
                        {
                            ["type"] = "tool_result",
                            ["tool_use_id"] = callId,
                            ["content"] = nested
                        });
                        continue;
                    }
                    if (po["text"]?.GetValue<string>() is string txt && !string.IsNullOrWhiteSpace(txt))
                    {
                        contentBlocks.Add(new JsonObject { ["type"] = "text", ["text"] = txt });
                    }
                    else if (po["inlineData"] is JsonObject idObj)
                    {
                        string mime = idObj["mimeType"]?.GetValue<string>() ?? "application/octet-stream";
                        string b64 = idObj["data"]?.GetValue<string>() ?? string.Empty;
                        if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                        {
                            contentBlocks.Add(new JsonObject
                            {
                                ["type"] = "image",
                                ["source"] = new JsonObject
                                {
                                    ["type"] = "base64",
                                    ["media_type"] = mime,
                                    ["data"] = b64
                                }
                            });
                        }
                        else if (string.Equals(mime, "application/pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            contentBlocks.Add(new JsonObject
                            {
                                ["type"] = "document",
                                ["source"] = new JsonObject
                                {
                                    ["type"] = "base64",
                                    ["media_type"] = mime,
                                    ["data"] = b64
                                }
                            });
                        }
                        else
                        {
                            contentBlocks.Add(new JsonObject
                            {
                                ["type"] = "text",
                                ["text"] = $"[Binary attachment: {mime} ({b64.Length * 3 / 4} bytes)]"
                            });
                        }
                    }
                }
                if (contentBlocks.Count > 0)
                {
                    messagesArr.Add(new JsonObject { ["role"] = "user", ["content"] = contentBlocks });
                }
            }
            else if (role == "model")
            {
                var contentBlocks = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    bool isThought = po["thought"]?.GetValue<bool>() ?? false;
                    if (!isThought && po["text"]?.GetValue<string>() is string txt && !string.IsNullOrWhiteSpace(txt))
                    {
                        contentBlocks.Add(new JsonObject { ["type"] = "text", ["text"] = txt });
                    }
                    else if (po["functionCall"] is JsonObject fc)
                    {
                        string callId = fc["id"]?.GetValue<string>() ?? ("toolu_" + Guid.NewGuid().ToString("N")[..12]);
                        string name = fc["name"]?.GetValue<string>() ?? string.Empty;
                        JsonNode inputObj = fc["args"]?.DeepClone() ?? new JsonObject();
                        contentBlocks.Add(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["id"] = callId,
                            ["name"] = name,
                            ["input"] = inputObj
                        });
                    }
                }
                if (contentBlocks.Count > 0)
                {
                    messagesArr.Add(new JsonObject { ["role"] = "assistant", ["content"] = contentBlocks });
                }
            }
            else if (role == "function")
            {
                var toolResults = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not JsonObject fr) continue;
                    string callId = fr["id"]?.GetValue<string>() ?? "toolu_0";
                    string outText = fr["response"]?.ToJsonString() ?? "{}";

                    var nested = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = outText }
                    };

                    if (fr["parts"] is JsonArray fParts)
                    {
                        foreach (JsonNode? fp in fParts)
                        {
                            if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject idObj)
                            {
                                string mime = idObj["mimeType"]?.GetValue<string>() ?? "image/png";
                                string b64 = idObj["data"]?.GetValue<string>() ?? string.Empty;
                                nested.Add(new JsonObject
                                {
                                    ["type"] = "image",
                                    ["source"] = new JsonObject
                                    {
                                        ["type"] = "base64",
                                        ["media_type"] = mime,
                                        ["data"] = b64
                                    }
                                });
                            }
                        }
                    }

                    toolResults.Add(new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = callId,
                        ["content"] = nested
                    });
                }

                if (toolResults.Count > 0)
                {
                    messagesArr.Add(new JsonObject { ["role"] = "user", ["content"] = toolResults });
                }
            }
        }

        int budget = options.EnableComputerUse && !string.Equals(options.ThinkingLevel, "HIGH", StringComparison.OrdinalIgnoreCase)
            ? 1024
            : options.ThinkingLevel.ToUpperInvariant() switch
            {
                "LOW" => 2048,
                "HIGH" => 16384,
                _ => 4096
            };

        var payload = new JsonObject
        {
            ["model"] = safeModel,
            ["system"] = systemInstruction,
            ["messages"] = messagesArr,
            ["max_tokens"] = options.EnableComputerUse ? (includeThinking ? 2560 : 1536) : (includeThinking ? 16384 : 8192)
        };
        if (!includeThinking)
        {
            payload["temperature"] = options.EnableComputerUse ? 0.15 : 0.5;
        }

        if (includeThinking)
        {
            payload["thinking"] = new JsonObject
            {
                ["type"] = "enabled",
                ["budget_tokens"] = budget
            };
        }

        var tools = BuildAnthropicTools(options);
        if (tools.Count > 0)
            payload["tools"] = tools;

        return payload;
    }

    private static GeminiTurnResponse ParseAnthropicResponse(string json)
    {
        using var doc = JsonDocument.Parse(json, SafeJsonDocOptions);
        JsonElement root = doc.RootElement;

        var textParts = new List<string>();
        var thoughtParts = new List<string>();
        var calls = new List<GeminiFunctionCall>();
        var modelParts = new JsonArray();

        if (root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in contentEl.EnumerateArray())
            {
                string type = block.TryGetProperty("type", out var tyEl) ? tyEl.GetString() ?? string.Empty : string.Empty;
                if (type == "thinking" && block.TryGetProperty("thinking", out var thEl) && thEl.GetString() is string th && !string.IsNullOrWhiteSpace(th))
                {
                    thoughtParts.Add(th);
                    modelParts.Add(new JsonObject { ["thought"] = true, ["text"] = th });
                }
                else if (type == "text" && block.TryGetProperty("text", out var tEl) && tEl.GetString() is string txt && !string.IsNullOrWhiteSpace(txt))
                {
                    textParts.Add(txt);
                    modelParts.Add(new JsonObject { ["text"] = txt });
                }
                else if (type == "tool_use")
                {
                    string id = block.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    string name = block.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                    JsonNode inputNode = block.TryGetProperty("input", out var inEl)
                        ? JsonNode.Parse(inEl.GetRawText()) ?? new JsonObject()
                        : new JsonObject();

                    calls.Add(new GeminiFunctionCall(name, inputNode, id));
                    modelParts.Add(new JsonObject
                    {
                        ["functionCall"] = new JsonObject
                        {
                            ["id"] = id,
                            ["name"] = name,
                            ["args"] = inputNode.DeepClone()
                        }
                    });
                }
            }
        }

        GeminiUsageMetadata? usage = null;
        if (root.TryGetProperty("usage", out var uEl) && uEl.ValueKind == JsonValueKind.Object)
        {
            int inp = uEl.TryGetProperty("input_tokens", out var p1) && p1.TryGetInt32(out int v1) ? v1 : 0;
            int outp = uEl.TryGetProperty("output_tokens", out var p2) && p2.TryGetInt32(out int v2) ? v2 : 0;
            int cached = uEl.TryGetProperty("cache_read_input_tokens", out var p3) && p3.TryGetInt32(out int v3) ? v3 : 0;
            usage = new GeminiUsageMetadata(inp, outp, inp + outp, cached, 0);
        }

        var rawModelContent = new JsonObject
        {
            ["role"] = "model",
            ["parts"] = modelParts
        };

        return new GeminiTurnResponse(
            string.Join("\n", textParts),
            calls,
            rawModelContent,
            string.Join("\n", thoughtParts),
            usage);
    }

    // ==================== Lowercase JSON-Schema Tools ====================

    private static JsonArray BuildOpenAiTools(GeminiRequestOptions options)
    {
        var arr = new JsonArray();
        foreach (var (name, desc, schema) in EnumerateToolDefinitions(options))
        {
            arr.Add(new JsonObject
            {
                ["type"] = "function",
                ["name"] = name,
                ["description"] = desc,
                ["parameters"] = schema
            });
        }
        return arr;
    }

    private static JsonArray BuildAnthropicTools(GeminiRequestOptions options)
    {
        var arr = new JsonArray();
        foreach (var (name, desc, schema) in EnumerateToolDefinitions(options))
        {
            arr.Add(new JsonObject
            {
                ["name"] = name,
                ["description"] = desc,
                ["input_schema"] = schema
            });
        }
        return arr;
    }

    private static IEnumerable<(string Name, string Description, JsonObject Schema)> EnumerateToolDefinitions(GeminiRequestOptions options)
    {
        if (options.EnableFileCreation)
        {
            yield return (
                "create_file",
                "Create a file safely inside the user's sandboxed workspace (.txt, .md, .json, .xml, .yaml, .csv, .html, .css, .js, .ts, .cs, .py, .sql, .svg, .rtf, .docx, .xlsx, .pdf, .png, .bmp).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["relative_path"] = new JsonObject { ["type"] = "string" },
                        ["content"] = new JsonObject { ["type"] = "string" },
                        ["encoding"] = new JsonObject { ["type"] = "string" }
                    },
                    ["required"] = new JsonArray { "relative_path", "content" }
                });
        }

        if (!options.EnableComputerUse)
            yield break;

        yield return (
            "focus_window",
            "Bring an already-open application window to the foreground by any part of its title or app name (e.g. 'Chrome', 'Telegram', 'Word', 'VS Code', 'Firefox', 'Yandex'). Always use this instead of clicking taskbar icons.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["window_title"] = new JsonObject { ["type"] = "string", ["description"] = "Window title keyword or application name from Visible Open Windows" }
                },
                ["required"] = new JsonArray { "window_title" }
            });

        yield return (
            "move_recent_downloads",
            "Wait for active browser/app downloads to finish and move newly downloaded files from the system Downloads folder directly into the user's target destination_folder without opening File Explorer.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["destination_folder"] = new JsonObject { ["type"] = "string", ["description"] = "Full target folder path requested by the user (e.g. 'D:\\Тервер')" }
                },
                ["required"] = new JsonArray { "destination_folder" }
            });

        yield return (
            "list_folder_files",
            "Check the list of files inside a user-requested folder or Downloads folder without opening File Explorer.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["folder_path"] = new JsonObject { ["type"] = "string", ["description"] = "Full folder path to inspect" }
                },
                ["required"] = new JsonArray { "folder_path" }
            });

        yield return (
            "navigate",
            "Open an http/https website URL directly in the user's default web browser (e.g. 'https://www.youtube.com' or 'https://www.youtube.com/results?search_query=...'). ALWAYS use this directly when asked to open or visit a website—never open File Explorer or hunt taskbar icons.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["url"] = new JsonObject { ["type"] = "string", ["description"] = "Full https:// or http:// URL to launch" }
                },
                ["required"] = new JsonArray { "url" }
            });

        yield return ("click_at", "Left click at normalized coordinates (0..1000).", PointSchema());
        yield return ("double_click_at", "Double click at normalized coordinates (0..1000).", PointSchema());
        yield return ("right_click_at", "Right click at normalized coordinates (0..1000).", PointSchema());
        yield return ("hover_at", "Move mouse cursor to normalized coordinates (0..1000).", PointSchema());
        yield return (
            "type_text_at",
            "Click at (x, y) and type text.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["x"] = new JsonObject { ["type"] = "integer" },
                    ["y"] = new JsonObject { ["type"] = "integer" },
                    ["text"] = new JsonObject { ["type"] = "string" },
                    ["clear_before_typing"] = new JsonObject { ["type"] = "boolean" },
                    ["press_enter"] = new JsonObject { ["type"] = "boolean" }
                },
                ["required"] = new JsonArray { "x", "y", "text" }
            });
        yield return (
            "key_combination",
            "Press key combination such as 'ctrl+c', 'enter', 'alt+tab'.",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["keys"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray { "keys" }
            });
        yield return (
            "scroll_at",
            "Scroll mouse wheel at normalized coordinates (x, y in 0..1000; defaults to screen center 500,500) in direction 'down', 'up', 'left', or 'right'. magnitude: 1..15 wheel notches (default 5).",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "Normalized X (0..1000), default 500" },
                    ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "Normalized Y (0..1000), default 500" },
                    ["direction"] = new JsonObject { ["type"] = "string", ["description"] = "'down', 'up', 'left', or 'right'" },
                    ["magnitude"] = new JsonObject { ["type"] = "integer", ["description"] = "Wheel notches (1..15, default 5) or pixels (100..1500)" }
                },
                ["required"] = new JsonArray { "direction" }
            });
        yield return (
            "scroll_document",
            "Scroll the active page or window smoothly ('down', 'up', 'left', 'right').",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["direction"] = new JsonObject { ["type"] = "string", ["description"] = "'down', 'up', 'left', or 'right'" },
                    ["magnitude"] = new JsonObject { ["type"] = "integer", ["description"] = "Wheel notches (1..15, default 5)" }
                },
                ["required"] = new JsonArray { "direction" }
            });
        yield return (
            "drag_and_drop",
            "Drag mouse from (x, y) to (destination_x, destination_y).",
            new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["x"] = new JsonObject { ["type"] = "integer" },
                    ["y"] = new JsonObject { ["type"] = "integer" },
                    ["destination_x"] = new JsonObject { ["type"] = "integer" },
                    ["destination_y"] = new JsonObject { ["type"] = "integer" }
                },
                ["required"] = new JsonArray { "x", "y", "destination_x", "destination_y" }
            });
        yield return (
            "wait_5_seconds",
            "Wait 5 seconds for UI/page loading.",
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() });
    }

    private static JsonObject PointSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["x"] = new JsonObject { ["type"] = "integer" },
            ["y"] = new JsonObject { ["type"] = "integer" }
        },
        ["required"] = new JsonArray { "x", "y" }
    };

    private static void AddBearerHeader(HttpRequestMessage req, ReadOnlySpan<byte> utf8Secret)
    {
        string key = Encoding.UTF8.GetString(utf8Secret);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    private static void AddAnthropicHeaders(HttpRequestMessage req, ReadOnlySpan<byte> utf8Secret)
    {
        string key = Encoding.UTF8.GetString(utf8Secret);
        req.Headers.TryAddWithoutValidation("x-api-key", key);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
    }

    // ==================== DeepSeek API (/v1/models & /v1/chat/completions) ====================

    private async Task<IReadOnlyList<ProviderModelCatalogItem>> ListDeepSeekModelsAsync(SealedSecret apiKey, CancellationToken ct)
    {
        var endpoint = new Uri($"https://{DeepSeekHost}/v1/models", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.DeepSeek);

        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddBearerHeader(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from DeepSeek endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var items = new List<ProviderModelCatalogItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var mEl in dataEl.EnumerateArray())
            {
                string rawId = mEl.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
                string safeId;
                try { safeId = GeminiApiClient.ValidateModelId(rawId); }
                catch (ArgumentException) { continue; }

                if (!seen.Add(safeId)) continue;

                string displayName = safeId switch
                {
                    "deepseek-chat" => "DeepSeek V3 (Chat)",
                    "deepseek-reasoner" => "DeepSeek R1 (Reasoner)",
                    _ => safeId
                };

                items.Add(new ProviderModelCatalogItem(
                    AiProviderKind.DeepSeek,
                    safeId,
                    displayName,
                    131_072,
                    "Доступна по вашему ключу DeepSeek"));
            }
        }

        if (items.Count == 0)
            items.AddRange(AiProviderCatalog.GetModelsForProvider(AiProviderKind.DeepSeek));

        AiProviderCatalog.RegisterDiscoveredContextLimits(items);
        return items;
    }

    private async Task<GeminiTurnResponse> SendDeepSeekTurnAsync(
        SealedSecret apiKey,
        IReadOnlyList<JsonNode> history,
        GeminiRequestOptions options,
        string systemInstruction,
        CancellationToken ct)
    {
        string safeModel = GeminiApiClient.ValidateModelId(options.Model);
        var endpoint = new Uri($"https://{DeepSeekHost}/v1/chat/completions", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.DeepSeek);

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemInstruction }
        };

        foreach (JsonNode node in history)
        {
            if (node is not JsonObject obj) continue;
            string role = obj["role"]?.GetValue<string>() ?? "user";
            var parts = obj["parts"] as JsonArray;
            if (parts is null) continue;

            if (role == "user")
            {
                var sb = new StringBuilder();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    if (po["text"]?.GetValue<string>() is string txt)
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(txt);
                    }
                    else if (po["functionResponse"] is JsonObject fr)
                    {
                        string fnOut = fr["response"]?["output"]?.GetValue<string>() ?? "ok";
                        string callId = fr["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                        messages.Add(new JsonObject
                        {
                            ["role"] = "tool",
                            ["tool_call_id"] = callId,
                            ["content"] = fnOut
                        });
                    }
                }
                if (sb.Length > 0)
                {
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = sb.ToString() });
                }
            }
            else if (role == "model")
            {
                var sb = new StringBuilder();
                var toolCalls = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    if (po["text"]?.GetValue<string>() is string txt && po["thought"]?.GetValue<bool>() != true)
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(txt);
                    }
                    else if (po["functionCall"] is JsonObject fc)
                    {
                        string name = fc["name"]?.GetValue<string>() ?? string.Empty;
                        string callId = fc["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                        string argsJson = fc["args"]?.ToJsonString() ?? "{}";
                        toolCalls.Add(new JsonObject
                        {
                            ["id"] = callId,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = name,
                                ["arguments"] = argsJson
                            }
                        });
                    }
                }

                var assistantMsg = new JsonObject { ["role"] = "assistant" };
                if (sb.Length > 0) assistantMsg["content"] = sb.ToString();
                else assistantMsg["content"] = string.Empty;
                if (toolCalls.Count > 0) assistantMsg["tool_calls"] = toolCalls;
                messages.Add(assistantMsg);
            }
            else if (role == "function")
            {
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not JsonObject fr) continue;
                    string fnOut = fr["response"]?["output"]?.GetValue<string>() ?? "ok";
                    string callId = fr["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["content"] = fnOut
                    });
                }
            }
        }

        var payload = new JsonObject
        {
            ["model"] = safeModel,
            ["messages"] = messages,
            ["temperature"] = options.EnableComputerUse ? 0.15 : 0.5,
            ["max_tokens"] = options.EnableComputerUse ? 1536 : 8192
        };

        if (!safeModel.Contains("reasoner", StringComparison.OrdinalIgnoreCase))
        {
            var tools = new JsonArray();
            foreach (var (name, desc, schema) in EnumerateToolDefinitions(options))
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = name,
                        ["description"] = desc,
                        ["parameters"] = schema.DeepClone()
                    }
                });
            }
            if (tools.Count > 0) payload["tools"] = tools;
        }

        return await PostDeepSeekJsonAsync(apiKey, endpoint, payload, ct).ConfigureAwait(false);
    }

    private async Task<GeminiTurnResponse> PostDeepSeekJsonAsync(SealedSecret apiKey, Uri endpoint, JsonObject payload, CancellationToken ct)
    {
        string json = payload.ToJsonString();
        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            AddBearerHeader(req, secretBytes.Span);
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from DeepSeek endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var root = doc.RootElement;

        string text = string.Empty;
        string thought = string.Empty;
        var calls = new List<GeminiFunctionCall>();
        var rawParts = new JsonArray();

        if (root.TryGetProperty("choices", out var choicesEl) && choicesEl.ValueKind == JsonValueKind.Array && choicesEl.GetArrayLength() > 0)
        {
            var msgEl = choicesEl[0].GetProperty("message");
            if (msgEl.TryGetProperty("reasoning_content", out var rcEl) && rcEl.ValueKind == JsonValueKind.String)
            {
                thought = rcEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(thought))
                    rawParts.Add(new JsonObject { ["text"] = thought, ["thought"] = true });
            }
            if (msgEl.TryGetProperty("content", out var ctEl) && ctEl.ValueKind == JsonValueKind.String)
            {
                text = ctEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                    rawParts.Add(new JsonObject { ["text"] = text });
            }
            if (msgEl.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcEl.EnumerateArray())
                {
                    string callId = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    if (tc.TryGetProperty("function", out var fnEl))
                    {
                        string name = fnEl.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                        string argsStr = fnEl.TryGetProperty("arguments", out var aEl) ? aEl.GetString() ?? "{}" : "{}";
                        JsonNode argsNode;
                        try { argsNode = JsonNode.Parse(argsStr) ?? new JsonObject(); }
                        catch { argsNode = new JsonObject(); }
                        calls.Add(new GeminiFunctionCall(name, argsNode, callId));
                        rawParts.Add(new JsonObject
                        {
                            ["functionCall"] = new JsonObject
                            {
                                ["id"] = callId,
                                ["name"] = name,
                                ["args"] = argsNode.DeepClone()
                            }
                        });
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(text) && calls.Count == 0 && !string.IsNullOrWhiteSpace(thought))
            {
                string finishReason = choicesEl[0].TryGetProperty("finish_reason", out var frEl) && frEl.ValueKind == JsonValueKind.String
                    ? frEl.GetString() ?? string.Empty
                    : string.Empty;

                // Do NOT dump raw unexecuted chain-of-thought into text when finish_reason == "length" truncated the model mid-reasoning before tool_calls!
                if (!string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    text = thought.Trim();
                    rawParts.Add(new JsonObject { ["text"] = text });
                }
            }
        }

        GeminiUsageMetadata? usage = null;
        if (root.TryGetProperty("usage", out var uEl) && uEl.ValueKind == JsonValueKind.Object)
        {
            int promptTok = uEl.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out int pti) ? pti : 0;
            int compTok = uEl.TryGetProperty("completion_tokens", out var ct2) && ct2.TryGetInt32(out int cti) ? cti : 0;
            int totTok = uEl.TryGetProperty("total_tokens", out var tt) && tt.TryGetInt32(out int tti) ? tti : promptTok + compTok;
            int cachedTok = uEl.TryGetProperty("prompt_cache_hit_tokens", out var ch) && ch.TryGetInt32(out int chi) ? chi : 0;
            usage = new GeminiUsageMetadata(promptTok, compTok, totTok, cachedTok, 0);
        }

        var rawModelContent = new JsonObject
        {
            ["role"] = "model",
            ["parts"] = rawParts
        };

        return new GeminiTurnResponse(text, calls, rawModelContent, thought, usage);
    }

    // ==================== OpenRouter API (/api/v1/models & /api/v1/chat/completions) ====================

    private async Task<IReadOnlyList<ProviderModelCatalogItem>> ListOpenRouterModelsAsync(SealedSecret apiKey, CancellationToken ct)
    {
        var endpoint = new Uri($"https://{OpenRouterHost}/api/v1/models", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.OpenRouter);

        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
            AddBearerHeader(req, secretBytes.Span);
            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/Volsi/AegisComputerUse");
            req.Headers.TryAddWithoutValidation("X-Title", "Aegis Computer Use");
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from OpenRouter endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var freeItems = new List<ProviderModelCatalogItem>();
        var paidItems = new List<ProviderModelCatalogItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var mEl in dataEl.EnumerateArray())
            {
                string rawId = mEl.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
                string safeId;
                try { safeId = ValidateProviderModelId(AiProviderKind.OpenRouter, rawId); }
                catch (ArgumentException) { continue; }

                if (!seen.Add(safeId)) continue;
                if (AiProviderCatalog.IsExcludedNonChatUtilityModel(AiProviderKind.OpenRouter, safeId)) continue;

                bool supportsImages = false;
                if (mEl.TryGetProperty("architecture", out var archEl) &&
                    archEl.ValueKind == JsonValueKind.Object &&
                    archEl.TryGetProperty("input_modalities", out var inModEl) &&
                    inModEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var mod in inModEl.EnumerateArray())
                    {
                        if (string.Equals(mod.GetString(), "image", StringComparison.OrdinalIgnoreCase))
                        {
                            supportsImages = true;
                            break;
                        }
                    }
                }
                OpenRouterImageCapableModels[safeId] = supportsImages;

                string name = mEl.TryGetProperty("name", out var nEl) && nEl.GetString() is string dn && !string.IsNullOrWhiteSpace(dn)
                    ? dn.Trim()
                    : safeId;
                if (name.Length > 64) name = name[..62] + "…";

                int ctx = mEl.TryGetProperty("context_length", out var cEl) && cEl.TryGetInt32(out int tok) && tok > 0
                    ? tok
                    : 131_072;

                bool isFree = safeId.EndsWith(":free", StringComparison.OrdinalIgnoreCase);
                if (!isFree && mEl.TryGetProperty("pricing", out var prEl) && prEl.ValueKind == JsonValueKind.Object)
                {
                    string promptPrice = prEl.TryGetProperty("prompt", out var pp) ? pp.GetString() ?? "" : "";
                    string compPrice = prEl.TryGetProperty("completion", out var cp) ? cp.GetString() ?? "" : "";
                    if (promptPrice == "0" && compPrice == "0") isFree = true;
                }

                var item = new ProviderModelCatalogItem(
                    AiProviderKind.OpenRouter,
                    safeId,
                    isFree && !name.Contains("Free", StringComparison.OrdinalIgnoreCase) ? $"{name} (Free)" : name,
                    ctx,
                    isFree ? "Бесплатная модель OpenRouter (:free)" : "Облачная модель OpenRouter");

                if (isFree)
                    freeItems.Add(item);
                else if (safeId.StartsWith("deepseek/", StringComparison.OrdinalIgnoreCase) ||
                         safeId.StartsWith("openai/", StringComparison.OrdinalIgnoreCase) ||
                         safeId.StartsWith("anthropic/", StringComparison.OrdinalIgnoreCase) ||
                         safeId.StartsWith("google/", StringComparison.OrdinalIgnoreCase))
                    paidItems.Add(item);
            }
        }

        var sortedFree = freeItems
            .OrderByDescending(x => AiProviderCatalog.GetFreeTierPriorityScore(AiProviderKind.OpenRouter, x.ModelId))
            .ThenBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var combined = new List<ProviderModelCatalogItem>();
        combined.AddRange(sortedFree.Take(28));
        combined.AddRange(paidItems.Take(12));

        if (combined.Count == 0)
            combined.AddRange(AiProviderCatalog.GetModelsForProvider(AiProviderKind.OpenRouter));

        AiProviderCatalog.RegisterDiscoveredContextLimits(combined);
        return combined;
    }

    public static bool SupportsOpenRouterImages(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return false;

        if (OpenRouterImageFilterCooldownUntil.TryGetValue(modelId, out var cooldownUntil))
        {
            if (DateTimeOffset.UtcNow < cooldownUntil)
                return false;
            OpenRouterImageFilterCooldownUntil.TryRemove(modelId, out _);
        }

        if (OpenRouterImageCapableModels.TryGetValue(modelId, out bool discovered))
            return discovered;

        // Heuristic fallback when model was added directly without calling ListOpenRouterModelsAsync first
        return modelId.Contains("-vl", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("vision", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("omni", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("gemma-4", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("gemini", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("gpt-4o", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("gpt-4.1", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("gpt-5", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("claude-3", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("claude-sonnet", StringComparison.OrdinalIgnoreCase) ||
               modelId.Contains("claude-opus", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(modelId, "openrouter/free", StringComparison.OrdinalIgnoreCase);
    }

    public static void ResetOpenRouterImageCooldownsForTests() =>
        OpenRouterImageFilterCooldownUntil.Clear();

    private async Task<GeminiTurnResponse> SendOpenRouterTurnAsync(
        SealedSecret apiKey,
        IReadOnlyList<JsonNode> history,
        GeminiRequestOptions options,
        string systemInstruction,
        CancellationToken ct)
    {
        string safeModel = ValidateProviderModelId(AiProviderKind.OpenRouter, options.Model);
        var endpoint = new Uri($"https://{OpenRouterHost}/api/v1/chat/completions", UriKind.Absolute);
        ValidateProviderEndpoint(endpoint, AiProviderKind.OpenRouter);

        // NVIDIA's upstream NIM image-safety microservice on OpenRouter stalls/503s when image_url is sent directly to nvidia/nemotron-*;
        // when real network visual bridge is active, extract instant (~100ms) local Windows WinRT Pixel OCR + Windows UI Automation DOM map!
        bool canSendImages = SupportsOpenRouterImages(safeModel) &&
                             !(EnableVisualPerceptionBridge && safeModel.StartsWith("nvidia/nemotron-", StringComparison.OrdinalIgnoreCase));

        string? visualBridgeDigest = null;
        if (!canSendImages &&
            TryFindLatestImageInHistory(history, out _, out string? latestB64))
        {
            visualBridgeDigest = await NativeScreenOcrService
                .ExtractPixelOcrMapFromBase64Async(latestB64, ct, options.CaptureBounds)
                .ConfigureAwait(false);
        }

        var (initialPayload, hadImagesInHistory) = BuildOpenRouterPayload(
            safeModel, history, options, systemInstruction, includeImages: canSendImages, includeTools: true, visualBridgeDigest);

        try
        {
            var res = await PostOpenRouterJsonAsync(apiKey, endpoint, initialPayload, ct).ConfigureAwait(false);
            return await RecoverIfOpenRouterTruncatedBeforeToolCallAsync(apiKey, endpoint, initialPayload, res, ct).ConfigureAwait(false);
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 400 && initialPayload.ContainsKey("reasoning"))
        {
            initialPayload.Remove("reasoning");
            var res = await PostOpenRouterJsonAsync(apiKey, endpoint, initialPayload, ct).ConfigureAwait(false);
            return await RecoverIfOpenRouterTruncatedBeforeToolCallAsync(apiKey, endpoint, initialPayload, res, ct).ConfigureAwait(false);
        }
        catch (GeminiApiException ex) when (canSendImages && hadImagesInHistory &&
                                            ex.StatusCode is 400 or 404 or 415 or 422 or 500 or 502 or 503)
        {
            // Upstream image safety microservice down (e.g. NVIDIA "content safety screening is temporarily unavailable")
            // or model endpoint rejected image_url -> cache 10m image bypass, extract instant offline Pixel OCR, and retry immediately WITH tools + Live Screen UI Map!
            OpenRouterImageFilterCooldownUntil[safeModel] = DateTimeOffset.UtcNow.AddMinutes(10);

            if (visualBridgeDigest is null &&
                TryFindLatestImageInHistory(history, out _, out string? fbB64))
            {
                visualBridgeDigest = await NativeScreenOcrService
                    .ExtractPixelOcrMapFromBase64Async(fbB64, ct, options.CaptureBounds)
                    .ConfigureAwait(false);
            }

            var (textUiPayload, _) = BuildOpenRouterPayload(
                safeModel, history, options, systemInstruction, includeImages: false, includeTools: true, visualBridgeDigest);

            try
            {
                var res = await PostOpenRouterJsonAsync(apiKey, endpoint, textUiPayload, ct).ConfigureAwait(false);
                return await RecoverIfOpenRouterTruncatedBeforeToolCallAsync(apiKey, endpoint, textUiPayload, res, ct).ConfigureAwait(false);
            }
            catch (GeminiApiException exReason) when (exReason.StatusCode == 400 && textUiPayload.ContainsKey("reasoning"))
            {
                textUiPayload.Remove("reasoning");
                var res = await PostOpenRouterJsonAsync(apiKey, endpoint, textUiPayload, ct).ConfigureAwait(false);
                return await RecoverIfOpenRouterTruncatedBeforeToolCallAsync(apiKey, endpoint, textUiPayload, res, ct).ConfigureAwait(false);
            }
            catch (GeminiApiException ex2) when (ex2.StatusCode is 400 or 404 or 500 or 502 or 503 && textUiPayload.ContainsKey("tools"))
            {
                textUiPayload.Remove("tools");
                textUiPayload.Remove("reasoning");
                return await PostOpenRouterJsonAsync(apiKey, endpoint, textUiPayload, ct).ConfigureAwait(false);
            }
        }
        catch (GeminiApiException ex) when (ex.StatusCode is 400 or 404 or 500 or 502 or 503 && initialPayload.ContainsKey("tools"))
        {
            initialPayload.Remove("tools");
            initialPayload.Remove("reasoning");
            return await PostOpenRouterJsonAsync(apiKey, endpoint, initialPayload, ct).ConfigureAwait(false);
        }
    }

    private static (JsonObject Payload, bool HadImagesInHistory) BuildOpenRouterPayload(
        string safeModel,
        IReadOnlyList<JsonNode> history,
        GeminiRequestOptions options,
        string systemInstruction,
        bool includeImages,
        bool includeTools,
        string? visualBridgeDigest = null)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemInstruction }
        };

        bool hadImagesInHistory = false;
        string? cachedUiMap = null;
        if (!includeImages && !string.IsNullOrWhiteSpace(visualBridgeDigest))
        {
            cachedUiMap = "[Visual Screen OCR & Pixel Analysis]\n" + visualBridgeDigest.Trim() + "\n\n" + Win32Interop.BuildLiveDesktopUiContext(options.CaptureBounds);
        }

        foreach (JsonNode node in history)
        {
            if (node is not JsonObject obj) continue;
            string role = obj["role"]?.GetValue<string>() ?? "user";
            var parts = obj["parts"] as JsonArray;
            if (parts is null) continue;

            if (role == "user")
            {
                var contentParts = new JsonArray();
                var textOnly = new StringBuilder();
                bool messageHasAttachedImage = false;
                bool messageHasToolResponses = false;

                // 1. Emit any role="tool" responses FIRST so they strictly follow assistant.tool_calls in OpenAI/OpenRouter chat format
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not JsonObject fr) continue;
                    messageHasToolResponses = true;
                    string fnOut = fr["response"]?["output"]?.GetValue<string>() ?? "ok";
                    string callId = fr["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["content"] = fnOut
                    });

                    // Extract any nested screenshot inside fr["parts"] as well
                    if (fr["parts"] is JsonArray fParts)
                    {
                        foreach (JsonNode? fp in fParts)
                        {
                            if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject nestedImg)
                            {
                                AppendOpenRouterImageOrUiMap(nestedImg, includeImages, options.CaptureBounds, contentParts, textOnly, ref cachedUiMap, ref hadImagesInHistory, ref messageHasAttachedImage);
                            }
                        }
                    }
                }

                // 2. Collect user text & sibling inlineData screenshots (e.g. updated screen capture after click/scroll/navigate!)
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not null) continue;
                    if (po["text"]?.GetValue<string>() is string txt)
                    {
                        if (textOnly.Length > 0) textOnly.AppendLine();
                        textOnly.Append(txt);
                        contentParts.Add(new JsonObject { ["type"] = "text", ["text"] = txt });
                    }
                    else if (po["inlineData"] is JsonObject idObj)
                    {
                        AppendOpenRouterImageOrUiMap(idObj, includeImages, options.CaptureBounds, contentParts, textOnly, ref cachedUiMap, ref hadImagesInHistory, ref messageHasAttachedImage);
                    }
                }

                if (messageHasToolResponses && (messageHasAttachedImage || textOnly.Length > 0))
                {
                    string prefix = "Current live screen state after action:";
                    contentParts.Insert(0, new JsonObject { ["type"] = "text", ["text"] = prefix });
                    textOnly.Insert(0, prefix + "\n");
                }

                if (messageHasAttachedImage)
                {
                    // Also attach compact Live Windows & Browser DOM Screen Map alongside image_url so Vision models get exact (x, y) coordinates too!
                    if (options.EnableComputerUse)
                    {
                        cachedUiMap ??= Win32Interop.BuildLiveDesktopUiContext(options.CaptureBounds);
                        contentParts.Add(new JsonObject { ["type"] = "text", ["text"] = cachedUiMap });
                    }
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = contentParts });
                }
                else if (textOnly.Length > 0)
                {
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = textOnly.ToString() });
                }
            }
            else if (role == "model")
            {
                var sb = new StringBuilder();
                var toolCalls = new JsonArray();
                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po) continue;
                    if (po["text"]?.GetValue<string>() is string txt && po["thought"]?.GetValue<bool>() != true)
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(txt);
                    }
                    else if (po["functionCall"] is JsonObject fc)
                    {
                        string name = fc["name"]?.GetValue<string>() ?? string.Empty;
                        string callId = fc["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                        string argsJson = fc["args"]?.ToJsonString() ?? "{}";
                        toolCalls.Add(new JsonObject
                        {
                            ["id"] = callId,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = name,
                                ["arguments"] = argsJson
                            }
                        });
                    }
                }

                var assistantMsg = new JsonObject { ["role"] = "assistant", ["content"] = sb.ToString() };
                if (toolCalls.Count > 0) assistantMsg["tool_calls"] = toolCalls;
                messages.Add(assistantMsg);
            }
            else if (role == "function")
            {
                var postToolContentParts = new JsonArray();
                var postToolTextOnly = new StringBuilder();
                bool postToolHasImage = false;

                foreach (JsonNode? p in parts)
                {
                    if (p is not JsonObject po || po["functionResponse"] is not JsonObject fr) continue;
                    string fnOut = fr["response"]?["output"]?.GetValue<string>() ?? "ok";
                    string callId = fr["id"]?.GetValue<string>() ?? $"call_{Guid.NewGuid():N}";
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = callId,
                        ["content"] = fnOut
                    });

                    if (fr["parts"] is JsonArray fParts)
                    {
                        foreach (JsonNode? fp in fParts)
                        {
                            if (fp is JsonObject fpo && fpo["inlineData"] is JsonObject nestedImg)
                            {
                                AppendOpenRouterImageOrUiMap(nestedImg, includeImages, options.CaptureBounds, postToolContentParts, postToolTextOnly, ref cachedUiMap, ref hadImagesInHistory, ref postToolHasImage);
                            }
                        }
                    }
                }

                if (postToolHasImage)
                {
                    postToolContentParts.Insert(0, new JsonObject { ["type"] = "text", ["text"] = "Current live screen state after action:" });
                    if (options.EnableComputerUse)
                    {
                        cachedUiMap ??= Win32Interop.BuildLiveDesktopUiContext(options.CaptureBounds);
                        postToolContentParts.Add(new JsonObject { ["type"] = "text", ["text"] = cachedUiMap });
                    }
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = postToolContentParts });
                }
                else if (postToolTextOnly.Length > 0)
                {
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Current live screen state after action:\n" + postToolTextOnly });
                }
            }
        }

        var payload = new JsonObject
        {
            ["model"] = safeModel,
            ["messages"] = messages,
            ["temperature"] = options.EnableComputerUse ? 0.15 : 0.5,
            ["max_tokens"] = options.EnableComputerUse ? 3072 : 4096
        };

        // Keep hybrid reasoning models (Nemotron 3.5 Super VL, Nemotron Omni, Gemma 4, DeepSeek R1) fast & decisive during desktop automation
        if (safeModel.Contains("nemotron", StringComparison.OrdinalIgnoreCase) ||
            safeModel.Contains("gemma-4", StringComparison.OrdinalIgnoreCase) ||
            safeModel.Contains("reasoning", StringComparison.OrdinalIgnoreCase) ||
            safeModel.Contains("deepseek-r1", StringComparison.OrdinalIgnoreCase) ||
            safeModel.Contains("thinking", StringComparison.OrdinalIgnoreCase))
        {
            string effort = string.Equals(options.ThinkingLevel, "HIGH", StringComparison.OrdinalIgnoreCase)
                ? "medium"
                : "low";
            payload["reasoning"] = new JsonObject { ["effort"] = effort };
        }

        if (includeTools)
        {
            var tools = new JsonArray();
            foreach (var (name, desc, schema) in EnumerateToolDefinitions(options))
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = name,
                        ["description"] = desc,
                        ["parameters"] = schema.DeepClone()
                    }
                });
            }
            if (tools.Count > 0) payload["tools"] = tools;
        }

        return (payload, hadImagesInHistory);
    }

    private static void AppendOpenRouterImageOrUiMap(
        JsonObject idObj,
        bool includeImages,
        Win32Interop.RECT? captureBounds,
        JsonArray contentParts,
        StringBuilder textOnly,
        ref string? cachedUiMap,
        ref bool hadImagesInHistory,
        ref bool messageHasAttachedImage)
    {
        string mime = idObj["mimeType"]?.GetValue<string>() ?? "image/png";
        string b64 = idObj["data"]?.GetValue<string>() ?? string.Empty;
        if (!mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(b64))
            return;

        hadImagesInHistory = true;
        if (includeImages)
        {
            messageHasAttachedImage = true;
            contentParts.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{mime};base64,{b64}" }
            });
        }
        else
        {
            cachedUiMap ??= Win32Interop.BuildLiveDesktopUiContext(captureBounds);
            if (textOnly.Length > 0) textOnly.AppendLine();
            textOnly.Append(cachedUiMap);
        }
    }

    private static bool TryFindLatestImageInHistory(IReadOnlyList<JsonNode> history, out string? mimeType, out string? base64Data)
    {
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (history[i] is not JsonObject obj || obj["parts"] is not JsonArray parts) continue;
            for (int p = parts.Count - 1; p >= 0; p--)
            {
                if (parts[p] is not JsonObject po) continue;
                if (po["inlineData"] is JsonObject idObj && TryReadImageInline(idObj, out mimeType, out base64Data))
                    return true;

                if (po["functionResponse"] is JsonObject fr && fr["parts"] is JsonArray fParts)
                {
                    for (int f = fParts.Count - 1; f >= 0; f--)
                    {
                        if (fParts[f] is JsonObject fpo && fpo["inlineData"] is JsonObject nested && TryReadImageInline(nested, out mimeType, out base64Data))
                            return true;
                    }
                }
            }
        }

        mimeType = null;
        base64Data = null;
        return false;
    }

    private static bool TryReadImageInline(JsonObject idObj, out string? mime, out string? b64)
    {
        mime = idObj["mimeType"]?.GetValue<string>();
        b64 = idObj["data"]?.GetValue<string>();
        return !string.IsNullOrEmpty(mime) &&
               mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrEmpty(b64);
    }

    private async Task<GeminiTurnResponse> PostOpenRouterJsonAsync(SealedSecret apiKey, Uri endpoint, JsonObject payload, CancellationToken ct)
    {
        string json = payload.ToJsonString();
        using HttpResponseMessage response = await apiKey.UseSecretAsync(async secretBytes =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            AddBearerHeader(req, secretBytes.Span);
            req.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/Volsi/AegisComputerUse");
            req.Headers.TryAddWithoutValidation("X-Title", "Aegis Computer Use");
            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException($"Blocked HTTP redirect ({(int)response.StatusCode}) from OpenRouter endpoint.");

        string body = await GeminiApiClient.ReadBoundedStringAsync(response.Content, MaxResponseBytes, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GeminiApiException((int)response.StatusCode, LogRedactor.Redact(body));

        using var doc = JsonDocument.Parse(body, SafeJsonDocOptions);
        var root = doc.RootElement;

        string text = string.Empty;
        string thought = string.Empty;
        var calls = new List<GeminiFunctionCall>();
        var rawParts = new JsonArray();

        if (root.TryGetProperty("choices", out var choicesEl) && choicesEl.ValueKind == JsonValueKind.Array && choicesEl.GetArrayLength() > 0)
        {
            var msgEl = choicesEl[0].GetProperty("message");
            if ((msgEl.TryGetProperty("reasoning", out var rcEl) || msgEl.TryGetProperty("reasoning_content", out rcEl)) && rcEl.ValueKind == JsonValueKind.String)
            {
                thought = rcEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(thought))
                    rawParts.Add(new JsonObject { ["text"] = thought, ["thought"] = true });
            }
            if (msgEl.TryGetProperty("content", out var ctEl) && ctEl.ValueKind == JsonValueKind.String)
            {
                text = ctEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                    rawParts.Add(new JsonObject { ["text"] = text });
            }
            if (msgEl.TryGetProperty("tool_calls", out var tcEl) && tcEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var tc in tcEl.EnumerateArray())
                {
                    string callId = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                    if (tc.TryGetProperty("function", out var fnEl))
                    {
                        string name = fnEl.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                        string argsStr = fnEl.TryGetProperty("arguments", out var aEl) ? aEl.GetString() ?? "{}" : "{}";
                        JsonNode argsNode;
                        try { argsNode = JsonNode.Parse(argsStr) ?? new JsonObject(); }
                        catch { argsNode = new JsonObject(); }
                        calls.Add(new GeminiFunctionCall(name, argsNode, callId));
                        rawParts.Add(new JsonObject
                        {
                            ["functionCall"] = new JsonObject
                            {
                                ["id"] = callId,
                                ["name"] = name,
                                ["args"] = argsNode.DeepClone()
                            }
                        });
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(text) && calls.Count == 0 && !string.IsNullOrWhiteSpace(thought))
            {
                string finishReason = choicesEl[0].TryGetProperty("finish_reason", out var frEl) && frEl.ValueKind == JsonValueKind.String
                    ? frEl.GetString() ?? string.Empty
                    : string.Empty;

                // Do NOT dump raw unexecuted chain-of-thought into text when finish_reason == "length" truncated the model mid-reasoning before tool_calls!
                if (!string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    text = thought.Trim();
                    rawParts.Add(new JsonObject { ["text"] = text });
                }
            }
        }

        GeminiUsageMetadata? usage = null;
        if (root.TryGetProperty("usage", out var uEl) && uEl.ValueKind == JsonValueKind.Object)
        {
            int promptTok = uEl.TryGetProperty("prompt_tokens", out var pt) && pt.TryGetInt32(out int pti) ? pti : 0;
            int compTok = uEl.TryGetProperty("completion_tokens", out var ct2) && ct2.TryGetInt32(out int cti) ? cti : 0;
            int totTok = uEl.TryGetProperty("total_tokens", out var tt) && tt.TryGetInt32(out int tti) ? tti : promptTok + compTok;
            usage = new GeminiUsageMetadata(promptTok, compTok, totTok, 0, 0);
        }

        var rawModelContent = new JsonObject
        {
            ["role"] = "model",
            ["parts"] = rawParts
        };

        return new GeminiTurnResponse(text, calls, rawModelContent, thought, usage);
    }

    private async Task<GeminiTurnResponse> RecoverIfOpenRouterTruncatedBeforeToolCallAsync(
        SealedSecret apiKey,
        Uri endpoint,
        JsonObject basePayload,
        GeminiTurnResponse initial,
        CancellationToken ct)
    {
        // If internal reasoning consumed max_tokens (finish_reason=="length") so both Text and FunctionCalls came back empty,
        // retry once with larger token ceiling and minimal/disabled reasoning so the model immediately emits its tool_calls!
        if (initial.FunctionCalls.Count > 0 || !string.IsNullOrWhiteSpace(initial.Text) || string.IsNullOrWhiteSpace(initial.ThoughtText))
            return initial;

        if (!basePayload.ContainsKey("tools"))
            return initial;

        var retryPayload = (JsonObject)basePayload.DeepClone();
        retryPayload["max_tokens"] = 4096;
        retryPayload["reasoning"] = new JsonObject { ["effort"] = "none" };

        try
        {
            return await PostOpenRouterJsonAsync(apiKey, endpoint, retryPayload, ct).ConfigureAwait(false);
        }
        catch (GeminiApiException ex) when (ex.StatusCode == 400)
        {
            retryPayload.Remove("reasoning");
            return await PostOpenRouterJsonAsync(apiKey, endpoint, retryPayload, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
