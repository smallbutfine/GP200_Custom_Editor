using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Gp200.Replica;

/// <summary>TONE3000 catalog integration (OAuth 2.0 + PKCE, Select flow).
/// Uses only the developer publishable key (client_id); per-user access tokens are
/// obtained by the user signing in to their own TONE3000 account in the browser and
/// are stored DPAPI-encrypted in preferences. The server secret key is never used here.</summary>
internal sealed record Tone3000Tone(int Id, string Title, string? Description, string Gear, string Format, string License, IReadOnlyList<string> Images, string Creator);
internal sealed record Tone3000Model(int Id, string Name, string Size, string? Architecture, string ModelUrl, int ToneId);
internal sealed record Tone3000Callback(string? Code, string? State, int? ToneId, string? Error, bool Canceled);

internal static class Tone3000Service
{
    // Developer publishable key (client_id) — safe to ship in client code per TONE3000 docs.
    internal const string ClientId = "t3k_pub_zUduBB01DUS8fPZ4AjtKnenIqF82VhM5";
    internal const string RedirectUri = "http://127.0.0.1:8765/callback";
    const int CallbackPort = 8765;
    const string ApiBase = "https://www.tone3000.com/api/v1";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    internal static string LibraryFolder => Path.Combine(AppPaths.Root, "Tone3000");

    internal static (string Verifier, string Challenge) GeneratePkce()
    {
        string verifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return (verifier, Base64UrlEncode(hash));
    }

