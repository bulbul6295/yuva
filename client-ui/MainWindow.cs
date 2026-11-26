using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Yuva;

internal sealed class MainWindow : Form
{
    private const long StateHeartbeatInterval = 30_000;
    private readonly LocalStore store;
    private DeviceState Local => store.State;
    private readonly Firebase cloud;
    private readonly DeviceLink link;
    private readonly SiteFilter filter = new();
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
    private readonly Button renew = Surface.Button("Yeni kod üret");
    private readonly Button copy = Surface.Button("Kodu kopyala", true);
    private QuizWindow? lockWindow;
    private bool ending;
    private bool sessionLocked;
    private bool expiryBusy;
    private bool parentPanelOpen;
    private bool updating;
    private bool resourcesDisposed;
    private double usageFraction;
    private long priorTick;
    private int lastReportedMinute = -1;
    private int lastSavedSeconds = -1;
    private long retryStateAfter;
    private long nextStateHeartbeat;
    private int lockRevision;
    private string? renderedPairingCode;
    public int ExitCode { get; private set; }

    public MainWindow(LocalStore store, FirebaseConfig config, bool showStatus = false)
    {
        this.store = store;
        cloud = new Firebase(config, store);
        link = new DeviceLink(store, cloud, lifetime.Token);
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
        body.Controls.AddRange([
            Surface.Label("Yuva", 30, true), Surface.Label(Local.Name, 15, true), connection, usage,
            pairingCard, allowed, filterState, lastMessage, parent
        ]);
        Controls.Add(body);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Cihaz durumu", null, (_, _) => ShowStatus());
        menu.Items.Add("Ebeveyn seçenekleri", null, async (_, _) => await OpenParentPanelAsync(null));
        tray = new NotifyIcon { Text = "Yuva • Cihaz durumu", Icon = brand, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowStatus();
        parent.Click += async (_, _) => await OpenParentPanelAsync(this);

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
            $"Dosya listesi {(Local.AllowedFolder is not null ? "açık" : "kapalı")}";
        filterState.Text = filter.Enabled ? "Site filtresi çalışıyor." :
            (Local.Settings.BlockedCategories?.Mask ?? 0) != 0 ? "Site filtresini ebeveyn seçeneklerinden başlat." :
            "Site filtresi kapalı.";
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
        if (Local.DailyLocked || lockWindow is not null || ending)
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
        if (revision != lockRevision || ending || Local.DailyLocked)
            return;
        if (question is null)
        {
            await UnlockAsync(null, parentOverride: false);
            await link.LogAsync("error", failure ?? $"{Local.Settings.Grade}. sınıf için kullanılabilir soru bulunamadı.");
            return;
        }
        await DisplayLockAsync(question, restoring ? null : "Ebeveyn öğrenme arası başlattı");
    }

    private async Task DisplayLockAsync(QuizQuestion? question, string? detail)
    {
        if (ending)
            return;
        Local.Locked = true;
        store.Save();
        if (!sessionLocked && lockWindow is null)
        {
            lockWindow = new QuizWindow(question);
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
        if (ending || !Local.Locked || Local.DailyLocked)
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
            Local.DailyOverride = true;
        Local.Locked = false;
        Local.DailyLocked = false;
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
        try { await filter.ApplyAsync(Local.Settings.BlockedCategories?.Mask ?? 0, lifetime.Token); }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            await link.LogAsync("error", "Site filtresi durdu. Cihazdan yeniden başlatılabilir.");
        }
        if (Local.DailyLocked && !LimitReached)
            await UnlockAsync("Günlük süre sınırı güncellendi", parentOverride: false);
        UpdateDisplay();
    }

    private async Task<string?> RunCommandAsync(string id, string type, string? message)
    {
        if (ending)
            return null;
        switch (type)
        {
            case "lock": await ManualLockAsync(); break;
            case "unlock": await UnlockAsync("Ebeveyn erişimi açtı", parentOverride: true); break;
            case "message":
                lastMessage.Text = message;
                Notify("Ebeveynden mesaj", message!);
                await link.LogAsync("message");
                break;
            case "stop": await FinishAsync(remove: false, commandId: id); break;
            case "remove": await FinishAsync(remove: true, commandId: id); break;
            case "screenshot" when Local.AllowScreenshot && !sessionLocked:
                return await ReadRequestedAsync(type, "Ebeveyn bir ekran karesi istedi.",
                    () => Local.AllowScreenshot && !sessionLocked, WindowsCore.Capture);
            case "history" when Local.AllowHistory:
                return await ReadRequestedAsync(type, "Ebeveyn yakın tarayıcı geçmişini istedi.",
                    () => Local.AllowHistory, WindowsCore.History);
            case "files" when Local.AllowedFolder is { } directory:
                return await ReadRequestedAsync(type, "Ebeveyn izinli klasörün dosya listesini istedi.",
                    () => Local.AllowedFolder == directory, () => WindowsCore.Files(directory));
            case "screenshot" or "history" or "files":
                await link.LogAsync("error", "Bu veri isteği için cihaz izni veya açık bir Windows oturumu gerekiyor.");
                break;
        }
        return null;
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

    private async Task OpenParentPanelAsync(Form? owner)
    {
        if (ending || parentPanelOpen)
            return;
        parentPanelOpen = true;
        try
        {
            if (!Surface.CheckPassword(Local, "Ebeveyn girişi", owner) || ending)
                return;
            var outcome = ShowParentOptions(owner);
            switch (outcome)
            {
                case ParentAction.Unlock: await UnlockAsync("Ebeveyn erişimi cihazdan açtı", true); break;
                case ParentAction.StartFilter: await StartFilterAsync(); break;
                case ParentAction.StopFilter:
                    await filter.ApplyAsync(0, lifetime.Token);
                    filter.Disconnect();
                    UpdateDisplay();
                    break;
                case ParentAction.Stop: await FinishAsync(remove: false); break;
                case ParentAction.Remove: await FinishAsync(remove: true); break;
            }
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            Surface.Info("İşlem tamamlanamadı. " + ex.Message);
        }
        finally { parentPanelOpen = false; }
    }

    private enum ParentAction { None, Unlock, StartFilter, StopFilter, Stop, Remove }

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
            using var picker = new FolderBrowserDialog { Description = "Yalnızca bu klasörün ilk düzey ad ve meta verileri paylaşılır." };
            if (picker.ShowDialog(dialog) == DialogResult.OK)
            {
                directory = picker.SelectedPath;
                selectedFolder.Text = directory;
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
        var sites = Action(filter.Enabled ? "Site filtresini durdur" : "Site filtresini başlat",
            filter.Enabled ? ParentAction.StopFilter : ParentAction.StartFilter,
            filter.Enabled ? null : "Windows yönetici izni istenir. Site filtresi bu bilgisayardaki web bağlantılarına uygulanır. " +
                                   "Aynı IP adresini paylaşan farklı siteler de etkilenebilir. Devam edilsin mi?");
        body.Controls.AddRange([
            Surface.Label("Cihaz izinleri", 19, true),
            Surface.Label("İstekler cihazın bildirim alanında görünür. Dosya isteği yalnızca ad, boyut ve tarih bilgilerini paylaşır."),
            capture, history, selectedFolder, folders, startup, save,
            Surface.Label("Erişim ve uygulama", 16, true), actions, sites
        ]);
        dialog.Controls.Add(body);
        dialog.ShowDialog(owner);
        return outcome;
    }

    private async Task StartFilterAsync()
    {
        try
        {
            await filter.StartAsync(Local.Settings.BlockedCategories?.Mask ?? 0, lifetime.Token);
            UpdateDisplay();
        }
        catch (Exception ex) when (DeviceLink.ExpectedFailure(ex))
        {
            Surface.Info("Site filtresi başlatılamadı. " + ex.Message);
        }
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
        DismissLock();
        filter.Dispose();
        lifetime.Cancel();

        var localErrors = new List<string>();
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
                DismissLock();
            }
            else if (m.WParam == 0x8)
            {
                sessionLocked = false;
                BeginInvoke(async () => await RestoreLockAsync());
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
