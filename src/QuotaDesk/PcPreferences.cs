namespace AIUsageMonitor;

internal sealed partial class SettingsForm
{
    private void AddPcPreferences(List<Control> rows)
    {
        var s = _host.Settings;
        bool Save(Action change)
        {
            var before = (s.PcName, s.PcDisks, s.PcHiddenDisks, s.PcShortcuts);
            change();
            if (!s.Save())
            {
                (s.PcName, s.PcDisks, s.PcHiddenDisks, s.PcShortcuts) = before;
                BeginInvoke(() => { if (!IsDisposed) MessageBox.Show(this, "Não foi possível salvar. A escolha anterior foi mantida.", "QuotaDesk"); });
                return false;
            }
            _host.PcChanged();
            return true;
        }

        rows.Add(ActionRow("Nome deste PC", PcText.MachineName(s.PcName), "Renomear", () =>
        {
            var name = TextPrompt.Ask(this, "Nome deste PC",
                "Como o computador aparece no painel e no dock. Use até 14 caracteres, por exemplo, PC da sala. Deixe em branco para detectar o nome.", s.PcName ?? "");
            if (name is null) return;
            if (name.Length > 14 || name.Any(char.IsControl))
            {
                MessageBox.Show(this, "Use um nome de até 14 caracteres.", "QuotaDesk");
                return;
            }
            if (Save(() => s.PcName = name.Length == 0 ? null : name)) Rebuild(() => { });
        }));

        var drives = _host.DemoHardware
            ? new List<(string Letter, double Total, double Free)> { ("C",480,184), ("D",1900,770) }
            : PcHardware.LocalVolumes();
        var system = _host.DemoHardware ? "C" : PcHardware.SystemDrive;
        var order = PcHardware.Order(drives.Select(d => d.Letter), s.PcDisks, system);
        var active = PcHardware.Visible(order, s.PcHiddenDisks);
        rows.Add(Section("Discos locais"));
        if (order.Length == 0)
            rows.Add(Info("Sem unidades disponíveis", "O painel voltará a procurar unidades locais automaticamente."));
        else
        {
            string Describe(string id)
            {
                var d = drives.First(drive => drive.Letter == id);
                return $"{id}:{(id == system ? "  ·  Windows" : "")}  ·  {PcText.Gb(d.Free)} GB livres de {PcText.Gb(d.Total)} GB";
            }
            rows.Add(PcOptionList("Discos locais", "O primeiro marcado recebe o aviso de pouco espaço. Clique no cartão para ver todos.",
                order, active, Describe, requireOne: true,
                (all, shown) => Save(() =>
                {
                    var hidden = all.Except(shown).Concat(PcHardware.Letters(s.PcHiddenDisks).Except(all)).ToList();
                    s.PcHiddenDisks = hidden.Count > 0 ? hidden : null;
                    s.PcDisks = string.Join(",", all.Concat(PcHardware.Preferred(s.PcDisks).Except(all)));
                }),
                () => Save(() => { s.PcDisks = null; s.PcHiddenDisks = null; })));
        }

        rows.Add(Section("Atalhos do cartão"));
        var remote = !_host.DemoHardware && RemotePc.Enabled;
        var selected = PcActions.Visible(s.PcShortcuts, remote);
        var available = PcActions.Choices.Where(id => remote || id != RemotePc.Label);
        rows.Add(PcOptionList("Atalhos deste PC",
            remote ? "Marque os atalhos desejados. Remoto abre o RustDesk." : "Marque os atalhos desejados. Remoto aparece quando o RustDesk está instalado.",
            selected.Union(available).ToArray(), selected,
            id => id switch
            {
                "Desktop" => "Desktop  ·  Mostrar a área de trabalho",
                "Telas" => "Telas  ·  Configurar monitores",
                "Sistema" => "Sistema  ·  Sobre este computador",
                "Limpar" => "Limpar  ·  Revisar arquivos temporários",
                "Otimizar" => "Otimizar  ·  Liberar recursos",
                "Processos" => "Processos  ·  Ver consumo por aplicativo",
                RemotePc.Label => "Remoto  ·  Acessar outro computador",
                _ => id
            }, requireOne: false,
            (_, shown) => Save(() =>
            {
                // Do not forget a chosen remote shortcut while RustDesk is temporarily unavailable.
                var chosen = shown.ToList();
                if (!remote && s.PcShortcuts?.IndexOf(RemotePc.Label) is >= 0 and var index)
                    chosen.Insert(Math.Min(index, chosen.Count), RemotePc.Label);
                s.PcShortcuts = chosen;
            }),
            () => Save(() => s.PcShortcuts = null)));
    }

