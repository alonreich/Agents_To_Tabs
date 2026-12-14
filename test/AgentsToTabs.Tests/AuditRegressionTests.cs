using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Domain;
using System.Text;
namespace AgentsToTabs.Tests;
public class AuditRegressionTests {
[Fact] public void UndoLeavesManualEdit(){
 using var f=new CoordinatorFixture();
 var a=f.C.AddAccount(AccountKind.Subscription,"A").Id!;
 string B(string s)=>f.C.Blobs.Put(a,Encoding.UTF8.GetBytes(s),DateTimeOffset.UtcNow.AddDays(1));
 ChangeRecord R(int i,string before,string after)=>new(){Id=i,AccountId=a,Path="demo.txt",OldHash=B(before),NewHash=B(after),Attribution="confirmed",MissionId="m",PromptId="p"};
 var first=R(1,"original\nkeep\n","agent1\nkeep\n");
 var last=R(3,"agent1\nMANUAL\n","agent2\nMANUAL\n");
 File.WriteAllText(Path.Combine(f.ProjectA.Path,"demo.txt"),"agent2\nMANUAL\n");
 var pv=f.C.History.PreviewRestoreSet(new[]{first,last},f.ProjectA.Path).Single().Preview;
 if(pv.CanApply) Assert.Contains("MANUAL",pv.Proposed);
}
[Fact] public void SelectionKeepsOtherTitlePrivate(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var b=c.AddAccount(AccountKind.Subscription,"B").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var other=f.NewMission(a,f.ProjectA.Path);
 c.Rename(other,"PrivateNotesMarker");c.WaitFor(m,other);
 var plan=c.PrepareTransfer(c.GetMission(m)!.ProjectId,b,[m],true);
 Assert.DoesNotContain("PrivateNotesMarker",plan.Text);
}
[Fact] public void UnknownRecipientHeld(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var b=c.AddAccount(AccountKind.Subscription,"B").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);
 Assert.True(c.PrepareTransfer(c.GetMission(m)!.ProjectId,b,[m],true).Blocked);
}
[Fact] public void SamePromptCannotBeSentTwiceFromOneDraft(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var v=c.Workspace(a).Tabs.Single().ViewId;
 var d=c.GetDrafts(m).Single().Id;
 Assert.True(c.Submit(v,0,"one",d).Ok);
 c.Submit(v,0,"one",d);Assert.Single(c.Queue.Values);
}
[Fact] public void RecoveryDoesNotOverrideManualPause(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);c.PauseAll(a);c.ResumeEligible(a);
 Assert.Contains(HoldKinds.ManualPause,c.GetMission(m)!.Holds);
}
[Fact] public void ClosingQueuedTabIsDeliberate(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var v=c.Workspace(a).Tabs.Single().ViewId;
 c.Submit(v,0,"one",null);
 Assert.True(c.QueryClose(v).NeedsChoice);
}
[Fact] public void RefusalHasRecoveryPath(){
 var now=DateTimeOffset.UtcNow;var ds=new List<UsageDecision>();var st=new AppSettings();
 UsageEvaluator.Evaluate("a",new(){ObservedAt=now,ProviderRefused=true},now,st,ds);
 now=now.AddDays(10);
 var ev=UsageEvaluator.Evaluate("a",new(){ObservedAt=now,FiveHourPct=1,WeeklyPct=2,FiveHourReset=now.AddHours(4),WeeklyReset=now.AddDays(4)},now,st,ds);
 Assert.False(ev.Exhausted);
}
[Fact] public async Task NewAccountHasNoPriorRecoveryTitles(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var b=c.AddAccount(AccountKind.Subscription,"B").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);
 c.Rename(m,"PrivateNotesMarker");var x=c.GetMission(m)!;x.LastRunState="Busy";c.SaveMission(x);c.SwitchAccount(b);
 await c.ShutdownAsync();
 using var n=new AgentsToTabs.Core.Coordinator.Coordinator(new(){Paths=new(f.Data.Path),StartTimers=false,HardenFolders=false,ClaudeExeOverride=Path.Combine(Environment.SystemDirectory,"cmd.exe")});
 n.Start();
 Assert.DoesNotContain("PrivateNotesMarker",System.Text.Json.JsonSerializer.Serialize(n.Snapshot()));
}
[Fact] public void ReopeningBlockerRestoresWait(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var other=f.NewMission(a,f.ProjectA.Path);
 c.WaitFor(m,other);c.MarkComplete(other,null);c.Reopen(other);
 Assert.Contains(HoldKinds.Dependency,c.GetMission(m)!.Holds);
}
[Fact] public void UsageReplyBoundToOneShownWindow(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);
 c.RecordUsage(new(){AccountId=a,ObservedAt=f.Clock,FiveHourPct=96,WeeklyPct=99,FiveHourReset=f.Clock.AddHours(4),WeeklyReset=f.Clock.AddDays(3)});
 Assert.Equal(2,c.UsageState[a].NeedsAnswer.Count);
 c.AnswerUsage(a,"continue",true);
 Assert.Single(c.UsageState[a].NeedsAnswer);
}

