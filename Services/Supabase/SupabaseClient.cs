using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raconteur.Services.Supabase;

/// <summary>
/// Lightweight REST, Auth (anonymous sign-in), RPC, and Edge Function client over HttpClient.
/// Persists the anonymous session in localStorage and auto-refreshes or re-authenticates on 401.
/// </summary>
public sealed class SupabaseClient(HttpClient http, SupabaseOptions options, IDomInterop dom) : IDisposable
{
    private const string SessionStorageKey = "raconteur.supabase.session.v1";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _authLock = new(1, 1);
    private StoredSession? _session;

    private string BaseUrl => options.Url.TrimEnd('/');

    public string? UserId => _session?.UserId;

    public async Task<string> EnsureSessionAsync()
    {
        if (_session is not null && !IsExpiringSoon(_session))
            return _session.AccessToken;

        await _authLock.WaitAsync();
        try
        {
            if (_session is null)
            {
                var raw = await dom.GetStorageAsync(SessionStorageKey);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    try { _session = JsonSerializer.Deserialize<StoredSession>(raw, JsonOpts); }
                    catch { _session = null; }
                }
            }

            if (_session is not null && !IsExpiringSoon(_session))
                return _session.AccessToken;

            if (_session is not null && !string.IsNullOrWhiteSpace(_session.RefreshToken))
            {
                var refreshed = await RefreshAsync(_session.RefreshToken);
                if (refreshed is not null)
                {
                    await SaveSessionAsync(refreshed);
                    return refreshed.AccessToken;
                }
            }

            var created = await SignInAnonymouslyAsync();
            await SaveSessionAsync(created);
            return created.AccessToken;
        }
        finally
        {
            _authLock.Release();
        }
    }

    private static bool IsExpiringSoon(StoredSession s) =>
        DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= s.ExpiresAt - 60;

    private async Task SaveSessionAsync(StoredSession session)
    {
        _session = session;
        await dom.SetStorageAsync(SessionStorageKey, JsonSerializer.Serialize(session, JsonOpts));
    }

    private async Task ClearSessionAsync()
    {
        _session = null;
        await dom.RemoveStorageAsync(SessionStorageKey);
    }

    private async Task<StoredSession> SignInAnonymouslyAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/auth/v1/signup");
        req.Headers.Add("apikey", options.AnonKey);
        req.Content = JsonContent.Create(new { }, options: JsonOpts);

        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            var err = await ReadErrorAsync(res);
            throw new InvalidOperationException($"Supabase anonymous sign-in failed: {err}");
        }

        var auth = await res.Content.ReadFromJsonAsync<AuthTokenResponse>(JsonOpts)
            ?? throw new InvalidOperationException("Invalid auth response from Supabase.");
        return ToStoredSession(auth);
    }

    private async Task<StoredSession?> RefreshAsync(string refreshToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/auth/v1/token?grant_type=refresh_token");
        req.Headers.Add("apikey", options.AnonKey);
        req.Content = JsonContent.Create(new { refresh_token = refreshToken }, options: JsonOpts);

        using var res = await http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return null;

        var auth = await res.Content.ReadFromJsonAsync<AuthTokenResponse>(JsonOpts);
        return auth is null ? null : ToStoredSession(auth);
    }

    private static StoredSession ToStoredSession(AuthTokenResponse auth) => new()
    {
        AccessToken = auth.AccessToken,
        RefreshToken = auth.RefreshToken,
        ExpiresAt = auth.ExpiresAt > 0
            ? auth.ExpiresAt
            : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Max(60, auth.ExpiresIn),
        UserId = auth.User?.Id ?? string.Empty
    };

    public async Task<T> RestGetAsync<T>(string relativePath)
    {
        using var res = await SendAuthorizedAsync(() =>
            new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/rest/v1/{relativePath}"));

        res.EnsureSuccessStatusCode();
        var data = await res.Content.ReadFromJsonAsync<T>(JsonOpts);
        return data!;
    }

    public async Task RestPostAsync<TBody>(string relativePath, TBody body, string? prefer = null)
    {
        using var res = await SendAuthorizedAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/rest/v1/{relativePath}")
            {
                Content = JsonContent.Create(body, options: JsonOpts)
            };
            if (!string.IsNullOrEmpty(prefer)) req.Headers.Add("Prefer", prefer);
            return req;
        });

        res.EnsureSuccessStatusCode();
    }

    public async Task RestDeleteAsync(string relativePath)
    {
        using var res = await SendAuthorizedAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"{BaseUrl}/rest/v1/{relativePath}"));

        res.EnsureSuccessStatusCode();
    }

    public async Task RpcAsync<TBody>(string functionName, TBody body)
    {
        using var res = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/rest/v1/rpc/{functionName}")
        {
            Content = JsonContent.Create(body, options: JsonOpts)
        });

        res.EnsureSuccessStatusCode();
    }

    public async Task<TRes> InvokeFunctionAsync<TReq, TRes>(string functionName, TReq payload)
    {
        using var res = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/functions/v1/{functionName}")
        {
            Content = JsonContent.Create(payload, options: new JsonSerializerOptions(JsonSerializerDefaults.Web))
        });

        if (!res.IsSuccessStatusCode)
        {
            var msg = await ReadErrorAsync(res);
            throw new SupabaseFunctionException(msg, res.StatusCode);
        }

        var result = await res.Content.ReadFromJsonAsync<TRes>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return result ?? throw new SupabaseFunctionException("Empty response from server.", res.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> buildRequest)
    {
        var token = await EnsureSessionAsync();
        using var req = buildRequest();
        ApplyHeaders(req, token);

        var res = await http.SendAsync(req);
        if (res.StatusCode != HttpStatusCode.Unauthorized)
            return res;

        res.Dispose();
        await _authLock.WaitAsync();
        try
        {
            await ClearSessionAsync();
            var fresh = await SignInAnonymouslyAsync();
            await SaveSessionAsync(fresh);
            token = fresh.AccessToken;
        }
        finally
        {
            _authLock.Release();
        }

        using var retry = buildRequest();
        ApplyHeaders(retry, token);
        return await http.SendAsync(retry);
    }

    private void ApplyHeaders(HttpRequestMessage req, string accessToken)
    {
        req.Headers.Add("apikey", options.AnonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage res)
    {
        try
        {
            var text = await res.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(text)) return $"HTTP {(int)res.StatusCode}";
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return err.GetString() ?? $"HTTP {(int)res.StatusCode}";
            if (doc.RootElement.TryGetProperty("msg", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString() ?? $"HTTP {(int)res.StatusCode}";
            if (doc.RootElement.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                return message.GetString() ?? $"HTTP {(int)res.StatusCode}";
            return $"HTTP {(int)res.StatusCode}";
        }
        catch
        {
            return $"HTTP {(int)res.StatusCode}";
        }
    }

    public void Dispose() => _authLock.Dispose();

    private sealed class StoredSession
    {
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public long ExpiresAt { get; set; }
        public string UserId { get; set; } = string.Empty;
    }

    private sealed class AuthTokenResponse
    {
        public string AccessToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public long ExpiresIn { get; set; }
        public long ExpiresAt { get; set; }
        public AuthUser? User { get; set; }
    }

    private sealed class AuthUser
    {
        public string Id { get; set; } = string.Empty;
    }
}

public sealed class SupabaseFunctionException(string message, HttpStatusCode statusCode) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}
