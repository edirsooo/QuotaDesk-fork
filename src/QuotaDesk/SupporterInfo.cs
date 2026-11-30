using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// Supporter / Pro metadata and dialog. Compiled in every edition:
/// - Community (open source MIT): clicking Central explains the Supporter plan (R$ 9,99/mês) and links to Hotmart + Releases.
/// - Pro (official installer): same dialog also includes the email + Hotmart code activation fields to unlock Central/Mesa/Arsenal.
/// </summary>
internal static class SupporterLinks
{
    public const string DefaultCheckoutUrl = "https://pay.hotmart.com/";
    public const string DefaultReleasesUrl = "https://github.com/QuotaDesk/QuotaDesk/releases";

    private static string Meta(string key, string fallback) =>
        typeof(SupporterLinks).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v : fallback;

    public static string CheckoutUrl => Meta("CheckoutUrl", DefaultCheckoutUrl);
    public static string ReleasesUrl => Meta("ReleasesUrl", DefaultReleasesUrl);

    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

/// <summary>
/// Shown when the user clicks Central without an active Supporter subscription (Pro) or in the open-source Community build.
/// </summary>
internal sealed class SupporterDialog : DarkForm
{
    private readonly bool _withActivation;
    private readonly Label _badge = new() { Text = "QUOTADESK APOIADOR · R$ 9,99/MÊS" };
    private readonly Label _title = new() { Text = "Desbloqueie a Central, a Mesa e o Arsenal" };
    private readonly Label _intro = new();
    private readonly Label _list = new();
    private readonly Button _support = new() { Text = "Apoiar na Hotmart (R$ 9,99/mês)" };
    private readonly Button _secondary = new();
    private readonly Label _emailLabel = new() { Text = "E-MAIL DA ASSINATURA" };
    private readonly Label _codeLabel = new() { Text = "CÓDIGO DA TRANSAÇÃO (HP…) OU ASSINATURA" };
    private readonly TextBox _email = new(), _code = new();
    private readonly Label _status = new();
    private readonly Button _activate = new() { Text = "Ativar" };
    private readonly Button _close = new() { Text = "Continuar no grátis" };
    private readonly Func<string, string, Task<(string? Token, string? Error)>>? _onActivate;

    public string Email => _email.Text.Trim();
    public string Transaction => _code.Text.Trim().ToUpperInvariant();
    public string Token { get; private set; } = "";

    public SupporterDialog(bool withActivation = false, string initialEmail = "", string? statusNote = null,
        Func<string, string, Task<(string? Token, string? Error)>>? onActivate = null) : base("QuotaDesk Apoiador")
    {
        _withActivation = withActivation;
        _onActivate = onActivate;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        // The information window is not modal; the activation one stays as it was (licence entry, modal).
        if (!withActivation) AllowMinimize();

        _intro.Text = withActivation
            ? "O Monitor de cotas, PC, Rotina e personagens voxel é gratuito para sempre. Para apoiar o projeto e liberar a Central neste computador, ative sua assinatura mensal da Hotmart:"
            : "Você está usando a edição Community (código disponível). O Monitor de cotas, PC, Rotina e os elencos voxel são 100% gratuitos. Apoiadores (R$ 9,99/mês) desbloqueiam na edição oficial:";

        _list.UseMnemonic = false;
        _list.Text =
            "• Central unificada: Claude Code, Codex e sites numa única janela\n" +
            "• Mesa de Equipe: Claude e Codex colaborando no mesmo projeto\n" +
            "• Arsenal de Prompts & Skills: biblioteca atualizada na interface\n" +
            "• Apoio direto para manter o projeto aberto e sempre evoluindo";

        _email.Text = initialEmail;
        _status.Text = statusNote ?? "";

        foreach (var label in new[] { _badge, _title, _intro, _list, _emailLabel, _codeLabel, _status })
            label.BackColor = Color.Transparent;

        _badge.ForeColor = Theme.Orange;
        _intro.ForeColor = Theme.TextDim;
        _list.ForeColor = Theme.Text;
        _emailLabel.ForeColor = _codeLabel.ForeColor = Theme.TextFaint;
        _status.ForeColor = Theme.Amber;

        foreach (var box in new[] { _email, _code })
        {
            box.BackColor = Theme.Panel;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.TextChanged += (_, _) => _activate.Enabled = Email.Contains('@') && Transaction.Length >= 5;
        }

        foreach (var button in new[] { _support, _secondary, _activate, _close })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Edge;
            button.BackColor = Theme.Panel;
            button.ForeColor = Theme.Text;
            button.Cursor = Cursors.Hand;
        }

