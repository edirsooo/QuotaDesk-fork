using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>
/// Reads the local Habblaud: is it there, is it really Habblaud, and who is waiting for the user. Only
/// GETs to the fixed loopback address, without cookies, proxy or redirects, with a short timeout and a size cap. From
/// the answer it keeps names and the reason of the wait; conversations are not read nor stored.
/// </summary>
internal static class HabblaudClient
{
    /// <summary>The numeric loopback, never a name: nothing can make it resolve to another computer.</summary>
    internal static readonly Uri Local = new("http://127.0.0.1:4747/");
    internal enum Status { Ready, DockerClosed, NotAnswering, OtherProgram, Exposed }
    internal sealed record Waiting(string Name, string Reason, string Id = "", string Since = "", string Session = "");

    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
    { Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    internal static bool Installed
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Directory.Exists(Path.Combine(home, "habblaud-docker")) || Directory.Exists(Path.Combine(home, ".habblaud"));
        }
    }

    /// <summary> Habblaud runs on Node, opened by this hidden launcher (also in the Windows Startup
    /// folder); null when it is absent and Habblaud lives in Docker.</summary>
    internal static string? NodeLauncher
    {
        get
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".habblaud", "iniciar-habblaud-oculto.vbs");
            return File.Exists(path) ? path : null;
        }
    }

    /// <summary>Opens Habblaud through its own launcher, the same one Windows runs at login.</summary>
    internal static bool StartNode()
    {
        if (NodeLauncher is not { } vbs) return false;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wscript.exe", $"\"{vbs}\"") { UseShellExecute = false, CreateNoWindow = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>The port is asked for before anything is shown: listening beyond this PC, or another program on it, is refused.</summary>
    /// <param name="docker">False for the periodic reading, which only asks "is it up": with nobody on the port the
    /// answer is "not answering" without listing the computer's processes to tell a closed Docker apart.</param>
    internal static async Task<Status> CheckAsync(Uri origin, CancellationToken token, bool docker = true)
    {
        var owner = await Task.Run(() => CentralT3Discovery.ListenerOwner(origin.Port), token).ConfigureAwait(false);
        if (owner.Exposed) return Status.Exposed;
        // Not able to tell who listens, or two owners: nothing is opened.
        if (owner.Failed) return Status.NotAnswering;
        // On Node, a closed Docker says nothing about Habblaud.
        if (NodeLauncher is not null) docker = false;
        if (owner.Pid is null) return !docker || DockerRunning() ? Status.NotAnswering : Status.DockerClosed;
        try
        {
            var body = await Http.GetStringAsync(new Uri(origin, "/api/health"), token).ConfigureAwait(false);
            return IsHealth(body) ? Status.Ready : Status.OtherProgram;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return Status.OtherProgram; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException && !token.IsCancellationRequested)
        {
            return !docker || DockerRunning() ? Status.NotAnswering : Status.DockerClosed;
        }
    }

    // ---------------------------------------------------------------- one reading for everyone
    // The tray's notices and the Central's count each asked Habblaud on their own (port, /api/health, the whole
    // /api/snapshot), often within the same second. Now a reading in flight is shared by whoever asks meanwhile, and
    // every finished one is offered to the other side (Looked), which then skips its own.

    /// <summary>One reading: is it up as itself, and who waits (null when only the count failed).</summary>
    internal sealed record Look(Status Status, Reading? Reading)
    {
        internal bool Up => Status == Status.Ready;
    }

    private static readonly Dictionary<string, Task<Look>> Looking = new(StringComparer.Ordinal);
    /// <summary>Every finished reading, on a worker thread: (address, what it said).</summary>
    internal static event Action<Uri, Look>? Looked;
    /// <summary>How many readings really went to Habblaud (a check counts them).</summary>
    internal static int LooksForTests;
    /// <summary>A check answers in Habblaud's place (null = not this address: the real reading).</summary>
    internal static Func<Uri, Task<Look>?>? LookOverrideForTests { get; set; }

    internal static Task<Look> LookAsync(Uri origin)
    {
        var key = origin.AbsoluteUri;
        lock (Looking)
        {
            if (Looking.TryGetValue(key, out var running)) return running;
            var task = Task.Run(async () =>
            {
                Interlocked.Increment(ref LooksForTests);
                Look look;
                try { look = await (LookOverrideForTests?.Invoke(origin) ?? LookCoreAsync(origin)).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException) { look = new(Status.NotAnswering, null); }
                finally { lock (Looking) Looking.Remove(key); }   // also on an error nobody expected: the next look must be a new one
                try { Looked?.Invoke(origin, look); } catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
                return look;
            });
            Looking[key] = task;
            return task;
        }
    }

    private static async Task<Look> LookCoreAsync(Uri origin)
    {
        var status = await CheckAsync(origin, CancellationToken.None, docker: false).ConfigureAwait(false);
        if (status != Status.Ready) return new(status, null);   // another program never lights the count
        try
        {
            // The client's own timeout ends with the headers: the body gets a limit too, or a stalled answer would
            // hold every later reading.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await using var body = await Http.GetStreamAsync(new Uri(origin, "/api/snapshot"), limit.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: limit.Token).ConfigureAwait(false);
            return new(Status.Ready, ReadSnapshot(doc.RootElement));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException) { return new(Status.Ready, null); }
    }

    /// <summary>Is it up as itself, and who waits. A failure of the count alone does not make it "out of service".</summary>
    internal static async Task<(bool Up, IReadOnlyList<Waiting> Who)> WaitingAsync(Uri origin, CancellationToken token)
    {
        try
        {
            var look = await LookAsync(origin).WaitAsync(token).ConfigureAwait(false);
            return (look.Up, look.Reading?.Who ?? []);
        }
        catch (OperationCanceledException) { return (false, []); }
    }

    /// <summary>Only who waits; null when it did not answer as Habblaud (not the same as "nobody waits").</summary>
    internal static async Task<Reading?> TryWaitingAsync(Uri origin, CancellationToken token)
    {
        try
        {
            var look = await LookAsync(origin).WaitAsync(token).ConfigureAwait(false);
            return look.Up ? look.Reading : null;
        }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>another local service may use the same port: only Habblaud's own answer counts.</summary>
    internal static bool IsHealth(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            return r.ValueKind == JsonValueKind.Object
                && r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
                && r.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                && r.TryGetProperty("codexEvents", out _)
                && r.TryGetProperty("sources", out var s) && s.ValueKind == JsonValueKind.Array
                && r.TryGetProperty("accounts", out var a) && a.ValueKind == JsonValueKind.Array;
        }
        catch (JsonException) { return false; }
    }

    internal sealed record Reading(long Started, IReadOnlyList<Waiting> Who);

    /// <summary>Who waits and since when this Habblaud is up: starting again, it dates everyone's wait anew.</summary>
    internal static Reading? ReadSnapshot(JsonElement root) =>
        Who(root) is not { } who ? null
        : new(root.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("startedAt", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out var ms) ? ms : 0, who);

    internal static IReadOnlyList<Waiting>? ReadWaiting(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Who(doc.RootElement);
        }
        catch (JsonException) { return null; }
    }

    private static IReadOnlyList<Waiting>? Who(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("agents", out var agents) || agents.ValueKind != JsonValueKind.Array) return null;
        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        return agents.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object && Text(a, "status") == "waiting")
                .Select(a => new Waiting(Text(a, "name"), Text(a, "waitingFor"), Text(a, "id"),
                    a.TryGetProperty("statusSince", out var since) && since.ValueKind == JsonValueKind.Number ? since.GetRawText() : "", Text(a, "sessionId"))).ToList();
    }

    private static bool DockerRunning()
    {
        var found = Process.GetProcessesByName("com.docker.backend");
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }
}

