using System.Security.Cryptography;
using System.Text;

namespace AgentsToTabs.Core.Storage;

/// <summary>
/// Authenticated encryption for sensitive persisted content. One AES-256-GCM key per profile
/// (plus a "global" key), each wrapped with Windows DPAPI for the current user.
/// Protects against other ordinary Windows users and offline copies, not same-user malware.
/// </summary>
public sealed class Protector
{
    private readonly string _keysDir;
    private readonly Dictionary<string, byte[]> _keys = new();
    private readonly Lock _lock = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AgentsToTabs.v1");

    public Protector(string keysDir)
    {
        _keysDir = keysDir;
        Directory.CreateDirectory(keysDir);
    }

    public bool HasKey(string scope) => File.Exists(KeyPath(scope));

    private string KeyPath(string scope) => Path.Combine(_keysDir, $"{scope}.key");

    private byte[] Key(string scope)
    {
        lock (_lock)
        {
            if (_keys.TryGetValue(scope, out var k)) return k;
            var path = KeyPath(scope);
            if (File.Exists(path))
            {
                k = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            }
            else
            {
                k = RandomNumberGenerator.GetBytes(32);
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, ProtectedData.Protect(k, Entropy, DataProtectionScope.CurrentUser));
                File.Move(tmp, path, overwrite: false);
            }
            _keys[scope] = k;
            return k;
        }
    }

    public void DeleteKey(string scope)
    {
        lock (_lock)
        {
            _keys.Remove(scope);
            var p = KeyPath(scope);
            if (File.Exists(p)) File.Delete(p);
        }
    }

    public byte[] Encrypt(string scope, ReadOnlySpan<byte> plain)
    {
        var key = Key(scope);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var output = new byte[1 + 12 + 16 + cipher.Length];
        output[0] = 1;
        nonce.CopyTo(output, 1);
        tag.CopyTo(output, 13);
        cipher.CopyTo(output, 29);
        return output;
    }

    public byte[] Decrypt(string scope, ReadOnlySpan<byte> data)
    {
        if (data.Length < 29 || data[0] != 1) throw new CryptographicException("Unknown envelope version.");
        var key = Key(scope);
        var plain = new byte[data.Length - 29];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(data.Slice(1, 12), data[29..], data.Slice(13, 16), plain);
        return plain;
    }

    public string ProtectString(string scope, string text) =>
        text.Length == 0 ? "" : Convert.ToBase64String(Encrypt(scope, Encoding.UTF8.GetBytes(text)));

    public string UnprotectString(string scope, string data) =>
        string.IsNullOrEmpty(data) ? "" : Encoding.UTF8.GetString(Decrypt(scope, Convert.FromBase64String(data)));

    /// <summary>DPAPI-only wrapping for secrets such as API keys (never sent to the renderer).</summary>
    public static string ProtectSecret(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    public static string UnprotectSecret(string data) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data), Entropy, DataProtectionScope.CurrentUser));
}
