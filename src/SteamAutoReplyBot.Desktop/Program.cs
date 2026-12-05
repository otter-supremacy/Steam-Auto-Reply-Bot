using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SteamAutoReplyBot.Desktop;

internal static class Program
{
    internal const string Brand = "Steam auto reply bot by otter";

    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var options = DesktopOptions.Parse(args);
            var instance = @"Local\SteamAutoReplyBot-" + Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(options.Directory.ToUpperInvariant())))[..24];
            using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, instance + "-open");
            using var mutex = new Mutex(true, instance, out var first);
            if (!first)
            {
                activate.Set();
                return;
            }
            using var context = new TrayApp(options, activate);
            Application.Run(context);
            mutex.ReleaseMutex();
        }
        catch (Exception error) { MessageBox.Show(error.Message, Brand, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}

internal sealed record DesktopOptions(string Directory, int Port, bool StartInTray)
{
    internal string BaseUrl => $"http://127.0.0.1:{Port}";
    internal string WorkerPath => Path.Combine(AppContext.BaseDirectory, "worker", "SteamAutoReplyBot.exe");

    internal static DesktopOptions Parse(string[] args)
    {
        string? Option(string name)
        {
            var index = Array.IndexOf(args, name);
            if (index == -1) return null;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--"))
                throw new ArgumentException("Supply a value for " + name + ".");
            return args[index + 1];
        }
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Option("--data-dir")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamAutoReplyBot")));
        if (!int.TryParse(Option("--port") ?? "3242", out var port) || port is < 1024 or > 65535)
            throw new ArgumentException("Port must be between 1024 and 65535.");
        return new(data, port, args.Contains("--start-in-tray"));
    }
}

internal sealed class TrayApp : ApplicationContext
{
    private readonly DesktopOptions options;
    private readonly Form window = new()
    {
        Text = Program.Brand, Width = 1100, Height = 820, MinimumSize = new(540, 450),
        StartPosition = FormStartPosition.CenterScreen
    };
    private readonly NotifyIcon tray;
    private readonly Icon otterIcon;
    private readonly ContextMenuStrip menu = new();
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly HttpClient http;
    private readonly CancellationTokenSource stop = new();
    private readonly System.Windows.Forms.Timer healthTimer = new() { Interval = 10000 };
    private readonly RegisteredWaitHandle activation;
    private Process? worker;
    private string? pairingKey;
    private Task? setupWeb;
    private bool ready;
    private bool exiting;
    private bool restarting;
    private bool useBrowser;

    internal TrayApp(DesktopOptions options, EventWaitHandle activate)
    {
        this.options = options;
        using (var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("Otter.ico")!)
        using (var embedded = new Icon(stream))
            otterIcon = (Icon)embedded.Clone();
        window.Icon = otterIcon;
        http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(options.BaseUrl), Timeout = TimeSpan.FromSeconds(2)
        };
        http.DefaultRequestHeaders.Add("X-Steam-Reply-Request", "1");
        window.Controls.Add(web);
        menu.Items.Add("Open settings", null, async (_, _) => await OpenSettingsAsync());
        menu.Items.Add("Hide settings", null, (_, _) => window.Hide());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, async (_, _) => await QuitAsync());
        tray = new NotifyIcon { Icon = window.Icon, Text = Program.Brand, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += async (_, _) => await OpenSettingsAsync();
        window.Resize += (_, _) => { if (window.WindowState == FormWindowState.Minimized) window.Hide(); };
        window.FormClosing += async (_, eventArgs) =>
        {
            if (exiting) return;
            eventArgs.Cancel = true;
            if (eventArgs.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing) await QuitAsync();
            else window.Hide();
        };
        _ = window.Handle;
        activation = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) =>
        {
            try { window.BeginInvoke(async () => await OpenSettingsAsync()); }
            catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, executeOnlyOnce: false);
        healthTimer.Tick += async (_, _) =>
        {
            if (worker is not { HasExited: true } || restarting || exiting) return;
            restarting = true;
            ready = false;
            try { await EnsureWorkerAsync(); if (web.CoreWebView2 is not null) web.Reload(); }
            catch (Exception) when (!exiting) { tray.ShowBalloonTip(4000, Program.Brand, "The local worker could not restart.", ToolTipIcon.Warning); }
            catch (OperationCanceledException) when (exiting) { }
            finally { restarting = false; }
        };
        Application.Idle += StartAsync;
    }

    private async void StartAsync(object? sender, EventArgs args)
    {
        Application.Idle -= StartAsync;
        try
        {
            if (!options.StartInTray) window.Show();
            await EnsureWorkerAsync();
            healthTimer.Start();
            if (!options.StartInTray) await OpenSettingsAsync();
        }
        catch (Exception error) when (!exiting)
        {
            MessageBox.Show(window, error.Message, Program.Brand, MessageBoxButtons.OK, MessageBoxIcon.Error);
            await QuitAsync();
        }
        catch (OperationCanceledException) when (exiting) { }
    }

    private Process RunWorker(string command)
    {
        if (!File.Exists(options.WorkerPath))
            throw new FileNotFoundException("Extract the complete archive and keep the worker folder beside SteamAutoReplyBot.Desktop.exe.");
        var start = new ProcessStartInfo(options.WorkerPath)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (var argument in new[] { command, "--data-dir", options.Directory, "--port", options.Port.ToString() })
            start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException("Could not start the local worker.");
    }

    private async Task ReadPairingKeyAsync(CancellationToken token)
    {
        if (pairingKey is not null || !File.Exists(Path.Combine(options.Directory, "session-dashboard.secret"))) return;
        using var process = RunWorker("dashboard-key");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        var key = (await output).Trim();
        await errors;
        if (process.ExitCode != 0 || key.Length != 64) return;
        pairingKey = key;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    private async Task<bool> IsReadyAsync(CancellationToken token)
    {
        if (pairingKey is null) return false;
        try { using var response = await http.GetAsync("/api/state", token); return response.IsSuccessStatusCode; }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    private async Task EnsureWorkerAsync()
    {
        var token = stop.Token;
        await ReadPairingKeyAsync(token);
        if (await IsReadyAsync(token)) { ready = true; return; }
        worker?.Dispose();
        worker = RunWorker("serve");
        worker.OutputDataReceived += (_, _) => { };
        worker.ErrorDataReceived += (_, _) => { };
        worker.BeginOutputReadLine();
        worker.BeginErrorReadLine();
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (worker.HasExited) throw new IOException("The local worker exited. Check the data directory and dashboard port.");
            await ReadPairingKeyAsync(token);
            if (await IsReadyAsync(token)) { ready = true; return; }
            await Task.Delay(500, token);
        }
        throw new TimeoutException("The local worker did not become ready.");
    }

    private async Task OpenSettingsAsync()
    {
        if (exiting) return;
        try
        {
            if (useBrowser) { OpenBrowser(PairedUrl); return; }
            window.Show();
            window.WindowState = FormWindowState.Normal;
            window.Activate();
            if (ready) await (setupWeb ??= InitializeWebAsync());
        }
        catch (Exception error) when (!exiting)
        {
            setupWeb = null;
            MessageBox.Show(window, error.Message, Program.Brand, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (OperationCanceledException) when (exiting) { }
    }

    private string PairedUrl => options.BaseUrl + "/#key=" + pairingKey;

    private async Task InitializeWebAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(options.Directory, "webview"));
            if (exiting) return;
            await web.EnsureCoreWebView2Async(environment);
            if (exiting) return;
            var view = web.CoreWebView2;
            view.Settings.IsPasswordAutosaveEnabled = false;
            view.Settings.IsGeneralAutofillEnabled = false;
            view.NavigationStarting += (_, args) =>
            {
                if (args.Uri == "about:blank" || Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)
                    && uri.GetLeftPart(UriPartial.Authority) == options.BaseUrl) return;
                args.Cancel = true;
                OpenAllowedLink(args.Uri);
            };
            view.NewWindowRequested += (_, args) => { args.Handled = true; OpenAllowedLink(args.Uri); };
            view.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            web.Source = new Uri(PairedUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (exiting) return;
            useBrowser = true;
            window.Hide();
            OpenBrowser(PairedUrl);
        }
    }

    private static void OpenAllowedLink(string url)
    {
        if (url is "https://console.groq.com/login" or "https://console.groq.com/keys"
            or "https://steamcommunity.com/profiles/76561198801078511/"
            or "https://github.com/otter-supremacy/Steam-Auto-Reply-Bot/blob/main/CHANGELOG.md")
            OpenBrowser(url);
    }

    private static void OpenBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private async Task QuitAsync()
    {
        if (exiting) return;
        exiting = true;
        ready = false;
        healthTimer.Stop();
        stop.Cancel();
        if (worker is { HasExited: false })
        {
            try { using var response = await http.PostAsync("/api/shutdown", null); }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { await worker.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!worker.HasExited) worker.Kill(); }
        }
        tray.Visible = false;
        window.Close();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.Idle -= StartAsync;
            activation.Unregister(null);
            healthTimer.Dispose();
            tray.Dispose();
            menu.Dispose();
            window.Dispose();
            otterIcon.Dispose();
            worker?.Dispose();
            http.Dispose();
            stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