/// <summary>
/// Habblaud's page, filling its tab, with its "out of service" screen. Same protections as the T3 page: own profile,
/// no host objects or messages, only the local address, no downloads and no permission but the notices, which QuotaDesk itself gives. Nothing is copied from Habblaud
/// (MIT, Márcio Junior): account labels and live Mac activity are added locally in the Central.
/// </summary>
internal sealed class CentralHabblaudPanel : Panel
{
    private readonly Panel _body = new() { Dock = DockStyle.Fill };
    private readonly Label _title = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter };
    private readonly Label _message = new() { AutoSize = false, TextAlign = ContentAlignment.TopCenter };
    private readonly PillButton _retry = CentralT3Host.Pill("Tentar de novo");
    private readonly CancellationTokenSource _closing = new();
    private readonly Uri _origin;
    private readonly string _profile;
    private readonly ApprovalBar _ask = new();
    /// <summary>What an AI asks permission for, answered without leaving Habblaud.</summary>
    internal ApprovalBar Ask => _ask;
    /// <summary>The character whose drawer is open in the page: only its name, only to choose which request comes first.</summary>
    internal string Chosen { get; private set; } = "";
    internal event Action? ChosenChanged;
    internal bool WatchChosen;
    private WebView2? _view;
    private Task? _attempt;
    private int _generation, _missed;
    private DateTime _hungSince, _hungLast;
    private readonly Queue<DateTime> _comebacks = new();
    private bool _loaded, _stateOn, _comesBack, _startOffered;
    /// <summary>Only this PC's own Habblaud, on Node, is opened from here.</summary>
    private bool CanStart => _origin.IsLoopback && _origin.Port == 4747 && HabblaudClient.NodeLauncher is not null;
    private float _s = 1;
    private DateTime _lastSeen = DateTime.Now;

    /// <summary>The page is on screen: the owner may give it the keyboard.</summary>
    internal event Action? PageShown;
    internal bool HasPage => _view is not null && _loaded;
    internal string StateTitle => _stateOn ? _title.Text : "";
    internal bool Asleep { get; private set; }
    internal CoreWebView2? PageForTests => _view?.CoreWebView2;
    /// <summary>Habblaud's own notices switch, each time it is read.</summary>
    internal event Action<bool>? NoticesSwitch;
    internal int NoticesSilenced { get; private set; }
    internal PillButton RetryForTests => _retry;
    // Often, and on its own: the Central may be closed or sent to the tray right after the switch is touched.
    private readonly System.Windows.Forms.Timer _switchTimer = new() { Interval = 700 };

    public CentralHabblaudPanel(Uri origin, string profile)
    {
        _origin = origin;
        _profile = profile;
        Visible = false;
        AccessibleName = "Habblaud";
        SetStyle(ControlStyles.Selectable, true);   // holds the keyboard while the page opens
        TabStop = false;
        BackColor = _body.BackColor = Theme.Modern ? Theme.ModernBg : Theme.Skin(Color.FromArgb(9, 11, 19));
        _title.ForeColor = Theme.Modern ? Theme.ModernText : Theme.Text;
        _message.ForeColor = Theme.Modern ? Theme.ModernDim : Theme.TextDim;
        _body.Controls.AddRange([_title, _message, _retry]);
        Controls.Add(_body);
        Controls.Add(_ask);   // after the body: it takes its strip at the top, the page gets the rest
        _ask.Put(null);
        _body.Resize += (_, _) => LayoutParts();
        _retry.Click += async (_, _) =>
        {
            // Habblaud on Node stays down until something opens it; the button opens it with its own launcher.
            if (_startOffered && HabblaudClient.StartNode())
            {
                _startOffered = false;
                ShowState("Ligando o Habblaud", "Isso leva alguns segundos.", busy: true);
                await Task.Delay(TimeSpan.FromSeconds(6));
                if (Gone) return;
            }
            await ConnectAsync();
        };
        _switchTimer.Tick += (_, _) =>
        {
            var form = FindForm();
            // slower while the user is in another window (HabblaudNotices.SwitchInterval).
            var interval = HabblaudNotices.SwitchInterval(form is not null && ReferenceEquals(Form.ActiveForm, form));
            if (_switchTimer.Interval != interval) _switchTimer.Interval = interval;
            if (Visible && form is { WindowState: not FormWindowState.Minimized }) _ = ReadSwitchAsync();
        };
    }

    /// <summary>The window the page is in, to read the switch the moment the user leaves it.</summary>
    private Form? _watchedForm;
    private void FormLeft(object? sender, EventArgs e) { if (!Gone) _ = ReadSwitchAsync(); }

    protected override void OnParentChanged(EventArgs e)
    {
        base.OnParentChanged(e);
        WatchForm(FindForm());
    }

    private void WatchForm(Form? form)
    {
        if (ReferenceEquals(form, _watchedForm)) return;
        if (_watchedForm is not null) _watchedForm.Deactivate -= FormLeft;
        _watchedForm = form;
        if (form is not null) form.Deactivate += FormLeft;
    }

    /// <summary>To the tray, or minimized with its tab in front: read once more before it is out of sight.</summary>
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) WatchForm(FindForm());
        else if (!Gone && !_putting) _ = ReadSwitchAsync();
    }

    internal void Fit(float scale)
    {
        _s = scale;
        _title.Font = Theme.Font(Theme.Modern ? "display" : "mono", 20f * _s, FontStyle.Bold);
        _message.Font = Theme.Font("mono", 13f * _s);
        _retry.Font = Theme.Font(Theme.Modern ? "display" : "mono", 13.5f * _s, FontStyle.Bold);
        _ask.Fit(_s);
        LayoutParts();
    }

    /// <summary>Windows enlarges the fonts of the parts by itself after a change of monitor: ours are put back once it is done.</summary>
    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (IsHandleCreated) BeginInvoke(() => { if (!Gone) Fit(_s); });
    }

    /// <summary>The page is hidden before its panel: hidden only through the parent, it could not be suspended.</summary>
    internal void Put(bool shown)
    {
        if (!shown) _ = ReadSwitchAsync();   // turned on or off just before leaving
        if (!shown && _view is { } view) view.Visible = false;
        _putting = true;
        try { Visible = shown; }
        finally { _putting = false; }
    }

    private bool _putting;   // Put already read the switch: the change of Visible does not read it again

    private int P(float v) => (int)Math.Round(v * _s);

    private void LayoutParts()
    {
        var width = Math.Max(0, Math.Min(_body.Width - P(32), P(440)));
        var x = (_body.Width - width) / 2;
        var y = Math.Max(P(16), (_body.Height - P(210)) / 2);
        _title.SetBounds(x, y, width, P(60));
        _message.SetBounds(x, y + P(66), width, P(84));
        _retry.SetBounds(x + (width - P(200)) / 2, y + P(160), P(200), P(38));
    }

    internal void FocusPage()
    {
        if (_view is { Visible: true } v) v.Focus();
        else if (_retry.Visible) _retry.Focus();
        else Focus();
    }

    /// <summary>The tab was closed: the page goes away, after the event that closed it (Ctrl+W comes from inside the page).</summary>
    internal void Release()
    {
        Put(false);
        _stateOn = false;
        if (!IsHandleCreated) { _attempt = null; DropView(); return; }
        BeginInvoke(() => _ = LetGoAsync());
    }

    /// <summary>Closed right after touching the switch: it is read before the page goes, without waiting long.</summary>
    private async Task LetGoAsync()
    {
        try { await ReadSwitchAsync().WaitAsync(TimeSpan.FromMilliseconds(500)); }
        catch (TimeoutException) { }
        if (!Gone && !Visible) { _attempt = null; DropView(); }
    }

    private bool Gone => IsDisposed || _closing.IsCancellationRequested;

    private void ShowState(string title, string message, bool busy = false)
    {
        _stateOn = true;
        _comesBack = false;
        _startOffered = false;
        _retry.Text = "Tentar de novo";
        _title.Text = title;
        _message.Text = message;
        _title.Visible = _message.Visible = true;
        // The keyboard stays here: hidden, the button would pass it to one of the title bar's.
        var form = FindForm();
        if (busy && Visible && form is not null && ReferenceEquals(form.ActiveControl, _retry)) form.ActiveControl = this;
        _retry.Visible = !busy;
        if (!busy && Visible && form is not null && ReferenceEquals(form.ActiveControl, this)) form.ActiveControl = _retry;
        LayoutParts();
    }

    /// <summary>On screen again: a page alive is only shown (woken when asleep); otherwise it is opened.</summary>
    internal void Activate()
    {
        _lastSeen = DateTime.Now;
        if (_view?.CoreWebView2 is { } core)
        {
            Asleep = false;
            if (_loaded) _view.Visible = true;
            try { core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; core.Resume(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { DropView(); }
        }
        if (_view is null) _ = ConnectAsync();
    }

    internal Task ConnectAsync()
    {
        if (_attempt is { IsCompleted: false } running) return running;
        return _attempt = ConnectCoreAsync();
    }

    private async Task ConnectCoreAsync()
    {
        if (Gone) return;
        DropView();
        var mine = _generation;
        ShowState("Abrindo o Habblaud…", "Conferindo se ele está no ar neste computador.", busy: true);
        HabblaudClient.Status status;
        try { status = await HabblaudClient.CheckAsync(_origin, _closing.Token); }
        catch (Exception ex) when (ex is OperationCanceledException || Gone) { return; }
        if (Gone || mine != _generation) return;   // closed and reopened meanwhile: the new attempt goes on
        if (status != HabblaudClient.Status.Ready) { ShowDown(status); return; }
        if (!Visible) { _stateOn = false; return; }   // closed or in the tray while checking: shown again, it starts over
        await OpenViewAsync();
    }

    private void ShowDown(HabblaudClient.Status status)
    {
        var (title, message) = status switch
        {
            HabblaudClient.Status.DockerClosed => ("O Docker Desktop está fechado", "O Habblaud roda no Docker. Abra o Docker Desktop, espere ele iniciar e tente de novo."),
            HabblaudClient.Status.OtherProgram => ("Outro programa está na porta do Habblaud", $"O que respondeu em {_origin.Authority} não é o Habblaud. Por segurança, a página não foi aberta."),
            HabblaudClient.Status.Exposed => ("O Habblaud está aberto para a rede", "A Central só abre o Habblaud quando ele atende apenas este computador. Volte a porta para 127.0.0.1 e tente de novo."),
            _ when CanStart => ("O Habblaud está desligado", "Ele não respondeu neste computador. Clique em Ligar o Habblaud; a Central abre sozinha quando ele estiver pronto."),
            _ => ("O Habblaud está fora do ar", $"O Habblaud não respondeu em {_origin.Authority}. Ele pode estar iniciando ou parado.")
        };
        ShowState(title, message);
        _startOffered = status == HabblaudClient.Status.NotAnswering && CanStart;
        if (_startOffered) _retry.Text = "Ligar o Habblaud";
        // Only a service that was off opens by itself when it answers; a refused address waits for the click.
        _comesBack = status is HabblaudClient.Status.DockerClosed or HabblaudClient.Status.NotAnswering;
    }

    /// <summary>The Central's periodic reading: two misses close a dead page; an answer brings it back by itself.</summary>
    internal void Heard(bool answered)
    {
        if (Gone || !Visible) return;
        if (answered)
        {
            _missed = 0;
            if (Asleep || _view is null && (_comesBack || !_stateOn)) Activate();
        }
        else if (++_missed >= 2 && _view is not null && _attempt is not { IsCompleted: false }) _ = ConnectAsync();
    }

    /// <summary>The switch lives in the page's settings; it is only read, never changed from here.</summary>
    private async Task ReadSwitchAsync()
    {
        if (!_loaded || Asleep || _view?.CoreWebView2 is not { } core) return;
        var generation = _generation;
        try
        {
            if (!CentralT3Discovery.SameOrigin(_origin, core.Source)) return;
            // one trip to the page for both answers (they were two scripts at every tick).
            if (HabblaudNotices.Both(await core.ExecuteScriptAsync(HabblaudOffice.Read(_origin))) is not { } both) return;
            if (HabblaudNotices.Switch(both.Switch) is { } value && !Gone && generation == _generation) NoticesSwitch?.Invoke(value);
            if (Gone || generation != _generation || Asleep || _view?.CoreWebView2 is not { } page || !CentralT3Discovery.SameOrigin(_origin, page.Source)) return;
            HabblaudSound.Send = SendSound;
            HabblaudSound.Report(both.Sound);
            if (!WatchChosen) return;
            var chosen = JsonSerializer.Deserialize<string?>(await page.ExecuteScriptAsync(T3Approvals.ReadChosen)) ?? "";
            if (Gone || generation != _generation || chosen == Chosen) return;
            Chosen = chosen;
            ChosenChanged?.Invoke();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or JsonException) { }
    }

    /// <summary>
    /// The mixer moved Habblaud's level. It goes as a gesture of the user, which it is: without one the page is not
    /// allowed to start its sound.
    /// </summary>
    private async void SendSound(string script)
    {
        if (!_loaded || Asleep || Gone || _view?.CoreWebView2 is not { } core) return;
        try
        {
            if (!CentralT3Discovery.SameOrigin(_origin, core.Source)) return;
            await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = script, userGesture = true }));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    private async Task OpenViewAsync()
    {
        var generation = ++_generation;
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, Visible = false };
        view.GotFocus += (_, _) => AppMenu.DismissActiveForWebViewFocus();
        _body.Controls.Add(view);
        _view = view;
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, _profile);
            if (Gone || generation != _generation) return;
            await view.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException or WebView2RuntimeNotFoundException or ObjectDisposedException)
        {
            if (Gone || generation != _generation) return;
            DropView();
            ShowState("O navegador embutido não abriu", "Tente de novo em instantes.");
            return;
        }
        if (Gone || generation != _generation || view.CoreWebView2 is not { } core) return;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.NavigationStarting += (_, e) => { if (!CentralT3Discovery.SameOrigin(_origin, e.Uri)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => { if (!CentralT3Discovery.SameOrigin(_origin, e.Uri) && e.Uri is not ("about:blank" or "about:srcdoc")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = e.Request.Uri;
            if (CentralT3Discovery.SameOrigin(_origin, uri) || uri.StartsWith("data:", StringComparison.Ordinal)) return;
            if (uri.StartsWith("blob:", StringComparison.Ordinal) && CentralT3Discovery.SameOrigin(_origin, uri[5..])) return;
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
        };
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.Handled = true;
            e.State = e.PermissionKind == CoreWebView2PermissionKind.Notifications && CentralT3Discovery.SameOrigin(_origin, e.Uri) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };
        // The page may turn its notices on, but QuotaDesk gives them (HabblaudNotices): the page's own never reaches Windows, or each would come twice.
        core.NotificationReceived += (_, e) =>
        {
            e.Handled = true;
            NoticesSilenced++;
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)) return;
            if (Gone || !IsHandleCreated) return;
            var kind = e.ProcessFailedKind;
            BeginInvoke(() =>
            {
                if (Gone || generation != _generation) return;
                if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive && !CentralT3Host.HungTooLong(ref _hungSince, ref _hungLast, DateTime.UtcNow)) return;
                var again = CentralT3Host.MayComeBack(_comebacks, DateTime.UtcNow);
                DropView();
                ShowState("A página do Habblaud caiu", "O T3 e a Central continuam normais.");
                _comesBack = again;
            });
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (Gone || generation != _generation) return;
            if (!e.IsSuccess)
            {
                if (_loaded || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                // Disposing the view inside its own event is not allowed: it goes after the event.
                BeginInvoke(() =>
                {
                    if (Gone || generation != _generation) return;
                    var again = CentralT3Host.MayComeBack(_comebacks, DateTime.UtcNow);
                    DropView();
                    ShowState("O Habblaud não carregou", "O servidor respondeu, mas a página não abriu. " + (again ? "A Central tenta de novo sozinha." : "Clique em Tentar de novo."));
                    _comesBack = again;
                });
                return;
            }
            _loaded = true;
            _ = HabblaudOffice.InstallAsync(core, _origin);
            _switchTimer.Start();
            _stateOn = false;
            _missed = 0;
            view.Visible = Visible;
            view.BringToFront();
            _title.Visible = _message.Visible = _retry.Visible = false;
            if (Visible) PageShown?.Invoke();
        };
        // The first versions refused every permission and the profile remembers it: the page would go on reading "blocked".
        try { await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Notifications, _origin.GetLeftPart(UriPartial.Authority), CoreWebView2PermissionState.Allow).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (Exception ex) when (ex is TimeoutException or COMException or InvalidOperationException or ArgumentException or NotImplementedException) { }
        if (Gone || generation != _generation) return;
        try { core.Navigate(_origin.ToString()); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            DropView();
            ShowState("O navegador embutido não abriu", "Tente de novo em instantes.");
        }
    }

    /// <summary>Same rule as the sleeping tabs: suspended after 5 minutes out of sight, let go after 30 (or 10 away).</summary>
    internal void Sleep(DateTime now, bool away, TimeSpan awayFor, TimeSpan suspendAfter, TimeSpan releaseAfter, TimeSpan releaseAway)
    {
        if (Visible && !away) { _lastSeen = now; return; }
        if (_view?.CoreWebView2 is not { } core || _attempt is { IsCompleted: false }) return;
        var unseen = now - _lastSeen;
        if (unseen >= releaseAfter || awayFor >= releaseAway) { DropView(); return; }
        if (unseen < suspendAfter || Asleep || Visible) return;
        Asleep = true;
        _ = SuspendAsync(core);
    }

    private async Task SuspendAsync(CoreWebView2 core)
    {
        try
        {
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            if (!await core.TrySuspendAsync()) Asleep = false;
            else if (Asleep) HabblaudSound.Forget();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { Asleep = false; }
    }

    private void DropView()
    {
        _generation++;
        _switchTimer.Stop();
        HabblaudSound.Forget();
        _loaded = false;
        _missed = 0;
        Asleep = false;
        _hungSince = _hungLast = default;
        if (_view is not { } view) return;
        _view = null;
        if (!Gone && Visible && FindForm() is { } form && ReferenceEquals(form.ActiveControl, view)) form.ActiveControl = this;
        _body.Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && ReferenceEquals(HabblaudSound.Send?.Target, this)) HabblaudSound.Send = null;
        if (disposing) { _closing.Cancel(); WatchForm(null); DropView(); _switchTimer.Dispose(); _closing.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>
/// The "Habblaud" square, at its fixed place right after the window's name. In colour; grey only when out of
/// service. A dot while its tab is open, a ring while it is in front; a red count says how many agents wait for the user.
/// The little figure is drawn here: no art of Habblaud's was copied.
/// </summary>
internal sealed class HabblaudButton : Control
{
    private static readonly string[] Figure = ["..hhhh..", ".hhhhhh.", ".hssssh.", ".sesses.", ".ssssss.", "..ssss..", ".bbbbbb.", "bbbbbbbb", "sbbbbbbs", "..bbbb..", "..pppp..", "..p..p.."];
    private readonly ToolTip _tips = new() { InitialDelay = 300, ReshowDelay = 80, AutoPopDelay = 8000 };
    private float _s = 1;
    private int _tile = 26;
    private bool _hot, _open, _front, _reachable = true;
    private int _count;
    private string _tip = "";

    public HabblaudButton()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
        SetState(false, false, [], true);
    }

    internal static int WidthFor(float scale) => (int)Math.Round(38 * scale);
    internal string TipForTests => _tip;
    internal int CountForTests => _count;

    internal void Fit(int left, int barHeight, float scale)
    {
        var tile = (int)Math.Round(26 * scale);
        var bounds = new Rectangle(left, 0, WidthFor(scale), barHeight);
        if (tile == _tile && scale == _s && bounds == Bounds) return;   // nothing moved: no repaint
        (_s, _tile) = (scale, tile);
        Bounds = bounds;
        Invalidate();
    }

    internal static string Short(string text, int most)
    {
        var one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= most ? one : one[..(most - 1)].TrimEnd() + "…";
    }

    /// <summary>Who waits and why, in one short line: the texts come from the agents, with any size.</summary>
    internal static string Who(IReadOnlyList<HabblaudClient.Waiting> waiting) => waiting.Count switch
    {
        0 => "",
        1 => $"{Short(waiting[0].Name, 30)} precisa de você" + (Short(waiting[0].Reason, 80) is { Length: > 0 } why ? $": {why}" : ""),
        var n => $"{n} agentes precisam de você"
    };

    internal void SetState(bool open, bool front, IReadOnlyList<HabblaudClient.Waiting> waiting, bool reachable, bool hasSession = false)
    {
        var who = Who(waiting);
        var status = !reachable ? " · fora do ar" : !open && hasSession ? " · oculta (sessão ativa)" : "";
        var action = open ? " · aba visível (clique para ocultar mantendo a sessão)" : " · clique para mostrar a aba";
        var tip = "Habblaud" + (who.Length > 0 ? " · " + who : status) + action;
        if (tip == _tip && open == _open && front == _front && reachable == _reachable && waiting.Count == _count) return;
        (_open, _front, _reachable, _count, _tip) = (open, front, reachable, waiting.Count, tip);
        AccessibleName = tip;
        _tips.SetToolTip(this, tip);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Enter or Keys.Space) { e.Handled = true; OnClick(EventArgs.Empty); return; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var box = new RectangleF((float)Math.Round(4 * _s) + 0.5f, (Height - _tile) / 2f, _tile - 1, _tile - 1);
        Color Tone(Color c)
        {
            if (_reachable && _open) return c;
            var level = !_reachable ? (_hot ? 0.85f : 0.55f) : (_hot ? 0.9f : 0.62f);
            var v = (int)((0.299f * c.R + 0.587f * c.G + 0.114f * c.B) * level);
            return Color.FromArgb(v, v, v);
        }
        PaintFigure(g, box, Figure.Length, Tone);
        using var tile = Theme.Rounded(box, _tile * 0.28f);
        if (_front)
            using (var edge = new Pen(Color.FromArgb(235, 240, 242, 246), Math.Max(1.4f, 1.5f * _s)))
            using (var ring = Theme.Rounded(RectangleF.Inflate(box, 2 * _s, 2 * _s), _tile * 0.28f + 2 * _s)) g.DrawPath(edge, ring);
        else if (_hot)
            using (var edge = new Pen(Color.FromArgb(140, 200, 206, 222), Math.Max(1f, _s))) g.DrawPath(edge, tile);
        if (_open && !_front)
        {
            var dot = 3.2f * _s;
            using var fill = new SolidBrush(Color.FromArgb(235, 240, 242, 246));
            g.FillEllipse(fill, box.X + box.Width / 2f - dot / 2f, Math.Min(Height - dot - 1, box.Bottom + 3.5f * _s), dot, dot);
        }
        if (_count > 0)
        {
            var d = 15 * _s;
            var badge = new RectangleF(Math.Min(Width - d - 0.5f, box.Right - d * 0.45f), Math.Max(0.5f, box.Top - d * 0.4f), d, d);
            using (var fill = new SolidBrush(Color.FromArgb(226, 58, 58))) g.FillEllipse(fill, badge);
            using var font = new Font("Segoe UI", 9.5f * _s, FontStyle.Bold, GraphicsUnit.Pixel);
            using var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            g.DrawString(_count > 9 ? "9+" : _count.ToString(), font, Brushes.White, badge, center);
        }
        if (Focused && ShowFocusCues)
            using (var focus = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(1f, _s)) { DashStyle = DashStyle.Dot })
            using (var ring = Theme.Rounded(RectangleF.Inflate(box, 2.5f, 2.5f), _tile * 0.28f + 2)) g.DrawPath(focus, ring);
    }

    /// <summary>The little person on its blue tile; the first rows alone are the head, for small sizes.</summary>
    private static void PaintFigure(Graphics g, RectangleF box, int rows, Func<Color, Color> tone)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var tile = Theme.Rounded(box, box.Width * 0.28f))
        using (var fill = new SolidBrush(tone(Color.FromArgb(64, 92, 168)))) g.FillPath(fill, tile);
        g.SmoothingMode = SmoothingMode.None;
        var px = Math.Max(1, (int)(box.Width * 0.98f / Math.Max(rows, Figure[0].Length)));
        var x0 = (int)Math.Round(box.X + (box.Width - px * Figure[0].Length) / 2);
        var y0 = (int)Math.Round(box.Y + (box.Height - px * rows) / 2);
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < Figure[y].Length; x++)
            {
                if (Figure[y][x] == '.') continue;
                using var ink = new SolidBrush(tone(Figure[y][x] switch
                {
                    'h' => Color.FromArgb(86, 48, 30), 's' => Color.FromArgb(248, 206, 166), 'e' => Color.FromArgb(30, 26, 34),
                    'b' => Color.FromArgb(250, 176, 60), _ => Color.FromArgb(30, 36, 58)
                }));
                g.FillRectangle(ink, x0 + x * px, y0 + y * px, px, px);
            }
        g.SmoothingMode = SmoothingMode.AntiAlias;
    }

    /// <summary>The tab's icon. Drawn in screen pixels: scaled by the row's own zoom, the little squares would blur.</summary>
    internal static void PaintTab(Graphics g, RectangleF box)
    {
        var corners = new[] { box.Location, new PointF(box.Right, box.Bottom) };
        g.TransformPoints(CoordinateSpace.Device, CoordinateSpace.World, corners);
        var kept = g.Save();
        g.ResetTransform();
        PaintFigure(g, RectangleF.FromLTRB(corners[0].X, corners[0].Y, corners[1].X, corners[1].Y), 8, c => c);
        g.Restore(kept);
    }

    protected override void Dispose(bool disposing) { if (disposing) _tips.Dispose(); base.Dispose(disposing); }
}

