using System.Text;

namespace AgentsToTabs.Core.Terminal;

public sealed record OutputChunk(long Seq, byte[] Data);

/// <summary>
/// One supervised terminal worker per live conversation: ordered output with sequence numbers, separate input
/// and output workers, bounded scrollback for view snapshots, explicit resize and controlled shutdown.
/// Stored output is only ever replayed into a view's renderer, never into the live terminal input.
/// </summary>
public sealed class TerminalWorker : IDisposable
{
    private readonly ConPtyProcess _pty;
    private readonly Thread _reader;
    private readonly Lock _bufLock = new();
    private readonly LinkedList<OutputChunk> _buffer = new();
    private long _bufferBytes;
    private long _seq;
    private readonly long _maxBufferBytes;
    private readonly Lock _writeLock = new();
    private int _disposed;

    public string RunId { get; }
    public int ProcessId => _pty.ProcessId;
    public long ProcessStartTime => _pty.StartTime;
    public short Cols { get; private set; }
    public short Rows { get; private set; }
    public DateTimeOffset LastOutput { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastInput { get; private set; } = DateTimeOffset.MinValue;
    public long TotalOutputBytes { get; private set; }
    /// <summary>True when the user has typed in the terminal since the last Enter (an unsent native line may exist).</summary>
    public bool TerminalLineDirty { get; private set; }
    public bool Exited { get; private set; }
    public int? ExitCode { get; private set; }

    public event Action<OutputChunk>? Output;
    public event Action<int?>? ExitedEvent;

    private TerminalWorker(string runId, ConPtyProcess pty, short cols, short rows, long maxBufferBytes)
    {
        RunId = runId;
        _pty = pty;
        Cols = cols;
        Rows = rows;
        _maxBufferBytes = maxBufferBytes;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = $"pty-out-{runId}" };
    }

    public static TerminalWorker Start(string runId, string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env,
        short cols = 120, short rows = 32, long maxBufferBytes = 4 * 1024 * 1024)
    {
        var pty = ConPtyProcess.Start(exe, args, cwd, env, cols, rows);
        var w = new TerminalWorker(runId, pty, cols, rows, maxBufferBytes);
        w._reader.Start();
        return w;
    }

    private void ReadLoop()
    {
        var buf = new byte[16 * 1024];
        try
        {
            while (true)
            {
                var n = _pty.Output.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                var data = buf.AsSpan(0, n).ToArray();
                OutputChunk chunk;
                lock (_bufLock)
                {
                    chunk = new OutputChunk(++_seq, data);
                    _buffer.AddLast(chunk);
                    _bufferBytes += n;
                    while (_bufferBytes > _maxBufferBytes && _buffer.First is { } first)
                    {
                        _bufferBytes -= first.Value.Data.Length;
                        _buffer.RemoveFirst();
                    }
                }
                TotalOutputBytes += n;
                LastOutput = DateTimeOffset.UtcNow;
                try { Output?.Invoke(chunk); } catch { /* a broken view must not stop the parser */ }
            }
        }
        catch (Exception) when (_disposed != 0 || _pty.HasExited) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        Exited = true;
        _pty.WaitForExit(TimeSpan.FromSeconds(2));
        ExitCode = _pty.ExitCode;
        try { ExitedEvent?.Invoke(ExitCode); } catch { }
    }

    /// <summary>Snapshot for a (re)connecting view: buffered output plus the sequence to continue from.</summary>
    public (byte[] Data, long LastSeq, bool Truncated) Snapshot()
    {
        lock (_bufLock)
        {
            var ms = new MemoryStream((int)Math.Min(_bufferBytes, int.MaxValue));
            foreach (var c in _buffer) ms.Write(c.Data);
            var truncated = _buffer.First is { } f && f.Value.Seq > 1;
            return (ms.ToArray(), _seq, truncated);
        }
    }

    /// <summary>Output after a given sequence number, or null if that range was evicted (caller takes a fresh snapshot).</summary>
    public List<OutputChunk>? Since(long seq)
    {
        lock (_bufLock)
        {
            if (_buffer.First is { } f && f.Value.Seq > seq + 1) return null;
            return _buffer.Where(c => c.Seq > seq).ToList();
        }
    }

    /// <summary>Raw input from the controlling view (keystrokes, paste, interactive answers).</summary>
    public void WriteUserInput(string data)
    {
        foreach (var ch in data)
        {
            if (ch is '\r' or '\n') TerminalLineDirty = false;
            else if (ch == '\u0003' || ch == '\u001b') { /* control keys don't create a pending line */ }
            else if (ch == '\u0015') TerminalLineDirty = false; // Ctrl+U clears the line
            else if (!char.IsControl(ch)) TerminalLineDirty = true;
        }
        WriteRaw(Encoding.UTF8.GetBytes(data));
    }

    /// <summary>Delivers an approved prompt as a bracketed paste followed by Enter. Caller has verified readiness.</summary>
    public void SubmitPrompt(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        // Strip escape characters so prompt text can never act as terminal control input.
        normalized = new string(normalized.Where(c => c == '\n' || c == '\t' || !char.IsControl(c)).ToArray());
        var payload = normalized.Contains('\n') ? "\u001b[200~" + normalized + "\u001b[201~" : normalized;
        WriteRaw(Encoding.UTF8.GetBytes(payload));
        Thread.Sleep(120); // let the TUI finish paste handling before Enter
        WriteRaw("\r"u8);
        TerminalLineDirty = false;
    }

    /// <summary>Supported interrupt for Claude Code: Escape.</summary>
    public void Interrupt() => WriteRaw("\u001b"u8);

    private void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        if (Exited) throw new InvalidOperationException("The terminal process has ended.");
        lock (_writeLock) _pty.Write(bytes);
        LastInput = DateTimeOffset.UtcNow;
    }

    public void Resize(short cols, short rows)
    {
        cols = Math.Clamp(cols, (short)20, (short)500);
        rows = Math.Clamp(rows, (short)5, (short)300);
        if (cols == Cols && rows == Rows) return;
        Cols = cols;
        Rows = rows;
        _pty.Resize(cols, rows);
    }

    public int OwnedProcessCount() => _pty.ActiveProcessCount();

    /// <summary>
    /// Graceful shutdown: interrupt, request exit, close the pseudoconsole, wait (bounded), then end only the
    /// verified owned process tree.
    /// </summary>
    public async Task<bool> ShutdownAsync(TimeSpan grace)
    {
        if (!Exited)
        {
            try
            {
                Interrupt();
                await Task.Delay(150);
                WriteRaw("\u0003"u8);
                await Task.Delay(150);
                WriteRaw("\u0003"u8);
            }
            catch { }
        }
        var deadline = DateTimeOffset.UtcNow + grace;
        while (!_pty.HasExited && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
        if (!_pty.HasExited)
        {
            _pty.ClosePseudoConsoleSession();
            await Task.Delay(500);
        }
        var graceful = _pty.HasExited;
        _pty.TerminateTree();
        return graceful;
    }

    public void Kill() => _pty.TerminateTree();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _pty.Dispose();
    }
}
