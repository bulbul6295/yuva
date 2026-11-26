using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Yuva;

internal sealed record FirebaseConfig(string ProjectId, string ApiKey, string DatabaseUrl, string? AuthEmulator)
{
    public static FirebaseConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize<FirebaseConfig>(json, Firebase.JsonOptions)
            ?? throw new InvalidDataException("Firebase yapılandırması boş.");
        if (string.IsNullOrWhiteSpace(config.ApiKey) || string.IsNullOrWhiteSpace(config.ProjectId) ||
            !Uri.TryCreate(config.DatabaseUrl, UriKind.Absolute, out var db) ||
            !string.IsNullOrEmpty(db.UserInfo) || db.AbsolutePath != "/" ||
            (config.AuthEmulator is null
                ? db.Scheme != "https" || !(db.Host.EndsWith(".firebaseio.com", StringComparison.Ordinal) ||
                                           db.Host.EndsWith(".firebasedatabase.app", StringComparison.Ordinal))
                : db.Scheme != "http" || !db.IsLoopback || !config.ProjectId.StartsWith("demo-", StringComparison.Ordinal) ||
                  db.Query != $"?ns={config.ProjectId}-default-rtdb" ||
                  !Uri.TryCreate(config.AuthEmulator, UriKind.Absolute, out var auth) ||
                  !auth.IsLoopback || auth.Scheme != "http" || !string.IsNullOrEmpty(auth.UserInfo)))
            throw new InvalidDataException("Firebase adresini ve API anahtarını kontrol edin.");
        return config;
    }
}

internal sealed class Firebase : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    public static readonly object Timestamp = new Dictionary<string, string> { [".sv"] = "timestamp" };
    private readonly HttpClient http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(8) })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private readonly FirebaseConfig config;
    private readonly LocalStore store;
    private readonly SemaphoreSlim authGate = new(1, 1);
    private string? token;
    private DateTimeOffset expires;

    public Firebase(FirebaseConfig config, LocalStore store)
    {
        this.config = config;
        this.store = store;
    }

    public async Task<string> EnsureDeviceAsync(CancellationToken ct)
    {
        await TokenAsync(ct);
        return store.State.DeviceId!;
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        await authGate.WaitAsync(ct);
        try
        {
            if (token is not null && DateTimeOffset.UtcNow.AddMinutes(2) < expires)
                return token;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var apiKey = Uri.EscapeDataString(config.ApiKey);
            var refresh = store.State.RefreshToken;
            HttpResponseMessage response;
            if (refresh is null)
            {
                var origin = config.AuthEmulator is null ? "https://identitytoolkit.googleapis.com" :
                    $"{config.AuthEmulator.TrimEnd('/')}/identitytoolkit.googleapis.com";
                response = await http.PostAsJsonAsync($"{origin}/v1/accounts:signUp?key={apiKey}",
                    new { returnSecureToken = true }, timeout.Token);
            }
            else
            {
                var origin = config.AuthEmulator is null ? "https://securetoken.googleapis.com" :
                    $"{config.AuthEmulator.TrimEnd('/')}/securetoken.googleapis.com";
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refresh
                });
                response = await http.PostAsync($"{origin}/v1/token?key={apiKey}", form, timeout.Token);
            }

            using (response)
            {
                var result = await ReadAsync(response, timeout.Token);
                var id = result.GetProperty(refresh is null ? "localId" : "user_id").GetString()!;
                if (store.State.DeviceId is { } known && known != id)
                    throw new InvalidDataException("Firebase cihaz kimliği değişti.");

                store.State.DeviceId = id;
                var issuedRefresh = result.GetProperty(refresh is null ? "refreshToken" : "refresh_token").GetString();
                if (refresh != issuedRefresh)
                {
                    store.State.RefreshToken = issuedRefresh;
                    store.Save();
                }
                token = result.GetProperty(refresh is null ? "idToken" : "id_token").GetString()!;
                expires = DateTimeOffset.UtcNow.AddSeconds(int.Parse(
                    result.GetProperty(refresh is null ? "expiresIn" : "expires_in").GetString()!));
                return token;
            }
        }
        finally
        {
            authGate.Release();
        }
    }

    public Task<JsonElement> GetAsync(string path, CancellationToken ct, string query = "") =>
        SendAsync(HttpMethod.Get, path, null, ct, query);

    public Task<JsonElement> PutAsync(string path, object value, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, path, value, ct);

    public Task<JsonElement> PatchAsync(Dictionary<string, object?> paths, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, "", paths, ct);

    public Task<JsonElement> DeleteAsync(string path, CancellationToken ct) =>
        SendAsync(HttpMethod.Delete, path, null, ct);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? value, CancellationToken ct, string query = "")
    {
        var auth = await TokenAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(method, Endpoint(path, auth, query));
        if (value is not null)
            request.Content = JsonContent.Create(value, options: JsonOptions);
        using var response = await http.SendAsync(request, timeout.Token);
        return await ReadAsync(response, timeout.Token);
    }

    public async IAsyncEnumerable<FirebaseChange> WatchAsync(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        var auth = await TokenAsync(ct);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(expires - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(2)
            ? expires - DateTimeOffset.UtcNow - TimeSpan.FromMinutes(1)
            : TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint(path, auth, ""));
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, lifetime.Token);
        if (!response.IsSuccessStatusCode)
            await ReadAsync(response, lifetime.Token);
        using var stream = await response.Content.ReadAsStreamAsync(lifetime.Token);
        using var reader = new StreamReader(stream);
        string? kind = null;
        string? data = null;
        while (await reader.ReadLineAsync(lifetime.Token) is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
                kind = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
                data = line[6..];
            else if (line.Length == 0)
            {
                if (kind is "auth_revoked")
                {
                    expires = DateTimeOffset.MinValue;
                    yield break;
                }
                if (kind is "cancel")
                    throw new InvalidOperationException("Cihazın Firebase bağlantı izni sona erdi.");
                if (kind is "put" or "patch" && data is not null)
                {
                    using var doc = JsonDocument.Parse(data);
                    yield return new FirebaseChange(kind, doc.RootElement.GetProperty("path").GetString()!,
                        doc.RootElement.GetProperty("data").Clone());
                }
                kind = data = null;
            }
        }
    }

    private Uri Endpoint(string path, string auth, string options)
    {
        var builder = new UriBuilder(config.DatabaseUrl);
        var original = builder.Query.TrimStart('?');
        builder.Path = $"/{path}.json";
        builder.Query = string.Join("&", new[] { original, $"auth={Uri.EscapeDataString(auth)}", options }
            .Where(value => value.Length != 0));
        return builder.Uri;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new FirebaseError(response.StatusCode);

        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.Clone();
    }

    public void Dispose() => http.Dispose();
}

internal sealed class FirebaseError(HttpStatusCode status) : Exception($"Firebase isteği sonuçlanmadı (HTTP {(int)status}).")
{
    public HttpStatusCode Status => status;
}

internal sealed record FirebaseChange(string Kind, string Path, JsonElement Data);
