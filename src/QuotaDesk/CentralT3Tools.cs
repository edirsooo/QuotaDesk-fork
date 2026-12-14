using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

/// <summary>The T3 page's everyday tools: links, files, saving, permissions, reload and pairing again.</summary>
internal sealed partial class CentralT3Host
{
    /// <summary>Opens a link in the system browser; a check records it instead.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Action<string> OpenLink { get; init; } = OpenOutsideByClick;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<CentralPath, bool> OpenLocalFile { get; init; } = (_, _) => { };
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<CentralT3Asset> OpenAssetTab { get; init; } = _ => { };
    /// <summary>Asks where to save (null = cancel); a check answers without a window.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Func<IWin32Window?, string, string?> AskWhere { get; init; } = AskWhereDialog;
    /// <summary>Finding and re-checking the server; a check points both at a server of its own.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Func<CancellationToken, Task<CentralT3Discovery.T3Found>> Find { get; init; } = CentralT3Discovery.FindAsync;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Func<CentralT3Discovery.T3Found, bool> Owned { get; init; } = CentralT3Discovery.StillOwned;

    /// <summary>Says how a download without a window ended; a check stays silent.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] internal Action<IWin32Window?, string, bool> Tell { get; init; } =
        (owner, text, ok) => MessageBox.Show(owner, text, "T3 Code", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);

    private bool _saving;
    private int _refusals;
    private DateTime _refusedAt;
    private string? _going;   // the exact address the Central asked for: nothing else inherits the exemption
    private Form? _viewer, _savingFor;
    private readonly HashSet<Form> _fetching = [];

