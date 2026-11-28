using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Yuva;

internal sealed record DeviceCommand(string Type, string? Message, string? FileAction, string? EntryId);

internal sealed class DeviceLink(LocalStore store, Firebase cloud, CancellationToken lifetime,
    Func<bool>? filterActive = null, Func<string>? filterPhase = null, Func<int>? fileScopeVersion = null)
{
    private DeviceState Local => store.State;
    private string Device => $"devices/{Local.DeviceId}";
    private readonly SemaphoreSlim pairingGate = new(1, 1);
    private readonly SemaphoreSlim stateGate = new(1, 1);
    private readonly SemaphoreSlim resultGate = new(1, 1);
    private readonly SemaphoreSlim eventGate = new(1, 1);
    private readonly Dictionary<string, string> recentResults = [];
    private readonly Dictionary<string, (string Type, string Data, int? FileScopeVersion)> pendingResults = [];
    private QuizQuestion[] cachedQuestions = [];
    private int cachedGrade;

    public event Action<string>? ConnectionChanged;
    public event Action? LocalChanged;
    public event Func<Task>? SettingsChanged;
    public event Func<string, DeviceCommand, Task<string?>>? Command;
    public event Func<Task>? Revoked;

    public async Task ConnectAsync()
    {
        await RetryAsync(async () =>
        {
            await cloud.EnsureDeviceAsync(lifetime);
            var ownership = await cloud.GetAsync($"{Device}/ownership", lifetime);
            if (ownership.ValueKind != JsonValueKind.Object)
            {
                if (Local.PairingCode is null || !await RefreshPairingTimeAsync(lifetime))
                    await CreatePairingCodeAsync(lifetime);
                else
                    ConnectionChanged?.Invoke("Panelden eşleştirme bekleniyor");

                await foreach (var change in cloud.WatchAsync($"{Device}/ownership", lifetime))
                {
                    if (change.Data.ValueKind == JsonValueKind.Object && change.Data.TryGetProperty("parentId", out _))
                    {
                        ownership = change.Data;
                        break;
                    }
                }
            }
            if (ownership.ValueKind != JsonValueKind.Object)
                return;
            if (ownership.TryGetProperty("revokedAt", out _))
            {
                if (Revoked is not null)
                    await Revoked.Invoke();
                return;
            }

            Local.ParentId = ownership.GetProperty("parentId").GetString();
            Local.PairingCode = null;
            Local.PairingHash = null;
            Local.PairingCreatedAt = 0;
            store.Save();
            ConnectionChanged?.Invoke("Ebeveyn hesabına bağlı");
            LocalChanged?.Invoke();
            await ApplySettingsAsync(lifetime);
            await PublishStateAsync(lifetime);
            await LogAsync("started");
            await ClearResultsAsync(lifetime);
            await Task.WhenAll(RetryAsync(WatchSettingsAsync), RetryAsync(WatchCommandsAsync));
        });
    }

    public async Task CreatePairingCodeAsync(CancellationToken ct)
    {
        await pairingGate.WaitAsync(ct);
        try
        {
            if (Local.ParentId is not null)
                return;
            var id = await cloud.EnsureDeviceAsync(ct);
            var identity = await cloud.GetAsync($"{Device}/identity", ct);
            var (code, hash) = WindowsCore.NewPairingCode();
            var updates = new Dictionary<string, object?>
            {
                [$"{Device}/identity"] = new { Local.Name, pairingHash = hash },
                [$"pairing/{hash}"] = new { deviceId = id, createdAt = Firebase.Timestamp }
            };
            if (identity.ValueKind == JsonValueKind.Object && identity.TryGetProperty("pairingHash", out var old))
            {
                var previous = old.GetString()!;
                try
                {
                    if ((await cloud.GetAsync($"pairing/{previous}", ct)).ValueKind == JsonValueKind.Object)
                        updates[$"pairing/{previous}"] = null;
                }
                catch (FirebaseError ex) when (ex.Status == HttpStatusCode.Unauthorized) { }
            }
            await cloud.PatchAsync(updates, ct);
            Local.PairingCode = code;
            Local.PairingHash = hash;
            Local.PairingCreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            store.Save();
            LocalChanged?.Invoke();
            await RefreshPairingTimeAsync(ct);
            ConnectionChanged?.Invoke("Panelden eşleştirme bekleniyor");
        }
        finally
        {
            pairingGate.Release();
        }
    }

    private async Task<bool> RefreshPairingTimeAsync(CancellationToken ct)
    {
        try
        {
            var record = await cloud.GetAsync($"pairing/{Local.PairingHash}", ct);
            if (record.ValueKind != JsonValueKind.Object)
                return false;
            Local.PairingCreatedAt = record.GetProperty("createdAt").GetInt64();
            store.Save();
            LocalChanged?.Invoke();
            return Local.PairingCreatedAt + 900_000 > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
        catch (FirebaseError ex) when (ex.Status == HttpStatusCode.Unauthorized)
        {
            return false;
        }
    }

    private async Task RetryAsync(Func<Task> run)
    {
        var delay = 1;
        while (!lifetime.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await run();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is HttpRequestException or FirebaseError or IOException or
                OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonException)
            {
                ConnectionChanged?.Invoke("Bağlantı yeniden deneniyor");
            }

            if (lifetime.IsCancellationRequested)
                break;
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromMinutes(1))
                delay = 1;
            try { await Task.Delay(TimeSpan.FromSeconds(delay), lifetime); }
            catch (OperationCanceledException) { break; }
            delay = Math.Min(delay * 2, 30);
        }
    }

    private async Task WatchSettingsAsync()
    {
        var initialized = false;
        await foreach (var change in cloud.WatchAsync($"{Device}/settings", lifetime))
        {
            if (!initialized && change.Path == "/" && change.Kind == "put")
            {
                await UseSettingsAsync(change.Data);
                initialized = true;
            }
            else
                await ApplySettingsAsync(lifetime);
        }
    }

    private async Task<bool> ApplySettingsAsync(CancellationToken ct)
    {
        var data = await cloud.GetAsync($"{Device}/settings", ct);
        await UseSettingsAsync(data);
        return data.ValueKind == JsonValueKind.Object;
    }

    private async Task UseSettingsAsync(JsonElement data)
    {
        var settings = data.ValueKind == JsonValueKind.Object
            ? data.Deserialize<DeviceSettings>(Firebase.JsonOptions) ?? new() : new();
        ConnectionChanged?.Invoke("Ebeveyn hesabına bağlı");
        if (settings.SamePolicyAs(Local.Settings))
            return;
        Local.Settings = settings;
        store.Save();
        LocalChanged?.Invoke();
        if (SettingsChanged is not null)
            await SettingsChanged.Invoke();
    }

    private async Task WatchCommandsAsync()
    {
        await foreach (var change in cloud.WatchAsync($"{Device}/commands", lifetime))
        {
            ConnectionChanged?.Invoke("Ebeveyn hesabına bağlı");
            if (change.Data.ValueKind != JsonValueKind.Object)
                continue;
            if (change.Path == "/")
            {
                var commands = change.Data.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.Object &&
                    entry.Value.TryGetProperty("createdAt", out _)).OrderBy(entry => entry.Value.GetProperty("createdAt").GetInt64());
                foreach (var entry in commands)
                {
                    await HandleCommandAsync(entry.Name, entry.Value);
                    if (lifetime.IsCancellationRequested)
                        break;
                }
            }
            else if (change.Path.Count(ch => ch == '/') == 1 && change.Data.TryGetProperty("createdAt", out _))
                await HandleCommandAsync(change.Path[1..], change.Data);
        }
    }

    private async Task HandleCommandAsync(string id, JsonElement command)
    {
        var type = command.GetProperty("type").GetString()!;
        var created = command.GetProperty("createdAt").GetInt64();
        var expired = created < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 300_000;
        if (!expired && !Local.HandledCommands.Contains(id) && Command is not null)
        {
            if (type is not ("remove" or "stop"))
            {
                Local.HandledCommands = Local.HandledCommands.Append(id).TakeLast(64).ToArray();
                store.Save();
            }
            var fileVersion = type == "files" ? fileScopeVersion?.Invoke() : null;
            var result = await Command.Invoke(id, new DeviceCommand(type, ReadString("message"), ReadString("fileAction"), ReadString("entryId")));
            if (result is not null)
                pendingResults[id] = (type, result, fileVersion);
        }
        if (lifetime.IsCancellationRequested)
            return;

        if (!expired && pendingResults.TryGetValue(id, out var pending))
        {
            await resultGate.WaitAsync(lifetime);
            try
            {
                if (pending.Type == "files" && pending.FileScopeVersion != fileScopeVersion?.Invoke())
                    await DeleteCommandAsync(id, lifetime);
                else
                {
                    await cloud.PatchAsync(new Dictionary<string, object?>
                    {
                        [$"{Device}/results/{pending.Type}"] = new { requestId = id, createdAt = Firebase.Timestamp, pending.Data },
                        [$"{Device}/commands/{id}"] = null
                    }, lifetime);
                    recentResults[pending.Type] = id;
                    _ = ExpireResultAsync(pending.Type, id);
                }
            }
            catch (FirebaseError ex) when (ex.Status == HttpStatusCode.Unauthorized)
            {
                await DeleteCommandAsync(id, lifetime);
            }
            finally { resultGate.Release(); }
        }
        else
            await DeleteCommandAsync(id, lifetime);
        pendingResults.Remove(id);

        string? ReadString(string key) => command.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    }

    private async Task DeleteCommandAsync(string id, CancellationToken ct)
    {
        try { await cloud.DeleteAsync($"{Device}/commands/{id}", ct); }
        catch (FirebaseError ex) when (ex.Status == HttpStatusCode.Unauthorized) { }
    }

    private async Task ExpireResultAsync(string type, string id)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), lifetime);
            await resultGate.WaitAsync(lifetime);
            try
            {
                if (recentResults.GetValueOrDefault(type) == id)
                {
                    await DeleteResultAsync(type, lifetime);
                    recentResults.Remove(type);
                }
            }
            finally { resultGate.Release(); }
        }
        catch (Exception ex) when (ExpectedFailure(ex)) { }
    }

    public async Task ClearResultsAsync(CancellationToken ct)
    {
        await resultGate.WaitAsync(ct);
        try
        {
            await Task.WhenAll(new[] { "screenshot", "history", "files" }.Select(type => DeleteResultAsync(type, ct)));
            pendingResults.Clear();
            recentResults.Clear();
        }
        finally { resultGate.Release(); }
    }

    private async Task DeleteResultAsync(string type, CancellationToken ct)
    {
        try { await cloud.DeleteAsync($"{Device}/results/{type}", ct); }
        catch (FirebaseError ex) when (ex.Status == HttpStatusCode.Unauthorized) { }
    }

    public async Task ClearFileResultAsync(CancellationToken ct)
    {
        if (Local.ParentId is null)
            return;
        await resultGate.WaitAsync(ct);
        try
        {
            await DeleteResultAsync("files", ct);
            recentResults.Remove("files");
        }
        finally { resultGate.Release(); }
    }

    public async Task RetireCommandsAsync(CancellationToken ct)
    {
        var commands = await cloud.GetAsync($"{Device}/commands", ct);
        if (commands.ValueKind != JsonValueKind.Object)
            return;
        foreach (var command in commands.EnumerateObject())
            await DeleteCommandAsync(command.Name, ct);
    }

    public async Task RetirePairingAsync(CancellationToken ct)
    {
        if (Local.PairingHash is { } hash)
            await cloud.DeleteAsync($"pairing/{hash}", ct);
    }

    public async Task PublishStateAsync(CancellationToken ct, string? commandId = null, bool closing = false)
    {
        if (Local.ParentId is null)
            return;
        await stateGate.WaitAsync(ct);
        try
        {
            var active = Local.Status == "active" && filterActive?.Invoke() == true;
            var state = new
            {
                Local.Status,
                Local.Locked,
                supportsDeviceLock = true,
                filterMode = "pac",
                siteFilterControl = true,
                filterActive = active,
                filterPhase = Local.Status == "active" && !active ? filterPhase?.Invoke() : null,
                usedMinutesToday = Math.Clamp(Local.UsedSeconds / 60, 0, 1440),
                reportsPresence = true,
                updatedAt = Firebase.Timestamp
            };
            if (!closing)
                await cloud.PutAsync($"{Device}/state", state, ct);
            else
            {
                var updates = new Dictionary<string, object?>
                {
                    [$"{Device}/state"] = state,
                    [$"{Device}/results/screenshot"] = null,
                    [$"{Device}/results/history"] = null,
                    [$"{Device}/results/files"] = null,
                    [$"{Device}/events/{Guid.NewGuid():N}"] = new { type = Local.Status, timestamp = Firebase.Timestamp }
                };
                if (commandId is not null)
                    updates[$"{Device}/commands/{commandId}"] = null;
                await cloud.PatchAsync(updates, ct);
            }
        }
        finally { stateGate.Release(); }
    }

    public async Task LogAsync(string type, string? detail = null, CancellationToken? ct = null)
    {
        if (Local.ParentId is null)
            return;
        var token = ct ?? lifetime;
        try
        {
            await eventGate.WaitAsync(token);
            try
            {
                var entry = new Dictionary<string, object> { ["type"] = type, ["timestamp"] = Firebase.Timestamp };
                if (!string.IsNullOrEmpty(detail))
                    entry["detail"] = detail.Length <= 500 ? detail : detail[..500];
                await cloud.PutAsync($"{Device}/events/{Guid.NewGuid():N}", entry, token);
                var events = await cloud.GetAsync($"{Device}/events", token, "orderBy=%22timestamp%22&limitToLast=101");
                if (events.ValueKind == JsonValueKind.Object)
                {
                    foreach (var old in events.EnumerateObject().OrderByDescending(e => e.Value.GetProperty("timestamp").GetInt64()).Skip(100))
                        await cloud.DeleteAsync($"{Device}/events/{old.Name}", token);
                }
            }
            finally { eventGate.Release(); }
        }
        catch (Exception ex) when (ExpectedFailure(ex)) { }
    }

    public async Task<QuizQuestion?> QuestionAsync()
    {
        var grade = Local.Settings.Grade;
        try
        {
            if (!await ApplySettingsAsync(lifetime))
                throw new QuizGradeNotSavedException();
            grade = Local.Settings.Grade;
            var questions = await cloud.GetAsync($"parents/{Local.ParentId}/questions", lifetime,
                $"orderBy=%22grade%22&equalTo={grade}");
            cachedQuestions = questions.ValueKind == JsonValueKind.Object
                ? questions.EnumerateObject().Select(entry => ParseQuestion(entry.Value)).OfType<QuizQuestion>().ToArray() : [];
            cachedGrade = grade;
        }
        catch (Exception ex) when ((ex is HttpRequestException or IOException or OperationCanceledException) &&
            cachedGrade == grade && cachedQuestions.Length > 0) { }
        return cachedGrade == grade && cachedQuestions.Length > 0 ? Random.Shared.GetItems(cachedQuestions, 1)[0] : null;
    }

    private static QuizQuestion? ParseQuestion(JsonElement entry)
    {
        var options = entry.GetProperty("options");
        var values = options.ValueKind switch
        {
            JsonValueKind.Array => options.EnumerateArray().Select(option => option.GetString()!).ToArray(),
            JsonValueKind.Object => options.EnumerateObject().OrderBy(option => option.Name).Select(option => option.Value.GetString()!).ToArray(),
            _ => []
        };
        var correct = entry.GetProperty("correctIndex").GetInt32();
        return values.Length >= 2 && correct >= 0 && correct < values.Length
            ? new QuizQuestion(entry.GetProperty("text").GetString()!, values, correct) : null;
    }

    public static bool ExpectedFailure(Exception exception) => exception is HttpRequestException or FirebaseError or IOException or
        OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonException;
}

internal sealed class QuizGradeNotSavedException : Exception { }
