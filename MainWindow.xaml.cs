using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AspectEnvironmentLauncher;

public partial class MainWindow : Window
{
    // One shared browser profile, so a login in one tab carries over to its duplicates.
    private CoreWebView2Environment? _webEnv;

    // Only the tabs of the active environment are shown. Other tabs stay open in the
    // background (page and login kept) and come back when you pick their environment.
    // null = show every tab.
    private string? _activeEnvName;
    private readonly Dictionary<string, TabItem> _lastTabPerEnv = new();

    public MainWindow()
    {
        InitializeComponent();
        LoadEnvironments();
        BrowserTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == BrowserTabs && BrowserTabs.SelectedItem is TabItem t && t.Tag is BrowserTabInfo i)
                _lastTabPerEnv[i.Environment.Name] = t;
        };
    }

    private bool IsVisibleTab(TabItem t) =>
        _activeEnvName == null || (t.Tag as BrowserTabInfo)?.Environment.Name == _activeEnvName;

    // Shows only the active environment's tabs and picks one of them.
    private void ApplyTabFilter()
    {
        foreach (var t in BrowserTabs.Items.OfType<TabItem>())
            t.Visibility = IsVisibleTab(t) ? Visibility.Visible : Visibility.Collapsed;

        if (BrowserTabs.SelectedItem is not TabItem sel || !IsVisibleTab(sel))
        {
            TabItem? pick = null;
            if (_activeEnvName != null && _lastTabPerEnv.TryGetValue(_activeEnvName, out var last) && BrowserTabs.Items.Contains(last))
                pick = last;
            pick ??= BrowserTabs.Items.OfType<TabItem>().LastOrDefault(IsVisibleTab);
            BrowserTabs.SelectedItem = pick;
        }
        UpdateEmptyState();
    }

    private void ShowAllTabs_Click(object sender, RoutedEventArgs e)
    {
        _activeEnvName = null;
        ApplyTabFilter();
    }

    private void LoadEnvironments()
    {
        try
        {
            EnvironmentList.ItemsSource = EnvironmentConfig.Load().Environments;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not read {EnvironmentConfig.FilePath}:\n\n{ex.Message}",
                "Config error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<CoreWebView2Environment> GetWebEnvironmentAsync()
    {
        if (_webEnv != null) return _webEnv;
        var dataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AspectEnvironmentLauncher", "WebView2");
        var options = new CoreWebView2EnvironmentOptions
        {
            // Lets work/school (Azure AD / Entra ID) logins use the Windows account automatically.
            AllowSingleSignOnUsingOSPrimaryAccount = true,
            // Lets Windows Integrated Authentication (Kerberos/NTLM) sites log in like Edge does.
            AdditionalBrowserArguments = "--auth-server-allowlist=* --auth-negotiate-delegate-allowlist=*",
        };
        _webEnv = await CoreWebView2Environment.CreateAsync(null, dataFolder, options);
        return _webEnv;
    }

    // Click on an environment: switch to its tab if one is open, otherwise open one.
    private async void OpenEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EnvironmentEntry env) return;

        _activeEnvName = env.Name;
        var hasTab = BrowserTabs.Items.OfType<TabItem>()
            .Any(t => (t.Tag as BrowserTabInfo)?.Environment.Name == env.Name);
        if (hasTab)
        {
            ApplyTabFilter();
            return;
        }
        await OpenTabAsync(env, env.Url);
    }

    // Duplicate button: always opens a NEW tab. If a tab of this environment is open,
    // the new tab copies the page it is currently on; otherwise it opens the configured URL.
    private async void DuplicateEnvironment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EnvironmentEntry env) return;

        var source = BrowserTabs.SelectedItem is TabItem sel && (sel.Tag as BrowserTabInfo)?.Environment.Name == env.Name
            ? sel
            : BrowserTabs.Items.OfType<TabItem>().LastOrDefault(t => (t.Tag as BrowserTabInfo)?.Environment.Name == env.Name);

        var url = (source?.Tag as BrowserTabInfo)?.Browser.Source?.ToString() ?? env.Url;
        _activeEnvName = env.Name;
        await OpenTabAsync(env, url);
    }

    private async Task OpenTabAsync(EnvironmentEntry env, string url, CoreWebView2NewWindowRequestedEventArgs? popup = null)
    {
        var browser = new WebView2();
        var info = new BrowserTabInfo(env, browser);

        var title = new TextBlock { Text = env.Name, Foreground = env.TextBrush, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "✕", Foreground = env.TextBrush, Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4, 0, 4, 0), BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, ToolTip = "Close tab" };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(title);
        header.Children.Add(close);

        // Coloured bar along the top of the page as well, so the environment is obvious at a glance.
        var content = new DockPanel();
        var bar = new Border { Height = 4, Background = env.ColorBrush };
        DockPanel.SetDock(bar, Dock.Top);
        content.Children.Add(bar);
        content.Children.Add(browser);

        // The tab itself is filled with the environment colour (see the TabItem style in App.xaml).
        var tab = new TabItem { Header = header, Content = content, Tag = info, Background = env.ColorBrush };
        close.Click += (_, _) => CloseTab(tab);

        BrowserTabs.Items.Add(tab);
        BrowserTabs.SelectedItem = tab;
        ApplyTabFilter();

        try
        {
            await browser.EnsureCoreWebView2Async(await GetWebEnvironmentAsync());

            // Stops tracking prevention from blocking the login provider's cookies (a common cause of login loops).
            browser.CoreWebView2.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.Basic;

            browser.CoreWebView2.DocumentTitleChanged += (_, _) =>
                title.Text = $"{env.Name} · {browser.CoreWebView2.DocumentTitle}";

            // Links and popups that would open a new window open as a new tab in the app instead.
            // The new tab is handed back to the page as its popup, so login popups can still
            // report back to the page that opened them.
            browser.CoreWebView2.NewWindowRequested += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try { await OpenTabAsync(env, args.Uri, args); }
                finally { deferral.Complete(); }
            };

            // If a page fails to load, show why instead of a blank tab.
            browser.CoreWebView2.NavigationCompleted += (_, args) =>
            {
                if (args.IsSuccess || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                var failedUrl = System.Net.WebUtility.HtmlEncode(browser.Source?.ToString() ?? url);
                browser.CoreWebView2.NavigateToString(
                    $"<html><body style='font-family:Segoe UI;padding:24px'><h2>Could not open the page</h2>" +
                    $"<p><b>URL:</b> {failedUrl}</p><p><b>Reason:</b> {args.WebErrorStatus} (HTTP {args.HttpStatusCode})</p>" +
                    "<p>Send this reason to Claude to get it fixed.</p></body></html>");
            };

            // Popups closing themselves (common after a login popup finishes) close their tab.
            browser.CoreWebView2.WindowCloseRequested += (_, _) => CloseTab(tab);

            if (popup != null)
            {
                popup.NewWindow = browser.CoreWebView2;
                popup.Handled = true;
            }
            else
            {
                browser.CoreWebView2.Navigate(url);
            }
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "Microsoft Edge WebView2 Runtime is not installed.\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                "WebView2 missing", MessageBoxButton.OK, MessageBoxImage.Error);
            CloseTab(tab);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {url}:\n\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseTab(TabItem tab)
    {
        if (!BrowserTabs.Items.Contains(tab)) return;
        (tab.Tag as BrowserTabInfo)?.Browser.Dispose();
        BrowserTabs.Items.Remove(tab);
        foreach (var key in _lastTabPerEnv.Where(kv => kv.Value == tab).Select(kv => kv.Key).ToList())
            _lastTabPerEnv.Remove(key);
        ApplyTabFilter();
    }

    private void UpdateEmptyState()
    {
        var any = BrowserTabs.Items.OfType<TabItem>().Any(IsVisibleTab);
        BrowserTabs.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        var hidden = BrowserTabs.Items.OfType<TabItem>().Count(t => !IsVisibleTab(t));
        ActiveEnvText.Text = _activeEnvName == null
            ? "Showing all tabs"
            : $"Showing {_activeEnvName}" + (hidden > 0 ? $" · {hidden} other tab(s) hidden" : "");
    }

    private void EditConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(EnvironmentConfig.FilePath)) EnvironmentConfig.Load();
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{EnvironmentConfig.FilePath}\"") { UseShellExecute = true });
    }

    private void ReloadConfig_Click(object sender, RoutedEventArgs e) => LoadEnvironments();

    private record BrowserTabInfo(EnvironmentEntry Environment, WebView2 Browser);
}
