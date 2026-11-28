using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Yuva;

internal readonly record struct BrowserProxySettings(uint Flags, string? ScriptUrl)
{
    public const uint Direct = 1;
    public const uint UseScript = 4;
    public const uint AutoDetect = 8;
    public const uint YuvaFlags = Direct | UseScript;
    public bool AcceptsFilter => (Flags & ~(Direct | AutoDetect)) == 0 && ScriptUrl is null;
    public bool UsesOnlyScript(string? url) =>
        url is not null && ScriptUrl == url && (Flags & ~Direct) == UseScript;
    public bool SameConnectionOptions(BrowserProxySettings other) =>
        ScriptUrl == other.ScriptUrl && (Flags & ~Direct) == (other.Flags & ~Direct);
}

internal static class WindowsBrowserProxy
{
    private const uint PerConnection = 75;
    private const uint ConnectionFlags = 1;
    private const uint ScriptUrl = 4;
    private const uint ConnectionFlagsUi = 10;
    private const uint SettingsChanged = 39;
    private const uint Refresh = 37;
    private const uint ProxySettingsChanged = 95;

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OptionList
    {
        public uint Size;
        public nint ConnectionName;
        public uint Count;
        public uint ErrorIndex;
        public Option* Options;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Option
    {
        public uint Id;
        public nint Value;
    }

    [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Query(nint handle, uint option, ref OptionList value, ref uint size);

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Set(nint handle, uint option, ref OptionList value, uint size);

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Notify(nint handle, uint option, nint value, uint size);

    [DllImport("winhttp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WinHttpDetectAutoProxyConfigUrl(uint flags, out nint url);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint memory);

    public static unsafe BrowserProxySettings Read()
    {
        var options = stackalloc Option[2];
        options[0] = new Option { Id = ConnectionFlagsUi };
        options[1] = new Option { Id = ScriptUrl };
        var list = new OptionList { Size = (uint)sizeof(OptionList), Count = 2, Options = options };
        uint size = list.Size;
        try
        {
            if (!Query(0, PerConnection, ref list, ref size))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows proxy ayarları okunamadı.");
            string? scriptUrl = Marshal.PtrToStringUni(options[1].Value);
            return new BrowserProxySettings((uint)options[0].Value, string.IsNullOrEmpty(scriptUrl) ? null : scriptUrl);
        }
        finally
        {
            if (options[1].Value != 0)
                GlobalFree(options[1].Value);
        }
    }

    public static unsafe void Write(BrowserProxySettings settings)
    {
        var url = Marshal.StringToHGlobalUni(settings.ScriptUrl ?? "");
        try
        {
            var options = stackalloc Option[2];
            options[0] = new Option { Id = ConnectionFlags, Value = (nint)settings.Flags };
            options[1] = new Option { Id = ScriptUrl, Value = url };
            var list = new OptionList { Size = (uint)sizeof(OptionList), Count = 2, Options = options };
            if (!Set(0, PerConnection, ref list, list.Size))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows proxy ayarları kaydedilemedi.");
            Notify(0, SettingsChanged, 0, 0);
            Notify(0, ProxySettingsChanged, 0, 0);
            Notify(0, Refresh, 0, 0);
        }
        finally { Marshal.FreeHGlobal(url); }
    }

    public static bool IsManaged()
    {
        const string connectionPolicy = @"SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings";
        const string proxyPolicy = @"SOFTWARE\Policies\Microsoft\Internet Explorer\Control Panel";
        using var connection = Registry.LocalMachine.OpenSubKey(connectionPolicy);
        using var machine = Registry.LocalMachine.OpenSubKey(proxyPolicy);
        using var user = Registry.CurrentUser.OpenSubKey(proxyPolicy);
        return connection?.GetValue("ProxySettingsPerUser") is 0 ||
            machine?.GetValue("Proxy") is 1 || user?.GetValue("Proxy") is 1;
    }

    public static bool NetworkUsesAutoProxy()
    {
        var detected = WinHttpDetectAutoProxyConfigUrl(3, out var url);
        if (url != 0)
            GlobalFree(url);
        return detected;
    }
}
