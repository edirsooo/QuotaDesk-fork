using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace QuotaDesk.Desktop.Modulos.ClaudeEstado;

/// <summary>
/// Unified "Conectar o Claude Code" window (statusLine for quota limits + local HTTP hooks for live
/// Trabalhando / Aguardando / Ocioso state). Explains exactly what changes before any click and offers
/// visible one-click removal for both individual pieces and everything at once.
/// </summary>
internal sealed class ClaudeEstadoWindow : KitWindow
{
    private readonly bool _readOnly;
    private readonly Func<ClaudeConnect.Status>? _checkConnect;
    private readonly Func<ClaudeHooks.Status>? _checkHooks;
    private readonly Func<ClaudeConnect.Result>? _doConnect;
    private readonly Func<ClaudeConnect.Result>? _doDisconnect;
    private readonly Func<ClaudeHooks.Result>? _doInstallHooks;
    private readonly Func<ClaudeHooks.Result>? _doRemoveHooks;
    private readonly Func<(string? Info, string? Error)>? _readReceiver;
    private readonly Action? _onChanged;

    // Top banners
    private readonly Border _demoBanner;
    private readonly Border _problemBanner;
    private readonly TextBlock _problemText;

    // Card 1: statusLine
    private readonly Border _connectBadge;
    private readonly TextBlock _connectBadgeText;
    private readonly TextBlock _connectDetail;
    private readonly Button _connectButton;
    private readonly Button _disconnectButton;

    // Card 2: HTTP hooks
    private readonly Border _hooksBadge;
    private readonly TextBlock _hooksBadgeText;
    private readonly TextBlock _hooksListTitle;
    private readonly TextBlock _hooksBullet1;
    private readonly TextBlock _hooksBullet2;
    private readonly TextBlock _hooksBullet3;
    private readonly TextBlock _hooksMissingLine;
    private readonly TextBlock _hooksReceiverLine;
    private readonly Button _installHooksButton;
    private readonly Button _removeHooksButton;

    // Feedback & footer
    private readonly Border _feedbackBox;
    private readonly TextBlock _feedbackText;
    private readonly Button _removeAllButton;

    private ClaudeConnect.Status _connectStatus;
    private ClaudeHooks.Status _hooksStatus;
    private string? _receiverError;
    private bool _busy;
    private bool _closed;

    internal Button InstallHooksButtonForTests => _installHooksButton;
    internal string? ClosedAppTextForTests => _hooksBullet3.Text;
    internal Button RemoveHooksButtonForTests => _removeHooksButton;

