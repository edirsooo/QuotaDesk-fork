using Avalonia.Controls;
using Avalonia.Media;

namespace QuotaDesk.Desktop;

/// <summary>
/// "Conectar o Claude Code": says what the connection is, what exactly will be written and where, and does it only
/// when the user clicks the button (<see cref="ClaudeConnect"/>). Opening or closing this window changes nothing.
/// </summary>
internal sealed class ConnectWindow : KitWindow
{
    private readonly TextBlock _state = Kit.Text("", 13.5, Look.Ink, true);
    private readonly TextBlock _result = Kit.Text("", 13, Look.Dim);
    private readonly Button _connect, _disconnect;
    private readonly TextBlock _instructions = Kit.Hint("");
    private bool _closed;
    private readonly Func<ClaudeConnect.Status> _check;

    /// <summary>Raised after the settings were changed, so the card stops (or starts) offering the connection.</summary>
    public event Action? Changed;

    public ConnectWindow() : this(ClaudeConnect.Check, ClaudeConnect.Connect, ClaudeConnect.Disconnect) { }

    /// <summary>With other actions: the self-test clicks the buttons without touching any file.</summary>
    internal ConnectWindow(Func<ClaudeConnect.Status> check, Func<ClaudeConnect.Result> connect, Func<ClaudeConnect.Result> disconnect)
        : base("Conectar o Claude Code", null, 600)
    {
        _check = check;
        _result.IsVisible = false;   // takes no room until there is something to say
        _connect = Kit.Button("Conectar", () => RunAsync(connect), primary: true);
        _disconnect = Kit.Button("Desconectar", () => RunAsync(disconnect));

        Body.Children.Add(Kit.Line(
            "O Claude Code só informa os limites (5 horas e semanal) para a própria \"linha de status\". " +
            "Para o cartão do QuotaDesk mostrar esses números, o Claude Code passa a chamar um pequeno script do QuotaDesk a cada " +
            "resposta; o script guarda os limites num arquivo deste computador e o cartão lê esse arquivo."));
        Body.Children.Add(Kit.Text("Ao clicar em Conectar:", 13.5, Look.Ink, true));
        Body.Children.Add(_instructions);
        Body.Children.Add(Kit.Hint(
            "Nada é enviado para fora do computador. O script usa sh e awk (ou python3, se houver), que já vêm no macOS e no Linux. " +
            "Para desfazer, use Desconectar ou restaure a cópia."));
        Body.Children.Add(Kit.Rule());
        Body.Children.Add(_state);
        Body.Children.Add(_result);
        Footer.Children.Add(_disconnect);
        Footer.Children.Add(_connect);
        Footer.Children.Add(Kit.Button("Fechar", Close));
        _state.Text = "Lendo…";
        _busy = true;
        _connect.IsEnabled = _disconnect.IsEnabled = false;
        _disconnect.IsVisible = false;
        Opened += async (_, _) =>
        {
            ClaudeConnect.Status status;
            try { status = await Task.Run(_check); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                status = new(ClaudeConnect.State.Unreadable, "", "", Problem: ex.Message);
            }
            if (_closed) return;
            _busy = false;
            Describe(status);
        };
        Closed += (_, _) => _closed = true;
    }

    internal string? StateForTests => _state.Text;
    internal Button ConnectButton => _connect;
    internal Button DisconnectButton => _disconnect;

    private void Describe(ClaudeConnect.Status status)
    {
        if (!string.IsNullOrEmpty(status.ScriptPath))
            _instructions.Text =
                $"1. O script é gravado em\n    {status.ScriptPath}\n" +
                $"2. Uma cópia do arquivo de ajustes do Claude Code é guardada ao lado dele\n    {status.SettingsPath}.quotadesk-(data e hora)\n" +
                "3. Nesse arquivo, só a entrada \"statusLine\" é criada ou trocada. Todo o resto fica como está.";
        (_state.Text, _state.Foreground) = status.State switch
        {
            ClaudeConnect.State.Connected => ("Situação: conectado. O cartão do Claude Code já recebe os limites.", Look.Brush(Look.Green)),
            ClaudeConnect.State.OtherStatusLine => ("Situação: o Claude Code já usa outra linha de status. Conectar troca essa linha pela do QuotaDesk " +
                $"(a atual fica na cópia): {Short(status.OtherCommand)}", Look.Brush(Look.Amber)),
            ClaudeConnect.State.NoClaudeFolder => ("Situação: o Claude Code ainda não foi usado neste computador (a pasta .claude não existe). " +
                "Instale-o, abra-o uma vez e volte aqui.", Look.Brush(Look.Amber)),
            ClaudeConnect.State.Unreadable => ($"Situação: o arquivo de ajustes do Claude Code não pode ser alterado com segurança: {status.Problem}. " +
                "Nada será alterado enquanto ele estiver assim.", Look.Brush(Look.Amber)),
            _ => ("Situação: não conectado.", Look.Brush(Look.Ink))
        };
        _connect.Content = status.State == ClaudeConnect.State.OtherStatusLine ? "Trocar e conectar" : "Conectar";
        _connect.IsVisible = status.State != ClaudeConnect.State.Connected;
        _connect.IsEnabled = status.State is ClaudeConnect.State.NotConnected or ClaudeConnect.State.OtherStatusLine;
        _disconnect.IsVisible = status.State == ClaudeConnect.State.Connected;
        _disconnect.IsEnabled = _disconnect.IsVisible;
    }

    private static string Short(string? command) =>
        command is null ? "" : command.Length <= 90 ? command : command[..87] + "…";

    private bool _busy;

    private async void RunAsync(Func<ClaudeConnect.Result> action)
    {
        if (_busy) return;
        _busy = true;
        _connect.IsEnabled = false;
        _disconnect.IsEnabled = false;
        try
        {
            var (result, status) = await Task.Run(() => (action(), _check()));
            _busy = false;
            Apply(result, status);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _busy = false;
            Apply(new ClaudeConnect.Result(false, "Não foi possível concluir (" + ex.Message + ")."), new(ClaudeConnect.State.Unreadable, "", "", Problem: ex.Message));
        }
    }

    private void Apply(ClaudeConnect.Result result, ClaudeConnect.Status status)
    {
        _result.IsVisible = true;
        _result.Text = result.Message + (result.Backup is { } copy ? $"\nCópia do arquivo anterior: {copy}" : "");
        _result.Foreground = Look.Brush(result.Ok ? Look.Ink : Look.Amber);
        Describe(status);
        if (result.Ok) Changed?.Invoke();
    }
}
