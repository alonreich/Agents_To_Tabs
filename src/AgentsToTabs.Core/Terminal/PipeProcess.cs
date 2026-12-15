using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static AgentsToTabs.Core.Terminal.Native;

namespace AgentsToTabs.Core.Terminal;

public sealed class PipeProcess : IDisposable
{
    private IntPtr _job;
    private IntPtr _process;
    private readonly FileStream _input;
    private readonly FileStream _output;
    private readonly FileStream _error;
    private int _disposed;
    private int _inputClosed;

    public int ProcessId { get; }
    public Stream Output => _output;
    public Stream Error => _error;

    private PipeProcess(IntPtr job, PROCESS_INFORMATION pi, SafeFileHandle inWrite, SafeFileHandle outRead, SafeFileHandle errRead)
    {
        _job = job;
        _process = pi.hProcess;
        ProcessId = pi.dwProcessId;
        _input = new FileStream(inWrite, FileAccess.Write, 1);
        _output = new FileStream(outRead, FileAccess.Read, 1);
        _error = new FileStream(errRead, FileAccess.Read, 1);
    }

    public static PipeProcess Start(string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env)
    {
        if (!Directory.Exists(cwd)) throw new DirectoryNotFoundException("Working directory does not exist: " + cwd);
        if (!CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var errRead, out var errWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        foreach (var h in new[] { inRead, outWrite, errWrite })
            if (!SetHandleInformation(h, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT)) throw new Win32Exception();

        var size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attrList = Marshal.AllocHGlobal(size);
        var handles = Marshal.AllocHGlobal(IntPtr.Size * 3);
        var envBlock = IntPtr.Zero;
        var job = IntPtr.Zero;
        try
        {
            Marshal.WriteIntPtr(handles, 0, inRead.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, outWrite.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size * 2, errWrite.DangerousGetHandle());
            if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref size)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attrList, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, IntPtr.Size * 3, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();

            var si = new STARTUPINFOEX { lpAttributeList = attrList };
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            si.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            si.StartupInfo.hStdInput = inRead.DangerousGetHandle();
            si.StartupInfo.hStdOutput = outWrite.DangerousGetHandle();
            si.StartupInfo.hStdError = errWrite.DangerousGetHandle();

            envBlock = Marshal.StringToHGlobalUni(ConPtyProcess.BuildEnvironmentBlock(env));
            var cmdLine = new StringBuilder(ConPtyProcess.BuildCommandLine(exe, args));

            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) throw new Win32Exception();
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new Win32Exception();

            if (!CreateProcessW(exe, cmdLine, IntPtr.Zero, IntPtr.Zero, true,
                    EXTENDED_STARTUPINFO_PRESENT | CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED | CREATE_NO_WINDOW, envBlock, cwd, ref si, out var pi))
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
            if (!inJob)
            {
                TerminateJobObject(job, 1);
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                throw new InvalidOperationException("Job membership could not be verified.");
            }
            ResumeThread(pi.hThread);
            CloseHandle(pi.hThread);
            return new PipeProcess(job, pi, inWrite, outRead, errRead);
        }
        catch
        {
            if (job != IntPtr.Zero) CloseHandle(job);
            inWrite.Dispose();
            outRead.Dispose();
            errRead.Dispose();
            throw;
        }
        finally
        {
            inRead.Dispose();
            outWrite.Dispose();
            errWrite.Dispose();
            DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            Marshal.FreeHGlobal(handles);
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        if (_disposed != 0 || _inputClosed != 0) throw new ObjectDisposedException(nameof(PipeProcess));
        _input.Write(data);
        _input.Flush();
    }

    public void CloseInput()
    {
        if (Interlocked.Exchange(ref _inputClosed, 1) != 0) return;
        try { _input.Dispose(); } catch { }
    }

    public bool HasExited => WaitForSingleObject(_process, 0) == 0;

    public int? ExitCode => HasExited && GetExitCodeProcess(_process, out var c) ? (int)c : null;

    public bool WaitForExit(TimeSpan timeout) => WaitForSingleObject(_process, (uint)Math.Clamp(timeout.TotalMilliseconds, 0, uint.MaxValue - 1)) == 0;

    public void TerminateTree(uint exitCode = 1)
    {
        if (_job != IntPtr.Zero) TerminateJobObject(_job, exitCode);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        CloseInput();
        try { _output.Dispose(); } catch { }
        try { _error.Dispose(); } catch { }
        if (_process != IntPtr.Zero) { CloseHandle(_process); _process = IntPtr.Zero; }
        if (_job != IntPtr.Zero) { CloseHandle(_job); _job = IntPtr.Zero; }
    }
}
