using System.ComponentModel;
using System.Text.Json;

namespace Yuva;

internal sealed class SiteFilterConflictException(string message, bool managed = false) : InvalidOperationException(message)
{
    public bool Managed { get; } = managed;
}

internal sealed class SiteFilter(string controlPlaneHost) : IDisposable
{
    private const string ExistingProxy = "Bu Windows hesabında başka bir proxy veya ağ yapılandırması var. Yuva mevcut ayarın yerine geçmedi.";
    private static readonly string JournalPath = Path.Combine(AppPaths.Data, "browser-filter.json");
    private static readonly string[] Social =
        ["facebook.com", "fbcdn.net", "instagram.com", "cdninstagram.com", "tiktok.com", "tiktokv.com", "tiktokcdn.com",
         "tiktokcdn-us.com", "x.com", "twitter.com", "twimg.com", "reddit.com", "redditstatic.com"];
    private static readonly string[] Games =
        ["roblox.com", "rbxcdn.com", "poki.com", "crazygames.com", "steampowered.com", "steamcommunity.com", "miniclip.com", "itch.io"];
    private static readonly string[] Adult =
        ["pornhub.com", "xvideos.com", "xnxx.com", "xhamster.com"];
    private readonly string[] allowedHosts =
        [controlPlaneHost.ToLowerInvariant(), "identitytoolkit.googleapis.com", "securetoken.googleapis.com"];
    private readonly object gate = new();
    private BrowserFilterServer? server;
    private string? currentUrl;
    private string[] blockedHosts = [];
    private int operation;
    private bool disposed;

    public bool Enabled
    {
        get
        {
            lock (gate)
            {
                try { return server is { IsRunning: true } && OwnsCurrentSettings(); }
                catch (Win32Exception) { return false; }
            }
        }
    }

    public bool Active => Enabled;

    public async Task StartAsync(int mask, string[]? sites, CancellationToken ct)
    {
        var domains = GetBlockedHosts(mask, sites);
        if (domains.Length == 0)
            throw new InvalidOperationException("Önce ebeveyn panelinden bir site kategorisi veya ek site kaydet.");

        int starting;
        BrowserProxySettings previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ct.ThrowIfCancellationRequested();
            Disconnect();
            RecoverSettings();
            if (WindowsBrowserProxy.IsManaged())
                throw new SiteFilterConflictException("Bu bilgisayarın proxy ayarı bir Windows politikasıyla yönetiliyor.", managed: true);
            previous = WindowsBrowserProxy.Read();
            if (!previous.AcceptsFilter)
                throw new SiteFilterConflictException(ExistingProxy);
            starting = ++operation;
        }

        if ((previous.Flags & BrowserProxySettings.AutoDetect) != 0 &&
            await Task.Run(WindowsBrowserProxy.NetworkUsesAutoProxy, ct).ConfigureAwait(false))
            throw new SiteFilterConflictException(ExistingProxy);

        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (starting != operation || disposed)
                return;
            if (!WindowsBrowserProxy.Read().SameConnectionOptions(previous))
                throw new SiteFilterConflictException(ExistingProxy);

