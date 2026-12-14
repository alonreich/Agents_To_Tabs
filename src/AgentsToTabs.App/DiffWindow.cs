using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AgentsToTabs.Core.Coordinator;

namespace AgentsToTabs.App;

/// <summary>
/// Separate, nonmodal file review window, permanently bound to its account, conversation, file identity and change.
/// Never a session tab, never navigates, never executes.
/// </summary>
public sealed class DiffWindow : Window
{
    private readonly Coordinator _c;
    private Bridge? _bridge;
    public string AccountId { get; }

    public DiffWindow(Coordinator c, string accountId, long changeId, string missionId, int? line, bool exact)
    {
        _c = c;
        AccountId = accountId;
        var m = c.GetMission(missionId);
        Title = $"{(m is null ? "Change" : $"Tab {m.TabNumber} · {m.Title}")} · {c.GetAccount(accountId)?.Alias} — Agents To Tabs";
        Width = 1100;
        Height = 760;
        MinWidth = 420;
        MinHeight = 300;
        WindowTheme.Attach(this, () => c.Settings.Theme);
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/agentstotabs.ico")); } catch { }
        var p = c.Db.Get<Placement>("ui", "diff-placement");
        if (p is not null && SystemParameters.VirtualScreenWidth > p.Left)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = p.Left; Top = p.Top; Width = p.Width; Height = p.Height;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var grid = new Grid();
        Content = grid;
        Loaded += async (_, _) =>
        {
            var query = $"diff.html?change={changeId}&mission={Uri.EscapeDataString(missionId)}&exact={(exact ? 1 : 0)}{(line is null ? "" : "&line=" + line)}";
            var web = await WebHost.Create(_c, grid, accountId, query);
            _bridge = new Bridge(web.CoreWebView2, _c, this, isMain: false) { BoundAccountId = accountId };
        };
        Closing += (_, _) =>
        {
            try { _c.Db.Put("ui", "diff-placement", null, new Placement(Left, Top, Width, Height, false)); } catch { }
            _bridge?.Dispose();
        };
    }
}
