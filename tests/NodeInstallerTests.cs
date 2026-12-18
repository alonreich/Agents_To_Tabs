using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AgentsToTabs.Core.Claude;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class NodeInstallerTests
{
    [Fact]
    public void NamesFollowTheNodeDistributionLayout()
    {
        Assert.Equal("v22.11.0", NodeInstaller.Tag("22.11.0"));
        Assert.Null(NodeInstaller.Tag("22.11"));
        Assert.Null(NodeInstaller.Tag("v22.11.0;calc"));
        Assert.Equal("node-v22.11.0-arm64.msi", NodeInstaller.MsiName("v22.11.0", Architecture.Arm64));
        Assert.Equal("node-v22.11.0-x64.msi", NodeInstaller.MsiName("22.11.0", Architecture.X64));
    }

    [Fact]
    public void ChecksumIsReadOnlyForTheExactFile()
    {
        var hash = new string('a', 64);
        var sums = $"{new string('b', 64)}  node-v22.11.0-x64.msi.sig\n{hash}  node-v22.11.0-x64.msi\nnot-a-hash  other.msi";
        Assert.Equal(hash, NodeInstaller.ChecksumFor(sums, "node-v22.11.0-x64.msi"));
        Assert.Null(NodeInstaller.ChecksumFor(sums, "other.msi"));
    }

    [Fact]
    public async Task DownloadKeepsOnlyAMatchingInstaller()
    {
        var folder = Path.Combine(Path.GetTempPath(), "att-node-" + Guid.NewGuid().ToString("N"));
        try
        {
            var msi = new byte[] { 1, 2, 3 };
            var good = Convert.ToHexString(SHA256.HashData(msi)).ToLowerInvariant();
            Task<byte[]?> Fetch(string sum, string url) => Task.FromResult<byte[]?>(url.EndsWith(".txt") ? System.Text.Encoding.UTF8.GetBytes($"{sum}  node-v22.11.0-x64.msi") : msi);
            var bad = await NodeInstaller.DownloadAsync("22.11.0", Architecture.X64, folder, url => Fetch(new string('0', 64), url));
            Assert.Null(bad.Path);
            Assert.Contains("did not match", bad.Problem);
            Assert.False(Directory.Exists(folder));
            var ok = await NodeInstaller.DownloadAsync("22.11.0", Architecture.X64, folder, url => Fetch(good, url));
            Assert.Null(ok.Problem);
            Assert.Equal(msi, File.ReadAllBytes(ok.Path!));
            var missing = await NodeInstaller.DownloadAsync("22.11.0", Architecture.X64, folder, _ => Task.FromResult<byte[]?>(null));
            Assert.Contains("checksum list", missing.Problem);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void InstallerExitCodesAreExplained()
    {
        Assert.Null(NodeInstaller.ResultProblem(0));
        Assert.Null(NodeInstaller.ResultProblem(3010));
        Assert.Contains("cancelled", NodeInstaller.ResultProblem(1602));
        Assert.Contains("code 5", NodeInstaller.ResultProblem(5));
    }
}
