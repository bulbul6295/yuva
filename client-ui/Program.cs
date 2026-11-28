using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;

namespace Yuva;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var installedCopy = string.Equals(Environment.ProcessPath, AppPaths.Exe, StringComparison.OrdinalIgnoreCase);
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        if (!installedCopy)
        {
            using var setupMutex = new Mutex(true, $@"Local\Yuva.Setup.{sid}", out var setupOwner);
            if (!setupOwner)
                return 0;
            try
            {
                if (AppPaths.IsInstalled)
                {
                    AppPaths.RequireOrdinaryFolders();
                    using var installed = Process.Start(new ProcessStartInfo(AppPaths.Exe)
                    {
                        UseShellExecute = false,
                        WorkingDirectory = AppPaths.App
                    }) ?? throw new InvalidOperationException("Kurulu Yuva uygulaması başlatılamadı.");
                    return 0;
                }

                using var wizard = new InstallerWindow();
                if (wizard.ShowDialog() == DialogResult.OK)
                    Install(wizard.CreateState());
                return 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException)
            {
                Surface.Info($"Yuva açılamadı. {ex.Message}");
                return 0;
            }
        }

        if (!AppPaths.IsInstalled)
            return 0;

        AppPaths.RequireOrdinaryFolders();

        var supervised = args.Contains("--supervised", StringComparer.Ordinal);
        using var mutex = new Mutex(true, $@"Local\Yuva.Client.{sid}", out var owner);
        if (!owner)
        {
            if (!supervised)
                Surface.Info("Yuva çalışıyor. Bildirim alanından açabilirsin.");
            return 0;
        }

        string? filterRecoveryIssue = null;
        if (supervised)
        {
            try { SiteFilter.RecoverSettings(); }
            catch (Exception ex) when (DeviceLink.ExpectedFailure(ex) || UninstallCleanup.IsLocalFailure(ex))
            {
                filterRecoveryIssue = "Önceki tarayıcı ayarı geri yüklenemedi. " + ex.Message;
            }
        }

        var store = LocalStore.Load();
        if (store.State.Status == "removed")
        {
            try
            {
                UninstallCleanup.Schedule();
                AppPaths.SetStartup(false);
                AppPaths.RemoveData();
            }
            catch (Exception ex) when (UninstallCleanup.IsLocalFailure(ex))
            {
                if (!supervised)
                    Surface.Info("Yuva kaldırma temizliğini tamamlayamadı. " + ex.Message);
            }
            return 2;
        }
        if (store.State.Status == "stopped")
        {
            if (supervised || !Surface.CheckPassword(store.State, "Yuva’yı yeniden başlat"))
                return 0;
            store.State.Status = "active";
            store.Save();
            AppPaths.SetStartup(store.State.StartWithWindows);
        }

        if (!supervised)
        {
            mutex.ReleaseMutex();
            try { StartWatchdog(showStatus: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Surface.Info($"Yuva izleyicisi açılamadı. {ex.Message}");
            }
            return 0;
        }

        var config = FirebaseConfig.Parse(File.ReadAllText(AppPaths.Config));
        using var window = new MainWindow(store, config, args.Contains("--show-status", StringComparer.Ordinal), filterRecoveryIssue);
        Application.Run(window);
        return window.ExitCode;
    }

    private static void Install(DeviceState state)
    {
        AppPaths.RequireOrdinaryFolders();
        var package = AppContext.BaseDirectory;
        var configPath = Path.Combine(package, "yuva.config.json");
        if (!File.Exists(configPath))
            throw new InvalidDataException("Kurulum paketinde yuva.config.json bulunamadı.");
        var config = File.ReadAllText(configPath);
        FirebaseConfig.Parse(config);
        foreach (var file in AppPaths.ProgramFiles)
            if (!File.Exists(Path.Combine(package, file)))
                throw new InvalidDataException($"Kurulum paketi eksik ({file}).");

        Directory.CreateDirectory(AppPaths.App);
        Directory.CreateDirectory(AppPaths.Data);
        try
        {
            foreach (var file in AppPaths.ProgramFiles)
                File.Copy(Path.Combine(package, file), Path.Combine(AppPaths.App, file), overwrite: true);
            File.WriteAllText(AppPaths.Config, config);
            new LocalStore(state).Save();
            AppPaths.SetStartup(state.StartWithWindows);
            StartWatchdog();
        }
        catch
        {
            AppPaths.SetStartup(false);
            AppPaths.RemoveData();
            foreach (var file in AppPaths.ProgramFiles)
                File.Delete(Path.Combine(AppPaths.App, file));
            throw;
        }
    }

    private static void StartWatchdog(bool showStatus = false)
    {
        var start = new ProcessStartInfo(AppPaths.Watchdog)
        {
            UseShellExecute = false,
            WorkingDirectory = AppPaths.App
        };
        if (showStatus)
            start.ArgumentList.Add("--show-status");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Yuva izleyicisi başlatılamadı.");
    }
}
