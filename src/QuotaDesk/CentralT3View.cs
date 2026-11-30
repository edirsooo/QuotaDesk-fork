using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// The official T3 Code web interface, served by the T3 desktop app the user already has open. One host per window: a state screen (not found, closed, error) with four actions, and
/// the page itself once the server is verified. The page gets its own WebView2 profile (one per environment GUID), no
/// host objects and no web messages, and stays inside the verified origin: other pages, frames and requests are refused.
///  it works as in T3's own window (CentralT3Policy and CentralT3Tools): links the user clicks open in the
/// system browser, files are saved through "Salvar como", T3's page may use the microphone and the clipboard. A watch
/// closes the page as soon as the verified T3 instance stops owning the port, and every callback only touches the attempt
/// it belongs to. Pairing is typed by the user on T3's own screen: nothing here reads, stores or logs a code, a QR, a
/// cookie or a session.
/// </summary>
internal sealed partial class CentralT3Host : Panel
{
    internal const string DownloadUrl = "https://t3.codes/download";

    private readonly Panel _state = new() { Dock = DockStyle.Fill };
    private readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _message = new() { AutoSize = false, TextAlign = ContentAlignment.TopCenter };
    private readonly PillButton _open = Pill("Abrir T3 Code"), _retry = Pill("Verificar de novo"), _download = Pill("Baixar T3 Code"), _classic = Pill("Usar Central clássica");
    private readonly System.Windows.Forms.Timer _watch = new() { Interval = 3000 };
    private readonly CancellationTokenSource _closing = new();
    private WebView2? _view;
    private CentralT3Discovery.T3Found? _found;
    private Task? _attempt;
    private int _generation;
    private bool _checking;
    private float _s = 1;

    /// <summary>"Usar Central clássica": the owner shows Mesa, Claude and Codex.</summary>
    internal event Action? ClassicRequested;
    /// <summary>A line about the connection, for a status bar (the proof window shows it).</summary>
    internal event Action<string>? StatusChanged;
    /// <summary>The profile root; a check passes a throwaway one.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal string ProfileRoot { get; init; } = Path.Combine(ClaudeIntegration.DataDirectory, "central-t3");
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal bool ShowClassicButton { get; init; } = true;
    internal bool HasPage => _view is not null;
    internal Uri? Origin => _found?.Origin;

