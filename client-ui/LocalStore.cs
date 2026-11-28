using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Yuva;

internal sealed class DeviceState
{
    public string Name { get; set; } = "";
    public string PasswordSalt { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string? DeviceId { get; set; }
    public string? ParentId { get; set; }
    public string? RefreshToken { get; set; }
    public string? PairingCode { get; set; }
    public string? PairingHash { get; set; }
    public long PairingCreatedAt { get; set; }
    public string Day { get; set; } = "";
    public int UsedSeconds { get; set; }
    public bool DailyLocked { get; set; }
    public bool DailyOverride { get; set; }
    public bool DailyWarningShown { get; set; }
    public bool ParentLocked { get; set; }
    public bool Locked { get; set; }
    public string Status { get; set; } = "active";
    public bool StartWithWindows { get; set; } = true;
    public bool SiteFilterApproved { get; set; }
    public bool AllowScreenshot { get; set; }
    public bool AllowHistory { get; set; }
    public string? AllowedFolder { get; set; }
    public string[] HandledCommands { get; set; } = [];
    public DeviceSettings Settings { get; set; } = new();

    public void SetPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(24);
        PasswordSalt = Convert.ToBase64String(salt);
        PasswordHash = Convert.ToBase64String(Derive(password, salt));
    }

    public bool Allows(string password) => CryptographicOperations.FixedTimeEquals(
        Derive(password, Convert.FromBase64String(PasswordSalt)), Convert.FromBase64String(PasswordHash));

    private static byte[] Derive(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);
}

internal sealed record DeviceSettings(int Grade = 1, int DailyLimitMinutes = 0, BlockedCategories? BlockedCategories = null,
    [property: JsonConverter(typeof(BlockedSitesConverter))] string[]? BlockedSites = null, bool SiteFilterEnabled = true)
{
    public bool SamePolicyAs(DeviceSettings other) => Grade == other.Grade && DailyLimitMinutes == other.DailyLimitMinutes &&
        BlockedCategories == other.BlockedCategories && SiteFilterEnabled == other.SiteFilterEnabled &&
        (BlockedSites ?? []).SequenceEqual(other.BlockedSites ?? [], StringComparer.Ordinal);
}
internal sealed record BlockedCategories(bool Social, bool Games, bool Adult)
{
    public int Mask => (Social ? 1 : 0) | (Games ? 2 : 0) | (Adult ? 4 : 0);
}

internal sealed class LocalStore(DeviceState state, string? statePath = null)
{
    private readonly string path = statePath ?? AppPaths.State;
    private bool saveEnabled = true;
    public DeviceState State { get; } = state;

    public static LocalStore Load(string? statePath = null)
    {
        var clear = ProtectedBytes.Transform(File.ReadAllBytes(statePath ?? AppPaths.State), false);
        try
        {
            return new(JsonSerializer.Deserialize<DeviceState>(clear, Firebase.JsonOptions)
                ?? throw new InvalidDataException("Cihaz ayarları okunamadı."), statePath);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Save()
    {
        if (!saveEnabled)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var clear = JsonSerializer.SerializeToUtf8Bytes(State, Firebase.JsonOptions);
        try
        {
            File.WriteAllBytes(path + ".new", ProtectedBytes.Transform(clear, true));
            File.Move(path + ".new", path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void StopSaving() => saveEnabled = false;
}

internal static class AppPaths
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Yuva");
    public static readonly string App = Path.Combine(Root, "app");
    public static readonly string Data = Path.Combine(Root, "data");
    public static string State => Path.Combine(Data, "state.bin");
    public static string Config => Path.Combine(Data, "config.json");
    public static string Exe => Path.Combine(App, "Yuva.exe");
    public static string Watchdog => Path.Combine(App, "Yuva.Watchdog.exe");
    public static bool IsInstalled => File.Exists(State) && File.Exists(Config);
    public static readonly string[] ProgramFiles = ["Yuva.exe", "Yuva.Core.dll", "Yuva.Watchdog.exe"];

    public static void RequireOrdinaryFolders()
    {
        foreach (var directory in new[] { Root, App, Data })
        {
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Yuva kurulum klasörü bir dosya sistemi bağlantısı içeriyor.");
        }
    }

    public static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunPath);
        if (enabled)
            key.SetValue("Yuva", $"\"{Watchdog}\"", RegistryValueKind.String);
        else
            key.DeleteValue("Yuva", throwOnMissingValue: false);
    }

    public static void RemoveData()
    {
        RequireOrdinaryFolders();
        if (!Directory.Exists(Data))
            return;
        File.Delete(State);
        File.Delete(State + ".new");
        File.Delete(Config);
        try { Directory.Delete(Data, recursive: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal static partial class ProtectedBytes
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public nint Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(in Blob input, nint description, nint entropy, nint reserved,
        nint prompt, int flags, out Blob output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(in Blob input, nint description, nint entropy, nint reserved,
        nint prompt, int flags, out Blob output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    public static unsafe byte[] Transform(byte[] bytes, bool encrypt)
    {
        fixed (byte* buffer = bytes)
        {
            var input = new Blob { Size = bytes.Length, Data = (nint)buffer };
            Blob output;
            const int uiForbidden = 1;
            var success = encrypt ? CryptProtectData(in input, 0, 0, 0, 0, uiForbidden, out output) :
                CryptUnprotectData(in input, 0, 0, 0, 0, uiForbidden, out output);
            if (!success)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                return new Span<byte>((void*)output.Data, output.Size).ToArray();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data, output.Size));
                LocalFree(output.Data);
            }
        }
    }
}
