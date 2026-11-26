using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Yuva;

internal static class UninstallCleanup
{
    private const string Script = """
        $process = Get-Process -Id ([int]$env:YUVA_UNINSTALL_PROCESS_ID) -ErrorAction SilentlyContinue
        if ($null -ne $process -and -not $process.WaitForExit(15000)) { exit }

        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $mutex = [Threading.Mutex]::new($false, ('Local\Yuva.Setup.' + $sid))
        $acquired = $false
        try {
            try { $acquired = $mutex.WaitOne(5000) }
            catch [Threading.AbandonedMutexException] { $acquired = $true }
            if (-not $acquired) { exit }

            $root = [IO.Path]::Combine([Environment]::GetFolderPath('ApplicationData'), 'Yuva')
            $app = [IO.Path]::Combine($root, 'app')
            $data = [IO.Path]::Combine($root, 'data')
            if (-not [IO.Directory]::Exists($app)) { exit }
            foreach ($path in @($root, $app, $data)) {
                if ([IO.Directory]::Exists($path) -and
                    ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint)) { exit }
            }
            if ([IO.File]::Exists([IO.Path]::Combine($data, 'config.json')) -or
                [IO.File]::Exists([IO.Path]::Combine($data, 'state.bin'))) { exit }

            for ($attempt = 0; $attempt -lt 20; $attempt++) {
                try {
                    foreach ($name in @('Yuva.exe', 'Yuva.Core.dll', 'Yuva.Watchdog.exe')) {
                        [IO.File]::Delete([IO.Path]::Combine($app, $name))
                    }
                    foreach ($path in @($app, $data, $root)) {
                        try { [IO.Directory]::Delete($path, $false) } catch {}
                    }
                    exit
                } catch [IO.IOException], [UnauthorizedAccessException] { Start-Sleep -Milliseconds 300 }
            }
        } finally {
            if ($acquired) { $mutex.ReleaseMutex() }
            $mutex.Dispose()
        }
        """;

    public static void Schedule()
    {
        AppPaths.RequireOrdinaryFolders();
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(Script);
        start.Environment["YUVA_UNINSTALL_PROCESS_ID"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Kaldırma temizliği başlatılamadı.");
    }

    public static bool IsLocalFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or InvalidOperationException or Win32Exception;
}
