namespace AIUsageMonitor;

/// <summary>The two kinds of shortcut accept a name and a validated address. Neither stores a password.</summary>
internal sealed class CentralAddressDialog : DarkForm
{
    private CentralAddressDialog(string title) : base(title)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(480, 300);
        Font = Theme.Font("ui", 10f);
    }

    internal static (string Name, string Value)? Ask(IWin32Window? owner, bool remote, string? name, string? value)
    {
        using var dialog = new CentralAddressDialog(remote ? "Computador remoto" : "Guia da Central");
        TextBox Field(string label, string? current, string hint, int y)
        {
            var caption = new Label { Text = label, ForeColor = Theme.TextDim, Bounds = new Rectangle(20, y, 440, 22) };
            var field = new TextBox
            {
                Text = current ?? "", AccessibleName = label, PlaceholderText = hint, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.Track, ForeColor = Theme.Text, Bounds = new Rectangle(20, y + 23, 440, 26)
            };
            dialog.Controls.AddRange([caption, field]);
            return field;
        }
        var title = Field("Nome", name, remote ? "Computador do escritório" : "Meu projeto", 54);
        var address = Field(remote ? "ID do RustDesk" : "Endereço do site", value, remote ? "Seu ID no outro computador" : "https://", 116);
        var status = new Label
        {
            Bounds = new Rectangle(20, 178, 440, 52), ForeColor = Theme.TextDim,
            Text = remote ? "Copie apenas o ID da janela do RustDesk. Se precisar de senha, o próprio RustDesk vai pedir."
                          : "A guia abre neste endereço ao iniciar a Central. Use um link sem senha nem código de acesso."
        };
        var ok = new DarkButton { Text = "Salvar", Highlighted = true, Bounds = new Rectangle(350, 244, 110, 36) };
        var cancel = new DarkButton { Text = "Cancelar", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(232, 244, 110, 36) };
        dialog.Controls.AddRange([status, ok, cancel]);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        dialog.Shown += (_, _) => title.Focus();
        (string Name, string Value)? result = null;
        ok.Click += (_, _) =>
        {
            var label = CentralSettings.Label(title.Text);
            var clean = remote ? RemotePc.Clean(address.Text) : CentralSettings.SiteAddress(address.Text);
            if (label is null || clean is null)
            {
                status.ForeColor = Theme.Orange;
                status.Text = label is null ? "Use um nome de até 64 caracteres." :
                    remote ? "Confira o ID do RustDesk do outro computador." :
                    "Use um endereço HTTP ou HTTPS sem dados de login. Para serviços criativos, use o menu Criativos.";
                (label is null ? title : address).Focus();
                return;
            }
            result = (label, clean);
            dialog.DialogResult = DialogResult.OK;
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? result : null;
    }
}
