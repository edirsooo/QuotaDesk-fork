using System.Drawing.Imaging;
using System.Text;

namespace AIUsageMonitor;

/// <summary>Deterministic installation fixtures. Runs in a separate process, never starts the tray or a monitor.</summary>
internal static class PersonalizationChecks
{
    public static int Run(string logFile)
    {
        var log = new StringBuilder();
        void Check(string name, bool pass) => log.AppendLine((pass ? "ok   " : "FAIL ") + name);
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(logFile))!, Guid.NewGuid().ToString("N") + ".json");
            var s = AppSettings.Load(path);
            Check("perfil novo, automático e Rotina", s.IsNew && s.PanelColumns == 0 && s.TodoEnabled && s.PcMonitor && s.PcDisks == null);
            File.WriteAllText(path, """{"CardOrder":["pc","codex"],"PcDisks":"D,C","HiddenCards":["claude","todo"],"PcName":"Estúdio"}""");
            var old = AppSettings.Load(path);
            Check("uma atualização preserva a fileira e os discos", !old.IsNew && old.PanelColumns == -1 && old.PcDisks == "D,C");
            CardCatalog.SetMac(false);
            CardCatalog.Load(old.CardOrder, old.HiddenCards, old.CardTitles);
            Check("atualização respeita o painel existente", CardCatalog.Visible().SequenceEqual(["pc","codex","antigravity","creative"]));
            CardCatalog.Load(null, null);
            CardCatalog.Persist = () => MonitorContext.PersistCards(s);
            Check("trio local", CardCatalog.SelectCards(["codex", "pc", "todo"]) && CardCatalog.Visible().SequenceEqual(["codex","todo","pc"]));
            Check("mover e editar", CardCatalog.Move("pc","todo") && CardCatalog.Rename("codex", "Projetos") && CardCatalog.Rename("todo","Meu dia"));
            Check("entrada inválida não apaga a escolha", !CardCatalog.Rename("todo", "a\nb") && !CardCatalog.SelectCards([]) &&
                !CardCatalog.Rename("outro","X") && !CardCatalog.Rename("todo",new string('X',25)));
            s.PanelColumns = 2;
            s.PcShortcuts = ["Telas", "Limpar"];
            s.PcHiddenDisks = ["F"];
            Check("salva as preferências", s.Save());
            var back = AppSettings.Load(path);
            CardCatalog.Load(back.CardOrder, back.HiddenCards, back.CardTitles);
            Check("nomes, ordem, colunas, disco e atalhos persistem", back.PanelColumns == 2 && back.PcHiddenDisks?.SequenceEqual(["F"]) == true &&
                back.PcShortcuts?.SequenceEqual(["Telas","Limpar"]) == true && CardCatalog.Visible().SequenceEqual(["codex","pc","todo"]) &&
                CardCatalog.Name("todo") == "Meu dia" && CardCatalog.Title("codex","Codex") == "Projetos");
            CardCatalog.Persist = () => false;
            Check("falha de escrita não altera o nome nem o trio", !CardCatalog.Rename("codex", "Novo") && !CardCatalog.SelectCards(["claude"]) &&
                CardCatalog.Name("codex") == "Projetos" && CardCatalog.Visible().SequenceEqual(["codex","pc","todo"]));
            CardCatalog.Persist = null;
            CardCatalog.SetMac(true);
            Check("adicionar Mac não troca a Rotina", CardCatalog.Visible().Contains("mac") && CardCatalog.Visible().Contains("todo"));
            CardCatalog.Rename("mac","Segunda mesa");
            CardCatalog.Move("mac", "codex");
            CardCatalog.SetHidden("mac",true);
            CardCatalog.SetMac(false);
            CardCatalog.Load(CardCatalog.OrderSetting, CardCatalog.HiddenSetting, CardCatalog.TitleSetting);
            CardCatalog.Shift("pc", 1);
            CardCatalog.SetMac(true);
            Check("a posição do Mac sobrevive a edições com o perfil desligado", CardCatalog.Order[0] == "mac");
            Check("Mac oculto reaparece na lista com o apelido, sem voltar ao painel", CardCatalog.IsHidden("mac") && CardCatalog.Name("mac") == "Segunda mesa");
            CardCatalog.SetMac(false);
            CardCatalog.Reset();
            Check("restaurar não altera os dados do PC", CardCatalog.Visible().Count == 6 && CardCatalog.TitleSetting == null && back.PcShortcuts?.Count == 2);
            using var welcome = new WelcomeForm(new WelcomeHost { Modern = true });
            welcome.ShowStep(2);
            welcome.Show();
            Application.DoEvents();
            var pick = Descendants(welcome).OfType<Button>().Single(x => x.Text == "Codex, Rotina e PC");
            pick.PerformClick();
            Application.DoEvents();
            Check("escolha real nas boas-vindas", CardCatalog.Visible().SequenceEqual(["codex","todo","pc"]) &&
                Descendants(welcome).OfType<CheckBox>().Count(x => x.Checked) == 3 && Descendants(welcome).OfType<Button>().Any(x => x.Text == "Concluir"));
            welcome.Close();
        }
        catch (Exception error) { log.AppendLine("FAIL " + error); }
        File.WriteAllText(logFile, log.ToString());
        return log.ToString().Contains("FAIL") ? 1 : 0;
    }

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));

    public static void Preview(string folder)
    {
        Directory.CreateDirectory(folder);
        var s = new AppSettings
        {
            IsNew = true, PcName = "Meu PC", PanelColumns = 0, PanelStyle = "modern", CleanupFolder = @"C:\Revisão",
            PcShortcuts = ["Limpar","Processos","Desktop","Telas"]
        };
        Theme.Configure(s);
        Theme.Modern = true;
        CardCatalog.SetMac(false);
        CardCatalog.SetAvailable(true, true);
        CardCatalog.Load(null, null);
        PcPaint.ConfigureShortcuts(s.PcShortcuts, false);
        void Save(Bitmap image, string file) => image.Save(Path.Combine(folder, "demonstracao-" + file + ".png"), ImageFormat.Png);
        void FormShot(Form form, string name, Action? prepare = null)
        {
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-7000, -7000);
            form.Show();
            Application.DoEvents();
            prepare?.Invoke();
            form.PerformLayout();
            form.Refresh();
            Application.DoEvents();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            Save(image, name);
            form.Close();
        }
        void Cards(string name, bool modern, bool twoDisks)
        {
            Theme.Modern = modern;
            var now = DateTimeOffset.Now;
            var disks = new List<DiskReading> { new("C", 480, 184, null, null, 5) };
            if (twoDisks) disks.Add(new("D", 1900, 770, null, null, 15));
            var pc = new PcSnapshot(now, 36, null, 54, true, "GPU", 24, 54, 2350, 8000, null, 0, 13, 32,
                disks, false, null, [], [], [], null, [], PcVerdict.Free);
            var samples = Enumerable.Range(0, 40).Select(i => new PcSample(now.AddSeconds(i * 15 - 600), 34 + 14 * Math.Sin(i / 6f), 24, 41, 54, 54, 0)).ToArray();
            using var window = new MonitorForm { PanelColumns = 0, Modern = modern, PcName = "Meu PC" };
            window.ShowData(CardsChecks.Sample());
            window.ShowTodo(true,new TodoView([new("a", "Revisar o roteiro", true, "10:00",false), new("b","Gravar o vídeo",false,"14:00",false),
                new("c","Enviar a proposta",false,"16:30",false)], 1,3,"14:00","Gravar o vídeo",1,0));
            window.ShowPc(true,pc,samples,new PcLimits(85,97,90,50));
            using var image = window.Snapshot(28, new Size(1620, CardCatalog.Visible().Count == 3 ? 680 : modern ? 1210 : 1710));
            Save(image,name);
        }
        Cards("escritorio",false,true);
        Cards("moderno",true,true);
        using (var look = new WelcomeForm(new WelcomeHost { Modern = true })) { look.ShowStep(2); FormShot(look,"inicio"); }
        CardCatalog.SelectCards(["codex", "todo", "pc"]);
        using (var look = new WelcomeForm(new WelcomeHost { Modern = true })) { look.ShowStep(2); FormShot(look,"trio"); }
        Cards("um-disco",true,false);
        CardCatalog.Move("pc","todo");
        Cards("dois-discos",true,true);
        var host = new SettingsHost
        {
            Settings = s, DemoHardware = true, GetTopMost = () => false, SetTopMost = _ => { }, SetCloseOnClickOutside = _ => { },
            SetWeather = _ => { }, ChooseCity = () => Task.CompletedTask, Refresh = () => { }, OpenCredits = () => { },
            TestNotification = () => { }, AppearanceChanged = () => { }, HidePanel = () => { }, Exit = () => { }
        };
        using (var remote = RemotePc.Preview()) FormShot(remote, "remoto");
        host.Central.AdoptT3();
        host.Central.StartupWebTabs = [CentralForm.OpenBotId];
        host.Central.EditSite(null, "Documentação", "https://example.com/docs");
        foreach (var (page,name) in new[] { ("Central","guias"), ("Aparência", "temas"), ("Aparência", "cartoes"), ("PC","discos"), ("PC","atalhos") })
        {
            using var form = new SettingsForm(host);
            form.ShowTab(page);
            FormShot(form, name, () =>
            {
                if (name == "cartoes") form.ScrollToEnd();
                if (name == "atalhos") form.ScrollToActionList();
            });
        }
    }
}
