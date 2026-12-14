namespace AgentsToTabs.Core.Terminal;

public interface ITerminal : IDisposable
{
    int ProcessId { get; }
    bool TerminalLineDirty { get; }
    event Action<OutputChunk>? Output;
    event Action<int?>? ExitedEvent;
    (byte[] Data, long LastSeq, bool Truncated) Snapshot();
    List<OutputChunk>? Since(long seq);
    void WriteUserInput(string data);
    bool SubmitPrompt(string text, Func<bool> safeToEnter);
    void Interrupt();
    void Resize(short cols, short rows);
    Task<bool> ShutdownAsync(TimeSpan grace);
    void Kill();
}