    private ClaudeEstadoWindow(
        ClaudeConnect.Status connectStatus,
        ClaudeHooks.Status hooksStatus,
        string? receiverInfo,
        string? receiverError,
        bool readOnly,
        string? initialFeedback = null,
        bool initialFeedbackOk = true,
        Func<ClaudeConnect.Status>? checkConnect = null,
        Func<ClaudeHooks.Status>? checkHooks = null,
        Func<ClaudeConnect.Result>? doConnect = null,
        Func<ClaudeConnect.Result>? doDisconnect = null,
        Func<ClaudeHooks.Result>? doInstallHooks = null,
        Func<ClaudeHooks.Result>? doRemoveHooks = null,
        Func<(string? Info, string? Error)>? readReceiver = null,
        Action? onChanged = null,
        bool loadOnOpen = false)
        : base("Conectar o Claude Code", "Limites de cota (linha de status) e estado ao vivo (hooks HTTP locais)", 640)
    {
        _connectStatus = connectStatus;
        _hooksStatus = hooksStatus;
        _readOnly = readOnly;
        _checkConnect = checkConnect;
        _checkHooks = checkHooks;
        _doConnect = doConnect;
        _doDisconnect = doDisconnect;
        _doInstallHooks = doInstallHooks;
        _doRemoveHooks = doRemoveHooks;
        _readReceiver = readReceiver;
        _onChanged = onChanged;

        // Demo mode banner (visible only in --home / ReadOnly mode)
        _demoBanner = TintedBox(
            Kit.Text("Modo de demonstração (--home): nenhum arquivo real do usuário é lido ou alterado.", 12.5, Look.Amber, true),
            Look.Rgb(46, 38, 22), Look.Rgb(120, 92, 36));
        _demoBanner.IsVisible = readOnly && checkConnect is not null;
        Body.Children.Add(_demoBanner);

        // Shared file problem banner (NoClaudeFolder or Unreadable / duplicate key)
        _problemText = Kit.Text("", 13, Look.Amber);
        _problemBanner = TintedBox(_problemText, Look.Rgb(46, 36, 22), Look.Rgb(128, 92, 36));
        _problemBanner.IsVisible = false;
        Body.Children.Add(_problemBanner);

        // ------------------------------------------------------------ Card 1: statusLine
        (_connectBadge, _connectBadgeText) = Badge();
        _connectDetail = Kit.Text("", 12.5, Look.Dim);
        _connectButton = Kit.Button("Conectar limites", OnConnectClick);
        _disconnectButton = RemovalButton("Remover limites", OnDisconnectClick);

        var card1 = new StackPanel { Spacing = 8 };
        card1.Children.Add(CardHeader("1. Limites de cota (linha de status)", _connectBadge));
        card1.Children.Add(Kit.Text(
            "Mostra o uso de 5 horas e semanal com horário exato de renovação. Grava o script local, cria cópia de segurança e altera apenas \"statusLine\" em settings.json.",
            13, Look.Ink));
        card1.Children.Add(_connectDetail);
        card1.Children.Add(ActionRow(_disconnectButton, _connectButton));
        Body.Children.Add(Kit.Box(card1));

        // ------------------------------------------------------------ Card 2: HTTP hooks
        (_hooksBadge, _hooksBadgeText) = Badge();
        _hooksListTitle = Kit.Text("", 12.5, Look.Ink, true);
        _hooksBullet1 = Kit.Text("", 12.5, Look.Dim);
        _hooksBullet2 = Kit.Text("", 12.5, Look.Dim);
        _hooksBullet3 = Kit.Text("", 12.5, Look.Dim);
        _hooksMissingLine = Kit.Text("", 12.5, Look.Amber);
        _hooksReceiverLine = Kit.Text("", 12, Look.Dim);
        _removeHooksButton = RemovalButton("Remover hooks", OnRemoveHooksClick);
        _installHooksButton = Kit.Button("Instalar hooks", OnInstallHooksClick, primary: true);

        var consentList = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2, 0, 0) };
        consentList.Children.Add(_hooksListTitle);
        consentList.Children.Add(_hooksBullet1);
        consentList.Children.Add(_hooksBullet2);
        consentList.Children.Add(_hooksBullet3);

        var card2 = new StackPanel { Spacing = 8 };
        card2.Children.Add(CardHeader("2. Estado ao vivo (hooks HTTP)", _hooksBadge));
        card2.Children.Add(Kit.Text(
            "Mostra em tempo real quando o Claude Code está Trabalhando, Aguardando você ou Ocioso no cartão do painel.",
            13, Look.Ink));
        card2.Children.Add(consentList);
        card2.Children.Add(_hooksMissingLine);
        card2.Children.Add(_hooksReceiverLine);
        card2.Children.Add(ActionRow(_removeHooksButton, _installHooksButton));
        Body.Children.Add(Kit.Box(card2));

        // ------------------------------------------------------------ Feedback banner
        _feedbackText = Kit.Text("", 12.5, Look.Ink);
        _feedbackBox = TintedBox(_feedbackText, Look.Raised, Look.Edge);
        _feedbackBox.IsVisible = false;
        Body.Children.Add(_feedbackBox);

        // ------------------------------------------------------------ Footer
        _removeAllButton = RemovalButton("Remover tudo do Claude Code", OnRemoveAllClick);
        var closeButton = Kit.Button("Fechar", Close);
        Footer.Children.Add(_removeAllButton);
        Footer.Children.Add(closeButton);

        Closed += (_, _) => _closed = true;
        _busy = loadOnOpen;
        ApplyState(connectStatus, hooksStatus, receiverInfo, receiverError);
        if (loadOnOpen)
        {
            StyleBadge(_connectBadge, _connectBadgeText, "Lendo…", Look.Raised, Look.Edge, Look.Dim);
            StyleBadge(_hooksBadge, _hooksBadgeText, "Lendo…", Look.Raised, Look.Edge, Look.Dim);
            _connectDetail.IsVisible = false;
            _hooksReceiverLine.IsVisible = false;
            Opened += (_, _) => RunOffUi();
        }
        if (!string.IsNullOrWhiteSpace(initialFeedback))
            ShowFeedback(initialFeedback, initialFeedbackOk);
    }

    /// <summary>Controlled test constructor for verifying off-UI execution without touching real user files.</summary>
    internal static ClaudeEstadoWindow CreateForTests(
        ClaudeConnect.Status connectStatus,
        ClaudeHooks.Status hooksStatus,
        Func<ClaudeConnect.Status> checkConnect,
        Func<ClaudeHooks.Status> checkHooks,
        Func<ClaudeHooks.Result> doInstallHooks,
        Func<ClaudeHooks.Result> doRemoveHooks,
        Action? onChanged = null,
        string? receiverError = null) =>
        new(connectStatus, hooksStatus, null, receiverError, readOnly: false,
            checkConnect: checkConnect, checkHooks: checkHooks,
            doInstallHooks: doInstallHooks, doRemoveHooks: doRemoveHooks,
            onChanged: onChanged);

    /// <summary>Live window bound to the real host (respects <c>host.Sample</c> and <c>HostSystem.ReadOnly</c>).</summary>
    public static ClaudeEstadoWindow CreateLive(ModuleHost host)
    {
        var sample = host.Sample || HostSystem.ReadOnly;
        if (sample)
        {
            const string demoSettings = "~/.claude/settings.json";
            const string demoScript = "~/Library/Application Support/AIUsageMonitor/claude-statusline.sh";
            return new ClaudeEstadoWindow(
                new ClaudeConnect.Status(ClaudeConnect.State.NotConnected, demoSettings, demoScript),
                new ClaudeHooks.Status(ClaudeHooks.State.NotConnected, demoSettings, 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false),
                receiverInfo: null,
                receiverError: null,
                readOnly: true,
                checkConnect: () => new(ClaudeConnect.State.NotConnected, demoSettings, demoScript),
                checkHooks: () => new(ClaudeHooks.State.NotConnected, demoSettings, 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false));
        }

        (string? Info, string? Error) ReadReceiver()
        {
            if (ClaudeReceiver.Current is not { Listening: true }) return (null, ClaudeEstadoModule.PortLost);
            var source = host.Current.Agents.FirstOrDefault(a => a.Id == "claude")?.StateSource;
            if (string.IsNullOrWhiteSpace(source)) return (null, null);
            if (source.Contains("ocupada", StringComparison.OrdinalIgnoreCase)) return (null, source);
            var first = source.Split(" · ", 2)[0];
            var second = source.Split(" · ", 3).Skip(1).FirstOrDefault();
            return (second is { Length: > 0 } ? second : first, null);
        }

        return CreateLoading(ClaudeConnect.Check, ClaudeHooks.Check, ReadReceiver,
            () => host.Command("connection-changed"));
    }

    private static ClaudeEstadoWindow CreateLoading(
        Func<ClaudeConnect.Status> checkConnect,
        Func<ClaudeHooks.Status> checkHooks,
        Func<(string? Info, string? Error)>? readReceiver = null,
        Action? onChanged = null) =>
        new(
            new(ClaudeConnect.State.NotConnected, "settings.json", ""),
            new(ClaudeHooks.State.NotConnected, "settings.json", 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false),
            null, null, readOnly: false,
            checkConnect: checkConnect, checkHooks: checkHooks,
            doConnect: ClaudeConnect.Connect, doDisconnect: ClaudeConnect.Disconnect,
            doInstallHooks: ClaudeHooks.Install, doRemoveHooks: ClaudeHooks.Remove,
            readReceiver: readReceiver, onChanged: onChanged, loadOnOpen: true);

    /// <summary>Pure in-memory preview window: never reads or writes any file on disk.</summary>
    public static ClaudeEstadoWindow CreatePreview(
        ClaudeConnect.Status connectStatus,
        ClaudeHooks.Status hooksStatus,
        string? receiverInfo = null,
        string? receiverError = null,
        string? feedback = null,
        bool feedbackOk = true) =>
        new(connectStatus, hooksStatus, receiverInfo, receiverError, readOnly: false, initialFeedback: feedback, initialFeedbackOk: feedbackOk);

    // ---------------------------------------------------------------- actions (off UI thread so file retries never stall the window)

    private void OnConnectClick()
    {
        if (_readOnly || _busy || _doConnect is null) return;
        RunOffUi(() =>
        {
            var res = _doConnect();
            return (FormatResult(res.Message, res.Backup), res.Ok, res.Ok);
        });
    }

    private void OnDisconnectClick()
    {
        if (_readOnly || _busy || _doDisconnect is null) return;
        RunOffUi(() =>
        {
            var res = _doDisconnect();
            return (FormatResult(res.Message, res.Backup), res.Ok, res.Ok);
        });
    }

    private void OnInstallHooksClick()
    {
        if (_readOnly || _busy || _doInstallHooks is null) return;
        RunOffUi(() =>
        {
            var res = _doInstallHooks();
            return (FormatResult(res.Message, res.Backup), res.Ok, res.Ok);
        });
    }

    private void OnRemoveHooksClick()
    {
        if (_readOnly || _busy || _doRemoveHooks is null) return;
        RunOffUi(() =>
        {
            var res = _doRemoveHooks();
            return (FormatResult(res.Message, res.Backup), res.Ok, res.Ok);
        });
    }

    private void OnRemoveAllClick()
    {
        if (_readOnly || _busy) return;
        var hasConnect = _connectStatus.State == ClaudeConnect.State.Connected && _doDisconnect is not null;
        var hasHooks = _hooksStatus.HasAnyOurs && _doRemoveHooks is not null;

        RunOffUi(() =>
        {
            var removedParts = new List<string>();
            var backups = new List<string>();
            var errors = new List<string>();
            var anyOk = false;

            if (hasConnect && _doDisconnect is not null)
            {
                var r = _doDisconnect();
                if (r.Ok) { anyOk = true; removedParts.Add("linha de status (limites)"); }
                else errors.Add(r.Message);
                if (r.Backup is { Length: > 0 } b) backups.Add(b);
            }

            if (hasHooks && _doRemoveHooks is not null)
            {
                var r = _doRemoveHooks();
                if (r.Ok) { anyOk = true; removedParts.Add($"{r.RemovedCount} hook(s) HTTP"); }
                else errors.Add(r.Message);
                if (r.Backup is { Length: > 0 } b) backups.Add(b);
            }

            if (removedParts.Count > 0 && errors.Count == 0)
            {
                var text = $"Tudo removido do Claude Code: {string.Join(" e ", removedParts)}. O arquivo settings.json voltou a conter apenas os seus outros ajustes.";
                if (backups.Count > 0) text += $"\nCópia de segurança: {backups[0]}";
                return (text, true, anyOk);
            }
            if (errors.Count > 0)
            {
                var prefix = removedParts.Count > 0 ? $"Removido parcialmente ({string.Join(" e ", removedParts)}). " : "";
                return (prefix + string.Join(" ", errors), false, anyOk);
            }
            return ("Nada do QuotaDesk estava ativo no Claude Code. Nenhum arquivo foi alterado.", false, anyOk);
        });
    }

    private void RunOffUi(Func<(string Feedback, bool Ok, bool Changed)>? work = null)
    {
        _busy = true;
        UpdateActionButtonsEnabled();

        _ = Task.Run(() =>
        {
            (string Feedback, bool Ok, bool Changed) outcome;
            try
            {
                outcome = work?.Invoke() ?? ("", true, false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                outcome = ($"Não foi possível concluir ({ex.Message}).", false, false);
            }

            var nextConnect = _connectStatus;
            var nextHooks = _hooksStatus;
            string? info = null, err = null;
            try
            {
                if (_checkConnect is not null) nextConnect = _checkConnect();
                if (_checkHooks is not null) nextHooks = _checkHooks();
                if (_readReceiver is not null) (info, err) = _readReceiver();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ErrorLog.Write("Claude: conferência dos ajustes", ex);
                nextConnect = nextConnect with { State = ClaudeConnect.State.Unreadable, Problem = ex.Message };
                nextHooks = nextHooks with { State = ClaudeHooks.State.Unreadable, Problem = ex.Message };
            }

            Dispatcher.UIThread.Post(() =>
            {
                _busy = false;
                // Closed meanwhile or not, the panel has to know that the connection changed.
                if (outcome.Changed) _onChanged?.Invoke();
                if (_closed) return;
                if (outcome.Feedback.Length > 0) ShowFeedback(outcome.Feedback, outcome.Ok);
                ApplyState(nextConnect, nextHooks, info, err);
            });
        });
    }

    private void UpdateActionButtonsEnabled()
    {
        var enabled = !_readOnly && !_busy;
        _connectButton.IsEnabled = enabled && _connectStatus.State is ClaudeConnect.State.NotConnected or ClaudeConnect.State.OtherStatusLine;
        _disconnectButton.IsEnabled = enabled;
        _installHooksButton.IsEnabled = enabled && string.IsNullOrWhiteSpace(_receiverError) && _hooksStatus.State is ClaudeHooks.State.NotConnected or ClaudeHooks.State.NoSettingsFile or ClaudeHooks.State.Partial;
        _removeHooksButton.IsEnabled = enabled;
        _removeAllButton.IsEnabled = enabled;
    }

    private void ApplyState(ClaudeConnect.Status connect, ClaudeHooks.Status hooks, string? receiverInfo, string? receiverError)
    {
        _connectStatus = connect;
        _hooksStatus = hooks;
        _receiverError = receiverError;

        // Shared problem banner
        if (hooks.State == ClaudeHooks.State.NoClaudeFolder || connect.State == ClaudeConnect.State.NoClaudeFolder)
        {
            _problemText.Text =
                $"A pasta do Claude Code não existe ({Path.GetDirectoryName(hooks.SettingsPath)}). Instale o Claude Code, abra-o uma vez e volte aqui. Nada foi alterado.";
            _problemBanner.IsVisible = true;
        }
        else if (hooks.State == ClaudeHooks.State.Unreadable || connect.State == ClaudeConnect.State.Unreadable)
        {
            var problem = hooks.Problem ?? connect.Problem ?? "arquivo ilegível";
            _problemText.Text =
                $"Não dá para alterar {hooks.SettingsPath} com segurança: {problem}. Corrija o arquivo antes de continuar — nada foi nem será alterado enquanto ele estiver assim.";
            _problemBanner.IsVisible = true;
        }
        else
        {
            _problemBanner.IsVisible = false;
        }

        // Card 1: statusLine
        var (cLabel, cBg, cBorder, cFg) = connect.State switch
        {
            ClaudeConnect.State.Connected => ("Conectado", Look.Rgb(22, 52, 40), Look.Rgb(42, 122, 86), Look.Green),
            ClaudeConnect.State.OtherStatusLine => ("Outra linha ativa", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            ClaudeConnect.State.NoClaudeFolder => ("Pasta ausente", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            ClaudeConnect.State.Unreadable => ("Arquivo com problema", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            _ => ("Não conectado", Look.Raised, Look.Edge, Look.Dim)
        };
        StyleBadge(_connectBadge, _connectBadgeText, cLabel, cBg, cBorder, cFg);

        if (connect.State == ClaudeConnect.State.OtherStatusLine)
        {
            _connectDetail.Text = $"Linha atual (fica salva na cópia): {Short(connect.OtherCommand)}";
            _connectDetail.Foreground = Look.Brush(Look.Amber);
            _connectDetail.IsVisible = true;
        }
        else if (connect.State is ClaudeConnect.State.Connected or ClaudeConnect.State.NotConnected)
        {
            _connectDetail.Text = $"Script: {connect.ScriptPath}";
            _connectDetail.Foreground = Look.Brush(Look.Dim);
            _connectDetail.IsVisible = true;
        }
        else
        {
            _connectDetail.IsVisible = false;
        }

        _connectButton.Content = connect.State == ClaudeConnect.State.OtherStatusLine ? "Trocar e conectar" : "Conectar limites";
        _connectButton.IsVisible = connect.State != ClaudeConnect.State.Connected;
        _disconnectButton.IsVisible = connect.State == ClaudeConnect.State.Connected;

        // Card 2: HTTP hooks
        var (hLabel, hBg, hBorder, hFg) = hooks.State switch
        {
            ClaudeHooks.State.Connected => ($"Conectado · {hooks.InstalledCount}/{hooks.TotalCount}", Look.Rgb(22, 52, 40), Look.Rgb(42, 122, 86), Look.Green),
            ClaudeHooks.State.Partial => ($"Parcial · {hooks.InstalledCount}/{hooks.TotalCount}", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            ClaudeHooks.State.NoSettingsFile => ("Sem settings.json", Look.Raised, Look.Edge, Look.Dim),
            ClaudeHooks.State.NoClaudeFolder => ("Pasta ausente", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            ClaudeHooks.State.Unreadable => ("Arquivo com problema", Look.Rgb(52, 42, 22), Look.Rgb(136, 100, 38), Look.Amber),
            _ => ("Não conectado", Look.Raised, Look.Edge, Look.Dim)
        };
        StyleBadge(_hooksBadge, _hooksBadgeText, hLabel, hBg, hBorder, hFg);

        if (hooks.State == ClaudeHooks.State.Connected)
        {
            _hooksListTitle.Text = "O que está configurado em settings.json:";
            _hooksBullet1.Text = $"• {ClaudeHooks.Events.Length} hooks HTTP locais em \"hooks\" ({ClaudeHooks.UrlPrefix}<Evento>, timeout {ClaudeHooks.HookTimeoutSeconds}\u00A0s); seus outros hooks e chaves permanecem intactos.";
            _hooksBullet2.Text = $"• O QuotaDesk só aceita eventos com a chave secreta desta instalação, que fica nesse arquivo (não publique as cópias dele). Com o QuotaDesk fechado, o Claude Code segue e pode mostrar um aviso de erro de hook; se outro programa deste computador ocupar a porta {ClaudeHooks.Port}, ele recebe os eventos, inclusive o texto dos pedidos. Se o programa que recebe os eventos travar, o Claude Code pode esperar até cerca de {ClaudeHooks.HookTimeoutSeconds} segundo por evento.";
            _hooksBullet3.Text = $"• Ao clicar em Remover hooks, cria cópia em {hooks.SettingsPath}.quotadesk-(data e hora) e remove só as entradas do QuotaDesk.";
        }
        else
        {
            _hooksListTitle.Text = hooks.State == ClaudeHooks.State.Partial
                ? "Ao clicar em Completar hooks:"
                : "Ao clicar em Instalar hooks:";
            _hooksBullet1.Text = hooks.State == ClaudeHooks.State.NoSettingsFile
                ? $"• Cria {hooks.SettingsPath} com apenas os hooks do QuotaDesk (ainda não existe arquivo anterior)."
                : $"• Guarda cópia antes de mexer em {hooks.SettingsPath}.quotadesk-(data e hora).";
            _hooksBullet2.Text = $"• Adiciona {ClaudeHooks.Events.Length} hooks HTTP locais em \"hooks\" ({ClaudeHooks.UrlPrefix}<Evento>, timeout {ClaudeHooks.HookTimeoutSeconds}\u00A0s) sem apagar seus outros hooks nem outras chaves.";
            _hooksBullet3.Text = $"• O QuotaDesk só aceita eventos com a chave secreta desta instalação, que fica nesse arquivo (não publique as cópias dele). Com o QuotaDesk fechado, o Claude Code segue e pode mostrar um aviso de erro de hook; se outro programa deste computador ocupar a porta {ClaudeHooks.Port}, ele recebe os eventos, inclusive o texto dos pedidos. Se o programa que recebe os eventos travar, o Claude Code pode esperar até cerca de {ClaudeHooks.HookTimeoutSeconds} segundo por evento.";
        }

        if (hooks.State == ClaudeHooks.State.Partial && hooks.MissingEvents.Count > 0)
        {
            _hooksMissingLine.Text = $"Eventos que ainda faltam ({hooks.MissingEvents.Count}): {string.Join(", ", hooks.MissingEvents)}.";
            _hooksMissingLine.IsVisible = true;
        }
        else
        {
            _hooksMissingLine.IsVisible = false;
        }

        if (!string.IsNullOrWhiteSpace(receiverError))
        {
            _hooksReceiverLine.Text = receiverError;
            _hooksReceiverLine.Foreground = Look.Brush(Look.Amber);
        }
        else if (!string.IsNullOrWhiteSpace(receiverInfo))
        {
            _hooksReceiverLine.Text = $"Receptor local 127.0.0.1:{ClaudeHooks.Port} · {receiverInfo}.";
            _hooksReceiverLine.Foreground = Look.Brush(Look.Dim);
        }
        else
        {
            _hooksReceiverLine.Text = $"Receptor local em 127.0.0.1:{ClaudeHooks.Port} · se o estado não mudar após instalar, reinicie o Claude Code.";
            _hooksReceiverLine.Foreground = Look.Brush(Look.Dim);
        }

        _installHooksButton.Content = hooks.State == ClaudeHooks.State.Partial ? "Completar hooks" : "Instalar hooks";
        _installHooksButton.IsVisible = hooks.State != ClaudeHooks.State.Connected;
        _removeHooksButton.IsVisible = hooks.HasAnyOurs && hooks.State != ClaudeHooks.State.Unreadable;

        // Footer: one-click clean uninstall whenever anything is installed
        var hasAnything = (connect.State == ClaudeConnect.State.Connected || hooks.HasAnyOurs) &&
                          connect.State != ClaudeConnect.State.Unreadable &&
                          hooks.State != ClaudeHooks.State.Unreadable;
        _removeAllButton.IsVisible = hasAnything;
        UpdateActionButtonsEnabled();
    }

    private void ShowFeedback(string message, bool ok)
    {
        _feedbackText.Text = message;
        _feedbackText.Foreground = Look.Brush(ok ? Look.Ink : Look.Amber);
        _feedbackBox.Background = Look.Brush(ok ? Look.Rgb(24, 38, 32) : Look.Rgb(46, 36, 22));
        _feedbackBox.BorderBrush = Look.Brush(ok ? Look.Rgb(42, 108, 76) : Look.Rgb(128, 92, 36));
        _feedbackBox.IsVisible = true;
    }

    private static string FormatResult(string message, string? backup) =>
        backup is { Length: > 0 } ? $"{message}\nCópia do arquivo anterior: {backup}" : message;

    private static string Short(string? text) =>
        text is null ? "" : text.Length <= 80 ? text : text[..77] + "…";

    // ---------------------------------------------------------------- UI helpers

    private static DockPanel CardHeader(string title, Control badge)
    {
        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(badge, Dock.Right);
        header.Children.Add(badge);
        var label = Kit.Text(title, 14.5, Look.Ink, true);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(label);
        return header;
    }

    private static StackPanel ActionRow(params Control[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    private static (Border Box, TextBlock Label) Badge()
    {
        var label = Kit.Text("", 11.5, Look.Dim, true);
        label.TextWrapping = TextWrapping.NoWrap;
        var box = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label
        };
        return (box, label);
    }

    private static void StyleBadge(Border box, TextBlock label, string text, Color bg, Color border, Color fg)
    {
        label.Text = text;
        label.Foreground = Look.Brush(fg);
        box.Background = Look.Brush(bg);
        box.BorderBrush = Look.Brush(border);
    }

    private static Border TintedBox(Control content, Color bg, Color border) => new()
    {
        Background = Look.Brush(bg),
        BorderBrush = Look.Brush(border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 10),
        Child = content
    };

    private static Button RemovalButton(string text, Action click)
    {
        var button = Kit.Button(text, click, primary: false);
        var fill = Look.Rgb(46, 34, 34);
        var over = Look.Rgb(62, 42, 42);
        var pressed = Look.Rgb(38, 28, 28);
        var edge = Look.Rgb(126, 74, 78);
        var fg = Look.Rgb(255, 196, 186);
        button.Resources["ButtonBackground"] = Look.Brush(fill);
        button.Resources["ButtonBackgroundPointerOver"] = Look.Brush(over);
        button.Resources["ButtonBackgroundPressed"] = Look.Brush(pressed);
        button.Resources["ButtonBorderBrush"] = Look.Brush(edge);
        button.Resources["ButtonBorderBrushPointerOver"] = Look.Brush(Look.Rgb(166, 92, 96));
        button.Resources["ButtonBorderBrushPressed"] = Look.Brush(edge);
        button.Resources["ButtonForeground"] = Look.Brush(fg);
        button.Resources["ButtonForegroundPointerOver"] = Look.Brush(Look.White);
        button.Resources["ButtonForegroundPressed"] = Look.Brush(fg);
        return button;
    }
}