            var local = new BrowserFilterServer();
            try
            {
                var url = local.Publish(domains, allowedHosts);
                SaveJournal(new ProxyJournal(previous.Flags, local.UrlPrefix));
                WindowsBrowserProxy.Write(new BrowserProxySettings(BrowserProxySettings.YuvaFlags, url));
                if (!WindowsBrowserProxy.Read().UsesOnlyScript(url))
                    throw new InvalidOperationException("Windows yeni site filtresi ayarını kabul etmedi.");
                server = local;
                currentUrl = url;
                blockedHosts = domains;
            }
            catch
            {
                local.Dispose();
                RecoverSettings();
                throw;
            }
        }
    }

    public Task ApplyAsync(int mask, string[]? sites, CancellationToken ct)
    {
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (server is null)
                return Task.CompletedTask;
            var domains = GetBlockedHosts(mask, sites);
            if (domains.Length == 0 || !server.IsRunning || !OwnsCurrentSettings())
            {
                Disconnect();
                return Task.CompletedTask;
            }
            if (!domains.SequenceEqual(blockedHosts))
            {
                var url = server.Publish(domains, allowedHosts);
                try
                {
                    WindowsBrowserProxy.Write(new BrowserProxySettings(BrowserProxySettings.YuvaFlags, url));
                    if (!WindowsBrowserProxy.Read().UsesOnlyScript(url))
                        throw new InvalidOperationException("Windows yeni site filtresi kurallarını kabul etmedi.");
                    currentUrl = url;
                    blockedHosts = domains;
                }
                catch
                {
                    Disconnect();
                    throw;
                }
            }
        }
        return Task.CompletedTask;
    }

    private bool OwnsCurrentSettings() => WindowsBrowserProxy.Read().UsesOnlyScript(currentUrl);

    private static string[] GetBlockedHosts(int mask, string[]? sites)
    {
        IEnumerable<string> domains = BlockedSitesConverter.CanonicalSites(sites ?? []);
        if ((mask & 1) != 0)
            domains = domains.Concat(Social);
        if ((mask & 2) != 0)
            domains = domains.Concat(Games);
        if ((mask & 4) != 0)
            domains = domains.Concat(Adult);
        return domains.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    public void CancelPendingStart()
    {
        lock (gate)
            operation++;
    }

    public void Disconnect()
    {
        lock (gate)
        {
            operation++;
            if (server is not { } local)
                return;
            try { RecoverSettings(); }
            finally
            {
                server = null;
                currentUrl = null;
                blockedHosts = [];
                local.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            try { Disconnect(); }
            catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex)) { }
        }
    }

    public static void RecoverSettings()
    {
        AppPaths.RequireOrdinaryFolders();
        if (!File.Exists(JournalPath))
            return;
        if ((File.GetAttributes(JournalPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Yuva’nın filtre kaydı bir dosya sistemi bağlantısı içeriyor.");
        var saved = JsonSerializer.Deserialize<ProxyJournal>(File.ReadAllText(JournalPath));
        if (saved is null || !saved.IsValid())
            throw new InvalidDataException("Yuva’nın önceki filtre kaydı okunamadı.");

        var current = WindowsBrowserProxy.Read();
        if (current.ScriptUrl?.StartsWith(saved.UrlPrefix, StringComparison.Ordinal) == true)
        {
            var priorFlags = current.UsesOnlyScript(current.ScriptUrl) ?
                saved.OriginalFlags : current.Flags & ~BrowserProxySettings.UseScript;
            var restored = new BrowserProxySettings(priorFlags == 0 ? BrowserProxySettings.Direct : priorFlags, null);
            WindowsBrowserProxy.Write(restored);
            if (!WindowsBrowserProxy.Read().SameConnectionOptions(restored))
                throw new InvalidOperationException("Önceki Windows proxy ayarı geri yüklenemedi.");
        }
        File.Delete(JournalPath);
    }

    private static void SaveJournal(ProxyJournal journal)
    {
        AppPaths.RequireOrdinaryFolders();
        var staging = Path.Combine(AppPaths.Data, $"browser-filter-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, journal);
            File.Move(staging, JournalPath, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private sealed record ProxyJournal(uint OriginalFlags, string UrlPrefix)
    {
        public bool IsValid() => new BrowserProxySettings(OriginalFlags, null).AcceptsFilter &&
            Uri.TryCreate(UrlPrefix, UriKind.Absolute, out var uri) && uri.Scheme == "http" &&
            uri.Host == "127.0.0.1" && !uri.IsDefaultPort && uri.AbsolutePath.StartsWith("/yuva-filter/", StringComparison.Ordinal) &&
            uri.AbsolutePath.Length == 46 && uri.AbsolutePath.EndsWith('/') &&
            Guid.TryParseExact(uri.AbsolutePath.AsSpan(13, 32), "N", out _) &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 && UrlPrefix == uri.AbsoluteUri;
    }
}
