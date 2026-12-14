using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AgentsToTabs.Core.Domain;

public sealed record PathVerdict(bool Inside, string? Canonical, string? Reason);

/// <summary>
/// Canonical path checks. Denies device paths, alternate data streams, UNC/mapped ambiguity and links that
/// resolve outside the root. Resolves the final target through the file system where the path exists.
/// </summary>
public static class PathPolicy
{
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Replace('/', '\\'));
        return full.Length > 3 ? full.TrimEnd('\\') : full;
    }

    public static PathVerdict Check(string candidate, IReadOnlyCollection<string> roots, string? cwd = null)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return new(false, null, "Empty path");
        var raw = candidate.Trim().Trim('"');
        if (raw.StartsWith(@"\\?\") || raw.StartsWith(@"\\.\") || raw.StartsWith("//?/") || raw.StartsWith("//./"))
            return new(false, null, "Device paths are not supported");
        // Git Bash style /c/Users/... → C:\Users\...
        if (raw.Length >= 3 && raw[0] == '/' && char.IsLetter(raw[1]) && raw[2] == '/')
            raw = $"{char.ToUpperInvariant(raw[1])}:\\{raw[3..]}";
        if (raw.StartsWith('~'))
            raw = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + raw[1..];
        var afterDrive = raw.Length > 2 && raw[1] == ':' ? raw[2..] : raw;
        if (afterDrive.Contains(':')) return new(false, null, "Alternate data streams are not supported");
        string full;
        try
        {
            full = Path.IsPathRooted(raw) ? Normalize(raw) : Normalize(Path.Combine(cwd ?? roots.First(), raw));
        }
        catch (Exception e)
        {
            return new(false, null, "Invalid path: " + e.Message);
        }
        if (full.StartsWith(@"\\")) return new(false, full, "Network paths are outside the project boundary");

        var resolved = ResolveFinal(full) ?? full;
        foreach (var root in roots)
        {
            var r = ResolveFinal(Normalize(root)) ?? Normalize(root);
            if (IsUnder(resolved, r)) return new(true, resolved, null);
        }
        return new(false, resolved, "Outside the project folder");
    }

    public static bool IsUnder(string path, string root) =>
        string.Equals(path, root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root.EndsWith('\\') ? root : root + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves junctions/symlinks for the deepest existing ancestor and re-appends the remainder,
    /// so a link inside the project that points outside is detected.
    /// </summary>
    public static string? ResolveFinal(string full)
    {
        try
        {
            var existing = full;
            var rest = new Stack<string>();
            while (!Directory.Exists(existing) && !File.Exists(existing))
            {
                var parent = Path.GetDirectoryName(existing);
                if (parent is null) return null;
                rest.Push(Path.GetFileName(existing));
                existing = parent;
            }
            var final = FinalPath(existing) ?? existing;
            foreach (var r in rest) final = Path.Combine(final, r);
            return final;
        }
        catch
        {
            return null;
        }
    }

    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char[] buf, uint len, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

    [StructLayout(LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes; public long Created; public long Accessed; public long Written;
        public uint VolumeSerial; public uint SizeHigh; public uint SizeLow; public uint Links; public uint IndexHigh; public uint IndexLow;
    }

    private static SafeFileHandle Open(string path) =>
        CreateFileW(path, 0, 7, IntPtr.Zero, 3, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

    public static string? FinalPath(string path)
    {
        using var h = Open(path);
        if (h.IsInvalid) return null;
        var buf = new char[1024];
        var n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n == 0 || n >= buf.Length) return null;
        var s = new string(buf, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\")) return @"\\" + s[8..];
        if (s.StartsWith(@"\\?\")) return s[4..];
        return s;
    }

    /// <summary>Stable folder/file identity: volume serial + file index. Detects moved folders and reused paths.</summary>
    public static string? Identity(string path)
    {
        using var h = Open(path);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var info)) return null;
        return $"{info.VolumeSerial:X8}-{info.IndexHigh:X8}{info.IndexLow:X8}";
    }

    public static bool IsNetworkOrRemovable(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Normalize(path));
            if (root is null || root.StartsWith(@"\\")) return true;
            var d = new DriveInfo(root);
            return d.DriveType is DriveType.Network or DriveType.Removable;
        }
        catch { return true; }
    }
}
