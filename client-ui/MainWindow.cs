using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Yuva;

internal sealed class MainWindow : Form
{
    private const long StateHeartbeatInterval = 30_000;
    private readonly LocalStore store;
    private DeviceState Local => store.State;
    private readonly Firebase cloud;
    private readonly DeviceLink link;
    private readonly SiteFilter filter;
    private readonly ScopedFileBrowser fileBrowser = new();
    private readonly SemaphoreSlim filterGate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 1000 };
    private readonly NotifyIcon tray;
    private readonly Icon brand;
    private readonly Label connection = Surface.Label("Bağlantı başlatılıyor…");
    private readonly Label usage = Surface.Label("", 12, true);
    private readonly Label pairing = Surface.Label("", 14, true);
    private readonly Label pairingHelp = Surface.Label("");
    private readonly FlowLayoutPanel pairingCard = Surface.Row();
    private readonly PictureBox pairingQr = new()
    {
        Size = new Size(176, 176), SizeMode = PictureBoxSizeMode.CenterImage,
        BackColor = Color.White, Margin = new Padding(0, 0, 14, 0),
        AccessibleName = "Cihaz eşleştirme QR kodu", Visible = false
    };
    private readonly Label allowed = Surface.Label("");
    private readonly Label filterState = Surface.Label("");
    private readonly Label lastMessage = Surface.Label("");
    private readonly List<string> pendingMessages = [];
    private readonly Button renew = Surface.Button("Yeni kod üret");
    private readonly Button copy = Surface.Button("Kodu kopyala", true);
    private QuizWindow? lockWindow;
    private DeviceNoticeWindow? dailyWarning;
    private DeviceNoticeWindow? messageNotice;
    private bool ending;
    private bool sessionLocked;
    private bool expiryBusy;
    private bool parentPanelOpen;
    private bool updating;
    private bool resourcesDisposed;
    private bool filterStarting;
    private double usageFraction;
    private long priorTick;
    private int lastReportedMinute = -1;
    private int lastSavedSeconds = -1;
    private long retryStateAfter;
    private long nextStateHeartbeat;
    private int lockRevision;
    private int fileScopeVersion;
    private string? renderedPairingCode;
    private string? filterIssue;
    private string? filterFailure;
    public int ExitCode { get; private set; }

    public MainWindow(LocalStore store, FirebaseConfig config, bool showStatus = false, string? filterRecoveryIssue = null)
    {
        this.store = store;
        filter = new SiteFilter(new Uri(config.DatabaseUrl).Host);
        filterIssue = filterRecoveryIssue;
        filterFailure = filterRecoveryIssue is null ? null : "restore_failed";
        cloud = new Firebase(config, store);
        link = new DeviceLink(store, cloud, lifetime.Token, filterActive: () => filter.Active, filterPhase: FilterPhase,
            fileScopeVersion: () => fileScopeVersion);
        Surface.Style(this, "Yuva cihaz durumu", new Size(566, 590));
        brand = CreateIcon();
        Icon = brand;

        var body = Surface.Column();
        var pairActions = Surface.Row();
        pairActions.Controls.AddRange([copy, renew]);
        pairing.Font = new Font("Consolas", 14, FontStyle.Bold);
        pairingHelp.MaximumSize = new Size(255, 0);
        var pairDetails = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Margin = new Padding(0, 8, 0, 0)
        };
        pairDetails.Controls.AddRange([pairing, pairingHelp, pairActions]);
        pairingCard.BackColor = Color.FromArgb(231, 236, 221);
        pairingCard.Padding = new Padding(14);
        pairingCard.Margin = new Padding(0, 0, 0, 14);
        pairingCard.Controls.AddRange([pairingQr, pairDetails]);
        var parent = Surface.Button("Ebeveyn seçenekleri");
        var sites = Surface.Button("Site filtresi", true);
        var actions = Surface.Row();
        actions.Controls.AddRange([sites, parent]);
        body.Controls.AddRange([
            Surface.Label("Yuva", 30, true), Surface.Label(Local.Name, 15, true), connection, usage,
            pairingCard, filterState, actions, allowed, lastMessage
        ]);
        Controls.Add(body);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Cihaz durumu", null, (_, _) => ShowStatus());
        menu.Items.Add("Site filtresi", null, async (_, _) => await OpenParentPanelAsync(lockWindow, siteFilterOnly: true));
        menu.Items.Add("Ebeveyn seçenekleri", null, async (_, _) => await OpenParentPanelAsync(null));
        tray = new NotifyIcon { Text = "Yuva • Cihaz durumu", Icon = brand, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowStatus();
        parent.Click += async (_, _) => await OpenParentPanelAsync(this);
        sites.Click += async (_, _) => await OpenParentPanelAsync(this, siteFilterOnly: true);

        link.ConnectionChanged += message => { if (!ending) connection.Text = message; };
        link.LocalChanged += UpdateDisplay;
        link.SettingsChanged += ApplySettingsAsync;
        link.Command += RunCommandAsync;
        link.Revoked += () => FinishAsync(remove: true, revoked: true);
        copy.Click += (_, _) =>
        {
            if (PairingActive)
            {
                try { Clipboard.SetText(Local.PairingCode!); }
                catch (ExternalException) { pairingHelp.Text = "Kodu elle yazabilirsin."; }
            }
        };
        renew.Click += async (_, _) =>
        {
            renew.Enabled = false;
            try { await link.CreatePairingCodeAsync(lifetime.Token); }
            catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
            {
                connection.Text = "Yeni kod alınamadı. Bağlantıyı kontrol et.";
            }
            finally { renew.Enabled = !ending; }
        };
        Shown += (_, _) =>
        {
            priorTick = Stopwatch.GetTimestamp();
            clock.Start();
            _ = link.ConnectAsync();
            if (Local.ParentId is not null)
            {
                if (!showStatus)
                    Hide();
                _ = RestoreLockAsync();
                if (Local.SiteFilterApproved)
                    _ = ReconcileSiteFilterAsync();
            }
        };
        clock.Tick += async (_, _) => await TickAsync();
        UpdateDisplay();
    }

    private static string Today => DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private bool PairingActive => Local.PairingCode is not null &&
        Local.PairingCreatedAt + 900_000 > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void ShowStatus()
    {
        if (ending || Local.Locked)
            return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void UpdateDisplay()
    {
        if (ending)
            return;
        var limit = Local.Settings.DailyLimitMinutes;
        var used = Math.Clamp(Local.UsedSeconds / 60, 0, 1440);
        usage.Text = limit == 0 ? $"Bugün {used} dk kullanıldı • Süre sınırı kapalı" :
            $"Bugün {used} dk kullanıldı • {Math.Max(0, limit - used)} dk kaldı";
        var unpaired = Local.ParentId is null;
        var activeCode = unpaired && PairingActive ? Local.PairingCode : null;
        pairingCard.Visible = unpaired;
        SetPairingQr(activeCode);
        copy.Enabled = activeCode is not null;
        pairing.Text = activeCode ?? "Eşleştirme kodu";
        var remaining = TimeSpan.FromMilliseconds(Math.Max(0,
            Local.PairingCreatedAt + 900_000 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        pairingHelp.Text = activeCode is not null ? $"Ebeveyn panelinden QR’ı tara veya kodu elle gir.\nKalan süre {remaining:mm\\:ss}." :
            "Eşleştirmek için geçerli bir kod üret.";
        allowed.Text = $"Ekran görüntüsü {(Local.AllowScreenshot ? "açık" : "kapalı")} · " +
            $"Geçmiş {(Local.AllowHistory ? "açık" : "kapalı")} · " +
            $"Dosya yöneticisi {(Local.AllowedFolder is not null ? "açık" : "kapalı")}";
        filterState.Text = filter.Active ? "Site filtresi açık. Kurallar Windows proxy ayarını kullanan tarayıcılara uygulanıyor." :
            filterStarting ? "Site filtresi başlatılıyor…" :
            !Local.Settings.SiteFilterEnabled && filterFailure != "restore_failed" ? "Site filtresi ebeveyn panelinden kapatıldı." :
            filterIssue ?? (Local.SiteFilterApproved ? (HasSiteRules ? "Site filtresi kapalı. Site filtresi düğmesinden yeniden deneyebilirsin." :
                "Site filtresine izin verildi. Ebeveyn panelinden kural bekleniyor.") :
                "Site filtresi kapalı. Açmak için Site filtresi düğmesini kullan.");
    }

    private void SetPairingQr(string? code)
    {
        if (renderedPairingCode == code)
            return;
        var previous = pairingQr.Image;
        pairingQr.Image = code is null ? null : PairingQr.Render(code);
        pairingQr.Visible = code is not null;
        renderedPairingCode = code;
        previous?.Dispose();
    }

    private async Task TickAsync()
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = Math.Min(2, Stopwatch.GetElapsedTime(priorTick, now).TotalSeconds);
        priorTick = now;
        if (ending)
            return;
        if (Local.Day != Today)
        {
            Local.Day = Today;
            Local.UsedSeconds = 0;
            Local.DailyOverride = false;
            Local.DailyWarningShown = false;
            dailyWarning?.Close();
            usageFraction = 0;
            lastReportedMinute = -1;
            lastSavedSeconds = -1;
            if (Local.DailyLocked)
                await UnlockAsync("Yeni gün başladı", parentOverride: false);
            else
                store.Save();
        }

        if (!sessionLocked && !Local.Locked && WindowsCore.HasRecentInput())
        {
            usageFraction += seconds;
            var whole = (int)usageFraction;
            Local.UsedSeconds = Math.Clamp(Local.UsedSeconds + whole, 0, 86400);
            usageFraction -= whole;
        }
        UpdateDisplay();
        if (Local.UsedSeconds >= lastSavedSeconds + 15)
        {
            store.Save();
            lastSavedSeconds = Local.UsedSeconds;
        }
        WarnAtDailyLimit();
        if (!Local.Locked && !sessionLocked && !Local.DailyOverride && LimitReached && !expiryBusy)
        {
            expiryBusy = true;
            try
            {
                Local.DailyLocked = true;
                await DisplayLockAsync(null, "Günlük süre doldu");
            }
            finally { expiryBusy = false; }
        }
        var tick = Environment.TickCount64;
        if (Local.ParentId is not null && !updating && tick >= retryStateAfter &&
            (Local.UsedSeconds / 60 != lastReportedMinute || tick >= nextStateHeartbeat))
        {
            updating = true;
            try { await SyncStateAsync(); }
            finally { updating = false; }
        }
    }

    private bool LimitReached => Local.Settings.DailyLimitMinutes > 0 &&
        Local.UsedSeconds >= Local.Settings.DailyLimitMinutes * 60;

    private void WarnAtDailyLimit()
    {
        var totalSeconds = Local.Settings.DailyLimitMinutes * 60;
        var remaining = totalSeconds - Local.UsedSeconds;
        if (sessionLocked || Local.Locked || Local.DailyOverride || Local.DailyWarningShown ||
            remaining <= 0 || Local.UsedSeconds * 5 < totalSeconds * 4)
            return;

        var minutes = remaining / 60;
        var seconds = remaining % 60;
        var time = minutes == 0 ? $"{seconds} saniye" :
            seconds == 0 ? $"{minutes} dakika" : $"{minutes} dakika {seconds} saniye";
        dailyWarning = new DeviceNoticeWindow("Yuva günlük süre", $"Bugünkü kullanım sürenin bitmesine {time} kaldı.", automatic: true);
        dailyWarning.ShowNear(Screen.FromPoint(Cursor.Position), atBottom: true);
        Local.DailyWarningShown = true;
        store.Save();
    }

    private async Task SyncStateAsync()
    {
        var minute = Local.UsedSeconds / 60;
        try
        {
            await link.PublishStateAsync(lifetime.Token);
            lastReportedMinute = minute;
            retryStateAfter = 0;
            nextStateHeartbeat = Environment.TickCount64 + StateHeartbeatInterval;
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            lastReportedMinute = -1;
            retryStateAfter = Environment.TickCount64 + 20_000;
        }
    }

    private async Task RestoreLockAsync()
    {
        if (Local.ParentLocked)
        {
            await DisplayLockAsync(null, null);
            return;
        }
        if (Local.Day != Today && Local.DailyLocked)
        {
            await UnlockAsync("Yeni gün başladı", parentOverride: false);
            return;
        }
        if (!Local.Locked)
            return;
        if (Local.DailyLocked)
            await DisplayLockAsync(null, null);
        else
            await ManualLockAsync(restoring: true);
    }

    private async Task ManualLockAsync(bool restoring = false)
    {
        if (Local.DailyLocked || Local.ParentLocked || lockWindow is not null || ending)
            return;
        var revision = ++lockRevision;
        QuizQuestion? question = null;
        string? failure = null;
        try { question = await link.QuestionAsync(); }
        catch (QuizGradeNotSavedException)
        {
            failure = "Cihazın sınıfı kaydedilmemiş. Panelde Cihaz ayarları bölümünden sınıfı seçip kaydet.";
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            failure = "Soru bankası yüklenemedi. Cihazın bağlantısını ve sınıf ayarını kontrol et.";
        }
        if (revision != lockRevision || ending || Local.DailyLocked || Local.ParentLocked)
            return;
        if (question is null)
        {
            await UnlockAsync(null, parentOverride: false);
            await link.LogAsync("error", failure ?? $"{Local.Settings.Grade}. sınıf için kullanılabilir soru bulunamadı.");
            return;
        }
        await DisplayLockAsync(question, restoring ? null : "Ebeveyn öğrenme arası başlattı");
    }

    private async Task LockDeviceAsync()
    {
        if (ending || Local.ParentLocked)
            return;
        ++lockRevision;
        Local.DailyLocked = false;
        Local.ParentLocked = true;
        DismissLock();
        await DisplayLockAsync(null, "Ebeveyn bilgisayarı kilitledi");
    }

    private async Task DisplayLockAsync(QuizQuestion? question, string? detail)
    {
        if (ending)
            return;
        dailyWarning?.Close();
        Local.Locked = true;
        store.Save();
        if (!sessionLocked && lockWindow is null)
        {
            lockWindow = new QuizWindow(question, parentLock: Local.ParentLocked);
            lockWindow.Answer += async correct => await QuizAnsweredAsync(correct);
            lockWindow.ParentRequested += async () => await OpenParentPanelAsync(lockWindow);
            lockWindow.Show();
            Hide();
        }
        await SyncStateAsync();
        if (detail is not null)
            await link.LogAsync("locked", detail);
    }

    private async Task QuizAnsweredAsync(bool correct)
    {
        if (ending || !Local.Locked || Local.DailyLocked || Local.ParentLocked)
            return;
        if (correct)
            await UnlockAsync("Öğrenme arası tamamlandı", parentOverride: false);
        await link.LogAsync(correct ? "quiz_correct" : "quiz_incorrect");
    }

    private async Task UnlockAsync(string? detail, bool parentOverride)
    {
        ++lockRevision;
        var wasLocked = Local.Locked;
        if (parentOverride && (Local.DailyLocked || LimitReached))
        {
            Local.DailyOverride = true;
            dailyWarning?.Close();
        }
        Local.Locked = false;
        Local.DailyLocked = false;
        Local.ParentLocked = false;
        DismissLock();
        store.Save();
        await SyncStateAsync();
        if (wasLocked && detail is not null)
            await link.LogAsync("unlocked", detail);
    }

    private void DismissLock()
    {
        var window = lockWindow;
        lockWindow = null;
        window?.Dismiss();
    }

    private async Task ApplySettingsAsync()
    {
        dailyWarning?.Close();
        if (!ShouldRunSiteFilter)
            filter.CancelPendingStart();
        if (Local.DailyLocked && !LimitReached)
            await UnlockAsync("Günlük süre sınırı güncellendi", parentOverride: false);
        await ReconcileSiteFilterAsync();
    }

    private async Task<string?> RunCommandAsync(string id, DeviceCommand command)
    {
        if (ending)
            return null;
        var type = command.Type;
        switch (type)
        {
            case "lock": await ManualLockAsync(); break;
            case "lock_device": await LockDeviceAsync(); break;
            case "unlock": await UnlockAsync("Ebeveyn erişimi açtı", parentOverride: true); break;
            case "message" when !string.IsNullOrWhiteSpace(command.Message):
                lastMessage.Text = command.Message;
                pendingMessages.Add(command.Message);
                await ShowParentMessagesAsync();
                break;
            case "stop": await FinishAsync(remove: false, commandId: id); break;
            case "remove": await FinishAsync(remove: true, commandId: id); break;
            case "screenshot" when Local.AllowScreenshot && !sessionLocked:
                return await ReadRequestedAsync(type, "Ebeveyn bir ekran karesi istedi.",
                    () => Local.AllowScreenshot && !sessionLocked, WindowsCore.Capture);
            case "history" when Local.AllowHistory:
                return await ReadRequestedAsync(type, "Ebeveyn yakın tarayıcı geçmişini istedi.",
                    () => Local.AllowHistory, WindowsCore.History);
            case "files": return await ReadFileRequestAsync(command);
            case "screenshot" or "history":
                await link.LogAsync("error", "Bu veri isteği için cihaz izni veya açık bir Windows oturumu gerekiyor.");
                break;
        }
        return null;
    }

    private async Task<string?> ReadFileRequestAsync(DeviceCommand command)
    {
        var legacy = command.FileAction is null;
        if (Local.AllowedFolder is not { } directory)
        {
            await link.LogAsync("error", "Dosya yöneticisi için Windows’ta bir klasöre izin verilmesi gerekiyor.");
            return legacy ? null : FileRequestError("Windows’ta Yuva → Ebeveyn seçenekleri bölümünden bir klasöre izin ver.");
        }

        var version = fileScopeVersion;
        var notice = command.FileAction == "preview" ? "Ebeveyn izinli klasördeki bir metni önizliyor." :
            "Ebeveyn izinli klasördeki dosyaları görüntülüyor.";
        var result = await ReadRequestedAsync("files", notice,
            () => fileScopeVersion == version, () => fileBrowser.Read(directory, command.FileAction ?? "list", command.EntryId));
        if (!legacy)
            return result ?? FileRequestError("İstek tamamlanamadı. Klasör iznini kontrol edip yeniden dene.");
        if (result is null)
            return null;

        using var data = JsonDocument.Parse(result);
        var payload = data.RootElement[0];
        return payload.TryGetProperty("entries", out var entries) ? entries.GetRawText() : "[]";
    }

    private static string FileRequestError(string message) =>
        JsonSerializer.Serialize(new[] { new { kind = "error", message } }, Firebase.JsonOptions);

    private async Task ClearFileResultAsync()
    {
        try { await link.ClearFileResultAsync(lifetime.Token); }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex)) { }
    }

    private async Task ShowParentMessagesAsync()
    {
        if (ending || sessionLocked || pendingMessages.Count == 0)
            return;
        var detail = string.Join(Environment.NewLine + Environment.NewLine, pendingMessages);
        var owner = lockWindow;
        if (messageNotice is { Visible: true } previous && previous.Owner == owner)
            previous.AppendMessage(detail);
        else
        {
            if (messageNotice is { Visible: true } unclosed)
            {
                detail = unclosed.Detail + Environment.NewLine + Environment.NewLine + detail;
                unclosed.Close();
            }
            messageNotice = new DeviceNoticeWindow("Ebeveynden mesaj", detail, automatic: false);
            messageNotice.ShowNear(owner is null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(owner), atBottom: false, owner);
        }
        var count = pendingMessages.Count;
        pendingMessages.Clear();
        for (var i = 0; i < count; i++)
            await link.LogAsync("message");
    }

    private async Task<string?> ReadRequestedAsync(string type, string notice, Func<bool> allowed, Func<string> read)
    {
        Notify("Yuva veri isteği", notice);
        try
        {
            await Task.Delay(650, lifetime.Token);
            if (!allowed())
            {
                await link.LogAsync("error", "Cihaz izni değiştiği için veri isteği kapatıldı.");
                return null;
            }
            var data = await Task.Run(read, lifetime.Token);
            if (!allowed())
                return null;
            await link.LogAsync(type);
            return data;
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            await link.LogAsync("error", "Yuva istenen veriyi bu oturumda hazırlayamadı.");
            return null;
        }
    }

    private void Notify(string title, string detail)
    {
        tray.BalloonTipTitle = title;
        tray.BalloonTipText = detail;
        tray.ShowBalloonTip(4500);
    }

    private async Task OpenParentPanelAsync(Form? owner, bool siteFilterOnly = false)
    {
        if (ending || parentPanelOpen)
            return;
        parentPanelOpen = true;
        try
        {
            if (!Surface.CheckPassword(Local, "Ebeveyn girişi", owner) || ending)
                return;
            var outcome = siteFilterOnly ? ParentAction.SiteFilter : ShowParentOptions(owner);
            switch (outcome)
            {
                case ParentAction.Unlock: await UnlockAsync("Ebeveyn erişimi cihazdan açtı", true); break;
                case ParentAction.SiteFilter: await ManageSiteFilterAsync(owner); break;
                case ParentAction.Stop: await FinishAsync(remove: false); break;
                case ParentAction.Remove: await FinishAsync(remove: true); break;
            }
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex))
        {
            Surface.Info("İşlem tamamlanamadı. " + ex.Message);
        }
        finally { parentPanelOpen = false; }
    }

    private enum ParentAction { None, Unlock, SiteFilter, Stop, Remove }

    private ParentAction ShowParentOptions(Form? owner)
    {
        using var dialog = new Form();
        Surface.Style(dialog, "Yuva ebeveyn seçenekleri", new Size(560, 525));
        dialog.TopMost = owner?.TopMost == true;
        var body = Surface.Column();
        var outcome = ParentAction.None;
        var capture = new CheckBox { AutoSize = true, Text = "Tek ekran karesi isteklerine izin ver", Checked = Local.AllowScreenshot };
        var history = new CheckBox { AutoSize = true, Text = "Yakın tarayıcı geçmişi isteklerine izin ver", Checked = Local.AllowHistory };
        var startup = new CheckBox { AutoSize = true, Text = "Windows oturumu açıldığında Yuva’yı başlat", Checked = Local.StartWithWindows };
        string? directory = Local.AllowedFolder;
        var selectedFolder = Surface.Label(directory ?? "Dosya listesi için klasör seçilmedi");
        var folders = Surface.Row();
        var select = Surface.Button("Klasör seç");
        var clear = Surface.Button("Klasör iznini kaldır");
        select.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            {
                Description = "Ebeveynin gezebileceği klasörü seç. Alt klasörler ve metin önizlemeleri izin kapsamına girer.",
                ShowNewFolderButton = false
            };
            if (picker.ShowDialog(dialog) == DialogResult.OK)
            {
                try
                {
                    directory = ScopedFileBrowser.ApproveRoot(picker.SelectedPath);
                    selectedFolder.Text = directory;
                }
                catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
                {
                    MessageBox.Show(dialog, ex.Message, "Yuva");
                }
            }
        };
        clear.Click += (_, _) => { directory = null; selectedFolder.Text = "Dosya listesi için klasör seçilmedi"; };
        folders.Controls.AddRange([select, clear]);
        var save = Surface.Button("Ayarları kaydet", true);
        save.Click += (_, _) =>
        {
            var previous = (Local.AllowScreenshot, Local.AllowHistory, Local.AllowedFolder, Local.StartWithWindows);
            var startupChanged = previous.StartWithWindows != startup.Checked;
            try
            {
                if (startupChanged)
                    AppPaths.SetStartup(startup.Checked);
                (Local.AllowScreenshot, Local.AllowHistory, Local.AllowedFolder, Local.StartWithWindows) =
                    (capture.Checked, history.Checked, directory, startup.Checked);
                store.Save();
                if (!string.Equals(previous.AllowedFolder, directory, StringComparison.OrdinalIgnoreCase))
                {
                    fileScopeVersion++;
                    fileBrowser.Clear();
                    _ = ClearFileResultAsync();
                }
                UpdateDisplay();
                dialog.Close();
            }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
            {
                (Local.AllowScreenshot, Local.AllowHistory, Local.AllowedFolder, Local.StartWithWindows) = previous;
                if (startupChanged)
                {
                    try { AppPaths.SetStartup(previous.StartWithWindows); }
                    catch (Exception rollback) when (UninstallCleanup.IsLocalFailure(rollback)) { }
                }
                MessageBox.Show(dialog, "Yuva ayarları kaydedilemedi. " + ex.Message, "Yuva");
            }
        };

        Button Action(string label, ParentAction action, string? confirm = null)
        {
            var button = Surface.Button(label);
            button.Click += (_, _) =>
            {
                if (confirm is not null && MessageBox.Show(dialog, confirm, "Yuva", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;
                outcome = action;
                dialog.Close();
            };
            return button;
        }
        var actions = Surface.Row();
        actions.Controls.AddRange([
            Action("Erişimi aç", ParentAction.Unlock),
            Action("Durdur", ParentAction.Stop, "Yuva bu Windows hesabında durdurulsun mu?"),
            Action("Kaldır", ParentAction.Remove, "Yuva ve yerel ayarları bu Windows hesabından kaldırılsın mı?")
        ]);
        body.Controls.AddRange([
            Action("Site filtresi", ParentAction.SiteFilter),
            Surface.Label("Cihaz izinleri", 19, true),
            Surface.Label("İstekler bildirim alanında görünür. Ebeveyn seçili klasörün alt klasörlerini gezebilir ve desteklenen metinleri önizleyebilir."),
            capture, history, selectedFolder, folders, startup, save,
            Surface.Label("Erişim ve uygulama", 16, true), actions
        ]);
        dialog.Controls.Add(body);
        dialog.ShowDialog(owner);
        return outcome;
    }

    private bool HasSiteRules => (Local.Settings.BlockedCategories?.Mask ?? 0) != 0 ||
        Local.Settings.BlockedSites is { Length: > 0 };

    private bool ShouldRunSiteFilter => Local.Settings.SiteFilterEnabled && Local.SiteFilterApproved && HasSiteRules;

    private string FilterPhase() => !Local.Settings.SiteFilterEnabled && filterFailure != "restore_failed" ? "disabled_by_parent" :
        filterStarting ? "starting" : filterFailure ??
        (!HasSiteRules ? "waiting_rules" : Local.SiteFilterApproved ? "start_failed" : "needs_approval");

    private async Task ManageSiteFilterAsync(Form? owner)
    {
        using var dialog = new Form();
        Surface.Style(dialog, "Yuva site filtresi", new Size(540, 280));
        dialog.TopMost = owner?.TopMost == true;
        var body = Surface.Column();
        body.Controls.AddRange([
            Surface.Label("Site filtresi", 19, true),
            Surface.Label(filterState.Text),
            Surface.Label("İzin verdiğinde ebeveyn, site filtresini panelden açıp kapatabilir. Kurallar bu Windows hesabında sistem proxy ayarını kullanan tarayıcılara uygulanır.")
        ]);
        var actions = Surface.Row();
        if (!Local.SiteFilterApproved || ShouldRunSiteFilter && !filter.Active)
        {
            var enable = Surface.Button(Local.SiteFilterApproved ? "Yeniden dene" : "Site filtresine izin ver", true);
            enable.DialogResult = DialogResult.Yes;
            actions.Controls.Add(enable);
        }
        if (Local.SiteFilterApproved)
        {
            var disable = Surface.Button("Filtre iznini kaldır");
            disable.DialogResult = DialogResult.No;
            actions.Controls.Add(disable);
        }
        var cancel = Surface.Button("Kapat");
        cancel.DialogResult = DialogResult.Cancel;
        dialog.CancelButton = cancel;
        actions.Controls.Add(cancel);
        body.Controls.Add(actions);
        dialog.Controls.Add(body);

        var result = dialog.ShowDialog(owner);
        if (ending || result is not (DialogResult.Yes or DialogResult.No))
            return;
        var previous = Local.SiteFilterApproved;
        Local.SiteFilterApproved = result == DialogResult.Yes;
        try
        {
            store.Save();
        }
        catch
        {
            Local.SiteFilterApproved = previous;
            throw;
        }
        await ReconcileSiteFilterAsync(showErrors: true);
    }

    private async Task ReconcileSiteFilterAsync(bool showErrors = false)
    {
        try { await filterGate.WaitAsync(lifetime.Token); }
        catch (OperationCanceledException) when (ending) { return; }

        string? error = null;
        var applyRules = ShouldRunSiteFilter;
        try
        {
            if (ending)
                return;
            if (applyRules)
            {
                if (!filter.Active)
                {
                    filterStarting = true;
                    UpdateDisplay();
                    _ = SyncStateAsync();
                    await filter.StartAsync(Local.Settings.BlockedCategories?.Mask ?? 0, Local.Settings.BlockedSites, lifetime.Token);
                }
                if (ending)
                    return;
                if (ShouldRunSiteFilter)
                {
                    await filter.ApplyAsync(Local.Settings.BlockedCategories?.Mask ?? 0, Local.Settings.BlockedSites, lifetime.Token);
                    if (!filter.Active)
                        throw new InvalidOperationException("Windows filtre ayarını doğrulayamadı.");
                }
                else
                    filter.Disconnect();
            }
            else
            {
                filter.Disconnect();
                if (showErrors)
                    SiteFilter.RecoverSettings();
            }
            if (applyRules || showErrors || filterFailure != "restore_failed")
            {
                filterIssue = null;
                filterFailure = null;
            }
        }
        catch (OperationCanceledException) when (ending) { return; }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex))
        {
            filterFailure = ex is SiteFilterConflictException conflict
                ? conflict.Managed ? "managed_proxy" : "proxy_conflict"
                : applyRules ? "start_failed" : "restore_failed";
            error = (applyRules ? "Site filtresi başlatılamadı. " : "Tarayıcı ayarı geri yüklenemedi. ") + ex.Message;
            filterIssue = error;
        }
        finally
        {
            filterStarting = false;
            filterGate.Release();
        }
        if (ending)
            return;
        UpdateDisplay();
        var reporting = SyncStateAsync();
        if (showErrors && error is not null)
            Surface.Info(error);
        await reporting;
    }

    private async Task FinishAsync(bool remove, bool revoked = false, string? commandId = null)
    {
        if (ending)
            return;
        ending = true;
        clock.Stop();
        ++lockRevision;
        Local.Locked = false;
        Local.DailyLocked = false;
        Local.ParentLocked = false;
        DismissLock();
        dailyWarning?.Close();
        messageNotice?.Close();
        var localErrors = new List<string>();
        try
        {
            filter.Disconnect();
            SiteFilter.RecoverSettings();
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex))
        {
            remove = false;
            localErrors.Add("Tarayıcı ayarı geri yüklenemedi. Yuva tekrar açıldığında geri yükleme yeniden denenecek.");
        }
        filter.Dispose();
        lifetime.Cancel();

        try { AppPaths.SetStartup(false); }
        catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
        {
            localErrors.Add("Windows başlangıç kaydı silinemedi.");
        }
        if (remove)
        {
            try
            {
                UninstallCleanup.Schedule();
                AppPaths.RemoveData();
                store.StopSaving();
                ExitCode = 2;
            }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
            {
                remove = false;
                localErrors.Add("Yerel kaldırma temizliği tamamlanamadı. Yuva durduruldu.");
            }
        }

        Local.Status = remove ? "removed" : "stopped";
        if (!remove)
        {
            try { store.Save(); }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
            {
                localErrors.Add("Yerel durdurma durumu kaydedilemedi.");
            }
        }
        if (localErrors.Count > 0)
            Notify("Yuva kapatılıyor", string.Join(" ", localErrors));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            if (!revoked && Local.ParentId is not null)
            {
                try { await link.PublishStateAsync(deadline.Token, commandId, closing: true); }
                catch (FirebaseError ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized && commandId is not null)
                {
                    await link.PublishStateAsync(deadline.Token, closing: true);
                }
                if (localErrors.Count > 0)
                    await link.LogAsync("error", string.Join(" ", localErrors), deadline.Token);
                await link.RetireCommandsAsync(deadline.Token);
            }
            else if (remove && !revoked)
                await link.RetirePairingAsync(deadline.Token);
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex)) { }
        finally { Application.Exit(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ending && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
        }
        else if (!ending)
        {
            ending = true;
            DismissLock();
            filter.Dispose();
            try { SiteFilter.RecoverSettings(); }
            catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex)) { }
            try { store.Save(); }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex)) { }
        }
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WTSRegisterSessionNotification(Handle, 0);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        WTSUnRegisterSessionNotification(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x02B1)
        {
            if (m.WParam == 0x7)
            {
                sessionLocked = true;
                dailyWarning?.Close();
                DismissLock();
            }
            else if (m.WParam == 0x8)
            {
                sessionLocked = false;
                BeginInvoke(async () =>
                {
                    await RestoreLockAsync();
                    await ShowParentMessagesAsync();
                });
            }
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            lifetime.Cancel();
            clock.Dispose();
            DismissLock();
            dailyWarning?.Dispose();
            messageNotice?.Dispose();
            filter.Dispose();
            cloud.Dispose();
            tray.Dispose();
            SetPairingQr(null);
            brand.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Icon CreateIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using var graphics = Graphics.FromImage(bitmap);
        using var body = new SolidBrush(Surface.Forest);
        using var lines = new Pen(Surface.Cream, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillEllipse(body, 1, 1, 30, 30);
        graphics.DrawArc(lines, 5, 10, 22, 15, 8, 164);
        graphics.DrawArc(lines, 7, 14, 18, 14, 12, 156);
        graphics.DrawLines(lines, [new Point(10, 9), new Point(15, 11), new Point(16, 13),
            new Point(19, 11), new Point(23, 9), new Point(23, 16), new Point(16, 19), new Point(10, 16), new Point(10, 9)]);
        var handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSRegisterSessionNotification(nint window, int flags);
    [DllImport("wtsapi32.dll")]
    private static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);
}
