using System.Xml.Linq;
using AgentsToTabs.App;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class NotifierTests
{
    private static AttentionItem Item(string id, bool waiting = false, bool busy = false, string? request = null) =>
        new(id, "v-" + id, "Session " + id, request, request is null ? null : "Bash", waiting ? "Run npm test?" : null, waiting, busy);

    [Fact]
    public void TrackerReportsNewQuestionsFinishedWorkAndAnswersButNothingOnFirstLook()
    {
        var t = new AttentionTracker();
        Assert.Empty(t.Update([Item("a", waiting: true, request: "r1"), Item("b", busy: true)]));
        Assert.Equal(1, t.Waiting);
        Assert.True(t.AnyBusy);
        var e = t.Update([Item("a", waiting: true, request: "r2"), Item("b")]);
        Assert.Equal([("needs", "a"), ("done", "b")], e.Select(x => (x.Kind, x.Item.MissionId)));
        Assert.Empty(t.Update([Item("a", waiting: true, request: "r2"), Item("b")]));
        e = t.Update([Item("b", busy: true)]);
        Assert.Equal([("cleared", "a")], e.Select(x => (x.Kind, x.Item.MissionId)));
        e = t.Update([Item("b", waiting: true, busy: true, request: "r3")]);
        Assert.Equal([("needs", "b")], e.Select(x => (x.Kind, x.Item.MissionId)));
        e = t.Update([Item("b")]);
        Assert.Equal([("cleared", "b"), ("done", "b")], e.Select(x => (x.Kind, x.Item.MissionId)));
    }

    [Fact]
    public void ToastXmlEscapesTextClipsItAndRoundTripsActions()
    {
        var xml = ToastXml.Build("A <b> & \"c\"", new string('x', 500) + "\nline", "open|m1", [new("Allow once", "allow|m1|r1"), new("Deny", "deny|m1|r1"), new("Open", "open|m1")]);
        var doc = XDocument.Parse(xml);
        var texts = doc.Descendants("text").Select(x => x.Value).ToList();
        Assert.Equal("A <b> & \"c\"", texts[0]);
        Assert.Equal(ToastXml.MaxText, texts[1].Length);
        Assert.Equal(["allow|m1|r1", "deny|m1|r1", "open|m1"], doc.Descendants("action").Select(a => a.Attribute("arguments")!.Value));
        Assert.Equal(("allow", "m1", "r1"), ToastXml.Parse("allow|m1|r1"));
        Assert.Equal(("open", "m1", (string?)null), ToastXml.Parse("open|m1"));
        Assert.Null(ToastXml.Parse("allow|m1"));
        Assert.Null(ToastXml.Parse("run|m1|r1"));
        Assert.Null(ToastXml.Parse(null));
    }

    [Fact]
    public void JumpListArgumentsBecomeSafePipeMessages()
    {
        Assert.Equal("next-needs", JumpArgs.ToPipeMessage(["--next-needs"]));
        Assert.Equal("sessions", JumpArgs.ToPipeMessage(["--sessions"]));
        Assert.Equal("new-in\tC:\\Work\\Shop", JumpArgs.ToPipeMessage(["--new-in", "C:\\Work\\Shop"]));
        Assert.Null(JumpArgs.ToPipeMessage(["--new-in"]));
        Assert.Null(JumpArgs.ToPipeMessage(["--new-in", "a\nb"]));
        Assert.Null(JumpArgs.ToPipeMessage(["--startup"]));
        Assert.Equal("--new-in \"C:\\Work\\Shop\"", JumpArgs.NewIn("C:\\Work\\\"Shop"));
    }

    [Fact]
    public void BadgeShowsTheCount()
    {
        var done = new ManualResetEventSlim();
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var img = (System.Windows.Media.Imaging.BitmapSource)Notifier.Badge(3);
                Assert.Equal(32, img.PixelWidth);
                var px = new byte[32 * 32 * 4];
                img.CopyPixels(px, 32 * 4, 0);
                Assert.True(px.Where((_, i) => i % 4 == 3).Count(a => a > 0) > 400);
                Assert.NotNull(Notifier.Badge(42));
            }
            catch (Exception e) { error = e; }
            finally { done.Set(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        done.Wait(TimeSpan.FromSeconds(20));
        Assert.Null(error);
    }

    [Fact]
    public void NotificationAnswersOnlyTheOpenToolRequest()
    {
        using var f = new CoordinatorFixture();
        Assert.False(f.C.AnswerFromNotification("missing", "r1", true).Ok);
        Assert.True(new AppSettings().WindowsNotifications);
        Assert.True(Coordinator.Editable("WindowsNotifications"));
        Assert.Empty(f.C.AttentionItems());
        Assert.Empty(f.C.RecentProjectPaths(5));
    }
}
