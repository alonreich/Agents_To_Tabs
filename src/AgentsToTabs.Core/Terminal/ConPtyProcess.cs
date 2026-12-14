using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static AgentsToTabs.Core.Terminal.Native;

namespace AgentsToTabs.Core.Terminal;

/// <summary>
/// A process attached to a Windows pseudoconsole, created suspended and assigned to a kill-on-close job object
/// before it runs, so every owned child is tracked. No handles are inherited.
/// </summary>
public sealed class ConPtyProcess : IDisposable
{
    private IntPtr _hpc;
    private IntPtr _job;
    private IntPtr _process;
    private readonly SafeFileHandle _inputWrite;
    private readonly SafeFileHandle _outputRead;
    private readonly FileStream _input;
    private readonly FileStream _output;
    private int _disposed;

    public int ProcessId { get; }
    public long StartTime { get; }
    public Stream Output => _output;

    private ConPtyProcess(IntPtr hpc, IntPtr job, PROCESS_INFORMATION pi, SafeFileHandle inputWrite, SafeFileHandle outputRead, long startTime)
    {
        _hpc = hpc;
        _job = job;
        _process = pi.hProcess;
        ProcessId = pi.dwProcessId;
        StartTime = startTime;
        _inputWrite = inputWrite;
        _outputRead = outputRead;
        _input = new FileStream(inputWrite, FileAccess.Write, 1);
        _output = new FileStream(outputRead, FileAccess.Read, 1);
    }

    public static ConPtyProcess Start(string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env, short cols, short rows)
    {
        if (!Directory.Exists(cwd)) throw new DirectoryNotFoundException("Working directory does not exist: " + cwd);
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        var hr = CreatePseudoConsole(new COORD { X = cols, Y = rows }, inRead, outWrite, 0, out var hpc);
        if (hr != 0) throw new Win32Exception(hr);
        // The pseudoconsole holds its own references; close our copies of its ends.
        inRead.Dispose();
        outWrite.Dispose();

        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attrList = Marshal.AllocHGlobal(size);
        var envBlock = IntPtr.Zero;
        var job = IntPtr.Zero;
        try
        {
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hpc, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();

            var si = new STARTUPINFOEX { lpAttributeList = attrList };
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            // STARTF_USESTDHANDLES with null handles: the child must not inherit the host's redirected stdio (it would
            // read EOF and exit); null handles make it bind to the pseudoconsole. bInheritHandles=false.
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;

            envBlock = Marshal.StringToHGlobalUni(BuildEnvironmentBlock(env));
            var cmdLine = new StringBuilder(BuildCommandLine(exe, args));

            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new Win32Exception();

            if (!CreateProcessW(exe, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED, envBlock, cwd, ref si, out var pi))
                throw new Win32Exception();
            if (!AssignProcessToJobObject(job, pi.hProcess))
            {
                var err = Marshal.GetLastWin32Error();
                TerminateJobObject(job, 1);
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                throw new Win32Exception(err, "Could not place the worker in its job object.");
            }
            IsProcessInJob(pi.hProcess, job, out var inJob);
            if (!inJob) throw new InvalidOperationException("Job membership could not be verified.");
            ResumeThread(pi.hThread);
            CloseHandle(pi.hThread);
            GetProcessTimes(pi.hProcess, out var created, out _, out _, out _);
            return new ConPtyProcess(hpc, job, pi, inWrite, outRead, created);
        }
        catch
        {
            if (job != IntPtr.Zero) CloseHandle(job);
            ClosePseudoConsole(hpc);
            inWrite.Dispose();
            outRead.Dispose();
            throw;
        }
        finally
        {
            DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (_disposed != 0) throw new ObjectDisposedException(nameof(ConPtyProcess));
        _input.Write(data);
        _input.Flush();
    }

    public void Resize(short cols, short rows)
    {
        if (_disposed == 0 && _hpc != IntPtr.Zero) ResizePseudoConsole(_hpc, new COORD { X = cols, Y = rows });
    }

    public bool HasExited => WaitForSingleObject(_process, 0) == 0;

    public int? ExitCode => HasExited && GetExitCodeProcess(_process, out var c) ? (int)c : null;

    public bool WaitForExit(TimeSpan timeout) => WaitForSingleObject(_process, (uint)Math.Clamp(timeout.TotalMilliseconds, 0, uint.MaxValue - 1)) == 0;

    /// <summary>Number of live processes in the job (the worker and its owned children).</summary>
    public int ActiveProcessCount()
    {
        const int JobObjectBasicAccountingInformation = 1;
        const int Size = 48; // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION: 4×LARGE_INTEGER + 4×DWORD; exact length required
        var buf = Marshal.AllocHGlobal(Size);
        try
        {
            if (!QueryInformationJobObject(_job, JobObjectBasicAccountingInformation, buf, Size, out _)) return -1;
            return Marshal.ReadInt32(buf, 8 * 4 + 4 + 4); // TotalProcesses(4) after 4 LARGE_INTEGERs, then ActiveProcesses
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>Ends the worker and every owned child in its job. Never matches processes by executable name.</summary>
    public void TerminateTree(uint exitCode = 1)
    {
        if (_job != IntPtr.Zero) TerminateJobObject(_job, exitCode);
    }

    /// <summary>Closes the pseudoconsole, which signals the attached console clients to close.</summary>
    public void ClosePseudoConsoleSession()
    {
        var h = Interlocked.Exchange(ref _hpc, IntPtr.Zero);
        if (h != IntPtr.Zero) ClosePseudoConsole(h);
    }

    public static string BuildEnvironmentBlock(IDictionary<string, string> env)
    {
        var sb = new StringBuilder();
        foreach (var kv in env.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (kv.Key.Contains('=') || kv.Key.Contains('\0') || kv.Value.Contains('\0')) continue;
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');
        return sb.ToString();
    }

    /// <summary>Quotes arguments per the Windows command-line rules so a folder, prompt or path is never parsed as extra arguments.</summary>
    public static string BuildCommandLine(string exe, IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        AppendQuoted(sb, exe);
        foreach (var a in args) { sb.Append(' '); AppendQuoted(sb, a); }
        return sb.ToString();
    }

    private static void AppendQuoted(StringBuilder sb, string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) { sb.Append(arg); return; }
        sb.Append('"');
        for (var i = 0; i < arg.Length; i++)
        {
            var backslashes = 0;
            while (i < arg.Length && arg[i] == '\\') { backslashes++; i++; }
            if (i == arg.Length) { sb.Append('\\', backslashes * 2); break; }
            if (arg[i] == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
            else { sb.Append('\\', backslashes); sb.Append(arg[i]); }
        }
        sb.Append('"');
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        ClosePseudoConsoleSession();
        try { _input.Dispose(); } catch { }
        try { _output.Dispose(); } catch { }
        if (_process != IntPtr.Zero) { CloseHandle(_process); _process = IntPtr.Zero; }
        // Closing the last job handle kills any remaining owned processes (kill-on-close).
        if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
    }
}
