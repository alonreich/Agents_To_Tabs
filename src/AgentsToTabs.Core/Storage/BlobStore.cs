using System.IO.Compression;
using System.Security.Cryptography;

namespace AgentsToTabs.Core.Storage;

/// <summary>
/// Immutable file versions: SHA-256 content addressing, per-account dedup, Brotli compression,
/// per-profile authenticated encryption. Written and verified before a reference is committed.
/// </summary>
public sealed class BlobStore
{
    private readonly AppPaths _paths;
    private readonly Db _db;
    private readonly Protector _protector;

    public BlobStore(AppPaths paths, Db db, Protector protector)
    {
        _paths = paths;
        _db = db;
        _protector = protector;
    }

    public static string Hash(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private string BlobPath(string accountId, string hash) =>
        Path.Combine(_paths.AccountBlobs(accountId), hash[..2], hash + ".bin");

    public bool Exists(string accountId, string hash) =>
        _db.Scalar("SELECT 1 FROM blobs WHERE account_id=$a AND hash=$h", ("$a", accountId), ("$h", hash)) is not null
        && File.Exists(BlobPath(accountId, hash));

    /// <summary>Stores content, returns its hash. Extends blob expiry to cover the new reference.</summary>
    public string Put(string accountId, ReadOnlySpan<byte> content, DateTimeOffset expires)
    {
        var hash = Hash(content);
        var path = BlobPath(accountId, hash);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var ms = new MemoryStream();
            using (var br = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true)) br.Write(content);
            var enc = _protector.Encrypt("blob-" + accountId, ms.ToArray());
            var tmp = Path.Combine(_paths.Staging, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllBytes(tmp, enc);
            // Verify before committing the reference.
            var check = Read(tmp, accountId);
            if (Hash(check) != hash) { File.Delete(tmp); throw new IOException("Blob verification failed."); }
            try { File.Move(tmp, path, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { File.Delete(tmp); }
        }
        var stored = new FileInfo(path).Length;
        _db.Exec("INSERT INTO blobs(account_id,hash,size,stored,created,expires) VALUES($a,$h,$s,$st,$c,$e) " +
                 "ON CONFLICT(account_id,hash) DO UPDATE SET expires=MAX(expires,$e)",
            ("$a", accountId), ("$h", hash), ("$s", content.Length), ("$st", stored),
            ("$c", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ("$e", expires.ToUnixTimeMilliseconds()));
        return hash;
    }

    public byte[]? Get(string accountId, string hash)
    {
        var path = BlobPath(accountId, hash);
        if (!File.Exists(path)) return null;
        var data = Read(path, accountId);
        if (Hash(data) != hash) throw new InvalidDataException($"Checksum mismatch for version {hash[..8]}.");
        return data;
    }

    private byte[] Read(string path, string accountId)
    {
        var plain = _protector.Decrypt("blob-" + accountId, File.ReadAllBytes(path));
        using var br = new BrotliStream(new MemoryStream(plain), CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        br.CopyTo(outMs);
        return outMs.ToArray();
    }

    public void SetProtected(string accountId, string hash, bool value) =>
        _db.Exec("UPDATE blobs SET protected=$p WHERE account_id=$a AND hash=$h",
            ("$p", value ? 1 : 0), ("$a", accountId), ("$h", hash));

    public void Remove(string accountId, string hash)
    {
        var path = BlobPath(accountId, hash);
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { /* locked: retried next cleanup */ }
        _db.Exec("DELETE FROM blobs WHERE account_id=$a AND hash=$h", ("$a", accountId), ("$h", hash));
    }

    public long StoredBytes() => Convert.ToInt64(_db.Scalar("SELECT COALESCE(SUM(stored),0) FROM blobs"));
}