        _support.BackColor = Theme.Orange;
        _support.ForeColor = Color.FromArgb(20, 12, 6);
        _support.FlatAppearance.BorderColor = Theme.Orange;
        _support.Click += (_, _) => SupporterLinks.OpenUrl(SupporterLinks.CheckoutUrl);

        _secondary.Text = "Baixar edição oficial (Releases)";
        _secondary.Click += (_, _) => SupporterLinks.OpenUrl(SupporterLinks.ReleasesUrl);

        _activate.BackColor = Color.FromArgb(0, 190, 210);
        _activate.ForeColor = Color.FromArgb(8, 18, 24);
        _activate.FlatAppearance.BorderColor = _activate.BackColor;
        _activate.Enabled = false;
        _activate.Click += async (_, _) => await ActivateAsync();

        _close.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        CancelButton = _close;
        AcceptButton = withActivation ? _activate : _support;

        Controls.AddRange([_badge, _title, _intro, _list, _support, _close]);
        if (withActivation) Controls.AddRange([_emailLabel, _email, _codeLabel, _code, _status, _activate]);
        else Controls.Add(_secondary);

        Arrange(DeviceDpi / 96f);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Arrange(e.DeviceDpiNew / 96f);
    }

    private void Arrange(float s)
    {
        int Px(float v) => (int)Math.Round(v * s);
        const int margin = 28, width = 560, inner = width - 2 * margin;
        var family = Theme.Mono ?? FontFamily.GenericSansSerif;
        Font = new Font(family, 9.5f);
        _badge.Font = new Font(family, 8.5f, FontStyle.Bold);
        _title.Font = new Font(family, 14f, FontStyle.Bold);
        _intro.Font = new Font(family, 9.5f);
        _list.Font = new Font(family, 9.5f);
        _emailLabel.Font = _codeLabel.Font = new Font(family, 8f, FontStyle.Bold);
        _email.Font = _code.Font = new Font(family, 10.5f);
        _support.Font = _secondary.Font = _activate.Font = _close.Font = new Font(family, 9.5f, FontStyle.Bold);

        Bar.Height = Px(TitleBar.LogicalHeight);
        var y = TitleBar.LogicalHeight + 20;
        void Place(Control c, int height, int gap) { c.SetBounds(Px(margin), Px(y), Px(inner), Px(height)); y += height + gap; }

        Place(_badge, 20, 4);
        Place(_title, 30, 8);
        Place(_intro, 54, 10);
        Place(_list, 118, 16);

        if (_withActivation)
        {
            Place(_support, 38, 18);
            Place(_emailLabel, 18, 4);
            Place(_email, 32, 12);
            Place(_codeLabel, 18, 4);
            Place(_code, 32, 10);
            Place(_status, 34, 12);
            _close.SetBounds(Px(margin), Px(y), Px(185), Px(38));
            _activate.SetBounds(Px(width - margin - 140), Px(y), Px(140), Px(38));
        }
        else
        {
            Place(_support, 40, 10);
            Place(_secondary, 38, 16);
            _close.SetBounds(Px(width - margin - 190), Px(y), Px(190), Px(38));
        }
        ClientSize = new Size(Px(width), Px(y + 38 + 24));
    }

    private async Task ActivateAsync()
    {
        if (_onActivate is null) return;
        _activate.Enabled = _close.Enabled = _support.Enabled = false;
        _status.ForeColor = Theme.TextDim;
        _status.Text = "Conferindo sua assinatura…";
        var (token, error) = await _onActivate(Email, Transaction);
        if (IsDisposed) return;
        if (token is { Length: > 0 })
        {
            Token = token;
            DialogResult = DialogResult.OK;
            Close();
            return;
        }
        _status.ForeColor = Theme.Amber;
        _status.Text = error ?? "Não foi possível validar a assinatura agora.";
        _activate.Enabled = _close.Enabled = _support.Enabled = true;
    }
}
