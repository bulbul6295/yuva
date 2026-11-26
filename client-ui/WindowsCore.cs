using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int YuvaListFiles(string directory, StringBuilder json, int capacity);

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

    public static string Files(string directory)
    {
        var text = new StringBuilder(48_001);
        Check(YuvaListFiles(directory, text, text.Capacity));
        return text.ToString();
    }

    public static void Check(int error)
    {
        if (error != 0)
            throw new Win32Exception(error);
    }
}

internal sealed class SiteFilter : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private NamedPipeServerStream? pipe;
    private StreamReader? reader;
    private StreamWriter? writer;
    private int lastMask = -1;
    private bool disposed;

    public bool Enabled => pipe?.IsConnected == true;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);

    public async Task StartAsync(int mask, CancellationToken ct)
    {
        var name = "Yuva.Filter." + Guid.NewGuid().ToString("N");
        await gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ClosePipe();
            var security = new PipeSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 256, 256, security);

            var helperPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Yuva", "Yuva.Filter.exe");
            if (!File.Exists(helperPath))
                throw new FileNotFoundException("Yuva site filtresi yönetici tarafından kurulmalı.");
            var start = new ProcessStartInfo(helperPath)
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            start.ArgumentList.Add(name);
            start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("Site filtresi başlatılamadı.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            await pipe.WaitForConnectionAsync(deadline.Token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) || pid != helper.Id)
                throw new InvalidOperationException("Site filtresi bağlantısı doğrulanamadı.");
            reader = new StreamReader(pipe, Encoding.ASCII, leaveOpen: true);
            writer = new StreamWriter(pipe, Encoding.ASCII, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            await WriteAsync(mask, ct);
        }
        catch
        {
            ClosePipe();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ApplyAsync(int mask, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (Enabled && lastMask != mask)
                await WriteAsync(mask, ct);
        }
        catch
        {
            ClosePipe();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WriteAsync(int mask, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await writer!.WriteLineAsync(mask.ToString(System.Globalization.CultureInfo.InvariantCulture).AsMemory(), timeout.Token);
        var reply = await reader!.ReadLineAsync(timeout.Token);
        if (!int.TryParse(reply, out var error))
            throw new IOException("Site filtresi yanıt vermedi.");
        WindowsCore.Check(error);
        lastMask = mask;
    }

    private void ClosePipe()
    {
        pipe?.Dispose();
        pipe = null;
        reader = null;
        writer = null;
        lastMask = -1;
    }

    public void Disconnect() => ClosePipe();

    public void Dispose()
    {
        disposed = true;
        ClosePipe();
    }
}