/// <summary>
/// The Central's side of Habblaud: a tab of its own beside T3, over the whole page area. The square in the
/// title bar opens it, and again goes back to where the user was, with the tab kept open. It starts closed: the page costs
/// memory and the red count already tells when someone waits. T3's page is hidden like behind any other tab: never moved
/// to another parent, suspended or reloaded.
/// </summary>
internal sealed partial class CentralForm
{
    private readonly HabblaudButton _habblaudButton = new();
    private CentralHabblaudPanel? _habblaud;
    private System.Windows.Forms.Timer? _habblaudTimer;
    private readonly CancellationTokenSource _habblaudClosing = new();
    private bool _habblaudReading;
    private int _habblaudMisses, _habblaudPainted;
    private string? _beforeHabblaud;
    private IReadOnlyList<HabblaudClient.Waiting> _habblaudWaiting = [];
    private DateTime _habblaudNext = DateTime.MinValue;

    /// <summary>The address; only a check changes it (to simulate Habblaud out of service).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Uri HabblaudOrigin { get; set; } = HabblaudClient.Local;
    internal CentralHabblaudPanel? HabblaudPanel => _habblaud;
    internal HabblaudButton HabblaudTile => _habblaudButton;
    internal bool HabblaudShown => _current.IsHabblaud;
    internal int HabblaudWaitingCount => _habblaudWaiting.Count;
    internal string HabblaudTip => "Habblaud" + (HabblaudButton.Who(_habblaudWaiting) is { Length: > 0 } who ? " · " + who : "");
    internal string HabblaudSpoken => HabblaudButton.Who(_habblaudWaiting) is { Length: > 0 } who ? ", " + who : "";
    private bool HasHabblaud { get; } = CentralSettings.HabblaudInstalled();

