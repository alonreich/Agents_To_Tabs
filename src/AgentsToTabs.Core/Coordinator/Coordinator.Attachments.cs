using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record ImageAttachment(string MediaType, byte[] Data);

public sealed partial class Coordinator
{
    public const int MaxImageBytes = 5 * 1024 * 1024;
    public const int MaxImagesPerMessage = 8;
    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

    private string AttachmentDir => Path.Combine(Paths.Root, "attachments");
    private string AttachmentPath(string id) => Path.Combine(AttachmentDir, id + ".bin");

    public static string? SniffImage(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? "image/png"
        : b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length >= 6 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8' ? "image/gif"
        : b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp"
        : null;

    public OpResult AddAttachment(string missionId, string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return OpResult.Fail("No image.");
        if (base64.Length > MaxImageBytes / 3 * 4 + 8) return OpResult.Fail("The image is larger than 5 MB.");
        byte[] data;
        try { data = Convert.FromBase64String(base64); } catch (FormatException) { return OpResult.Fail("This image could not be read."); }
        if (data.Length > MaxImageBytes) return OpResult.Fail("The image is larger than 5 MB.");
        var type = SniffImage(data);
        if (type is null || !ImageTypes.Contains(type)) return OpResult.Fail("Only PNG, JPEG, GIF and WebP images can be attached.");
        string accountId;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            accountId = m.AccountId;
        }
        var id = Ids.New("img");
        Directory.CreateDirectory(AttachmentDir);
        var sealedBytes = Protector.Encrypt(DraftScope(accountId), [.. System.Text.Encoding.ASCII.GetBytes(missionId + "\n"), .. data]);
        File.WriteAllBytes(AttachmentPath(id), sealedBytes);
        return OpResult.Success(id, type);
    }

    internal ImageAttachment? ReadAttachment(string id, string missionId, string accountId)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^img[_-]?[A-Za-z0-9]+$")) return null;
        try
        {
            var plain = Protector.Decrypt(DraftScope(accountId), File.ReadAllBytes(AttachmentPath(id)));
            var nl = Array.IndexOf(plain, (byte)'\n');
            if (nl < 0 || System.Text.Encoding.ASCII.GetString(plain, 0, nl) != missionId) return null;
            var data = plain[(nl + 1)..];
            return SniffImage(data) is { } t ? new(t, data) : null;
        }
        catch { return null; }
    }

    internal void DeleteAttachments(IEnumerable<string>? ids)
    {
        if (ids is null) return;
        foreach (var id in ids)
            if (System.Text.RegularExpressions.Regex.IsMatch(id, "^img[_-]?[A-Za-z0-9]+$"))
                try { File.Delete(AttachmentPath(id)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void SweepAttachments(TimeSpan olderThan)
    {
        HashSet<string> keep;
        lock (_gate) keep = Queue.Values.Where(q => q.Attachments is { Count: > 0 } && q.State is not (QueueState.Finished or QueueState.Canceled)).SelectMany(q => q.Attachments!).ToHashSet();
        if (!Directory.Exists(AttachmentDir)) return;
        foreach (var f in Directory.EnumerateFiles(AttachmentDir, "*.bin"))
            if (!keep.Contains(Path.GetFileNameWithoutExtension(f)) && DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > olderThan)
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
