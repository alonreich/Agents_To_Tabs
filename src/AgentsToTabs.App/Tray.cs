using System.Drawing;
using System.IO;
using System.Windows.Forms;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.App;

/// <summary>System tray presence. Shows status counts only, never project content.</summary>
public sealed class Tray : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Coordinator _c;
    private readonly ToolStripMenuItem _counts;

    private Tray(Coordinator c, NotifyIcon icon)
    {
        _c = c;
        _icon = icon;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Workspace", null, (_, _) => App.Current.ShowMain());
        menu.Items.Add("New Session", null, (_, _) => { App.Current.ShowMain(); App.Current.MainWin?.Send(new { t = "command", name = "finder" }); });
        _counts = new ToolStripMenuItem("Nothing running") { Enabled = true };
        _counts.Click += (_, _) => { App.Current.ShowMain(); App.Current.MainWin?.Send(new { t = "command", name = "activity" }); };
        menu.Items.Add(_counts);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Pause All", null, (_, _) => { if (_c.ActiveAccountId is { } a) _c.PauseAll(a); });
        menu.Items.Add("Resume Eligible", null, (_, _) => { if (_c.ActiveAccountId is { } a) _c.ResumeEligible(a); });
        menu.Items.Add("Settings", null, (_, _) => { App.Current.ShowMain(); App.Current.MainWin?.Send(new { t = "command", name = "settings" }); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit Completely", null, async (_, _) => await App.Current.ExitCompletely());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => App.Current.ShowMain();
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) App.Current.ShowMain(); };
        Update();
    }

    public static Tray? TryCreate(Coordinator c)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "assets", "agentstotabs.ico");
            var ico = File.Exists(path) ? new Icon(path) : Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
            var icon = new NotifyIcon { Icon = ico, Text = "Agents To Tabs", Visible = true };
            return new Tray(c, icon);
        }
        catch (Exception e)
        {
            App.Log("tray", e);
            return null; // caller keeps a visible taskbar route
        }
    }

    public void Update()
    {
        var runs = _c.LiveRuns;
        var running = runs.Count(r => r.State == RunState.Busy);
        var waiting = runs.Count(r => r.State == RunState.AwaitingInput);
        var live = runs.Count;
        var text = live == 0 ? "Nothing running" : $"{running} running · {waiting} waiting · {live} live";
        _counts.Text = text;
        var tip = $"Agents To Tabs · {text}";
        _icon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

