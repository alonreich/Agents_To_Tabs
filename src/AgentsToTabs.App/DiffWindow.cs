using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AgentsToTabs.Core.Coordinator;

namespace AgentsToTabs.App;

public sealed class DiffWindow : Window
{
    private readonly Coordinator _c;
    private Bridge? _bridge;
    public string AccountId { get; }
    public string MissionId { get; }
    public bool Live { get; }
    private static readonly Dictionary<string, DiffWindow> LiveWindows = new();

    public static DiffWindow? LiveFor(string missionId) => LiveWindows.GetValueOrDefault(missionId);

    public DiffWindow(Coordinator c, string accountId, long changeId, string missionId, string? viewId, int? line, bool exact, bool live = false, Window? beside = null)
    {
        _c = c;
        AccountId = accountId;
        MissionId = missionId;
        Live = live;
        if (live) LiveWindows[missionId] = this;
        var m = c.GetMission(missionId);
        Title = $"{(live ? "Live changes · " : "")}{(m is null ? "Change" : $"Tab {m.TabNumber} · {m.Title}")} · {c.GetAccount(accountId)?.Alias} — Agents To Tabs";
        Width = 1100;
        Height = 760;
        MinWidth = 420;
        MinHeight = 300;
        WindowTheme.Attach(this, () => c.Settings.Theme);
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/agentstotabs.ico")); } catch { }
        var placementKey = live ? "live-placement" : "diff-placement";
        var p = c.Db.Get<Placement>("ui", placementKey);
        if (p is not null && SystemParameters.VirtualScreenWidth > p.Left)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = p.Left; Top = p.Top; Width = p.Width; Height = p.Height;
        }
        else if (live && beside is not null && beside.WindowState == WindowState.Normal)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = Math.Min(900, Math.Max(560, beside.Width * 0.45));
            Height = beside.Height;
            Top = beside.Top;
            Left = beside.Left + beside.Width + Width <= SystemParameters.VirtualScreenWidth ? beside.Left + beside.Width : Math.Max(0, beside.Left + beside.Width - Width);
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var grid = new Grid();
        Content = grid;
        Loaded += async (_, _) =>
        {
            var query = $"diff.html?change={changeId}&mission={Uri.EscapeDataString(missionId)}&exact={(exact ? 1 : 0)}{(line is null ? "" : "&line=" + line)}{(live ? "&live=1" : "")}";
            var web = await WebHost.Create(_c, grid, accountId, query);
            _bridge = new Bridge(web.CoreWebView2, _c, this, isMain: false) { BoundAccountId = accountId, BoundMissionId = missionId, BoundViewId = viewId };
        };
        Closing += (_, _) =>
        {
            try { _c.Db.Put("ui", placementKey, null, new Placement(Left, Top, Width, Height, false)); } catch { }
            if (live && LiveWindows.GetValueOrDefault(missionId) == this) LiveWindows.Remove(missionId);
            _bridge?.Dispose();
        };
    }
}
