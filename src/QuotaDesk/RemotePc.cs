using System.Diagnostics;

namespace AIUsageMonitor;

/// <summary>Opens a remote PC in RustDesk. Only the ID is saved.</summary>
internal static class RemotePc
{
    public const string Label = "Remoto";

    public static bool Enabled
    {
        get
        {
            try { return MacActions.FindRustDesk() is not null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
        }
    }

    /// <summary>RustDesk IDs are digits (sometimes with spaces) or a name with "@"; anything else is not accepted.</summary>
    internal static string? Clean(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length is 0 or > 64) return null;
        var digits = t.Replace(" ", "");
        if (digits.All(char.IsDigit)) return digits.Length is >= 6 and <= 12 ? digits : null;
        return t.Contains('@') && char.IsLetterOrDigit(t[0]) && t.All(c => char.IsLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or ':') ? t : null;
    }

    public static string Tip => "Ver e controlar a tela do PC remoto no RustDesk (o RustDesk pede a senha e o QuotaDesk guarda apenas o ID). Ctrl + clique troca o ID.";

    /// <summary>Opens the remote screen. Returns a message when it could not (null = it opened).</summary>
    public static string? Open(IWin32Window? owner, bool changeId)
    {
        var settings = AppSettings.Load();
        var id = Clean(settings.RemotePcId);
        if (id is null || changeId)
        {
            var asked = Ask(owner, settings.RemotePcId);
            if (asked is null) return null;
            if (Clean(asked) is not { } clean) return "Esse ID não parece um ID do RustDesk.";
            id = clean;
            settings.RemotePcId = id;
            settings.Save();
        }
        if (MacActions.FindRustDesk() is not { } rustdesk) return "O RustDesk não foi encontrado neste computador.";
        try
        {
            Process.Start(new ProcessStartInfo(rustdesk, "--connect " + id) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal })?.Dispose();
            return null;
        }
        catch (System.ComponentModel.Win32Exception ex) { return "Não foi possível abrir o RustDesk: " + ex.Message; }
    }

    private static string? Ask(IWin32Window? owner, string? current)
    {
        using var form = new Form
        {
            Text = "QuotaDesk · PC remoto", StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, Font = new Font("Segoe UI", 9.5f),
            AutoScaleMode = AutoScaleMode.Font, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 14, 16, 14)
        };
        // One column that grows with the text and the letter size (100% and 150%): nothing is cut off.
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill };
        var label = new Label { AutoSize = true, MaximumSize = new Size(420, 0), Margin = new Padding(0, 0, 0, 10),
            Text = "ID do RustDesk do PC remoto.\nAbra o RustDesk no outro computador. O número fica na janela principal (\"Seu ID\"). A senha é pedida pelo RustDesk." };
        var box = new TextBox { Width = 420, Margin = new Padding(0, 0, 0, 12), Text = current ?? "" };
        var ok = new Button { Text = "Salvar e abrir", AutoSize = true, MinimumSize = new Size(120, 30), DialogResult = DialogResult.OK, Margin = new Padding(0, 0, 8, 0) };
        var cancel = new Button { Text = "Cancelar", AutoSize = true, MinimumSize = new Size(90, 30), DialogResult = DialogResult.Cancel, Margin = new Padding(0) };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Right, Margin = new Padding(0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(label);
        layout.Controls.Add(box);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = ok; form.CancelButton = cancel;
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