    private Control PcOptionList(string title, string hint, string[] order, IEnumerable<string> active, Func<string, string> label,
        bool requireOne, Func<string[], string[], bool> save, Func<bool> reset)
    {
        var checkedIds = active.ToHashSet();
        var panel = new Panel { BackColor = Back };
        var help = new Label
        {
            Text = hint, Font = RowFont(9), ForeColor = Theme.TextDim, Dock = DockStyle.Top,
            Height = Px(44), TextAlign = ContentAlignment.MiddleLeft
        };
        var list = new ListView
        {
            AccessibleName = title, CheckBoxes = true, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, View = View.Details, HeaderStyle = ColumnHeaderStyle.None,
            Dock = DockStyle.Top, Height = Px(Math.Min(order.Length, 5) * 25 + 8), Font = RowFont(10f),
            BackColor = Row, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, ShowItemToolTips = true
        };
        var col = list.Columns.Add(title);
        list.Resize += (_, _) => col.Width = Math.Max(1, list.ClientSize.Width - 1);
        list.HandleCreated += (_, _) => SetWindowTheme(list.Handle, "DarkMode_Explorer", null);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Px(44), WrapContents = false, BackColor = Back, TabIndex = 1 };
        panel.Height = help.Height + list.Height + Px(8) + actions.Height;
        panel.Controls.AddRange([actions, list, help]);
        Button AddAction(string text)
        {
            var b = new DarkButton
            {
                Text = text, AccessibleName = title + " · " + text, AutoSize = true, MinimumSize = new Size(Px(72), Px(38)),
                Margin = new Padding(0, 0, Px(8), 0), Padding = new Padding(Px(8), 0, Px(8), 0), Font = RowFont(10f)
            };
            actions.Controls.Add(b);
            return b;
        }
        var up = AddAction("Subir");
        var down = AddAction("Descer");
        var automatic = AddAction("Automático");
        var syncing = false;
        int Selected() => list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0];
        void Buttons()
        {
            var index = Selected();
            up.Enabled = index > 0;
            down.Enabled = index >= 0 && index < order.Length - 1;
        }
        void Fill(int selected)
        {
            syncing = true;
            list.BeginUpdate();
            for (var i = 0; i < order.Length; i++)
            {
                var row = i < list.Items.Count ? list.Items[i] : list.Items.Add("");
                row.Text = row.ToolTipText = label(order[i]);
                row.Checked = checkedIds.Contains(order[i]);
                row.Selected = i == selected;
            }
            list.EndUpdate();
            syncing = false;
            if (list.IsHandleCreated) list.EnsureVisible(selected);
            Buttons();
        }
        void Move(int delta)
        {
            var i = Selected();
            var j = i + delta;
            if (i < 0 || j < 0 || j >= order.Length) return;
            var next = order.ToArray();
            (next[i], next[j]) = (next[j], next[i]);
            if (!save(next, next.Where(checkedIds.Contains).ToArray())) return;
            order = next;
            Fill(j);
        }
        up.Click += (_, _) => Move(-1);
        down.Click += (_, _) => Move(1);
        automatic.Click += (_, _) => { if (reset()) Rebuild(() => { }); };
        list.SelectedIndexChanged += (_, _) => { if (!syncing) Buttons(); };
        list.ItemCheck += (_, e) =>
        {
            if (syncing || e.NewValue == e.CurrentValue) return;
            var id = order[e.Index];
            var on = e.NewValue == CheckState.Checked;
            if (on == checkedIds.Contains(id)) return;
            var next = checkedIds.ToHashSet();
            if (on) next.Add(id); else next.Remove(id);
            if (requireOne && next.Count == 0)
            {
                help.Text = "Deixe ao menos uma unidade marcada para monitorar o espaço livre.";
                e.NewValue = e.CurrentValue;
                return;
            }
            if (!save(order, order.Where(next.Contains).ToArray())) { e.NewValue = e.CurrentValue; return; }
            checkedIds = next;
            help.Text = hint;
        };
        Fill(0);
        list.HandleCreated += (_, _) => Buttons();
        return panel;
    }
}
