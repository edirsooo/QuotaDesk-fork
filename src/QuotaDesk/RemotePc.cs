using System.Diagnostics;
using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>Opens a remote PC in RustDesk. Only the display name and ID are saved.</summary>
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

    public static string Tip => "Abrir uma tela pelo RustDesk. Ctrl + clique para adicionar, editar ou organizar os computadores.";

    internal sealed record Target(string Name, string Id)
    {
        public override string ToString() => $"{Name}   ·   {Id}";
    }

    private static bool Valid(IEnumerable<Target> targets)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return targets.All(t => t != null && CentralSettings.Label(t.Name) is { } label && label == t.Name
            && Clean(t.Id) is { } id && id == t.Id && seen.Add(id));
    }

    // A saved empty list means the owner removed every shortcut. The old ID is only used before the first edit.
    internal static List<Target>? Read(string path, string? legacy)
    {
        try
        {
            var targets = JsonSerializer.Deserialize<List<Target>>(File.ReadAllText(path));
            return targets != null && Valid(targets) ? targets : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Clean(legacy) is { } id ? [new Target("PC remoto", id)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static bool Save(string path, List<Target> targets)
    {
        if (!Valid(targets)) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(targets));
            File.Move(temporary, path, true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? Open(IWin32Window? owner, bool changeId)
    {
        if (!Enabled) return "Instale o RustDesk neste computador para abrir uma tela remota.";
        var path = Path.Combine(ClaudeIntegration.DataDirectory, "computadores-remotos.json");
        var targets = Read(path, AppSettings.Load().RemotePcId);
        if (targets is null) return "Não foi possível ler computadores-remotos.json. Confira o arquivo de dados antes de editar os atalhos.";
        Target? target;
        if (!changeId && targets.Count == 1) target = targets[0];
        else
        {
            using var manager = new Manager(path, targets);
            if (manager.ShowDialog(owner) != DialogResult.OK || manager.Current is not { } selected) return null;
            target = selected;
        }
        try
        {
            if (MacActions.FindRustDesk() is not { } rustdesk) return "O RustDesk não foi encontrado neste computador.";
            Process.Start(new ProcessStartInfo(rustdesk, "--connect " + target.Id) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Normal })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or JsonException)
        { return "Não foi possível abrir o RustDesk. Confira a instalação neste computador."; }
    }

    internal static Form Preview() => new Manager("", [
        new Target("Estúdio", "estudio@example.invalid"), new Target("Notebook", "notebook@example.invalid"),
        new Target("Sala de edição", "edicao@example.invalid")]);

    private sealed class Manager : DarkForm
    {
        private readonly ListBox _list = new()
        {
            Bounds = new Rectangle(20, 106, 510, 208), IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Track, ForeColor = Theme.Text, HorizontalScrollbar = true, AccessibleName = "Computadores remotos"
        };
        internal Target? Current => _list.SelectedItem as Target;

        internal Manager(string path, List<Target> targets) : base("Computadores remotos")
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(550, 432);
            Font = Theme.Font("ui", 10f);
            Controls.Add(new Label
            {
                Text = "Com um computador salvo, o atalho Remoto abre a tela direto. Com dois ou mais, você escolhe nesta lista.",
                ForeColor = Theme.TextDim, Bounds = new Rectangle(20, 52, 510, 46)
            });
            Controls.Add(_list);
            DarkButton Action(string label, int x, int y, int width)
            {
                var button = new DarkButton { Text = label, Bounds = new Rectangle(x, y, width, 36) };
                Controls.Add(button);
                return button;
            }
            var add = Action("Adicionar", 20, 326, 104);
            var edit = Action("Editar", 132, 326, 90);
            var up = Action("Subir", 230, 326, 88);
            var down = Action("Descer", 326, 326, 92);
            var remove = Action("Remover", 426, 326, 104);
            var close = Action("Fechar", 280, 378, 110);
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            var connect = Action("Conectar", 398, 378, 132);
            connect.Highlighted = true;
            connect.DialogResult = DialogResult.OK;
            AcceptButton = connect;
            _list.DoubleClick += (_, _) => { if (Current != null) connect.PerformClick(); };
            void UpdateActions()
            {
                connect.Enabled = edit.Enabled = remove.Enabled = Current != null;
                up.Enabled = _list.SelectedIndex > 0;
                down.Enabled = Current != null && _list.SelectedIndex < targets.Count - 1;
            }
            void ShowItems(int index)
            {
                _list.BeginUpdate();
                try
                {
                    _list.Items.Clear();
                    _list.Items.AddRange(targets.Cast<object>().ToArray());
                    _list.SelectedIndex = Math.Min(index, targets.Count - 1);
                }
                finally { _list.EndUpdate(); }
                UpdateActions();
            }
            void Change(List<Target> updated, int index)
            {
                if (!Save(path, updated))
                {
                    MessageBox.Show(this, "Não foi possível salvar os atalhos. A lista anterior foi mantida.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                targets = updated;
                ShowItems(index);
            }
            void Edit(Target? old)
            {
                if (CentralAddressDialog.Ask(this, true, old?.Name, old?.Id) is not { } entry) return;
                var index = old == null ? targets.Count : _list.SelectedIndex;
                var updated = targets.ToList();
                var target = new Target(entry.Name, entry.Value);
                if (old == null) updated.Add(target); else updated[index] = target;
                if (!Valid(updated))
                {
                    MessageBox.Show(this, "Já existe um computador com esse ID.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Change(updated, index);
            }
            void MoveBy(int step)
            {
                var from = _list.SelectedIndex;
                var to = from + step;
                if (from < 0 || to < 0 || to >= targets.Count) return;
                var updated = targets.ToList();
                (updated[from], updated[to]) = (updated[to], updated[from]);
                Change(updated, to);
            }
            add.Click += (_, _) => Edit(null);
            edit.Click += (_, _) => Edit(Current);
            up.Click += (_, _) => MoveBy(-1);
            down.Click += (_, _) => MoveBy(1);
            remove.Click += (_, _) =>
            {
                if (Current is { } current && MessageBox.Show(this, $"Remover o atalho para “{current.Name}”?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    Change(targets.Where(t => t != current).ToList(), _list.SelectedIndex);
            };
            _list.SelectedIndexChanged += (_, _) => UpdateActions();
            ShowItems(0);
            Shown += (_, _) => { if (targets.Count == 0) add.Focus(); else _list.Focus(); };
        }
    }
}
