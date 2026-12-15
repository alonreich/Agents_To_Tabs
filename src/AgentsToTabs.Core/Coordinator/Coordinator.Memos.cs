using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public const int MaxMemoSeconds = 120;
    public const int MaxMemoBytes = 8 * 1024 * 1024;

    private string MemoDir => Path.Combine(Paths.Root, "memos");
    private string MemoPath(string missionId) => Path.Combine(MemoDir, missionId + ".bin");

    public static double? WaveSeconds(ReadOnlySpan<byte> b)
    {
        if (b.Length < 44 || b[0] != 'R' || b[1] != 'I' || b[2] != 'F' || b[3] != 'F' || b[8] != 'W' || b[9] != 'A' || b[10] != 'V' || b[11] != 'E') return null;
        var byteRate = BitConverter.ToUInt32(b.Slice(28, 4));
        if (byteRate == 0) return null;
        return (b.Length - 44) / (double)byteRate;
    }

    public OpResult SaveMemo(string missionId, byte[]? wav)
    {
        if (wav is null || wav.Length == 0) return OpResult.Fail("Nothing was recorded. Check that Windows lets desktop apps use the microphone.");
        if (wav.Length > MaxMemoBytes) return OpResult.Fail("The memo is too long.");
        if (WaveSeconds(wav) is not { } seconds) return OpResult.Fail("The recording could not be read.");
        if (seconds < 0.3) return OpResult.Fail("The memo was too short. Hold on a moment longer before you stop.");
        if (seconds > MaxMemoSeconds + 5) return OpResult.Fail("The memo is longer than 2 minutes.");
        string accountId;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            accountId = m.AccountId;
        }
        Directory.CreateDirectory(MemoDir);
        File.WriteAllBytes(MemoPath(missionId), Protector.Encrypt(DraftScope(accountId), [.. System.Text.Encoding.ASCII.GetBytes(missionId + "\n"), .. wav]));
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            m.NoteMemoSeconds = seconds;
            m.NoteMemoAt = Now;
            SaveMission(m);
            LogEvent("memo", m.AccountId, m.Id, null, new { seconds = Math.Round(seconds, 1) });
        }
        Changed();
        return OpResult.Success(data: Math.Round(seconds, 1));
    }

    public byte[]? ReadMemo(string missionId)
    {
        string accountId;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || m.NoteMemoSeconds <= 0) return null;
            accountId = m.AccountId;
        }
        try
        {
            var plain = Protector.Decrypt(DraftScope(accountId), File.ReadAllBytes(MemoPath(missionId)));
            var nl = Array.IndexOf(plain, (byte)'\n');
            if (nl < 0 || System.Text.Encoding.ASCII.GetString(plain, 0, nl) != missionId) return null;
            var data = plain[(nl + 1)..];
            return WaveSeconds(data) is null ? null : data;
        }
        catch { return null; }
    }

    public OpResult DeleteMemo(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (m.NoteMemoSeconds <= 0) return OpResult.Success();
            m.NoteMemoSeconds = 0;
            m.NoteMemoAt = null;
            SaveMission(m);
            LogEvent("memo", m.AccountId, m.Id, null, new { removed = true });
        }
        try { File.Delete(MemoPath(missionId)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Changed();
        return OpResult.Success();
    }
}
