using System.IO;
using System.Windows;
using System.Windows.Controls;
using AgentsToTabs.Core.Coordinator;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentsToTabs.App;

public static class WebHost
{
    private static CoreWebView2Environment? _env;

    public static async Task<CoreWebView2Environment> Environment(Coordinator c)
    {
        if (_env is not null) return _env;
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection --disable-background-networking",
            AllowSingleSignOnUsingOSPrimaryAccount = false,
        };
        _env = await CoreWebView2Environment.CreateAsync(null, c.Paths.Renderer, options);
        return _env;
    }

    public static async Task<WebView2> Create(Coordinator c, Grid host, string profile, string page)
    {
        var env = await Environment(c);
        var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 30, 41, 59) };
        host.Children.Clear();
        host.Children.Add(web);
        var controllerOptions = env.CreateCoreWebView2ControllerOptions();
        controllerOptions.ProfileName = Sanitize(profile);
        controllerOptions.IsInPrivateModeEnabled = false;
        await web.EnsureCoreWebView2Async(env, controllerOptions);
        var core = web.CoreWebView2;
        var s = core.Settings;
#if DEBUG
        s.AreDevToolsEnabled = true;
#else
        s.AreDevToolsEnabled = false;
#endif
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        s.IsStatusBarEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = true;
        web.KeyDown += (_, e) =>
        {
            if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0) return;
            var zoom = e.Key switch
            {
                System.Windows.Input.Key.OemPlus or System.Windows.Input.Key.Add => web.ZoomFactor + 0.1,
                System.Windows.Input.Key.OemMinus or System.Windows.Input.Key.Subtract => web.ZoomFactor - 0.1,
                System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0 => 1.0,
                _ => 0
            };
            if (zoom == 0) return;
            web.ZoomFactor = Math.Clamp(Math.Round(zoom, 2), 0.5, 3);
            e.Handled = true;
        };
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        core.SetVirtualHostNameToFolderMapping("agentstotabs.app", root, CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Bridge.Origin + "/", StringComparison.Ordinal)) e.Cancel = true;
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.Navigate($"{Bridge.Origin}/{page}");
        return web;
    }

    private static string Sanitize(string profile)
    {
        var clean = new string(profile.Where(char.IsLetterOrDigit).ToArray());
        return clean.Length == 0 ? "default" : clean[..Math.Min(clean.Length, 60)];
    }
}
