using System.Net;
using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>What was pasted, cleaned, and whose key it is ("claude" or "codex"); or why it does not serve.</summary>
internal readonly record struct SiteKeyText(string? Owner, string? Key, string? Problem, string? Workspace = null)
{
    /// <summary>What is kept: the key and, when it needs one, the Anthropic workspace it spends from.</summary>
    public string? Stored => Workspace is null ? Key : Key + " " + Workspace;
    internal static string? WorkspaceIn(string? text) => Regex.Match(text ?? "", "(?<![A-Za-z0-9_-])wrkspc_[A-Za-z0-9]{4,80}(?![A-Za-z0-9_-])") is { Success: true } m ? m.Value : null;

    public static SiteKeyText Read(string? pasted)
    {
        // Quotes, spaces, NAME= and invisible characters come along with the copy; the key itself has none of them.
        var text = new string((pasted ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());
        var found = Regex.Matches(text, "(?<![A-Za-z0-9_-])sk-[A-Za-z0-9_-]+").Select(m => m.Value).Distinct().ToArray();
        if (found.Length > 1) return No("Cole uma chave por vez.");
        if (found.Length == 0) return No("Não encontrei uma chave. Ela começa com sk-.");
        var key = found[0];
        bool Is(string start) => key.StartsWith(start, StringComparison.Ordinal);
        if (Is("sk-ant-oat") || Is("sk-ant-sid") || Is("sk-ant-ort")) return No("Esse é um código de login da assinatura. Crie uma chave de API no site.");
        if (Is("sk-ant-admin") || Is("sk-admin-")) return No("Essa é uma chave de administrador. Crie uma chave de API comum.");
        if (Is("sk-or-")) return No("Essa chave é do OpenRouter. Aqui servem as do Claude e do ChatGPT.");
        // Any other sk-ant- is taken (sk-ant-api03-, the personal sk-ant-usr-, the next one): Anthropic's own answer decides.
        if (key.Length is < 20 or > 400 || Is("sk-ant-") && key.Length < 24) return No("A chave está incompleta. Copie de novo, inteira.");
        return new(Is("sk-ant-") ? "claude" : "codex", key, null, Is("sk-ant-") ? WorkspaceIn(text) : null);
    }

    private static SiteKeyText No(string why) => new(null, null, why);
}

internal enum KeyVerdict { Good, Refused, Unknown, Workspace }

/// <summary>The company's answer about a key, with its own words when it said something else.</summary>
internal readonly record struct KeyAnswer(KeyVerdict Verdict, string? Detail = null)
{
    public static implicit operator KeyAnswer(KeyVerdict verdict) => new(verdict);
}

/// <summary>
/// Asks for the API key of the site chat: one window for Claude and ChatGPT, which recognises the key and
/// checks it with its own company before it is kept. Masked; the value only leaves as the answer, to be protected by Windows.
/// </summary>
internal sealed class KeyPrompt : DarkForm
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(12) };
    /// <summary>Lists the models: spends nothing. A test puts its own answer here.</summary>
    internal static Func<SiteKeyText, CancellationToken, Task<KeyAnswer>> Verify = VerifyAsync;

    private readonly TextBox _box = new() { UseSystemPasswordChar = true, MaxLength = 1000, BorderStyle = BorderStyle.FixedSingle };
    private readonly TextBox _space = new() { MaxLength = 120, BorderStyle = BorderStyle.FixedSingle, Visible = false, PlaceholderText = "ID do workspace (wrkspc_…)", AccessibleName = "ID do workspace da Anthropic" };
    private readonly Button _cancel = new() { Text = "Cancelar", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(364, 238, 96, 32), FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, BackColor = Theme.Skin(Color.FromArgb(22, 26, 44)) };
    private readonly Label _status = new() { Font = Theme.Font("ui", 9.5f), ForeColor = Theme.Text };
    private readonly Button _ok = new() { Text = "Usar esta chave", FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, BackColor = Theme.Skin(Color.FromArgb(34, 40, 70)) };
    private readonly CancellationTokenSource _closed = new();
    private string? _unverified;

    internal string? Key { get; private set; }
    internal string StatusText => _status.Text;

    internal KeyPrompt(string id) : base("Chave da API")
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, 286);
        var label = new Label
        {
            Text = "Serve a chave do Claude ou a do ChatGPT: o QuotaDesk reconhece qual é. O chat passa a gastar o seu crédito da API, e os limites do plano ficam livres.\n\nA chave fica protegida pelo Windows, só neste computador.",
            ForeColor = Theme.Text, Bounds = new Rectangle(20, 52, 440, 68), Font = Theme.Font("ui", 9.5f)
        };
        LinkLabel Link(string text, string page, int left)
        {
            var link = new LinkLabel { Text = text, Bounds = new Rectangle(left, 126, 214, 24), LinkColor = Theme.Cyan, ActiveLinkColor = Theme.Text, Font = Theme.Font("ui", 9.5f) };
            link.LinkClicked += (_, _) => LinkOpener.OpenUrl(page);
            return link;
        }
        var claude = Link("Criar chave do Claude", "https://console.anthropic.com/settings/keys", id == "codex" ? 246 : 20);
        var open = Link("Criar chave do ChatGPT", "https://platform.openai.com/api-keys", id == "codex" ? 20 : 246);
        _box.Bounds = new Rectangle(20, 156, 440, 26);
        _box.BackColor = Theme.Skin(Color.FromArgb(22, 26, 44));
        _box.ForeColor = Theme.Text;
        _box.AccessibleName = "Chave da API do Claude ou do ChatGPT";
        _status.Bounds = new Rectangle(20, 190, 440, 42);
        _ok.Bounds = new Rectangle(214, 238, 138, 32);
        _space.Bounds = new Rectangle(20, 188, 440, 26);
        _space.BackColor = _box.BackColor;
        _space.ForeColor = Theme.Text;
        Controls.AddRange([label, claude, open, _box, _space, _status, _ok, _cancel]);
        AcceptButton = _ok;
        CancelButton = _cancel;
        _ok.Click += async (_, _) => await AcceptAsync();
        _box.TextChanged += (_, _) =>
        {
            _unverified = null;
            var read = SiteKeyText.Read(_box.Text);
            if (read.Owner is { } who) Say("Chave reconhecida: " + Company(who) + ".", Theme.Cyan); else Say("", Theme.Text);
        };
        FormClosed += (_, _) => _closed.Cancel();
        Shown += (_, _) => _box.Focus();
    }

    internal static string Company(string id) => id == "codex" ? "ChatGPT (OpenAI)" : "Claude (Anthropic)";

    internal void Paste(string text) => _box.Text = text;
    internal void PasteWorkspace(string text) => _space.Text = text;
    internal bool AsksWorkspace => _space.Visible;

    /// <summary>The field only shows up for the keys that need it.</summary>
    private void AskWorkspace()
    {
        if (!_space.Visible)
        {
            var row = _space.Height + (_space.Top - _box.Bottom);
            _space.Visible = true;
            ClientSize = new Size(ClientSize.Width, ClientSize.Height + row);
            foreach (Control c in new Control[] { _status, _ok, _cancel }) c.Top += row;
        }
        _space.Focus();
    }

    private void Say(string text, Color color) { _status.ForeColor = color; _status.Text = text; }

    internal async Task AcceptAsync()
    {
        if (!_ok.Enabled) return;
        var read = SiteKeyText.Read(_box.Text);
        if (read.Key is null) { Say(read.Problem!, Theme.Orange); _box.Focus(); return; }
        if (_space.Visible && read.Owner == "claude")
        {
            if (SiteKeyText.WorkspaceIn(_space.Text) is { } space) read = read with { Workspace = space };
            else if (read.Workspace is null) { Say("Cole o ID do workspace. Ele começa com wrkspc_.", Theme.Orange); _space.Focus(); return; }
        }
        if (_unverified != read.Stored)
        {
            _ok.Enabled = _box.Enabled = _space.Enabled = false;
            Say("Conferindo com " + (read.Owner == "codex" ? "a OpenAI" : "a Anthropic") + "…", Theme.Text);
            var (verdict, detail) = await Verify(read, _closed.Token);
            if (IsDisposed || _closed.IsCancellationRequested) return;
            _ok.Enabled = _box.Enabled = _space.Enabled = true;
            if (verdict == KeyVerdict.Workspace)
            {
                Say(read.Workspace is null ? "A chave é válida, mas não está presa a um workspace. Copie o ID dele em Workspaces, no site, e cole acima." : "A Anthropic não aceitou este workspace para esta chave. Confira o ID.", Theme.Orange);
                AskWorkspace();
                return;
            }
            if (verdict == KeyVerdict.Refused) { Say(Company(read.Owner!) + " recusou esta chave. Confira se copiou inteira e se ela está ativa.", Theme.Orange); _box.Focus(); return; }
            if (verdict == KeyVerdict.Unknown) { _unverified = read.Stored; Say(detail is null ? "Não deu para conferir agora (sem resposta). Para usar assim mesmo, clique de novo." : "Resposta: " + detail + " Para usar assim mesmo, clique de novo.", Theme.Orange); return; }
        }
        Key = read.Stored;
        DialogResult = DialogResult.OK;
        Close();
    }

    private static async Task<KeyAnswer> VerifyAsync(SiteKeyText key, CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, key.Owner == "codex" ? "https://api.openai.com/v1/models" : "https://api.anthropic.com/v1/models");
            if (key.Owner == "codex") request.Headers.Authorization = new("Bearer", key.Key);
            else { request.Headers.Add("x-api-key", key.Key); request.Headers.Add("anthropic-version", "2023-06-01"); if (key.Workspace is { } space) request.Headers.Add("anthropic-workspace-id", space); }
            using var answer = await Http.SendAsync(request, token);
            return Judge(key, answer.StatusCode, answer.IsSuccessStatusCode ? "" : await answer.Content.ReadAsStringAsync(token));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return KeyVerdict.Unknown; }
    }

    internal static KeyAnswer Judge(SiteKeyText key, HttpStatusCode status, string body)
    {
        // A restricted key may be unable to list models and still be able to chat: only a key nobody knows is refused.
        if (status == HttpStatusCode.Unauthorized) return body.Contains("scope", StringComparison.OrdinalIgnoreCase) ? KeyVerdict.Good : KeyVerdict.Refused;
        // A personal key (sk-ant-usr-) made for no workspace in particular has to say which one at each request.
        if (key.Owner == "claude" && (status == HttpStatusCode.BadRequest && body.Contains("anthropic-workspace-id", StringComparison.OrdinalIgnoreCase) || status == HttpStatusCode.NotFound && key.Workspace is not null && body.Contains("workspace", StringComparison.OrdinalIgnoreCase))) return KeyVerdict.Workspace;
        if ((int)status is >= 200 and < 300 || status is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) return KeyVerdict.Good;
        string? said = null;
        try { said = System.Text.Json.Nodes.JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>(); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { }
        said = said is null ? "erro " + (int)status + "." : Regex.Replace(said, "sk-[A-Za-z0-9_-]+", "sk-…");
        return new(KeyVerdict.Unknown, said.Length > 60 ? said[..60] + "…" : said);
    }

    public static string? Ask(IWin32Window owner, string id)
    {
        using var f = new KeyPrompt(id) { TopMost = owner is Form { TopMost: true } };
        return f.ShowDialog(owner) == DialogResult.OK ? f.Key : null;
    }
}