    /// <summary>The Central's own navigation (the only one that may open the pairing form).</summary>
    private void Go(CoreWebView2 core, string address)
    {
        _going = address = new Uri(address).AbsoluteUri;
        try { core.Navigate(address); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { _going = null; }
    }

    private bool Asked(string address)
    {
        if (_going is null || !string.Equals(address, _going, StringComparison.Ordinal)) return false;
        _going = null;
        return true;
    }

    private void Protect(CoreWebView2 core, Uri origin, Func<bool> alive, Form? window = null)
    {
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.FrameNavigationStarting += (_, e) => { if (!CentralT3Policy.MayFrame(origin, e.Uri)) e.Cancel = true; };
        // Requests to anywhere else are answered "forbidden" without leaving the PC. blob: only from this very origin.
        // Every source kind (document, shared/service workers), not only the page. WebSockets and
        // WebRTC are not seen here: CentralT3Policy.BrowserArguments closes them (except other ports of 127.0.0.1).
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!CentralT3Policy.MayRequest(origin, e.Request.Uri)) e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
        };
        core.PermissionRequested += (_, e) =>
        {
            e.SavesInProfile = false;
            e.Handled = true;
            e.State = CentralT3Policy.MayUse(origin, e.Uri, e.PermissionKind) ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        };
        // Previews and embedded apps never inherit the microphone or the clipboard from T3's page.
        core.FrameCreated += (_, e) => DenyInFrame(e.Frame);
        core.DownloadStarting += (_, e) => Save(origin, alive, e, window);
    }

    private static void DenyInFrame(CoreWebView2Frame frame)
    {
        frame.PermissionRequested += (_, e) => { e.SavesInProfile = false; e.Handled = true; e.State = CoreWebView2PermissionState.Deny; };
        frame.FrameCreated += (_, e) => DenyInFrame(e.Frame);
    }

    /// <summary>The first version refused every permission and the profile may remember it: back to "ask" for what T3 uses.</summary>
    private static async Task ForgetDenialsAsync(CoreWebView2 core, Uri origin)
    {
        foreach (var kind in CentralT3Policy.PermissionKinds)
            try { await core.Profile.SetPermissionStateAsync(kind, origin.GetLeftPart(UriPartial.Authority), CoreWebView2PermissionState.Default).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception ex) when (ex is TimeoutException or COMException or InvalidOperationException or ArgumentException or NotImplementedException) { }
    }

    /// <summary>A page out of sight (another tab, minimized, tray) may not open a question.</summary>
    private bool MayAsk => (Visible && FindForm() is { Visible: true } f && f.WindowState != FormWindowState.Minimized) || _viewer is { IsDisposed: false, Visible: true };

    /// <summary>Two "cancel" in a row: half a minute without questions, enough to close a preview that insists.</summary>
    internal static bool Insisting(int refusals, DateTime last, DateTime now) => refusals >= 2 && now - last < TimeSpan.FromSeconds(30);

    private void Save(Uri origin, Func<bool> alive, CoreWebView2DownloadStartingEventArgs e, Form? window)
    {
        // One question at a time; anything from elsewhere is refused. The browser's own list shows the progress.
        if (_saving || !alive() || !MayAsk || Insisting(_refusals, _refusedAt, DateTime.UtcNow) || !CentralT3Policy.MaySave(origin, e.DownloadOperation.Uri)) { e.Cancel = true; e.Handled = true; CloseUnseen(window); return; }
        _saving = true;
        _savingFor = window;
        var deferral = e.GetDeferral();
        var name = CentralT3Policy.SafeName(e.ResultFilePath);
        void Ask()
        {
            try
            {
                var shown = alive() && MayAsk;
                var path = shown ? AskWhere(FindForm(), name) : null;
                if (path is not null) _refusals = 0;
                else if (shown)
                {
                    if (DateTime.UtcNow - _refusedAt > TimeSpan.FromSeconds(30)) _refusals = 0;
                    _refusals++;
                    _refusedAt = DateTime.UtcNow;
                }
                if (path is null || !alive()) { e.Cancel = true; e.Handled = true; if (window is { IsDisposed: false, Visible: false }) BeginInvoke(() => CloseFile(window)); }
                else
                {
                    e.ResultFilePath = path;
                    if (window is { IsDisposed: false, Visible: false }) { e.Handled = true; Follow(window, e.DownloadOperation, path); }
                }
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
            {
                try { e.Cancel = true; } catch (Exception gone) when (gone is COMException or InvalidOperationException) { }
                if (window is not null) _fetching.Remove(window);
                CloseUnseen(window);
            }
            finally
            {
                _saving = false;
                _savingFor = null;
                try { deferral.Complete(); } catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
            }
        }
        try { BeginInvoke(Ask); }
        catch (InvalidOperationException) { _saving = false; _savingFor = null; e.Cancel = true; deferral.Complete(); }
    }

    /// <summary>A hidden window whose download was refused has nothing left to do; one still saving is left alone.</summary>
    private void CloseUnseen(Form? window)
    {
        if (window is not { IsDisposed: false, Visible: false } || Gone || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!window.IsDisposed && !window.Visible && !_fetching.Contains(window) && !ReferenceEquals(_savingFor, window)) CloseFile(window); }); }
        catch (InvalidOperationException) { }
    }

    private void CloseFile(Form window)
    {
        _fetching.Remove(window);
        if (ReferenceEquals(_viewer, window)) _viewer = null;
        if (!window.IsDisposed) window.Dispose();
    }

    /// <summary>A download whose window was never shown: the user is told how it ended and the window goes away.</summary>
    private void Follow(Form window, CoreWebView2DownloadOperation operation, string path)
    {
        _fetching.Add(window);
        operation.StateChanged += (_, _) =>
        {
            var state = operation.State;
            if (state == CoreWebView2DownloadState.InProgress || Gone || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (!_fetching.Contains(window)) return;
                CloseFile(window);
                var done = state == CoreWebView2DownloadState.Completed;
                Tell(FindForm(), done ? "Arquivo salvo em " + path : "O arquivo não foi salvo. Tente de novo.", done);
            });
        };
    }

    internal static string? AskWhereDialog(IWin32Window? owner, string name)
    {
        using var dialog = new SaveFileDialog { Title = "Salvar arquivo do T3", FileName = name, OverwritePrompt = true, AddExtension = false, RestoreDirectory = true, Filter = "Todos os arquivos (*.*)|*.*" };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private void OpenPopup(CoreWebView2 core, Uri origin, Func<bool> alive, string address, bool byUser, string? from)
    {
        switch (CentralT3Policy.ForPopup(origin, address, byUser, from))
        {
            case CentralT3Policy.Popup.App: core.Navigate(address); break;
            case CentralT3Policy.Popup.Browser: BeginInvoke(() => { if (alive()) OpenLink(address); }); break;
            case CentralT3Policy.Popup.File: BeginInvoke(() => { if (alive()) _ = ShowFileAsync(core.Environment, origin, address); }); break;
        }
    }

    // ---------------------------------------------------------------- a file of T3 in a window of its own

    /// <summary>For the checks: the window with a file, when one is open.</summary>
    internal Form? FileWindow => _viewer is { IsDisposed: false } f ? f : null;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private async Task ShowFileAsync(CoreWebView2Environment env, Uri origin, string address)
    {
        if (_viewer is { } shown && !_fetching.Contains(shown)) shown.Dispose();
        // White, the browser's own: files without a background of their own would be dark on dark.
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
        view.GotFocus += (_, _) => AppMenu.DismissActiveForWebViewFocus();
        var form = new Form { Text = "T3 Code · arquivo", BackColor = BackColor, Icon = FindForm()?.Icon, StartPosition = FormStartPosition.Manual };
        form.HandleCreated += (_, _) => { var dark = 1; _ = DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)); };   // dark title bar
        _viewer = form;
        var area = Screen.FromControl(this).WorkingArea;
        var size = new Size(Math.Min(area.Width * 8 / 10, (int)(1100 * _s)), Math.Min(area.Height * 85 / 100, (int)(820 * _s)));
        form.Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
        form.Controls.Add(view);
        bool Alive() => !Gone && !form.IsDisposed && !view.IsDisposed && (ReferenceEquals(_viewer, form) || _fetching.Contains(form));
        void Outside(string to, bool byUser) { if (byUser && CentralT3Policy.MayOpenOutside(origin, to)) BeginInvoke(() => { if (Alive()) OpenLink(to); }); }
        try
        {
            _ = form.Handle;
            await view.EnsureCoreWebView2Async(env);
            if (!Alive() || view.CoreWebView2 is not { } core) return;
            Protect(core, origin, Alive, form);
            AddMenu(core, origin, Alive, tools: false);
            core.NavigationStarting += (_, e) => { if (CentralT3Policy.IsFile(origin, e.Uri)) return; e.Cancel = true; Outside(e.Uri, e.IsUserInitiated); };
            core.NewWindowRequested += (_, e) => { e.Handled = true; Outside(e.Uri, e.IsUserInitiated); };
            core.WindowCloseRequested += (_, _) => BeginInvoke(form.Close);
            // The page has the keyboard, not the form. Deferred: the browser is inside this event.
            view.KeyDown += (_, e) => { if (e.KeyData != Keys.Escape || core.ContainsFullScreenElement) return; e.Handled = true; form.BeginInvoke(form.Close); };
            // Shown once (a page that reloads itself may not take the keyboard again). A file that becomes a download has no
            // page: the window stays hidden and only serves the saving. An answer of "not found" is shown, with what to do.
            core.NavigationCompleted += (_, e) =>
            {
                if (!Alive() || form.Visible || !ReferenceEquals(_viewer, form) || (!e.IsSuccess && e.HttpStatusCode < 400)) return;
                if (!e.IsSuccess) form.Text = "T3 Code · arquivo não disponível (volte à conversa e abra de novo)";
                form.Show();
                form.Activate();
            };
            core.Navigate(address);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or ArgumentException) { if (!form.IsDisposed) form.Dispose(); }
    }

    // ---------------------------------------------------------------- the menus

    private void AddMenu(CoreWebView2 core, Uri origin, Func<bool> alive, bool tools = true)
    {
        core.ContextMenuRequested += (_, e) =>
        {
            static bool Line(CoreWebView2ContextMenuItem i) => i.Kind == CoreWebView2ContextMenuItemKind.Separator;
            var items = e.MenuItems;
            var target = e.ContextMenuTarget;
            bool Keep(string name) => CentralT3Policy.KeepMenuItem(name)
                && !(name is "saveLinkAs" && target.HasLinkUri && !CentralT3Policy.MaySave(origin, target.LinkUri))
                && !(name is "saveImageAs" or "saveMediaAs" && target.HasSourceUri && !CentralT3Policy.MaySave(origin, target.SourceUri));
            for (var i = items.Count - 1; i >= 0; i--) if (!Line(items[i]) && !Keep(items[i].Name)) items.RemoveAt(i);
            for (var i = items.Count - 1; i >= 0; i--) if (Line(items[i]) && (i == 0 || i == items.Count - 1 || Line(items[i - 1]))) items.RemoveAt(i);
            if (!tools) { if (items.Count == 0) e.Handled = true; return; }
            if (items.Count > 0) items.Add(core.Environment.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            foreach (var (text, act) in Tools)
            {
                var item = core.Environment.CreateContextMenuItem(text, null, CoreWebView2ContextMenuItemKind.Command);
                item.CustomItemSelected += (_, _) => BeginInvoke(() => { if (alive()) act(); });
                items.Add(item);
            }
        };
    }

    internal static string FrontendArchive => Path.Combine(CentralT3Discovery.InstallFolder, "resources", "server.asar");
    private static bool _preparing;
    internal static async void PrepareFrontend()
    {
        if (_preparing || MessageBox.Show("Criar uma cópia local da interface do T3 0.1.16 com tradução e layout adaptável? O aplicativo original permanece intacto.",
            "Interface opcional do T3", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _preparing = true;
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaDesk");
            var folder = await Task.Run(() => T3Frontend.Prepare(FrontendArchive, root));
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
            MessageBox.Show("No T3 Desktop, escolha “Usar interface personalizada…” e selecione a pasta aberta. Para desfazer, use “Usar o frontend incluído”.\n" + folder, "Interface pronta");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        { MessageBox.Show(ex.Message, "Interface do T3"); }
        finally { _preparing = false; }
    }

    /// <summary>The same on the page's right click and on the tab's; only what would do something now.</summary>
    internal (string Text, Action Act)[] Tools =>
    [
        ("Recarregar o T3", Reload),
        .. _ready == _generation && _found is not null && _view is not null ? new (string, Action)[] { ("Parear de novo…", PairAgain) } : [],
        .. File.Exists(CentralT3Discovery.DesktopExe) ? new (string, Action)[] { ("Abrir no app do T3", () => StartDesktop()) } : [],
        .. File.Exists(FrontendArchive) ? new (string, Action)[] { ("Preparar interface do T3 0.1.16…", PrepareFrontend) } : []
    ];

    internal void Reload()
    {
        if (_ready != _generation || _found?.Origin is not { } o || _view?.CoreWebView2 is not { } core) { _ = ConnectAsync(); return; }
        try
        {
            // In the app: the same conversation again, as the desktop's Reload. From pairing and the rest: back to the app.
            if (CentralT3Policy.IsAppPage(o, core.Source)) core.Reload(); else Go(core, o.ToString());
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    // Starting the official client must never patch the installation or restart the service.
    internal static bool StartDesktop()
    {
        var exe = CentralT3Discovery.DesktopExe;
        if (!File.Exists(exe)) return false;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose(); return true; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>Opens the personalization script only when the user explicitly clicks and confirms closing T3.</summary>
    internal void ReapplyLook()
    {
        if (!File.Exists(CentralT3Look.ApplyScript)) return;
        var apply = new TaskDialogButton("Reaplicar estilo");
        var page = new TaskDialogPage
        {
            Caption = "Reaplicar estilo no T3 Code",
            Heading = "Reaplicar a barra lateral e o estilo mobile no T3?",
            Text = "Após atualizar o T3 Code, o estilo precisa ser reaplicado.\n\n"
                 + "1. Feche o app do T3 Code por completo (ícone perto do relógio → Quit) antes de continuar, ou aguarde na janela que abrir.\n"
                 + "2. O script atualiza os arquivos locais e reabre o T3 Code com o estilo preservado."
        };
        page.Buttons.Add(apply);
        page.Buttons.Add(TaskDialogButton.Cancel);
        page.DefaultButton = TaskDialogButton.Cancel;
        if (TaskDialog.ShowDialog(this, page) != apply || Gone) return;
        try
        {
            Process.Start(new ProcessStartInfo(CentralT3Look.ApplyScript)
            {
                UseShellExecute = true,
                WorkingDirectory = CentralT3Look.PersonalizationDir
            })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>
    /// A new pairing with the permissions of a working day. The user confirms, T3's own command line shows the code in a
    /// visible console and the user pastes it into T3's own form: nothing here reads or keeps it.
    /// </summary>
    internal void PairAgain()
    {
        if (_ready != _generation || _found?.Origin is null || _view?.CoreWebView2 is null) { _ = ConnectAsync(); return; }
        var launcher = Path.Combine(CentralT3Discovery.Home, "bin", "t3.cmd");
        if (CentralT3Policy.PairCommand(launcher) is not { } command)
        {
            MessageBox.Show(this, "Não achei o comando do T3 neste computador. Abra o app do T3 uma vez e tente de novo.", "T3 Code", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var make = new TaskDialogButton("Gerar código");
        var page = new TaskDialogPage
        {
            Caption = "Parear o T3 de novo",
            Heading = "Dar ao T3 da Central as permissões do app?",
            Text = "Libera aqui: ver imagens e arquivos, editar arquivos, terminal, Git, configurações, provedores, prévia e uso.\n\n"
                 + "Continua só no app: aparelhos pareados, T3 Connect e atualização do servidor.\n\n"
                 + "1. Abre uma janela preta com o código na linha Token. Copie.\n"
                 + "2. A tela de pareamento já abre com um aviso de token inválido: é normal. Apague o que estiver no campo e cole o código.\n"
                 + "3. Clique em Continuar. O código vale 10 minutos e uma vez só.\n\n"
                 + "A página recarrega: se houver texto não enviado, copie antes."
        };
        page.Buttons.Add(make);
        page.Buttons.Add(TaskDialogButton.Cancel);
        page.DefaultButton = TaskDialogButton.Cancel;
        // The dialog pumps messages: the page may have been made anew meanwhile, so the current one is used.
        if (TaskDialog.ShowDialog(this, page) != make || Gone || _ready != _generation || _found?.Origin is not { } origin || _view?.CoreWebView2 is not { } core) return;
        // No page written by an agent stays open while a code is being pasted.
        // (a window only saving a file has no page: it goes on).
        if (_viewer is { } shown && (shown.Visible || !_fetching.Contains(shown))) { _fetching.Remove(shown); shown.Dispose(); }
        _viewer = null;
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return; }
        ShowPairing(core, origin);
    }

    /// <summary>T3's pairing form, also while the current session is still valid.</summary>
    internal void ShowPairing(CoreWebView2 core, Uri origin) => Go(core, new Uri(origin, CentralT3Policy.PairingPath).ToString());

    // ---------------------------------------------------------------- coming back alone

    private DateTime _hungSince, _hungLast;
    private readonly Queue<DateTime> _comebacks = new();

    /// <summary>WebView2 repeats "unresponsive" every few seconds while it lasts: only half a minute of it counts as a fall.</summary>
    internal static bool HungTooLong(ref DateTime since, ref DateTime last, DateTime now)
    {
        if (now - last > TimeSpan.FromSeconds(20)) since = now;
        last = now;
        return now - since > TimeSpan.FromSeconds(30);
    }

    /// <summary>At most three times a minute by itself; after that, only by the button.</summary>
    internal static bool MayComeBack(Queue<DateTime> past, DateTime now)
    {
        while (past.Count > 0 && now - past.Peek() > TimeSpan.FromMinutes(1)) past.Dequeue();
        if (past.Count >= 3) return false;
        past.Enqueue(now);
        return true;
    }

    /// <summary>An error screen keeps looking (3 s, then slower up to 15 s), so it never depends on a click.</summary>
    private void KeepLooking(bool slower = true)
    {
        if (Gone) return;
        _watch.Interval = slower ? Math.Min(15000, _watch.Interval + 3000) : 3000;
        _watch.Start();
    }

    private void Fell(CoreWebView2ProcessFailedKind kind, int generation)
    {
        if (Gone || generation != _generation) return;
        if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive && !HungTooLong(ref _hungSince, ref _hungLast, DateTime.UtcNow)) return;
        var again = MayComeBack(_comebacks, DateTime.UtcNow);
        DropView();
        _found = null;
        ShowState("A página do T3 caiu", again ? "Ela volta sozinha em instantes." : "Clique em Verificar de novo.");
        if (again) KeepLooking(slower: false);
    }
}

/// <summary>The tab's right click: the same tools, for where the page has a menu of its own.</summary>
internal sealed partial class CentralForm
{
    internal void AddT3Tools(ContextMenuStrip menu, CentralTab tab)
    {
        if (tab.Id == T3MacId) { AddLiveTools(menu, tab.Id); return; }
        if (!tab.IsT3 || _t3Host is not { } host) return;
        AddLiveTools(menu, tab.Id, includeDesktop: false);
        foreach (var (text, act) in host.Tools)
            menu.Items.Add(AppMenu.Item(menu, text, () => { if (!_tabs.Contains(tab)) return; if (!ReferenceEquals(_current, tab)) Select(tab); act(); }));
    }
}