    static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static string BuildAuthorizeUrl(string challenge, string state, string gears, string format)
    {
        string locale = UiText.Language switch { "es" => "es", "pt" => "pt", "de" => "de", "fr" => "fr", "zh" => "zh-CN", "ru" => "ru", _ => "en" };
        var p = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["prompt"] = "select_tone",
            ["gears"] = gears,
            ["format"] = format,
            ["architecture"] = "2",
            ["menubar"] = "true",
            ["preview"] = "true",
            ["locale"] = locale,
        };
        return ApiBase + "/oauth/authorize?" + string.Join("&", p.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    internal static async Task<Tone3000Callback> WaitForCallbackAsync(string expectedState, TimeSpan timeout, CancellationToken cancellation = default)
    {
        var listener = new TcpListener(IPAddress.Loopback, CallbackPort);
        try { listener.Start(); }
        catch (SocketException e) { throw new IOException($"Tone3000 callback port {CallbackPort} is unavailable ({e.Message}). Close other apps using it and try again."); }
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeoutCts.CancelAfter(timeout);
            using var client = await listener.AcceptTcpClientAsync(timeoutCts.Token);
            using var stream = client.GetStream();
            string requestLine = await ReadLineAsync(stream, timeoutCts.Token);
            // Drain headers (bounded) so the browser does not hang on unread data.
            for (int i = 0; i < 64; i++)
            {
                string line = await ReadLineAsync(stream, timeoutCts.Token);
                if (line.Length == 0) break;
            }
            var query = ParseQuery(requestLine);
            string page = UiText.Language == "es"
                ? "<html><body style='font-family:sans-serif;background:#0b0f17;color:#e6edf3;padding:2rem'><h2>TONE3000</h2><p>Autorización recibida. Ya puedes cerrar esta pestaña y volver al editor.</p></body></html>"
                : "<html><body style='font-family:sans-serif;background:#0b0f17;color:#e6edf3;padding:2rem'><h2>TONE3000</h2><p>Authorization received. You can close this tab and return to the editor.</p></body></html>";
            byte[] body = Encoding.UTF8.GetBytes(page);
            string response = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeoutCts.Token);
            await stream.WriteAsync(body, timeoutCts.Token);
            string? state = query.GetValueOrDefault("state");
            if (!string.Equals(state, expectedState, StringComparison.Ordinal))
                throw new IOException("Tone3000 callback state mismatch. No tokens were exchanged.");
            int? toneId = int.TryParse(query.GetValueOrDefault("tone_id"), out int parsed) ? parsed : null;
            return new Tone3000Callback(
                query.GetValueOrDefault("code"),
                state,
                toneId,
                query.GetValueOrDefault("error"),
                query.GetValueOrDefault("canceled") == "true");
        }
        finally { listener.Stop(); }
    }

    static async Task<string> ReadLineAsync(NetworkStream stream, CancellationToken cancellation)
    {
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (bytes.Count < 8192)
        {
            int read = await stream.ReadAsync(buffer, cancellation);
            if (read == 0) break;
            if (buffer[0] == (byte)'\n') break;
            if (buffer[0] != (byte)'\r') bytes.Add(buffer[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    static Dictionary<string, string> ParseQuery(string requestLine)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int q = requestLine.IndexOf('?');
        if (q < 0) return result;
        string query = requestLine[(q + 1)..].Split(' ')[0];
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0) result[Uri.UnescapeDataString(pair)] = "";
            else result[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
        }
        return result;
    }

    internal static async Task ExchangeCodeAsync(string code, string verifier)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = RedirectUri,
            ["client_id"] = ClientId,
        };
        using var response = await Http.PostAsync(ApiBase + "/oauth/token", new FormUrlEncodedContent(form));
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new IOException($"Tone3000 token exchange failed (HTTP {(int)response.StatusCode}): {body}");
        StoreTokens(body);
    }

    static void StoreTokens(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string access = root.GetProperty("access_token").GetString() ?? "";
        string refresh = root.TryGetProperty("refresh_token", out var r) ? r.GetString() ?? "" : "";
        long expiresIn = root.TryGetProperty("expires_in", out var e) ? e.GetInt64() : 3600;
        var prefs = AppPreferences.Load();
        (prefs with
        {
            Tone3000AccessToken = AppPreferences.EncryptSecret(access),
            Tone3000RefreshToken = AppPreferences.EncryptSecret(refresh),
            Tone3000TokenExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn,
        }).Save();
    }

    internal static async Task<string> GetAccessTokenAsync()
    {
        var prefs = AppPreferences.Load();
        string access = AppPreferences.DecryptSecret(prefs.Tone3000AccessToken);
        if (access.Length > 0 && prefs.Tone3000TokenExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 60)
            return access;
        string refresh = AppPreferences.DecryptSecret(prefs.Tone3000RefreshToken);
        if (refresh.Length == 0) throw new InvalidOperationException("Tone3000 sign-in required.");
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refresh,
            ["client_id"] = ClientId,
        };
        using var response = await Http.PostAsync(ApiBase + "/oauth/token", new FormUrlEncodedContent(form));
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            (AppPreferences.Load() with { Tone3000AccessToken = "", Tone3000RefreshToken = "", Tone3000TokenExpiresAt = 0 }).Save();
            throw new InvalidOperationException("Tone3000 sign-in expired. Please sign in again.");
        }
        StoreTokens(body);
        return AppPreferences.DecryptSecret(AppPreferences.Load().Tone3000AccessToken);
    }

    static HttpRequestMessage Authed(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.UserAgent.ParseAdd("GP200Replica/1.0");
        return request;
    }

    internal static async Task<Tone3000Tone> GetToneAsync(string token, int toneId)
    {
        using var response = await Http.SendAsync(Authed($"{ApiBase}/tones/{toneId}?architecture=2", token));
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new IOException($"Tone3000 tone fetch failed (HTTP {(int)response.StatusCode}): {body}");
        using var doc = JsonDocument.Parse(body);
        var t = doc.RootElement;
        string Str(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var images = new List<string>();
        if (t.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
            foreach (var img in imgs.EnumerateArray()) if (img.ValueKind == JsonValueKind.String) images.Add(img.GetString() ?? "");
        string creator = t.TryGetProperty("user", out var user) && user.TryGetProperty("username", out var un) ? un.GetString() ?? "" : "";
        return new Tone3000Tone(t.GetProperty("id").GetInt32(), Str("title"), Str("description"), Str("gear"), Str("format"), Str("license"), images, creator);
    }

    internal static async Task<IReadOnlyList<Tone3000Model>> ListModelsAsync(string token, int toneId)
    {
        var models = await ListModelsOnceAsync(token, $"{ApiBase}/models?tone_id={toneId}&architecture=2&page=1&page_size=100");
        if (models.Count == 0)
            models = await ListModelsOnceAsync(token, $"{ApiBase}/models?tone_id={toneId}&page=1&page_size=100");
        return models;
    }

    static async Task<IReadOnlyList<Tone3000Model>> ListModelsOnceAsync(string token, string url)
    {
        using var response = await Http.SendAsync(Authed(url, token));
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new IOException($"Tone3000 model list failed (HTTP {(int)response.StatusCode}): {body}");
        using var doc = JsonDocument.Parse(body);
        var result = new List<Tone3000Model>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in data.EnumerateArray())
            {
                string Str(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                result.Add(new Tone3000Model(
                    m.GetProperty("id").GetInt32(),
                    Str("name"),
                    Str("size"),
                    m.TryGetProperty("architecture_version", out var av) && av.ValueKind == JsonValueKind.String ? av.GetString() : null,
                    Str("model_url"),
                    m.TryGetProperty("tone_id", out var tid) ? tid.GetInt32() : 0));
            }
        }
        return result;
    }

    internal static async Task DownloadModelAsync(string token, Tone3000Model model, string destPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        using var response = await Http.SendAsync(Authed(model.ModelUrl, token), HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) throw new IOException($"Tone3000 model download failed (HTTP {(int)response.StatusCode}).");
        await using var file = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
        await response.Content.CopyToAsync(file);
    }

    internal static string SanitizeFileName(string name)
    {
        string clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '-' or '.' ? c : '_').ToArray()).Trim();
        return clean.Length == 0 ? "tone3000-model" : clean;
    }
}
