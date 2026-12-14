using System.Security.AccessControl;
using System.Security.Principal;

namespace AgentsToTabs.Core.Storage;

/// <summary>
/// Application-owned storage under the Windows user's local application data folder.
/// Separate areas for runtime, profiles, renderer data, draft exchange, blobs and diagnostics.
/// </summary>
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
    public string Ledger => Path.Combine(Root, "ownership-ledger.json");

    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgentsToTabs");
    }

    public string ProfileConfigDir(string accountId) => Path.Combine(Profiles, accountId, "claude");
    public string ProfileRuntimeDir(string accountId) => Path.Combine(Profiles, accountId, "runtime");
    public string AccountBlobs(string accountId) => Path.Combine(Blobs, accountId);

    public void EnsureCreated(bool harden = true)
    {
        foreach (var d in new[] { Root, Data, Profiles, Renderer, Exchange, Blobs, Diagnostics, Runtime, Keys, Staging })
            Directory.CreateDirectory(d);
        if (harden) TryHarden(Root);
    }

    /// <summary>
    /// Restricts the app folder to the current user and SYSTEM (inheritance removed).
    /// Administrators and same-user processes are not excluded; this denies other ordinary Windows users.
    /// </summary>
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

    /// <summary>Returns true when no principal other than the current user, SYSTEM or Administrators has access.</summary>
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
