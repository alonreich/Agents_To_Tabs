using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Claude;

public static partial class NodeInstaller
{
    public const string DistUrl = "https://nodejs.org/dist/";

    [GeneratedRegex(@"^v?(\d+\.\d+\.\d+)$")]
    private static partial Regex ExactVersion();

    public static string? Tag(string version) => ExactVersion().Match(version.Trim()) is { Success: true } m ? "v" + m.Groups[1].Value : null;

    public static string Arch(Architecture os) => os == Architecture.Arm64 ? "arm64" : os == Architecture.X86 ? "x86" : "x64";

    public static string? MsiName(string version, Architecture os) => Tag(version) is { } tag ? $"node-{tag}-{Arch(os)}.msi" : null;

    public static string Command(string version) =>
        $"Download {MsiName(version, RuntimeInformation.OSArchitecture) ?? "the Node.js installer"} from nodejs.org, check its SHA-256, then run it";

    public static string? ChecksumFor(string shasums, string fileName)
    {
        foreach (var line in shasums.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim() == fileName && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit)) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    public sealed record Download(string? Path, string? Problem);

    public static async Task<Download> DownloadAsync(string version, Architecture os, string folder, Func<string, Task<byte[]?>> fetch)
    {
        if (Tag(version) is not { } tag || MsiName(version, os) is not { } name) return new(null, "The Node.js version is not valid.");
        var sums = await fetch(DistUrl + tag + "/SHASUMS256.txt");
        if (sums is null) return new(null, "The Node.js checksum list could not be downloaded. Check the internet connection and try again.");
        if (ChecksumFor(System.Text.Encoding.UTF8.GetString(sums), name) is not { } expected) return new(null, $"nodejs.org does not list {name} yet. Try again later.");
        var msi = await fetch(DistUrl + tag + "/" + name);
        if (msi is null) return new(null, "The Node.js installer could not be downloaded. Check the internet connection and try again.");
        if (Convert.ToHexString(SHA256.HashData(msi)).ToLowerInvariant() != expected) return new(null, "The downloaded Node.js installer did not match its published checksum, so it was not run.");
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, msi);
        return new(path, null);
    }

    public static string? ResultProblem(int exitCode) => exitCode switch
    {
        0 or 3010 => null,
        1602 => "The Node.js installer was cancelled. Nothing was changed.",
        1618 => "Another installation is running. Wait for it to finish, then try again.",
        _ => $"The Node.js installer stopped with code {exitCode}. Nothing else was changed. Try again.",
    };
}
