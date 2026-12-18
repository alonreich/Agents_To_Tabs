using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace AgentsToTabs.App;

public sealed class Notifier
{
    private readonly Coordinator _c;
    private readonly MainWindow _w;
    private readonly AttentionTracker _tracker = new();
    private ToastNotifier? _toasts;
    private bool _toastsBroken;
    private int _badge = -1;
    private bool _busy;
    private string _jumpKey = "";

    public Notifier(Coordinator c, MainWindow w) { _c = c; _w = w; }

    public void Refresh()
    {
        var items = _c.AttentionItems();
        var events = _tracker.Update(items);
        UpdateTaskbar(_tracker.Waiting, _tracker.AnyBusy);
        UpdateJumpList();
        if (!_c.Settings.WindowsNotifications) return;
        foreach (var e in events)
        {
            if (e.Kind == "cleared") { Remove(e.Item.MissionId); continue; }
            if (_w.IsActive && _w.WindowState != WindowState.Minimized) continue;
            if (e.Kind == "needs") ShowNeeds(e.Item);
            else if (e.Kind == "done") Show(e.Item.MissionId, "done", e.Item.Title + " finished", "Claude is done and waiting for your next message.", [new("Open", "open|" + e.Item.MissionId)]);
        }
    }

    private void ShowNeeds(AttentionItem i)
    {
        var body = i.Question is { Length: > 0 } q ? q : i.Tool is { } t ? "Claude wants to use " + t + "." : "Claude is waiting for your answer.";
        var actions = new List<ToastAction>();
        if (i.RequestId is { } r && i.Tool is { } tool && tool != "AskUserQuestion")
        {
            actions.Add(new("Allow once", $"allow|{i.MissionId}|{r}"));
            actions.Add(new("Deny", $"deny|{i.MissionId}|{r}"));
        }
        actions.Add(new("Open", "open|" + i.MissionId));
        Show(i.MissionId, "needs", i.Title + " needs you", body, actions);
    }

    private static string Tag(string missionId) => missionId.Length > 60 ? missionId[..60] : missionId;

    private void Show(string missionId, string group, string title, string body, IReadOnlyList<ToastAction> actions)
    {
        if (_toastsBroken) return;
        try
        {
            _toasts ??= ToastNotificationManager.CreateToastNotifier(App.AppUserModelId);
            var doc = new XmlDocument();
            doc.LoadXml(ToastXml.Build(title, body, "open|" + missionId, actions));
            var toast = new ToastNotification(doc) { Tag = Tag(missionId), Group = group, ExpirationTime = DateTimeOffset.Now.AddHours(1) };
            toast.Activated += (_, args) =>
            {
                var argument = (args as ToastActivatedEventArgs)?.Arguments;
                _w.Dispatcher.BeginInvoke(() => Handle(argument));
            };
            _toasts.Show(toast);
        }
        catch (Exception e) { _toastsBroken = true; App.Log("toast", e); }
    }

    private void Remove(string missionId)
    {
        if (_toastsBroken) return;
        try { ToastNotificationManager.History.Remove(Tag(missionId), "needs", App.AppUserModelId); }
        catch (Exception e) { App.Log("toast-remove", e); }
    }

    private void Handle(string? argument)
    {
        if (ToastXml.Parse(argument) is not { } a) { App.Current.ShowMain(); return; }
        if (a.Kind is "allow" or "deny")
        {
            var r = _c.AnswerFromNotification(a.MissionId, a.RequestId!, a.Kind == "allow");
            if (r.Ok) return;
        }
        App.Current.ShowMain();
        _w.Send(new { t = "command", name = "openMission", missionId = a.MissionId });
    }

    private void UpdateTaskbar(int waiting, bool busy)
    {
        if (waiting == _badge && busy == _busy) return;
        _badge = waiting;
        _busy = busy;
        var info = _w.TaskbarItemInfo ??= new TaskbarItemInfo();
        info.Overlay = waiting > 0 ? Badge(waiting) : null;
        info.Description = waiting > 0 ? $"{waiting} session{(waiting == 1 ? "" : "s")} need{(waiting == 1 ? "s" : "")} you" : busy ? "Claude is working" : "Agents To Tabs";
        info.ProgressState = busy && waiting == 0 ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.None;
    }

    public static ImageSource Badge(int count)
    {
        var text = count > 9 ? "9+" : count.ToString(CultureInfo.InvariantCulture);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A)), new Pen(Brushes.White, 1.5), new Point(16, 16), 15, 15);
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), count > 9 ? 15 : 19, Brushes.White, 1.0);
            dc.DrawText(ft, new Point(16 - ft.Width / 2, 16 - ft.Height / 2));
        }
        var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    private void UpdateJumpList()
    {
        var recent = _c.RecentProjectPaths(5);
        var key = string.Join("|", recent);
        if (key == _jumpKey) return;
        _jumpKey = key;
        try
        {
            var exe = Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "agentstotabs.exe");
            var list = new JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            list.JumpItems.Add(new JumpTask { Title = "Next session that needs you", Arguments = "--next-needs", ApplicationPath = exe, IconResourcePath = exe, Description = "Open the next session that is waiting for you" });
            list.JumpItems.Add(new JumpTask { Title = "Sessions", Arguments = "--sessions", ApplicationPath = exe, IconResourcePath = exe, Description = "Find and open a session" });
            foreach (var path in recent)
                list.JumpItems.Add(new JumpTask { Title = System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path, Arguments = JumpArgs.NewIn(path), ApplicationPath = exe, IconResourcePath = exe, Description = "New session in " + path, CustomCategory = "New session in" });
            JumpList.SetJumpList(Application.Current, list);
            list.Apply();
        }
        catch (Exception e) { App.Log("jumplist", e); }
    }
}

public static class JumpArgs
{
    public static string NewIn(string path) => "--new-in \"" + path.Replace("\"", "") + "\"";

    public static string? ToPipeMessage(IReadOnlyList<string> args)
    {
        if (args.Contains("--next-needs")) return "next-needs";
        if (args.Contains("--sessions")) return "sessions";
        var i = args.ToList().IndexOf("--new-in");
        if (i >= 0 && i + 1 < args.Count && args[i + 1].Length is > 0 and < 1024 && !args[i + 1].Contains('\n')) return "new-in\t" + args[i + 1];
        return null;
    }
}
