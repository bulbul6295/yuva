using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Yuva;

internal static class WindowsCore
{
    private const string Library = "Yuva.Core.dll";

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int YuvaCreatePairingCode(StringBuilder code, int codeLength, StringBuilder hash, int hashLength);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int YuvaCaptureJpeg([Out] byte[] data, int capacity, out int written);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int YuvaReadHistory(StringBuilder json, int capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput data);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public int Size;
        public uint Time;
    }

    public static (string Code, string Hash) NewPairingCode()
    {
        var code = new StringBuilder(25);
        var hash = new StringBuilder(65);
        Check(YuvaCreatePairingCode(code, code.Capacity, hash, hash.Capacity));
        return (code.ToString(), hash.ToString());
    }

    public static bool HasRecentInput()
    {
        var input = new LastInput { Size = Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) < 300_000;
    }

    public static string Capture()
    {
        var bytes = new byte[120_000];
        Check(YuvaCaptureJpeg(bytes, bytes.Length, out var written));
        return Convert.ToBase64String(bytes, 0, written);
    }

    public static string History()
    {
        var text = new StringBuilder(48_001);
        Check(YuvaReadHistory(text, text.Capacity));
        return text.ToString();
    }

    public static void Check(int error)
    {
        if (error != 0)
            throw new Win32Exception(error);
    }
}