    private void SetUpHabblaud()
    {
        _habblaudButton.Visible = HasHabblaud && ToolOn(HabblaudId);
        if (!HasHabblaud) return;
        Bar.Controls.Add(_habblaudButton);
        _habblaudButton.Click += (_, _) => ToggleHabblaud();
        _habblaudButton.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right) ShowAgentIconMenu(HabblaudId, _habblaudButton, e.Location); };
        FormClosed += (_, _) => { HabblaudClient.Looked -= HabblaudLooked; _habblaudClosing.Cancel(); _habblaudTimer?.Dispose(); _habblaud?.Dispose(); };
        if (_settings.Volatile) return;   // a check reads when it wants to
        HabblaudClient.Looked += HabblaudLooked;
        _habblaudTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _habblaudTimer.Tick += (_, _) => _ = ReadHabblaudAsync();
        _habblaudTimer.Start();
    }

    /// <summary>Every 4 s while the Central is on screen (30 s when Habblaud is away and its panel is closed).</summary>
    internal async Task ReadHabblaudAsync(bool force = false)
    {
        if (_habblaudReading || IsDisposed || _habblaudClosing.IsCancellationRequested) return;
        if (!force && (!Visible || WindowState == FormWindowState.Minimized || DateTime.Now < _habblaudNext)) return;
        _habblaudReading = true;
        try
        {
            var origin = HabblaudOrigin;
            var token = _habblaudClosing.Token;
            HabblaudClient.Look look;
            try { look = await HabblaudClient.LookAsync(origin).WaitAsync(token); }
            catch (OperationCanceledException) { return; }
            if (IsDisposed || token.IsCancellationRequested) return;
            HeardHabblaud(look, mine: true);
        }
        finally { _habblaudReading = false; }
    }

    private HabblaudClient.Look? _habblaudLook;

    /// <summary>
    /// A reading someone else asked for (the tray's notices, every 4 s) serves the Central too: the count
    /// is as fresh as with its own reading, and its own then only happens when nobody else has read for a while.
    /// </summary>
    private void HabblaudLooked(Uri origin, HabblaudClient.Look look)
    {
        if (IsDisposed || !IsHandleCreated || _habblaudClosing.IsCancellationRequested) return;
        try
        {
            BeginInvoke(() =>
            {
                // Same rule as its own readings: nothing while out of sight, the first tick back catches up.
                if (IsDisposed || _habblaudClosing.IsCancellationRequested || !Visible || WindowState == FormWindowState.Minimized || origin != HabblaudOrigin) return;
                if (_habblaudReading) return;   // its own reading is on the way with this very answer (or a newer one)
                HeardHabblaud(look, mine: false);
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    private void HeardHabblaud(HabblaudClient.Look look, bool mine)
    {
        if (ReferenceEquals(look, _habblaudLook)) return;   // its own reading also arrives as "someone's": once is enough
        _habblaudLook = look;
        // Two misses turn the button grey and close a dead page: they stay as far apart as the Central's own readings
        // always were, so a miss of someone else's reading right after one of its own is not a second one.
        var counts = look.Up || HabblaudMissCounts(mine, DateTime.UtcNow - _habblaudMissAt);
        if (look.Up) _habblaudMisses = 0;
        else if (counts) { _habblaudMisses++; _habblaudMissAt = DateTime.UtcNow; }
        _habblaudWaiting = look.Reading?.Who ?? [];
        ShowApprovals(_approvals);
        _habblaudNext = DateTime.Now.AddSeconds(HabblaudWait(_habblaudMisses < 2 || HabblaudShown, mine));
        if (counts) _habblaud?.Heard(look.Up);
        PaintHabblaud();
    }

    private DateTime _habblaudMissAt = DateTime.MinValue;
    internal static bool HabblaudMissCounts(bool mine, TimeSpan sinceLastMiss) => mine || sinceLastMiss >= TimeSpan.FromSeconds(3.5);

    /// <summary>
    /// Seconds until the Central's own next reading: 3.5 (30 with Habblaud away and its panel closed), as before. After
    /// a reading that came from someone else at least 5, so whoever reads every 4 s keeps feeding it.
    /// </summary>
    internal static double HabblaudWait(bool near, bool mine) => Math.Max(near ? 3.5 : 30, mine ? 0 : 5);

    private void PaintHabblaud()
    {
        if (!HasHabblaud || IsDisposed) return;
        // One slow answer does not turn it grey: the page itself only gives up after two.
        _habblaudButton.SetState(FindPage(HabblaudId) is not null, HabblaudShown, _habblaudWaiting, _habblaudMisses < 2, _habblaud is { HasPage: true });
        if (_habblaudPainted == _habblaudWaiting.Count) return;
        _habblaudPainted = _habblaudWaiting.Count;
        _strip.Invalidate();
    }

    /// <summary>The notices switch changed in Habblaud's page.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<bool>? HabblaudNoticesSwitch { get; set; }
    /// <summary>He is looking at Habblaud right now: a notice would only repeat what is on screen.</summary>
    internal bool HabblaudInSight => HabblaudShown && Visible && WindowState != FormWindowState.Minimized && ReferenceEquals(ActiveForm, this) && _habblaud is { HasPage: true };

    /// <summary>A click on a notice: Habblaud in front, whatever was there.</summary>
    internal void OpenHabblaud()
    {
        if (HasHabblaud && !_current.IsHabblaud) SetAgentVisible(HabblaudId, true);
    }

    private CentralTab AddHabblaudTab()
    {
        var tab = new CentralTab { Id = HabblaudId, Title = "Habblaud", Closable = false, Accent = Color.FromArgb(120, 160, 240) };
        _tabs.Insert(SlotFor(HabblaudId), tab);   // its place in the order: after T3 and Orca by default
        _strip.Arrange();
        return tab;
    }

    /// <summary>Where the user was before Habblaud; never Habblaud itself.</summary>
    private CentralTab HabblaudReturn() =>
        (_beforeHabblaud is { } id ? FindPage(id) : null) ?? FindPage(T3Id) ?? _tabs.FirstOrDefault(t => !t.IsHabblaud) ?? _tabs[0];

    internal void ToggleHabblaud() => ToggleAgentTab(HabblaudId);

    private void ShowHabblaud()
    {
        LandFloat();
        if (_habblaud is null)
        {
            _habblaud = new CentralHabblaudPanel(HabblaudOrigin, _settings.Volatile && _profile is not null
                ? _profile + "-habblaud" : Path.Combine(ClaudeIntegration.DataDirectory, "central-habblaud")) { Dock = DockStyle.Fill };
            _habblaud.NoticesSwitch += on => HabblaudNoticesSwitch?.Invoke(on);
            _habblaud.PageShown += () => { if (HabblaudShown && ContainsFocus && !_strip.AddressFocused && !_strip.Focused) _habblaud?.FocusPage(); };
            WireApprovals(_habblaud);
            _host.Controls.Add(_habblaud);
        }
        if (_failure is not null) _host.Controls.Remove(_failure);
        _habblaudNext = DateTime.MinValue;
        _habblaud.Fit(_s);
        _habblaud.Put(true);
        _habblaud.BringToFront();
        _habblaud.Activate();
        if (!_strip.AddressFocused) _habblaud.FocusPage();   // before T3 goes, or the keyboard would land on some button
        if (_t3Host is not null) _t3Host.Visible = false;
        if (_orcaHost is not null) _orcaHost.Visible = false;
        foreach (var other in _tabs) if (other.View is { } v) v.Visible = false;
        if (_arsenal?.View is { } arsenal) arsenal.Visible = false;
    }

    private void FitHabblaud() => _habblaud?.Fit(_s);

    /// <summary>Check: the page has the whole area of its tab and T3 is put away behind it.</summary>
    internal bool HabblaudPlaced => HabblaudShown && _habblaud is { Visible: true } p && ReferenceEquals(p.Parent, _host) && p.Bounds == _host.ClientRectangle && _t3Host is not { Visible: true };
    internal string HabblaudBounds => $"painel {_habblaud?.Bounds} página {_host.Bounds} área {DisplayRectangle}";
    /// <summary>Check: the title's name, the grouped agent icons, the divider, the creative logos and Arsenal, without overlap.</summary>
    internal bool HabblaudInRow => AgentsGroupInRow && (!HasHabblaud || _habblaudButton.Left >= Bar.TitleEnd() && (_shelf is not { Visible: true } || _habblaudButton.Right <= _shelf.Left && _shelf.Right <= _arsenalButton.Left));

    private void SleepHabblaud(DateTime now, bool away, TimeSpan awayFor)
    {
        _habblaud?.Sleep(now, away, awayFor, SuspendAfter, ReleaseAfter, ReleaseAway);
        // Back on screen with its page let go: it opens again.
        if (!away && HabblaudShown && _habblaud is { HasPage: false, StateTitle: "" }) _habblaud.Activate();
    }
}
