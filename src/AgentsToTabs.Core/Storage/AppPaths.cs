using System.Security.AccessControl;
using System.Security.Principal;

namespace AgentsToTabs.Core.Storage;

public sealed class AppPaths
{
    public string Root { get; }
    public string Data => Path.Combine(Root, "data");
    public string Database => Path.Combine(Data, "agentstotabs.db");
    public string Profiles => Path.Combine(Root, "profiles");
    public string Renderer => Path.Combine(Root, "renderer");
    public string Exchange => Path.Combine(Root, "exchange");
    public string Blobs => Path.Combine(Root, "blobs");
    public string Diagnostics => Path.Combine(Root, "diagnostics");
    public string Runtime => Path.Combine(Root, "runtime");
    public string Keys => Path.Combine(Root, "keys");
    public string Staging => Path.Combine(Root, "staging");

    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentsToTabs");
    }

    public string ProfileConfigDir(string accountId) => Path.Combine(Profiles, accountId, "claude");
    public string ProfileCodexDir(string accountId) => Path.Combine(Profiles, accountId, "codex");
    public string ProfileRuntimeDir(string accountId) => Path.Combine(Profiles, accountId, "runtime");
    public string AccountBlobs(string accountId) => Path.Combine(Blobs, accountId);

    public string? EnsureCreated(bool harden = true)
    {
        Directory.CreateDirectory(Root);
        if (harden && !(TryHarden(Root) && SafeIsPrivate(Root)))
            return $"The data folder {Root} could not be limited to your Windows account, so other users of this PC might read your drafts and history.";
        foreach (var d in new[] { Data, Profiles, Renderer, Exchange, Blobs, Diagnostics, Runtime, Keys, Staging })
            Directory.CreateDirectory(d);
        if (harden && !SafeIsPrivate(Root))
            return $"The data folder {Root} lost its private permissions while it was being prepared.";
        return null;
    }

    public static bool SafeIsPrivate(string dir)
    {
        try { return IsPrivate(dir); }
        catch { return false; }
    }

    public FileStream? TryLockInstance()
    {
        try { return new FileStream(Path.Combine(Root, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static bool TryHarden(string dir)
    {
        try
        {
            var di = new DirectoryInfo(dir);
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var user = WindowsIdentity.GetCurrent().User!;
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            const InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            sec.SetOwner(user);
            di.SetAccessControl(sec);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPrivate(string dir)
    {
        var sec = new DirectoryInfo(dir).GetAccessControl();
        var user = WindowsIdentity.GetCurrent().User!;
        var allowed = new HashSet<string>
        {
            user.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
        };
        foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (r.AccessControlType == AccessControlType.Allow && !allowed.Contains(r.IdentityReference.Value))
                return false;
        return true;
    }
}
