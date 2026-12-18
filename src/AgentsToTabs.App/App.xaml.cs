using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using AgentsToTabs.Core.Coordinator;
using Microsoft.Win32;

namespace AgentsToTabs.App;

public partial class App : Application
{
    public const string AppUserModelId = "AgentsToTabs.Workspace";
    private Mutex? _single;
    private CancellationTokenSource? _activationCts;
    public Coordinator Coordinator { get; private set; } = null!;
    public Tray? Tray { get; private set; }
    public MainWindow? MainWin { get; private set; }
    public bool ExitRequested { get; private set; }
    public bool SystemEnding { get; private set; }

    public static new App Current => (App)Application.Current;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? commandLine, int flags);

    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRestart();

    private const int RestartNoCrash = 1;
    private const int RestartNoHang = 2;

    private static readonly string LocationPointer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentsToTabs.location");

    private static string? _dataRootOverride = ReadDataRootOverride();
    private static string? DataRootOverride => _dataRootOverride;

    private static string? ReadDataRootOverride()
    {
        var env = Environment.GetEnvironmentVariable("AGENTSTOTABS_DATA");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        try { return File.Exists(LocationPointer) && File.ReadAllText(LocationPointer).Trim() is { Length: > 0 } p && Directory.Exists(p) ? p : null; }
        catch { return null; }
    }

    private Coordinator? CreateCoordinator(bool quiet)
    {
        while (true)
        {
            try
            {
                return new Coordinator(new CoordinatorOptions
                {
                    Paths = new AgentsToTabs.Core.Storage.AppPaths(DataRootOverride),
                    HookExePath = Path.Combine(AppContext.BaseDirectory, "agentstotabs-hook.exe"),
                });
            }
            catch (InstanceLockedException) when (quiet)
            {
                return null;
            }
            catch (StorageNotPrivateException) when (quiet)
            {
                return null;
            }
            catch (InstanceLockedException ex)
            {
                MessageBox.Show(ex.Message, "Agents To Tabs", MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
            catch (StorageNotPrivateException ex)
            {
                var choice = MessageBox.Show(ex.Message + "\n\nNothing private was saved there.\n\nYes: choose another folder that only you can use.\nNo: exit.",
                    "Agents To Tabs · private storage", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (choice != MessageBoxResult.Yes) return null;
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a private folder for Agents To Tabs data" };
                if (dlg.ShowDialog() != true) return null;
                var chosen = Path.Combine(dlg.FolderName, "AgentsToTabs");
                try { File.WriteAllText(LocationPointer, chosen); } catch { }
                _dataRootOverride = chosen;
            }
        }
    }

    private static string UserScope => (WindowsIdentity.GetCurrent().User?.Value ?? "user") + (DataRootOverride is null ? "" :
        "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(DataRootOverride).ToUpperInvariant())))[..12]);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        var startup = e.Args.Contains("--startup");
        var minimized = e.Args.Contains("--minimized");

        _single = new Mutex(true, $"Local\\AgentsToTabs-{UserScope}", out var first);
        if (!first)
        {
            SignalPrimary(JumpArgs.ToPipeMessage(e.Args) ?? (startup ? "startup" : "activate"));
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log("ui", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log("domain", args.ExceptionObject as Exception);

        var created = CreateCoordinator(quiet: startup);
        if (created is null)
        {
            Shutdown();
            return;
        }
        Coordinator = created;
        if (startup)
        {
            var settings = LoadSettingsQuick();
            var pickUp = settings.pickUp && !Coordinator.LastExitByUser();
            if (settings.never || (!settings.startWithWindows && !pickUp))
            {
                Shutdown();
                return;
            }
        }
        Coordinator.Start();
        StartActivationListener();
        if (Coordinator.Settings.CheckUpdates) _ = Task.Run(async () => { try { await UpdateProbe.RunAsync(Coordinator); } catch { } });

        Tray = Tray.TryCreate(Coordinator);
        MainWin = new MainWindow(Coordinator);
        var startHidden = (minimized || (startup && Coordinator.Settings.StartMinimized)) && Tray is not null;
        if (!startHidden) MainWin.Show();
        MainWin.TrayAvailable = Tray is not null;
        Notifier = new Notifier(Coordinator, MainWin);
        Notifier.Refresh();
        SessionEnding += (_, _) => OnWindowsEnding();
        ApplyRunningRegistration();
        Coordinator.StateChanged += () => Dispatcher.BeginInvoke(() =>
        {
            ApplyRunningRegistration();
            Tray?.Update();
            try { Notifier?.Refresh(); } catch (Exception ex) { Log("notifier", ex); }
        });
    }

    private (bool never, bool startWithWindows, bool pickUp) LoadSettingsQuick()
    {
        var s = Coordinator.Db.Get<AgentsToTabs.Core.Model.AppSettings>("settings", "app");
        return (s?.NeverStartAutomatically ?? false, s?.StartWithWindows ?? false, s?.ResumeAfterWindowsRestart ?? true);
    }

    private bool PickUpEnabled => Coordinator.Settings.ResumeAfterWindowsRestart && !Coordinator.Settings.NeverStartAutomatically;

    public bool RetryStartup() { ApplyRunningRegistration(); return RegistrationOk; }
    public bool RegistrationOk { get; private set; } = true;

    private void ApplyRunningRegistration()
    {
        if (ExitRequested || SystemEnding) return;
        var s = Coordinator.Settings;
        RegistrationOk = ApplyStartupRegistration(s.StartWithWindows || s.ResumeAfterWindowsRestart);
        RegistrationOk &= ApplyRestartRegistration(PickUpEnabled);
    }

    private static bool _restartRegistered;

    private static bool ApplyRestartRegistration(bool enabled)
    {
        if (DataRootOverride is not null || enabled == _restartRegistered) return true;
        try
        {
            if ((enabled ? RegisterApplicationRestart("--startup", RestartNoCrash | RestartNoHang) : UnregisterApplicationRestart()) != 0) return false;
            _restartRegistered = enabled;
            return true;
        }
        catch { return false; }
    }

    private void OnWindowsEnding()
    {
        if (ExitRequested) return;
        SystemEnding = true;
        try { Coordinator.PrepareForSystemShutdown(); } catch (Exception ex) { Log("system-shutdown", ex); }
    }

    public Notifier? Notifier { get; private set; }

    private void OnActivationMessage(string msg)
    {
        if (msg == "startup") return;
        if (msg == "next-needs") { MainWin?.NextNeeds(); return; }
        ShowMain();
        if (msg == "sessions") MainWin?.Send(new { t = "command", name = "finder" });
        else if (msg.StartsWith("new-in\t", StringComparison.Ordinal)) MainWin?.Send(new { t = "command", name = "newSession", path = msg[7..] });
    }

    public void ShowMain()
    {
        if (MainWin is null) return;
        if (!MainWin.IsVisible) MainWin.Show();
        if (MainWin.WindowState == WindowState.Minimized) MainWin.WindowState = WindowState.Normal;
        MainWin.Activate();
        MainWin.RestoreChildWindows();
    }

    public async Task ExitCompletely()
    {
        if (ExitRequested || SystemEnding) return;
        ExitRequested = true;
        ApplyStartupRegistration(Coordinator.Settings.StartWithWindows && !Coordinator.Settings.NeverStartAutomatically);
        ApplyRestartRegistration(false);
        if (MainWin is not null)
        {
            var saved = false;
            try { saved = await MainWin.FlushDraftsAsync(); } catch (Exception ex) { Log("flush", ex); }
            if (!saved && MessageBox.Show(MainWin, "A draft could not be saved. If you exit now, the text typed since its last save is lost.\n\nExit anyway?", "Agents To Tabs",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            {
                ExitRequested = false;
                ShowMain();
                return;
            }
        }
        MainWin?.ShowExiting();
        try { await Coordinator.ShutdownAsync(); } catch (Exception ex) { Log("exit", ex); }
        _activationCts?.Cancel();
        Tray?.Dispose();
        MainWin?.CloseForExit();
        Coordinator.Db.Dispose();
        if (Coordinator.FullRemovalScheduled) ScheduleDataFolderRemoval();
        Shutdown();
    }

    private void ScheduleDataFolderRemoval()
    {
        try
        {
            ApplyStartupRegistration(false);
            var root = Coordinator.Paths.Root;
            if (!AgentsToTabs.Core.Coordinator.Coordinator.LooksLikeAppRoot(root)) return;
            var script = $"Wait-Process -Id {Environment.ProcessId} -ErrorAction SilentlyContinue; Start-Sleep -Seconds 3; " +
                         $"Remove-Item -LiteralPath '{root.Replace("'", "''")}' -Recurse -Force -ErrorAction SilentlyContinue";
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe")
            {
                ArgumentList = { "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encoded },
                UseShellExecute = false, CreateNoWindow = true,
            });
        }
        catch (Exception ex) { Log("remove-data", ex); }
    }

    private static void SignalPrimary(string message)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", $"agentstotabs-activate-{UserScope}", PipeDirection.Out, PipeOptions.CurrentUserOnly);
            c.Connect(2000);
            using var w = new StreamWriter(c);
            w.WriteLine(message);
        }
        catch { }
    }

    private void StartActivationListener()
    {
        _activationCts = new CancellationTokenSource();
        var ct = _activationCts.Token;
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var s = new NamedPipeServerStream($"agentstotabs-activate-{UserScope}", PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await s.WaitForConnectionAsync(ct);
                    using var r = new StreamReader(s);
                    var msg = await r.ReadLineAsync(ct);
                    if (msg is not null) await Dispatcher.InvokeAsync(() => OnActivationMessage(msg));
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(500, CancellationToken.None); }
            }
        }, ct);
    }

    public static bool ApplyStartupRegistration(bool enabled)
    {
        if (DataRootOverride is not null) return true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return false;
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "agentstotabs.exe");
            var current = key.GetValue("AgentsToTabs") as string;
            if (enabled)
            {
                var value = $"\"{exe}\" --startup";
                if (current != value) key.SetValue("AgentsToTabs", value);
            }
            else if (current is not null) key.DeleteValue("AgentsToTabs", false);
            return enabled ? key.GetValue("AgentsToTabs") as string == $"\"{exe}\" --startup" : key.GetValue("AgentsToTabs") == null;
        }
        catch { return false; }
    }

    public static void Log(string area, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentsToTabs", "diagnostics");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "app.log"), $"{DateTimeOffset.Now:O} [{area}] {ex}\n");
        }
        catch { }
    }
}