[Fact] public void MissingBeforeImageCannotBeInverted(){
 using var f=new CoordinatorFixture();
 var a=f.C.AddAccount(AccountKind.Subscription,"A").Id!;
 var file=Path.Combine(f.ProjectA.Path,"demo.txt");
 File.WriteAllText(file,"edited content");
 var hash=f.C.Blobs.Put(a,File.ReadAllBytes(file),DateTimeOffset.UtcNow.AddDays(1));
 var pv=f.C.History.PreviewRestore(new ChangeRecord(){AccountId=a,Path="demo.txt",Kind="modify",OldHash=null,NewHash=hash},f.ProjectA.Path);
 Assert.False(pv.CanApply);
}
[Fact] public async Task ExtraFolderDoesNotMoveToAnotherOwner(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var b=c.AddAccount(AccountKind.Subscription,"B").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var pid=c.GetMission(m)!.ProjectId;
 c.Accounts[a].VerifiedPrincipal="org-a:user-a";c.Accounts[b].VerifiedPrincipal="org-b:user-b";
 Assert.True(c.AddGrant(pid,new(){Kind="folder",Target=f.ProjectB.Path,Scope="persistent",Write=true}).Ok);
 var plan=c.PrepareTransfer(pid,b,[m],true);
 Assert.False(plan.Blocked);
 Assert.True((await c.CommitTransfer(plan.Id,plan.Hash,false,false)).Ok);
 Assert.Empty(c.GetProject(pid)!.Grants);
}
[Fact] public void CheckpointDoesNotReplaceManualSectionEditSilently(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var pid=c.GetMission(m)!.ProjectId;
 var p=c.PrepareHandover(pid,[m]);Assert.True(c.PublishHandover(p.Id,p.Hash).Ok);
 var path=Path.Combine(f.ProjectA.Path,"TASK-IN-PROGRESS.md");
 var text=File.ReadAllText(path).Replace("### Progress","### Progress\nManualMarker");
 Assert.Contains("ManualMarker",text);File.WriteAllText(path,text);
 var next=c.PrepareHandover(pid,[m]);
 Assert.True(next.Blocked || next.Text.Contains("ManualMarker") || next.Warnings.Any(w=>w.Contains("edited",StringComparison.OrdinalIgnoreCase)));
}
[Fact] public void UnsentDraftFromOtherMissionSurvivesSend(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 var m=f.NewMission(a,f.ProjectA.Path);var other=f.NewMission(a,f.ProjectA.Path);
 var d=c.GetDrafts(other).Single();
 Assert.True(c.SaveDraftText(d.Id,"PrivateMarker",d.Revision,true,0,0,0).Ok);
 c.Submit(c.Workspace(a).Tabs.Single(t=>t.MissionId==m).ViewId,0,"one",d.Id);
 Assert.Contains(c.GetDrafts(other),x=>x.Text=="PrivateMarker");
}

[Fact] public void RemovingLastProfileReturnsToSetup(){
 using var f=new CoordinatorFixture();var c=f.C;
 var a=c.AddAccount(AccountKind.Subscription,"A").Id!;
 Assert.True(c.RemoveAccount(a,false).Ok);
 var err=Record.Exception(()=>{_ = c.Snapshot();});
 Assert.Null(err);
 Assert.Null(c.ActiveAccountId);
}
}