    public CentralT3Host()
    {
        BackColor = Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));
        _state.BackColor = BackColor;
        _title.ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text;
        _message.ForeColor = Theme.Modern ? Theme.ModernDim : Theme.TextDim;
        _state.Controls.AddRange([_title, _message, _open, _retry, _download, _classic]);
        _state.Resize += (_, _) => LayoutState();
        Controls.Add(_state);
        _open.Click += (_, _) => OpenDesktop();
        _retry.Click += (_, _) => _ = ConnectAsync();
        _download.Click += (_, _) => OpenOutsideByClick(DownloadUrl);
        _classic.Click += (_, _) => ClassicRequested?.Invoke();
        _watch.Tick += (_, _) => _ = WatchAsync();
        ShowState("Procurando o T3 Code…", "Conferindo se o app do T3 Code está aberto neste computador.", busy: true);
    }

    internal static PillButton Pill(string text)
    {
        var b = new PillButton { Text = text, AccessibleName = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, Cursor = Cursors.Hand,
            BackColor = Theme.Modern ? Theme.ModernRaised : Theme.Skin(Color.FromArgb(22, 27, 42)), ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text };
        b.FlatAppearance.BorderColor = Theme.Modern ? Theme.ModernEdge : Theme.Skin(Color.FromArgb(60, 68, 90));
        b.FlatAppearance.MouseOverBackColor = Theme.Modern ? Color.FromArgb(48, 52, 58) : Theme.Skin(Color.FromArgb(32, 40, 62));
        return b;
    }

    /// <summary>Only a new scale places things again (the state screen already follows its own size).</summary>
    internal void Fit(float scale) { if (scale == _s) return; _s = scale; LayoutState(); }

    private void LayoutState()
    {
        int P(float v) => (int)Math.Round(v * _s);
        var width = Math.Min(_state.Width - P(40), P(480));
        var x = (_state.Width - width) / 2;
        var buttons = new[] { _open, _retry, _download, _classic }.Where(b => b.Visible).ToArray();
        var h = P(38);
        var block = P(34) + P(14) + P(60) + P(20) + buttons.Length * (h + P(8));
        var y = Math.Max(P(20), (_state.Height - block) / 2);
        _title.Font = Theme.Font(Theme.Modern ? "display" : "mono", 20f * _s, FontStyle.Bold);
        _message.Font = Theme.Modern ? new Font("Segoe UI", 13f * _s, GraphicsUnit.Pixel) : Theme.Font("mono", 13f * _s);
        _title.SetBounds(x, y, width, P(34));
        _message.SetBounds(x, y + P(48), width, P(60));
        var by = y + P(48) + P(60) + P(20);
        foreach (var b in buttons)
        {
            b.Font = Theme.Font(Theme.Modern ? "display" : "mono", 13.5f * _s, FontStyle.Bold);
            b.SetBounds(x + P(40), by, width - P(80), h);
            by += h + P(8);
        }
    }

    private void ShowState(string title, string message, bool busy = false, bool canOpen = false, bool canDownload = false)
    {
        _title.Text = title;
        _message.Text = message;
        _open.Visible = canOpen && !busy;
        _retry.Visible = !busy;
        _download.Visible = canDownload && !busy;
        _classic.Visible = ShowClassicButton;
        _state.Visible = true;
        _state.BringToFront();
        LayoutState();
        StatusChanged?.Invoke(title);
    }

    private bool Gone => IsDisposed || _closing.IsCancellationRequested;

    /// <summary>Shows the page, or starts finding the server; a healthy page is only shown (its draft stays).</summary>
    internal void Activate()
    {
        if (_view is not null || _attempt is { IsCompleted: false }) return;
        _ = ConnectAsync();
    }

    /// <summary>One attempt at a time: a second click waits for the one running.</summary>
    internal Task ConnectAsync(bool quiet = false)
    {
        if (_attempt is { IsCompleted: false } running) return running;
        return _attempt = ConnectCoreAsync(quiet);
    }

    private async Task ConnectCoreAsync(bool quiet)
    {
        if (Gone) return;
        if (_view is null && !quiet) ShowState("Procurando o T3 Code…", "Conferindo se o app do T3 Code está aberto neste computador.", busy: true);
        CentralT3Discovery.T3Found found;
        try { found = await Find(_closing.Token); }
        catch (OperationCanceledException) { return; }
        if (Gone) return;
        if (found.State != CentralT3Discovery.T3State.Ready || found.Origin is null)
        {
            DropView();
            _found = null;
            var installed = File.Exists(CentralT3Discovery.DesktopExe);
            var (title, message) = found.State switch
            {
                CentralT3Discovery.T3State.NotInstalled => ("T3 Code não encontrado", "Instale o T3 Code para usar suas conversas aqui, no celular e no app, todas juntas."),
                CentralT3Discovery.T3State.NotRunning => ("O T3 Code está fechado", "Abra o app do T3 Code; a Central se conecta a ele sozinha. " + found.Detail),
                _ when found.Detail == CentralT3Discovery.NetworkHelp => ("O T3 está aberto para a rede", found.Detail),
                _ => ("Não deu para conectar ao T3 Code", found.Detail)
            };
            ShowState(title, message, canOpen: installed, canDownload: !installed);
            if (found.State != CentralT3Discovery.T3State.NotInstalled) KeepLooking(slower: quiet && found.State != CentralT3Discovery.T3State.NotRunning);   // it connects once the app opens or settles
            return;
        }
        // Another origin, environment or instance than the page on screen: the page and its filters are made anew.
        if (_found is not { } old || old.Origin != found.Origin || old.EnvironmentId != found.EnvironmentId || old.Pid != found.Pid || old.PidStart != found.PidStart)
            DropView();
        _found = found;
        StatusChanged?.Invoke($"T3 Code {found.ServerVersion} · ambiente {found.EnvironmentId.ToString()[..8]}… · {found.Origin.Authority} (só neste PC)");
        if (_view is null) await OpenViewAsync(found);
        if (!Gone && _view is not null) KeepLooking(slower: false);
    }

    /// <summary>Every 3 s: the verified instance must keep the port (page open), or the app may have opened (page closed).</summary>
    private async Task WatchAsync()
    {
        if (_checking || Gone) return;
        _checking = true;
        try
        {
            if (_found is { } found)
            {
                await FollowLookAsync();
                var owned = await Task.Run(() => Owned(found));
                if (Gone || owned || !ReferenceEquals(_found, found)) return;
                DropView();
                _found = null;
                ShowState("O T3 Code fechou ou mudou", "A página foi fechada por segurança. Assim que o T3 Code estiver aberto de novo, a Central volta sozinha.", canOpen: File.Exists(CentralT3Discovery.DesktopExe));
                _watch.Start();   // keeps looking: a new port or a reopened app is found and verified anew (Codex review 4)
                return;
            }
            // Waiting for the app: try again quietly.
            if (_attempt is not { IsCompleted: false } && File.Exists(Path.Combine(CentralT3Discovery.Home, "userdata", "server-runtime.json")))
                await ConnectAsync(quiet: true);
        }
        finally { _checking = false; }
    }

    private async Task OpenViewAsync(CentralT3Discovery.T3Found found)
    {
        var generation = ++_generation;
        var origin = found.Origin!;
        var profile = Path.Combine(ProfileRoot, found.EnvironmentId.ToString("D"));
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, Visible = false };
        Controls.Add(view);
        _view = view;
        bool Alive() => !Gone && generation == _generation;
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, profile, new CoreWebView2EnvironmentOptions(CentralT3Policy.BrowserArguments));
            if (!Alive()) return;
            await view.EnsureCoreWebView2Async(env);
            if (!Alive() || view.CoreWebView2 is not { } core) return;
            // Only a page or browser process that is gone closes the page (a GPU hiccup does not lose the draft).
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
                var kind = e.ProcessFailedKind;
                BeginInvoke(() => Fell(kind, generation));
            };
            await ForgetDenialsAsync(core, origin);
            if (!Alive()) return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(CentralT3Policy.NoBlankWindow);
            if (!Alive()) return;
            await DressAsync(core, origin, Alive);
            if (!Alive()) return;
            // The owner is checked again after the slow start: no await may come between this and the first navigation.
            if (!await Task.Run(() => Owned(found)) || !Alive())
            {
                if (Alive()) { DropView(); _found = null; ShowState("O T3 Code mudou durante a conexão", "A Central tenta de novo sozinha."); KeepLooking(); }
                return;
            }
            // All filters go in before the first navigation (CentralT3Tools, CentralT3Policy).
            Protect(core, origin, Alive);
            AddMenu(core, origin, Alive);
            core.NavigationStarting += (_, e) =>
            {
                if (CentralT3Policy.MayNavigate(origin, e.Uri, Asked(e.Uri))) return;
                e.Cancel = true;
                if (!e.IsRedirected) OpenPopup(core, origin, Alive, e.Uri, e.IsUserInitiated, core.Source);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;   // never a second browser window: the app stays, files get their own window, links leave
                OpenPopup(core, origin, Alive, e.Uri, e.IsUserInitiated, e.OriginalSourceFrameInfo?.Source);
            };
            var shown = false;
            core.NavigationCompleted += (_, e) =>
            {
                if (!Alive()) return;
                if (!e.IsSuccess && !shown && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                {
                    // The first page did not load: the state screen with its buttons stays, and a new click starts over.
                    DropView();
                    _found = null;
                    var again = MayComeBack(_comebacks, DateTime.UtcNow);
                    ShowState("O T3 Code não carregou", "O servidor respondeu, mas a página não abriu. " + (again ? "A Central tenta de novo sozinha." : "Clique em Verificar de novo."));
                    if (again) KeepLooking();
                    return;
                }
                if (!e.IsSuccess) return;
                shown = true;
                view.Visible = true;
                view.BringToFront();
                _state.Visible = false;
            };
            _ready = generation;   // filters in place: only now may the pairing screen be asked for (Codex review 1)
            _going = new Uri(origin.ToString()).AbsoluteUri;
            core.Navigate(_going);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotImplementedException or WebView2RuntimeNotFoundException)
        {
            if (generation != _generation) return;
            DropView();
            _found = null;
            if (Gone) return;
            var noRuntime = ex is WebView2RuntimeNotFoundException;
            ShowState("O navegador embutido não abriu", noRuntime ? "Instale o \"Microsoft Edge WebView2 Runtime\" e tente de novo." : "A Central tenta de novo sozinha.");
            if (!noRuntime) KeepLooking();
        }
    }

    private string? _lookId, _look;
    private DateTime _lookStamp;

    /// <summary>The sidebar's look (CentralT3Look): set before the first page, and again in place when the sheet changes.</summary>
    private async Task DressAsync(CoreWebView2 core, Uri origin, Func<bool> alive, bool now = false)
    {
        var stamp = CentralT3Look.Stamp(LookFile);
        if (CentralT3Look.Load(LookFile) is not { } css) return;   // being written: the next watch reads it
        if (now && css == _look) { _lookStamp = stamp; return; }
        var script = CentralT3Look.Script(origin, css);
        var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
        if (!alive()) return;
        var old = _lookId;
        (_lookId, _look) = (id, null);
        if (now && old is not null) core.RemoveScriptToExecuteOnDocumentCreated(old);
        if (now) await core.ExecuteScriptAsync(script);
        // Only now is it on: a failure leaves the older stamp, and the next watch (3 s) tries again.
        if (alive()) (_look, _lookStamp) = (css, stamp);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal string LookFile { get; init; } = CentralT3Look.UserFile;

    private async Task FollowLookAsync()
    {
        if (_ready != _generation || _view?.CoreWebView2 is not { } core || _found?.Origin is not { } origin) return;
        if (CentralT3Look.Stamp(LookFile) == _lookStamp) return;
        var generation = _generation;
        try { await DressAsync(core, origin, () => !Gone && generation == _generation, now: true); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private int _ready = -1;

    /// <summary>The proof window's "Tela de pareamento": T3's own /pair screen, without any fragment.</summary>
    internal void OpenPairing()
    {
        if (_ready != _generation) return;
        if (_found?.Origin is { } o && _view?.CoreWebView2 is { } core) Go(core, new Uri(o, "/pair").ToString());
    }

    internal void FocusPage() { if (_view is { Visible: true } v) v.Focus(); }

    private void OpenDesktop()
    {
        if (!StartDesktop()) return;
        ShowState("Abrindo o T3 Code…", "A Central se conecta assim que o app estiver pronto.", busy: true);
        KeepLooking(slower: false);
        _retry.Visible = true;
        LayoutState();
    }

    /// <summary>The fixed download page or a link of the page, only on the user's click.</summary>
    private static void OpenOutsideByClick(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private void DropView()
    {
        _generation++;
        _watch.Stop();
        _going = null;
        _hungSince = _hungLast = default;
        foreach (var window in _fetching.ToArray()) window.Dispose();
        _fetching.Clear();
        _viewer?.Dispose();
        _viewer = null;
        if (_view is not { } view) return;
        _view = null;
        Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing.Cancel();
            DropView();
            _watch.Dispose();
            _closing.Dispose();
        }
        base.Dispose(disposing);
    }

    // ---------------------------------------------------------------- the tab's icon

    private static readonly Lazy<Image?> AppIcon = new(() =>
    {
        try
        {
            if (!File.Exists(CentralT3Discovery.DesktopExe)) return null;
            using var icon = Icon.ExtractAssociatedIcon(CentralT3Discovery.DesktopExe);
            return icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException) { return null; }
    });

    /// <summary>T3's own app icon when installed; else a quiet "T3" tile.</summary>
    internal static void PaintIcon(Graphics g, RectangleF box)
    {
        using var tile = Theme.Rounded(box, 5);
        if (AppIcon.Value is { } icon)
        {
            var kept = g.Save();
            g.SetClip(tile, CombineMode.Intersect);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, box);
            g.Restore(kept);
            return;
        }
        using (var fill = new SolidBrush(Color.FromArgb(18, 18, 20))) g.FillPath(fill, tile);
        using var font = new Font("Segoe UI", box.Height * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("T3", font, Brushes.White, box, format);
    }
}

/// <summary>The Central's side of the T3 tab.</summary>
internal sealed partial class CentralForm
{
    private CentralT3Host? _t3Host;

    /// <summary>Where the T3 page keeps its sign-in; a check sets a throwaway folder.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string? T3ProfileRoot { get; set; }

    private void ShowT3()
    {
        LandFloat();
        if (_t3Host is null)
        {
            _t3Host = T3ProfileRoot is { } root
                ? new CentralT3Host { Dock = DockStyle.Fill, Visible = false, ProfileRoot = root }
                : new CentralT3Host { Dock = DockStyle.Fill, Visible = false };
            _t3Host.ClassicRequested += ShowClassic;
            _host.Controls.Add(_t3Host);
            FormClosed += (_, _) => _t3Host?.Dispose();
        }
        if (_failure is not null) _host.Controls.Remove(_failure);
        _t3Host.Fit(_s);
        // T3 comes in front first, then what was there leaves: no empty frame and no jump of the old page.
        _t3Host.Visible = true;
        _t3Host.BringToFront();
        _t3Host.Activate();
        if (!_strip.AddressFocused) _t3Host.FocusPage();   // before the others go, or the keyboard would land on some button
        foreach (var other in _tabs) if (other.View is { } v) v.Visible = false;
        if (_arsenal?.View is { } arsenalView) arsenalView.Visible = false;
        _habblaud?.Put(false);
    }

    /// <summary>
    /// "Usar Central clássica": Mesa, Claude and Codex come back to the row (right after T3) and stay there; the Mesa is
    /// chosen. Conversations, histories and settings were never touched.
    /// </summary>
    internal void ShowClassic()
    {
        // Mesa, Claude, Codex in that order right after T3; a tab already open (by "+") is moved, never recreated.
        var existing = CentralSettings.ClassicIds.Select(id => FindPage(id)).ToArray();
        foreach (var tab in existing) if (tab is not null) _tabs.Remove(tab);
        var at = Math.Max(0, _tabs.FindIndex(t => t.IsT3) + 1);
        if (at < _tabs.Count && _tabs[at].IsHabblaud) at++;   // Habblaud keeps its place beside T3
        for (var i = 0; i < CentralSettings.ClassicIds.Length; i++)
        {
            var id = CentralSettings.ClassicIds[i];
            _settings.HiddenTabs.RemoveAll(hidden => hidden == id);
            var tab = existing[i] ?? (FixedTabs.FirstOrDefault(c => c.Id == id) is { } choice ? CreateTab(choice) : null);
            if (tab is null) continue;
            _tabs.Insert(Math.Min(at, _tabs.Count), tab);
            at++;
        }
        _settings.Save();
        _strip.Arrange();
        Select(FindPage("mesa") ?? _tabs[0]);
    }
}