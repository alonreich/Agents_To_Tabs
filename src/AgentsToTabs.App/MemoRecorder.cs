using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AgentsToTabs.App;

public static class MemoRecorder
{
    private const string Alias = "atm_memo";

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendStringW(string command, StringBuilder? returnValue, int returnLength, IntPtr callback);

    private static string? _missionId;
    private static System.Media.SoundPlayer? _player;

    public static string? RecordingFor => _missionId;

    private static bool Send(string command) => mciSendStringW(command, null, 0, IntPtr.Zero) == 0;

    public static bool Start(string missionId)
    {
        Cancel();
        StopPlaying();
        if (!Send($"open new type waveaudio alias {Alias}")) return false;
        Send($"set {Alias} bitspersample 16 samplespersec 16000 channels 1 bytespersec 32000 alignment 2");
        if (!Send($"record {Alias}")) { Send($"close {Alias}"); return false; }
        _missionId = missionId;
        return true;
    }

    public static byte[]? Stop(string missionId, string tempDir)
    {
        if (_missionId != missionId) return null;
        _missionId = null;
        Send($"stop {Alias}");
        Directory.CreateDirectory(tempDir);
        var file = Path.Combine(tempDir, "memo-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            if (!Send($"save {Alias} \"{file}\"")) return null;
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
        finally
        {
            Send($"close {Alias}");
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static void Cancel()
    {
        if (_missionId is null) return;
        _missionId = null;
        Send($"stop {Alias}");
        Send($"close {Alias}");
    }

    public static void Play(byte[] wav)
    {
        StopPlaying();
        _player = new System.Media.SoundPlayer(new MemoryStream(wav));
        _player.Play();
    }

    public static void StopPlaying()
    {
        _player?.Stop();
        _player?.Dispose();
        _player = null;
    }
}
