using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace OwlAI.Services;

public sealed record CloudAccountInfo(
    string Token,
    string Email,
    string Name,
    string Role,
    string PlanId,
    string PlanName,
    string Status,
    string PeriodEnd,
    int AudioSecondsUsed,
    int AudioMinutesLimit,
    int AiRequestsUsed,
    int AiRequestsLimit,
    int ScreenScansUsed,
    int ScreenScansLimit);

public sealed class CloudAuthService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(25)
    };

    public Task<CloudAccountInfo> LoginAsync(string serverUrl, string email, string password, CancellationToken ct = default)
        => PostAuthAsync(serverUrl, "/api/auth/login", new { email, password }, ct);

    public Task<CloudAccountInfo> RegisterAsync(string serverUrl, string email, string name, string password, CancellationToken ct = default)
        => PostAuthAsync(serverUrl, "/api/auth/register", new { email, name, password }, ct);

    public async Task<CloudAccountInfo> GetAccountAsync(string serverUrl, string token, CancellationToken ct = default)
    {
        string url = $"{serverUrl.TrimEnd('/')}/api/auth/me";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(ExtractError(body, (int)resp.StatusCode));

        return ParseAccount(body, token);
    }

    public async Task<CloudAccountInfo> RedeemLicenseAsync(string serverUrl, string token, string licenseKey, CancellationToken ct = default)
    {
        string url = $"{serverUrl.TrimEnd('/')}/api/subscriptions/redeem";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { licenseKey }), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(ExtractError(body, (int)resp.StatusCode));

        return ParseAccount(body, token);
    }

    private static async Task<CloudAccountInfo> PostAuthAsync(string serverUrl, string path, object payload, CancellationToken ct)
    {
        string url = $"{serverUrl.TrimEnd('/')}{path}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(ExtractError(body, (int)resp.StatusCode));

        return ParseAccount(body, fallbackToken: string.Empty);
    }

    internal static CloudAccountInfo ParseAccount(string json, string fallbackToken)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string token = root.TryGetProperty("token", out var tokEl) ? tokEl.GetString() ?? fallbackToken : fallbackToken;
        var user = root.GetProperty("user");
        var sub = root.GetProperty("subscription");
        var usage = root.GetProperty("usage");

        return new CloudAccountInfo(
            Token: token,
            Email: user.GetProperty("email").GetString() ?? string.Empty,
            Name: user.GetProperty("name").GetString() ?? string.Empty,
            Role: user.GetProperty("role").GetString() ?? "user",
            PlanId: sub.GetProperty("plan_id").GetString() ?? "free",
            PlanName: sub.GetProperty("plan_name").GetString() ?? "Free Trial",
            Status: sub.GetProperty("status").GetString() ?? "inactive",
            PeriodEnd: sub.GetProperty("current_period_end").GetString() ?? string.Empty,
            AudioSecondsUsed: usage.GetProperty("audio_seconds").GetInt32(),
            AudioMinutesLimit: sub.GetProperty("audio_minutes_limit").GetInt32(),
            AiRequestsUsed: usage.GetProperty("ai_requests").GetInt32(),
            AiRequestsLimit: sub.GetProperty("ai_requests_limit").GetInt32(),
            ScreenScansUsed: usage.GetProperty("screen_scans").GetInt32(),
            ScreenScansLimit: sub.GetProperty("screen_scans_limit").GetInt32());
    }

    private static string ExtractError(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString() ?? $"HTTP {statusCode}";
        }
        catch
        {
        }
        return $"HTTP {statusCode}: {body}";
    }
}

