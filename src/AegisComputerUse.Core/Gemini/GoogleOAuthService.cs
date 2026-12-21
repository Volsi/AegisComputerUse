using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using AegisComputerUse.Core.Security;

namespace AegisComputerUse.Core.Gemini;

public sealed record GoogleOAuthSession(
    string Email,
    string DisplayName,
    string AccessToken,
    string? RefreshToken,
    DateTimeOffset ExpiresAtUtc,
    string? ClientId,
    string? ClientSecret,
    bool IsFromGcloud = false)
{
    public bool IsExpired => DateTimeOffset.UtcNow >= ExpiresAtUtc - TimeSpan.FromMinutes(2);

    /// <summary>
    /// Creates a SealedSecret with the oauth2: prefix recognized by GeminiApiClient as a Bearer token.
    /// </summary>
    public SealedSecret CreateBearerSealedSecret() =>
        SealedSecret.Create(("oauth2:" + AccessToken).AsSpan());
}

/// <summary>
/// Google Account OAuth 2.0 sign-in for Windows desktop apps (RFC 8252 loopback redirect + PKCE S256),
/// plus optional gcloud CLI token acquisition and DPAPI-encrypted session storage.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GoogleOAuthService
{
    public const string OAuthSecretPrefix = "oauth2:";
    private static readonly byte[] SessionEntropy = "AegisComputerUse::DPAPI::GoogleOAuth::2026::v1"u8.ToArray();

    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string UserInfoEndpoint = "https://www.googleapis.com/oauth2/v2/userinfo";
    private const string DefaultScopes =
        "openid email profile https://www.googleapis.com/auth/generative-language.retriever https://www.googleapis.com/auth/cloud-platform";

    private readonly string _sessionFilePath;
    private readonly HttpMessageHandler? _customHandler;

    public GoogleOAuthService(string? customVaultDirectory = null, HttpMessageHandler? customHandler = null)
    {
        string dir = string.IsNullOrWhiteSpace(customVaultDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisComputerUse", "Vault")
            : Path.GetFullPath(customVaultDirectory);
        _sessionFilePath = Path.Combine(dir, "google_oauth.dpapi");
        _customHandler = customHandler;
    }

    public static string GeneratePkceVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Base64UrlEncode(bytes);
    }

    public static string ComputePkceChallenge(string verifier)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    public static string BuildAuthorizationUrl(string clientId, string redirectUri, string codeChallenge, string state)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        var sb = new StringBuilder(AuthEndpoint);
        sb.Append("?client_id=").Append(Uri.EscapeDataString(clientId.Trim()));
        sb.Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri));
        sb.Append("&response_type=code");
        sb.Append("&scope=").Append(Uri.EscapeDataString(DefaultScopes));
        sb.Append("&code_challenge=").Append(Uri.EscapeDataString(codeChallenge));
        sb.Append("&code_challenge_method=S256");
        sb.Append("&state=").Append(Uri.EscapeDataString(state));
        sb.Append("&access_type=offline");
        sb.Append("&prompt=consent");
        return sb.ToString();
    }

    /// <summary>
    /// Runs interactive Google OAuth 2.0 PKCE login via the user's system browser and a loopback HttpListener.
    /// </summary>
    public async Task<GoogleOAuthSession> SignInInteractiveAsync(
        string clientId,
        string? clientSecret,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new InvalidOperationException(
                "Укажите Google OAuth Client ID (тип: Desktop App из Google Cloud Console) или используйте вход через gcloud CLI.");
        }

        int port = FindFreeLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/callback/";
        string verifier = GeneratePkceVerifier();
        string challenge = ComputePkceChallenge(verifier);
        string expectedState = Base64UrlEncode(RandomNumberGenerator.GetBytes(16));

        string authUrl = BuildAuthorizationUrl(clientId, redirectUri, challenge, expectedState);

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

        HttpListenerContext context;
        try
        {
            var getContextTask = listener.GetContextAsync();
            using var reg = timeoutCts.Token.Register(() => { try { listener.Stop(); } catch { } });
            context = await getContextTask.ConfigureAwait(false);
        }
        catch (Exception) when (timeoutCts.IsCancellationRequested)
        {
            throw new OperationCanceledException("Время ожидания входа через Google истекло или вход был отменён.");
        }

        string? error = context.Request.QueryString["error"];
        string? returnedState = context.Request.QueryString["state"];
        string? code = context.Request.QueryString["code"];

        if (!string.IsNullOrEmpty(error))
        {
            await WriteBrowserHtmlAsync(context.Response, false, $"Google вернул ошибку: {WebUtility.HtmlEncode(error)}").ConfigureAwait(false);
            throw new InvalidOperationException($"Авторизация Google отклонена: {error}");
        }

        if (!string.Equals(returnedState, expectedState, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(code))
        {
            await WriteBrowserHtmlAsync(context.Response, false, "Некорректный state или отсутствует код авторизации.").ConfigureAwait(false);
            throw new InvalidOperationException("Не удалось проверить ответ авторизации Google (state mismatch).");
        }

        await WriteBrowserHtmlAsync(context.Response, true, "Вход через Google выполнен! Вы можете закрыть эту вкладку и вернуться в Aegis Computer Use.").ConfigureAwait(false);

        return await ExchangeCodeForSessionAsync(clientId.Trim(), clientSecret?.Trim(), code, verifier, redirectUri, ct).ConfigureAwait(false);
    }

    public async Task<GoogleOAuthSession> ExchangeCodeForSessionAsync(
        string clientId,
        string? clientSecret,
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = redirectUri
        };
        if (!string.IsNullOrWhiteSpace(clientSecret))
        {
            form["client_secret"] = clientSecret;
        }

        using var http = CreateHttpClient();
        using var resp = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Google OAuth HTTP {(int)resp.StatusCode}: {LogRedactor.Redact(body)}");
        }

        using var doc = JsonDocument.Parse(body);
        string accessToken = doc.RootElement.TryGetProperty("access_token", out var atEl) ? atEl.GetString() ?? string.Empty : string.Empty;
        string? refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : null;
        int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exEl) && exEl.TryGetInt32(out int sec) ? sec : 3600;

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("Google OAuth не вернул access_token.");

        var (email, name) = await FetchUserInfoAsync(http, accessToken, ct).ConfigureAwait(false);
        var session = new GoogleOAuthSession(
            email,
            name,
            accessToken,
            refreshToken,
            DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            clientId,
            clientSecret,
            IsFromGcloud: false);

        SaveSession(session);
        return session;
    }

    public async Task<GoogleOAuthSession> RefreshSessionAsync(GoogleOAuthSession existing, CancellationToken ct = default)
    {
        if (existing.IsFromGcloud)
        {
            return await SignInWithGcloudAsync(interactiveLoginIfNeeded: false, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(existing.RefreshToken) || string.IsNullOrWhiteSpace(existing.ClientId))
        {
            throw new InvalidOperationException("Refresh token отсутствует — выполните вход через Google заново.");
        }

        var form = new Dictionary<string, string>
        {
            ["client_id"] = existing.ClientId,
            ["refresh_token"] = existing.RefreshToken,
            ["grant_type"] = "refresh_token"
        };
        if (!string.IsNullOrWhiteSpace(existing.ClientSecret))
        {
            form["client_secret"] = existing.ClientSecret;
        }

        using var http = CreateHttpClient();
        using var resp = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Не удалось обновить токен Google (HTTP {(int)resp.StatusCode}): {LogRedactor.Redact(body)}");
        }

        using var doc = JsonDocument.Parse(body);
        string accessToken = doc.RootElement.TryGetProperty("access_token", out var atEl) ? atEl.GetString() ?? string.Empty : string.Empty;
        int expiresIn = doc.RootElement.TryGetProperty("expires_in", out var exEl) && exEl.TryGetInt32(out int sec) ? sec : 3600;

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("Google OAuth refresh не вернул access_token.");

        var updated = existing with
        {
            AccessToken = accessToken,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expiresIn)
        };
        SaveSession(updated);
        return updated;
    }

    public static string? FindGcloudExecutable()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Google", "Cloud SDK", "google-cloud-sdk", "bin", "gcloud.cmd"),
            @"C:\Program Files (x86)\Google\Cloud SDK\google-cloud-sdk\bin\gcloud.cmd",
            @"C:\Program Files\Google\Cloud SDK\google-cloud-sdk\bin\gcloud.cmd"
        ];

        foreach (string path in candidates)
        {
            if (File.Exists(path)) return path;
        }

        string[] pathVars =
        [
            Environment.GetEnvironmentVariable("PATH") ?? string.Empty,
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty,
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? string.Empty
        ];

        foreach (string pathEnv in pathVars)
        {
            if (string.IsNullOrWhiteSpace(pathEnv)) continue;
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string cmd = Path.Combine(dir.Trim(), "gcloud.cmd");
                    if (File.Exists(cmd)) return cmd;
                    string exe = Path.Combine(dir.Trim(), "gcloud.exe");
                    if (File.Exists(exe)) return exe;
                }
                catch { }
            }
        }

        return null;
    }

    public static bool IsGcloudInstalled() => FindGcloudExecutable() is not null;

    /// <summary>
    /// Obtains an OAuth Bearer token via locally installed Google Cloud CLI (gcloud auth).
    /// If no active session exists and <paramref name="interactiveLoginIfNeeded"/> is true,
    /// automatically opens Google Sign-In in the system browser via <c>gcloud auth application-default login</c>.
    /// </summary>
    public async Task<GoogleOAuthSession> SignInWithGcloudAsync(bool interactiveLoginIfNeeded = true, CancellationToken ct = default)
    {
        string? gcloudExe = FindGcloudExecutable();
        if (gcloudExe is null)
        {
            throw new InvalidOperationException(
                "Google Cloud CLI (gcloud) не установлен на этом ПК. Нажмите «⬇ Установить gcloud CLI» или установите через winget: winget install Google.CloudSDK");
        }

        // Prioritize Application Default Credentials token (which supports Gemini generative-language scope!)
        string token = await RunGcloudAsync(gcloudExe, "auth application-default print-access-token", interactive: false, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(token) && interactiveLoginIfNeeded)
        {
            // Launch official Google browser sign-in via gcloud ADC login with explicit Gemini API scope!
            await RunGcloudAsync(
                gcloudExe,
                "auth application-default login --scopes=openid,https://www.googleapis.com/auth/userinfo.email,https://www.googleapis.com/auth/userinfo.profile,https://www.googleapis.com/auth/cloud-platform,https://www.googleapis.com/auth/generative-language.retriever",
                interactive: true,
                ct).ConfigureAwait(false);

            token = await RunGcloudAsync(gcloudExe, "auth application-default print-access-token", interactive: false, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            token = await RunGcloudAsync(gcloudExe, "auth print-access-token", interactive: false, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                "Вход через gcloud не завершён или отменён. Попробуйте ещё раз и завершите авторизацию в открывшемся окне браузера.");
        }

        string email = "Google Account (gcloud)";
        string name = "Google User";
        try
        {
            using var http = CreateHttpClient();
            (email, name) = await FetchUserInfoAsync(http, token, ct).ConfigureAwait(false);
        }
        catch
        {
            // Keep default label if userinfo scope isn't present
        }

        var session = new GoogleOAuthSession(
            email,
            name,
            token.Trim(),
            RefreshToken: null,
            ExpiresAtUtc: DateTimeOffset.UtcNow.AddMinutes(50),
            ClientId: null,
            ClientSecret: null,
            IsFromGcloud: true);

        SaveSession(session);
        return session;
    }

    public void SaveSession(GoogleOAuthSession session)
    {
        string? dir = Path.GetDirectoryName(_sessionFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(session);
        try
        {
            byte[] encrypted = ProtectedData.Protect(plain, SessionEntropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_sessionFilePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public GoogleOAuthSession? LoadSession()
    {
        try
        {
            if (!File.Exists(_sessionFilePath)) return null;
            byte[] encrypted = File.ReadAllBytes(_sessionFilePath);
            byte[] plain = ProtectedData.Unprotect(encrypted, SessionEntropy, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<GoogleOAuthSession>(plain);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch
        {
            return null;
        }
    }

    public void ClearSession()
    {
        try
        {
            if (File.Exists(_sessionFilePath))
                File.Delete(_sessionFilePath);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private HttpClient CreateHttpClient()
    {
        if (_customHandler is not null)
        {
            return new HttpClient(_customHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        }

        var handler = GeminiApiClient.CreateSocketsHttpHandler(ValidateGoogleOAuthCertificate);
        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
    }

    private static bool ValidateGoogleOAuthCertificate(
        object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        if (sslPolicyErrors != SslPolicyErrors.None || certificate is null)
            return false;

        using var cert2 = new X509Certificate2(certificate);
        string? host = (sender as SslStream)?.TargetHostName;
        if (!string.IsNullOrWhiteSpace(host))
        {
            return cert2.MatchesHostname(host, allowWildcards: true, allowCommonName: false);
        }
        return true;
    }

    private static async Task<(string Email, string Name)> FetchUserInfoAsync(HttpClient http, string accessToken, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return ("Google Account", "Google User");

        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        string email = doc.RootElement.TryGetProperty("email", out var em) ? em.GetString() ?? "Google Account" : "Google Account";
        string name = doc.RootElement.TryGetProperty("name", out var nm) ? nm.GetString() ?? email : email;
        return (email, name);
    }

    private static async Task<string> RunGcloudAsync(string gcloudExe, string arguments, bool interactive, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{gcloudExe}\" {arguments}\"",
                UseShellExecute = false,
                RedirectStandardOutput = !interactive,
                RedirectStandardError = !interactive,
                CreateNoWindow = !interactive
            };

            // Pass configured VPN/Gateway proxy to gcloud so browser auth & token exchange work behind Happ/Clash/Bridge
            Uri? proxyUri = GeminiApiClient.ParseProxyUri(GeminiApiClient.GlobalProxyUrl);
            if (proxyUri is not null)
            {
                string proxyStr = proxyUri.ToString();
                psi.Environment["HTTPS_PROXY"] = proxyStr;
                psi.Environment["HTTP_PROXY"] = proxyStr;
                psi.Environment["https_proxy"] = proxyStr;
                psi.Environment["http_proxy"] = proxyStr;
                psi.Environment["CLOUDSDK_PROXY_TYPE"] = proxyUri.Scheme.StartsWith("socks", StringComparison.OrdinalIgnoreCase) ? "socks5" : "http";
                psi.Environment["CLOUDSDK_PROXY_ADDRESS"] = proxyUri.Host;
                psi.Environment["CLOUDSDK_PROXY_PORT"] = proxyUri.Port.ToString();
            }

            using var proc = Process.Start(psi);
            if (proc is null) return string.Empty;

            if (interactive)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                return string.Empty;
            }

            string output = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            return proc.ExitCode == 0 ? output.Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static int FindFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task WriteBrowserHtmlAsync(HttpListenerResponse response, bool success, string message)
    {
        string color = success ? "#10B981" : "#EF4444";
        string title = success ? "✓ Вход выполнен" : "⛔ Ошибка авторизации";
        string html = $$"""
            <!DOCTYPE html>
            <html lang="ru">
            <head><meta charset="utf-8"><title>Aegis Computer Use — Google OAuth</title></head>
            <body style="margin:0;background:#0D0F14;color:#ECEEF2;font-family:'Segoe UI',sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;">
              <div style="background:#14171F;border:1px solid #262C38;border-radius:16px;padding:32px 36px;max-width:440px;text-align:center;">
                <h2 style="margin:0 0 12px;color:{{color}};">{{title}}</h2>
                <p style="margin:0;color:#94A3B8;font-size:14px;line-height:1.5;">{{message}}</p>
              </div>
            </body>
            </html>
            """;
        byte[] buf = Encoding.UTF8.GetBytes(html);
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = buf.Length;
        await response.OutputStream.WriteAsync(buf).ConfigureAwait(false);
        response.OutputStream.Close();
    }
}
