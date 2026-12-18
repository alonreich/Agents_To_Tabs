using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AgentsToTabs.Core.Coordinator;
using Microsoft.Web.WebView2.Wpf;

namespace AgentsToTabs.App;

public sealed record Placement(double Left, double Top, double Width, double Height, bool Maximized);

public partial class MainWindow : Window
{
    private readonly Coordinator _c;
    private WebView2? _web;
    private Bridge? _bridge;
    private string? _profile;
    private bool _exiting;
    private readonly List<Window> _children = [];
    private readonly List<Window> _hiddenChildren = [];
    public bool TrayAvailable { get; set; }

    public MainWindow(Coordinator c)
    {
        _c = c;
        InitializeComponent();
        WindowTheme.Attach(this, () => _c.Settings.Theme);
        RestorePlacement();
        Loaded += async (_, _) => await LoadWeb();
        SourceInitialized += (_, _) => Hotkeys.Attach(this, NextNeeds);
        Closing += OnClosing;
        StateChanged += (_, _) => SavePlacement();
        LocationChanged += (_, _) => SavePlacement();
        SizeChanged += (_, _) => SavePlacement();
    }

    private async Task LoadWeb()
    {
        _profile = _c.ActiveAccountId ?? "setup";
        _bridge?.Dispose();
        try
        {
            _web = await WebHost.Create(_c, Host, _profile, "index.html");
            _bridge = new Bridge(_web.CoreWebView2, _c, this, isMain: true);
        }
        catch (Exception e)
        {
            App.Log("webview", e);
            Host.Children.Clear();
            Host.Children.Add(new TextBlock
            {
                Text = "Microsoft Edge WebView2 Runtime is required.\nInstall it from Microsoft (Evergreen), then reopen Agents To Tabs.\n\n" + e.Message,
                Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(32), TextWrapping = TextWrapping.Wrap, FontSize = 14,
            });
        }
    }

    public async Task OnAccountSwitched()
    {
        foreach (var w in _children.OfType<DiffWindow>().ToList())
            if (w.AccountId != _c.ActiveAccountId) w.Hide();
            else if (!w.IsVisible) w.Show();
        if (_c.ActiveAccountId == _profile) return;
        await Dispatcher.InvokeAsync(async () => await LoadWeb());
    }

    public void NextNeeds()
    {
        App.Current.ShowMain();
        Send(new { t = "command", name = "nextNeeds" });
    }

    public void Send(object message) => Dispatcher.BeginInvoke(() => _bridge?.Post(message));

    public Task<bool> FlushDraftsAsync() => _bridge?.FlushDraftsAsync(TimeSpan.FromSeconds(3)) ?? Task.FromResult(true);

    public void TrackChild(Window w)
    {
        _children.Add(w);
        w.Closed += (_, _) => _children.Remove(w);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting || App.Current.SystemEnding) return;
        e.Cancel = true;
        if (_c.Settings.CloseToTray && TrayAvailable)
        {
            HideToTray();
            return;
        }
        Dispatcher.BeginInvoke(async () => await App.Current.ExitCompletely());
    }

    public void HideToTray()
    {
        if (!TrayAvailable)
        {
            WindowState = WindowState.Minimized;
            return;
        }
        _hiddenChildren.Clear();
        foreach (var w in _children.Where(w => w.IsVisible)) { _hiddenChildren.Add(w); w.Hide(); }
        Hide();
    }

    public void RestoreChildWindows()
    {
        foreach (var w in _hiddenChildren) if (w is not DiffWindow d || d.AccountId == _c.ActiveAccountId) w.Show();
        _hiddenChildren.Clear();
    }

    public void ShowExiting()
    {
        Send(new { t = "command", name = "exiting" });
    }

    public void CloseForExit()
    {
        _exiting = true;
        foreach (var w in _children.ToList()) w.Close();
        _bridge?.Dispose();
        Close();
    }

    private void RestorePlacement()
    {
        var p = _c.Db.Get<Placement>("ui", "placement");
        if (p is null) return;
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var r = new Rect(p.Left, p.Top, Math.Max(MinWidth, p.Width), Math.Max(MinHeight, p.Height));
        if (!vs.IntersectsWith(r) || r.Left > vs.Right - 80 || r.Top > vs.Bottom - 80) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = r.Left;
        Top = r.Top;
        Width = r.Width;
        Height = r.Height;
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    private DateTime _lastSave;

    private void SavePlacement()
    {
        if (!IsLoaded || WindowState == WindowState.Minimized) return;
        if ((DateTime.UtcNow - _lastSave).TotalMilliseconds < 400) return;
        _lastSave = DateTime.UtcNow;
        var b = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
        try { _c.Db.Put("ui", "placement", null, new Placement(b.Left, b.Top, b.Width, b.Height, WindowState == WindowState.Maximized)); } catch { }
    }
}
