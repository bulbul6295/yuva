using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Yuva;

internal sealed class ScopedFileBrowser
{
    private const int MaxPathLength = 2048;
    private const int MaxDepth = 16;
    private const int MaxEntries = 128;
    private const int MaxScannedEntries = 2048;
    private const int MaxTokens = 2048;
    private const int WireLimit = 47_900;
    private const int PreviewBytes = 16 * 1024;
    private const int PreviewCharacters = 7000;
    private const int TokenLifetime = 5 * 60 * 1000;
    private const FileAttributes RestrictedAttributes = FileAttributes.Hidden | FileAttributes.System |
        FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Encrypted;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();
    private static readonly HashSet<string> RestrictedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "AppData", "ProgramData", "Windows", "Windows.old", "Program Files", "Program Files (x86)",
        "System Volume Information", "Local Settings", "Application Data", "Login Data", "Local State",
        "credential", "credentials", "password", "passwords", "parola", "parolalar", "passwd", "shadow",
        "secret", "secrets", "cookie", "cookies", "apikey", "apikeys", "tokens", "keychain", "privatekey",
        "api key", "private key", "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "ntuser"
    };
    private readonly object gate = new();
    private readonly Dictionary<string, BrowseToken> tokens = new(StringComparer.Ordinal);
    private readonly Queue<string> issued = new();
    private string? activeRoot;
    private FileIdentity? activeRootIdentity;

    private sealed record BrowseToken(string[] Segments, bool IsDirectory, long Expires);
    private sealed record Crumb(string Name, string? EntryId);
    private sealed record Item(string Name, string EntryId, bool IsDirectory, long Size, long? ModifiedAt, bool CanPreview);
    private sealed record DirectoryResult(string Kind, string Name, Crumb[] Breadcrumbs, List<Item> Entries, bool Truncated);
    private sealed record Entry(string Name, bool IsDirectory, long Size, long? ModifiedAt);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInformation
    {
        public FileAttributes Attributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerial;
        public uint SizeHigh;
        public uint SizeLow;
        public uint NumberOfLinks;
        public uint IndexHigh;
        public uint IndexLow;
    }

    private readonly record struct FileIdentity(uint Volume, uint IndexHigh, uint IndexLow);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenFile(string name, uint access, FileShare share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPath(SafeFileHandle handle, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, byte* buffer, uint size);

    private sealed class PathLease : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        public SafeFileHandle Target => handles[^1];
        public FileIdentity RootIdentity { get; set; }
        public string RootPath { get; set; } = "";
        public void Add(SafeFileHandle handle) => handles.Add(handle);

        public void Dispose()
        {
            for (var index = handles.Count - 1; index >= 0; index--)
                handles[index].Dispose();
        }
    }

    public static string ApproveRoot(string path)
    {
        var full = NormalizeRoot(path);
        using var lease = OpenPath(full, [], directory: true);
        return lease.RootPath;
    }

    public void Clear()
    {
        lock (gate)
        {
            tokens.Clear();
            issued.Clear();
            activeRoot = null;
            activeRootIdentity = null;
        }
    }

    public string Read(string approvedRoot, string action, string? entryId)
    {
        if (action is not ("list" or "preview") || (entryId is null && action == "preview"))
            return Error("Bu dosya isteği geçerli değil.");

        lock (gate)
        {
            try
            {
                var root = NormalizeRoot(approvedRoot);
                if (!string.Equals(root, activeRoot, StringComparison.Ordinal))
                {
                    Clear();
                    activeRoot = root;
                }

                var directory = action == "list";
                string[] segments = [];
                if (entryId is not null)
                {
                    if (entryId.Length != 32 || !tokens.TryGetValue(entryId, out var entry) ||
                        entry.Expires <= Environment.TickCount64 || entry.IsDirectory != directory)
                        return Error("Bu öğenin bağlantısı artık geçerli değil. İzinli klasörü yeniden aç.");
                    segments = entry.Segments;
                }

                using var lease = OpenPath(root, segments, directory);
                if (activeRootIdentity is { } existing && lease.RootIdentity != existing)
                {
                    tokens.Clear();
                    issued.Clear();
                    return Error("İzinli klasör değişti. Windows’taki Yuva ayarlarından klasörü yeniden seç.");
                }
                activeRootIdentity = lease.RootIdentity;
                var rootName = Path.GetFileName(lease.RootPath);
                return directory ? List(lease.Target, rootName, segments) : Preview(lease.Target, segments[^1]);
            }
            catch (DecoderFallbackException)
            {
                return Error("Bu dosya desteklenen bir düz metin kodlamasında değil.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or Win32Exception or System.Security.SecurityException)
            {
                return Error("Öğe izinli klasörde açılamadı. Cihazdaki klasör iznini ve öğenin durumunu kontrol et.");
            }
        }
    }

    private string List(SafeFileHandle handle, string rootName, string[] segments)
    {
        var crumbs = new Crumb[segments.Length + 1];
        crumbs[0] = new Crumb(rootName, null);
        for (var index = 0; index < segments.Length; index++)
            crumbs[index + 1] = new Crumb(segments[index], AddToken(segments[..(index + 1)], true));

        var entries = new List<Item>();
        var listing = new DirectoryResult("directory", crumbs[^1].Name, crumbs, entries, false);
        var available = WireLimit - Encode(listing).Length;
        var (raw, truncated) = Scan(handle);
        foreach (var entry in raw.OrderByDescending(item => item.IsDirectory).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (segments.Length == MaxDepth && entry.IsDirectory)
            {
                truncated = true;
                continue;
            }
            var next = new Item(entry.Name, AddToken([.. segments, entry.Name], entry.IsDirectory),
                entry.IsDirectory, entry.Size, entry.ModifiedAt, !entry.IsDirectory && IsTextFile(entry.Name));
            var length = JsonSerializer.Serialize(next, Json).Length + 1;
            if (length > available)
            {
                truncated = true;
                break;
            }
            entries.Add(next);
            available -= length;
        }
        return Encode(listing with { Truncated = truncated });
    }

    private string AddToken(string[] segments, bool directory)
    {
        while (issued.TryPeek(out var oldest) &&
            (tokens.Count >= MaxTokens || tokens[oldest].Expires <= Environment.TickCount64))
            tokens.Remove(issued.Dequeue());
        var id = Guid.NewGuid().ToString("N");
        tokens.Add(id, new BrowseToken(segments, directory, Environment.TickCount64 + TokenLifetime));
        issued.Enqueue(id);
        return id;
    }

    private static unsafe (List<Entry> Items, bool Truncated) Scan(SafeFileHandle directory)
    {
        // FILE_FULL_DIR_INFO ends with a flexible UTF-16 name at byte 68.
        const int fileFullDirectoryInfo = 14;
        const int nameOffset = 68;
        const int noMoreFiles = 18;
        var buffer = new byte[32 * 1024];
        var items = new List<Entry>();
        var scanned = 0;
        fixed (byte* start = buffer)
        {
            while (GetFileInformationByHandleEx(directory, fileFullDirectoryInfo, start, (uint)buffer.Length))
            {
                var offset = 0;
                while (true)
                {
                    var row = start + offset;
                    var next = *(uint*)row;
                    var attributes = (FileAttributes)(*(uint*)(row + 56));
                    var nameBytes = *(uint*)(row + 60);
                    if (nameBytes > 510 || nameBytes % 2 != 0 || nameBytes > buffer.Length - offset - nameOffset)
                        throw new IOException("Klasör bilgisi geçersiz.");

                    var name = new string((char*)(row + nameOffset), 0, (int)nameBytes / 2);
                    if ((attributes & RestrictedAttributes) == 0 && IsSafeName(name))
                    {
                        var isDirectory = (attributes & FileAttributes.Directory) != 0;
                        var fileTime = *(long*)(row + 24);
                        var size = isDirectory ? 0 : Math.Max(0, *(long*)(row + 40));
                        var modifiedAt = fileTime is >= 0 and <= 2_650_467_743_999_999_999
                            ? (fileTime - 116_444_736_000_000_000) / 10_000 : (long?)null;
                        if (items.Count == MaxEntries)
                            return (items, true);
                        items.Add(new Entry(name, isDirectory, size, modifiedAt));
                    }
                    if (++scanned == MaxScannedEntries)
                        return (items, true);
                    if (next == 0)
                        break;
                    if (next < nameOffset + nameBytes || next > buffer.Length - offset - nameOffset)
                        throw new IOException("Klasör satırı geçersiz.");
                    offset += (int)next;
                }
            }
        }
        if (Marshal.GetLastWin32Error() != noMoreFiles)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return (items, false);
    }

    private static string Preview(SafeFileHandle handle, string name)
    {
        if (!IsTextFile(name))
            return Error("Bu dosya türü için önizleme yok. TXT, MD ve CSV dosyaları açılabilir.");
        using var stream = new FileStream(handle, FileAccess.Read);
        var buffer = new byte[PreviewBytes + 1];
        var count = stream.ReadAtLeast(buffer, buffer.Length, false);
        var truncated = count > PreviewBytes;
        ReadOnlySpan<byte> input = buffer.AsSpan(0, Math.Min(count, PreviewBytes));
        Encoding encoding = new UTF8Encoding(false, true);
        if (input.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            input = input[3..];
        else if (input.StartsWith(new byte[] { 0xff, 0xfe }))
        {
            encoding = new UnicodeEncoding(false, true, true);
            input = input[2..];
        }
        else if (input.StartsWith(new byte[] { 0xfe, 0xff }))
        {
            encoding = new UnicodeEncoding(true, true, true);
            input = input[2..];
        }
        var chars = new char[encoding.GetMaxCharCount(input.Length)];
        encoding.GetDecoder().Convert(input, chars, flush: !truncated, out _, out var decoded, out _);
        var text = new string(chars, 0, Math.Min(decoded, PreviewCharacters));
        if (text.Length > 0 && char.IsHighSurrogate(text[^1]))
            text = text[..^1];
        if (text.Any(value => char.IsControl(value) && value is not ('\r' or '\n' or '\t')))
            return Error("Bu dosya düz metin olarak okunamadı.");
        return Encode(new { kind = "preview", name, text, truncated = truncated || decoded > text.Length });
    }

    private static PathLease OpenPath(string root, string[] segments, bool directory)
    {
        const uint readAttributes = 0x80;
        const uint listDirectory = 0x01;
        const uint genericRead = 0x80000000;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        var chain = new PathLease();
        var volume = root[..3];
        var rootSegments = root[3..].Split('\\');
        string[] names = [.. rootSegments, .. segments];
        var path = volume;
        var resolved = new StringBuilder(MaxPathLength + 8);
        try
        {
            for (var index = -1; index < names.Length; index++)
            {
                if (index >= 0)
                    path = Path.Join(path, names[index]);
                if (path.Length > MaxPathLength)
                    throw new UnauthorizedAccessException();
                var target = index == names.Length - 1;
                var expectDirectory = !target || directory;
                var access = target ? expectDirectory ? readAttributes | listDirectory : genericRead : readAttributes;
                var flags = openReparsePoint | (expectDirectory ? backupSemantics : 0);
                var extended = @"\\?\" + path;
                var handle = OpenFile(extended, access, FileShare.ReadWrite, 0, openExisting, flags, 0);
                chain.Add(handle);
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information) ||
                    (information.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    ((information.Attributes & FileAttributes.Directory) != 0) != expectDirectory ||
                    (index >= rootSegments.Length - 1 && (information.Attributes & RestrictedAttributes) != 0) ||
                    (!expectDirectory && information.NumberOfLinks != 1))
                    throw new UnauthorizedAccessException("İzinli klasör veya öğe güvenli biçimde açılamadı.");

                var length = GetFinalPath(handle, resolved, (uint)resolved.Capacity, 0);
                if (length == 0 || length >= resolved.Capacity ||
                    !string.Equals(resolved.ToString(), extended, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("İzinli klasör yolu bir bağlantıya yönlendiriliyor.");

                if (index == rootSegments.Length - 1)
                {
                    chain.RootIdentity = new(information.VolumeSerial, information.IndexHigh, information.IndexLow);
                    chain.RootPath = resolved.ToString()[4..];
                }
            }
            return chain;
        }
        catch
        {
            chain.Dispose();
            throw;
        }
    }

    private static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length is < 4 or > MaxPathLength ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.AsSpan(2).IndexOf(':') >= 0)
            throw new UnauthorizedAccessException("Sabit diskte yerel bir klasör seç.");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var profiles = Path.GetDirectoryName(profile);
        if (root.Length <= 3 || new DriveInfo(root[..3]).DriveType != DriveType.Fixed ||
            !root[3..].Split('\\').All(IsSafeName) ||
            (!string.IsNullOrEmpty(profile) && IsInside(profile, root)) ||
            (!string.IsNullOrEmpty(profiles) && IsInside(root, profiles) && !IsInside(root, profile)))
            throw new UnauthorizedAccessException("Sürücü, kullanıcı profili veya sistem klasörü paylaşılamaz. Belgeler gibi belirli bir klasör seç.");

        foreach (var folder in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            var protectedPath = Environment.GetFolderPath(folder);
            if (!string.IsNullOrEmpty(protectedPath) && (IsInside(root, protectedPath) || IsInside(protectedPath, root)))
                throw new UnauthorizedAccessException("Sistem veya uygulama klasörü paylaşılamaz.");
        }
        return root;
    }

    private static bool IsInside(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + "\\", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeName(string name)
    {
        if (name.Length == 0 || name[0] == '.' || name[^1] is '.' or ' ' ||
            name.AsSpan().IndexOfAny(InvalidNameCharacters) >= 0 || RestrictedNames.Contains(name))
            return false;
        var stem = Path.GetFileNameWithoutExtension(name);
        return !RestrictedNames.Contains(stem) &&
            !stem.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries).Any(RestrictedNames.Contains);
    }

    private static bool IsTextFile(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".txt" or ".md" or ".csv";

    private static string Error(string message) => Encode(new { kind = "error", message });
    private static string Encode<T>(T item) => JsonSerializer.Serialize(new[] { item }, Json);
}
