using System.Runtime.InteropServices;
using System.Text;
using AIUsageMonitor;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace QuotaDesk.Desktop.Modulos.Diagnostico;

internal sealed class DiagnosticoModule : Module
{
    private ModuleHost? _host;
    public override string Id => "diagnostico";
    public override string Name => "Diagnóstico";
    public override int Order => 95;

    public override void Start(ModuleHost host) => _host = host;
    public override void Stop() => _host = null;

    public override IEnumerable<ModuleMenuItem> MenuItems() =>
        [new ModuleMenuItem("Diagnóstico…", Open)];

    private void Open()
    {
        if (_host is not { } host) return;
        host.ShowWindow(Id, () =>
        {
            var sample = host.Sample || HostSystem.ReadOnly;
            var model = host.Current;
            var modules = StartedLine(Modules.Active.Select(m => m.Id), Modules.StartedIds);
            return new DiagnosticWindow(() => Task.Run(() => Report(model, modules, sample
                ? "Registro indisponível no modo de exemplo."
                : DiagnosticoFilter.ReadTail(Path.Combine(HostSystem.DataDirectory, "error.log")))), !sample);
        });
    }

    /// <summary>The line of the modules in the running app: the ones whose start ended well and, apart, the ones that did not.</summary>
    internal static string StartedLine(IEnumerable<string> present, IReadOnlyList<string> started)
    {
        var failed = present.Where(id => !started.Contains(id)).ToArray();
        return $"Módulos iniciados: {(started.Count == 0 ? "nenhum" : Labels(started))}"
            + (failed.Length == 0 ? "" : $"\nMódulos que não iniciaram: {Labels(failed)}");
    }

    private static string PreviewLine() => "Módulos iniciados: " + Labels(Modules.Active.Select(m => m.Id));

    private static string Labels(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => id switch
    {
        "configuracoes" => "Configurações",
        "claude-estado" => "Estado do Claude Code",
        "avisos" => "Avisos",
        "historico" => "Histórico",
        "computador" => "Computador",
        "animacoes" => "Animações",
        "diagnostico" => "Diagnóstico",
        _ => "Outro módulo"
    }));

    private static string Reading(string id, PanelModel model)
    {
        var quota = model.Agents.FirstOrDefault(a => a.Id == id)?.Quota;
        if (quota is null) return "sem leitura";
        if (quota.Error is not null)
            return quota.Windows.Count > 0 ? "falha na atualização, última leitura disponível" : "leitura indisponível";
        if (quota.Windows.Count == 0) return "sem leitura";
        return quota.Stale ? "leitura anterior, aguardando atualização" : "leitura disponível";
    }

    private static string Report(PanelModel model, string modules, string log)
    {
        var os = OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux"
            : OperatingSystem.IsWindows() ? "Windows" : "Outro";
        var version = typeof(DiagnosticoModule).Assembly.GetName().Version;
        return $"""
            QuotaDesk {version?.ToString(3) ?? "versão desconhecida"}
            Sistema: {os} {Environment.OSVersion.Version}
            Arquitetura: {RuntimeInformation.OSArchitecture} (app: {RuntimeInformation.ProcessArchitecture})
            {modules}

            Leitura de cotas
            Codex: {Reading("codex", model)}
            Claude Code: {Reading("claude", model)}
            Antigravity: {Reading("antigravity", model)}

            Últimos registros de error.log (filtrados)
            {log}
            """;
    }

    public override Window PreviewWindow(ModulePreview context) =>
        new DiagnosticWindow(() => Task.FromResult(PreviewReport(context.Model)), canExport: true,
            initial: PreviewReport(context.Model));

    private static string PreviewReport(PanelModel model) => Report(model, PreviewLine(),
        DiagnosticoFilter.Line("[2026-12-01 10:00:00 · core] Painel: System.TimeoutException: exemplo"));

    public override void SelfTest(ModuleChecks checks)
    {
        const string sample = "[2026-12-01 10:00:00 · core] Painel: System.IO.IOException: ";
        const string expected = "[2026-12-01 10:00:00] Painel · falha de leitura ou gravação";
        string[] hostile =
        [
            "Bearer tok_SUPERSECRETO Cookie: sess=segredo api_key=sk-ficticia",
            "pessoa-exemplo@example.test /Users/usuario-teste/segredo Z:\\Pasta\\usuario-teste",
            "maquina-interna.local 127.0.0.1:32871 203.0.113.8 2001:db8::8",
            "at System.SenhaDoUsuario() in /home/fulano/chat.txt:line 4",
            "conversa secreta: exemplo de conteúdo privado"
        ];
        checks.Check("log reconhecido reconstrói somente data, categoria e motivo fixo",
            hostile.All(payload => DiagnosticoFilter.Line(sample + payload) == expected));
        checks.Check("linhas sem cabeçalho e timestamps com lixo são omitidos",
            hostile.Append("[2026-12-01 10:00:00@host] Painel: senha").Append("[2026-12-01 10:00:00 · core ] Painel: senha")
                .All(line => DiagnosticoFilter.Line(line) == "[detalhe omitido]"));
        CheckCategories(checks, hostile);
        CheckBuild(checks);

        var path = Path.Combine(checks.Work, "diagnostico-error.log");
        File.WriteAllText(path, new string('x', DiagnosticoFilter.MaxBytes) + "\n"
            + string.Join("\n", Enumerable.Repeat(sample + hostile[0], 25)));
        checks.Check("cauda ignora linha parcial e exporta somente os últimos 20 registros filtrados",
            DiagnosticoFilter.ReadTail(path) == string.Join("\n", Enumerable.Repeat(expected, 20)));
        File.WriteAllText(path, new string('x', DiagnosticoFilter.MaxBytes + 1));
        checks.Check("linha gigante sem quebra é descartada no limite de bytes",
            DiagnosticoFilter.ReadTail(path) == "O registro tem conteúdo, mas nenhuma linha recente pôde ser reconhecida.");
        File.WriteAllText(path, "");
        checks.Check("registro vazio diz que não há linhas", DiagnosticoFilter.ReadTail(path) == "Sem linhas recentes.");

        // As ErrorLog.Write leaves it: header, then one line per stack frame and a blank line.
        static string Record(int second, int frames) => $"[2026-12-01 10:00:{second:00} · core] Painel: System.IO.IOException: segredo\r\n"
            + string.Concat(Enumerable.Repeat("   at App.Metodo() in /Users/usuario-teste/x.cs:line 1\r\n", frames)) + "\r\n";
        File.WriteAllText(path, Record(0, 24));
        checks.Check("uma exceção com 24 níveis de pilha continua com data, categoria e motivo", DiagnosticoFilter.ReadTail(path) == expected);
        File.WriteAllText(path, string.Concat(Enumerable.Range(0, 25).Select(i => Record(i, 24))));
        checks.Check("25 exceções com pilha: ficam as 20 mais novas, sem linha de pilha", DiagnosticoFilter.ReadTail(path) ==
            string.Join("\n", Enumerable.Range(5, 20).Select(i => $"[2026-12-01 10:00:{i:00}] Painel · falha de leitura ou gravação")));

        if (checks.Sample is not { } model) return;
        var agent = model.Agents.First(a => a.Id == "codex");
        var risky = agent with { Name = hostile[1], StateDetail = hostile[3], Quota = agent.Quota with { Error = hostile[0] } };
        var report = Report(model with { Agents = [risky] }, PreviewLine(), expected);
        checks.Check("relatório de falha não inclui texto livre do provedor",
            !hostile.Any(report.Contains) && report.Contains("Codex: falha na atualização"));
        using var picture = checks.Picture(PreviewWindow(new ModulePreview(model, 1, null, checks.Work)));
        checks.Check("janela de diagnóstico renderiza", checks.Colours(picture) > 50);

        checks.Check("módulos: lista só os que iniciaram, separa os que falharam e não repete texto livre",
            StartedLine(["avisos", "historico"], ["avisos", "historico"]) == "Módulos iniciados: Avisos, Histórico"
            && StartedLine(["avisos", "historico", hostile[0]], ["avisos"]) == "Módulos iniciados: Avisos\nMódulos que não iniciaram: Histórico, Outro módulo"
            && StartedLine([], []) == "Módulos iniciados: nenhum");
        foreach (var usable in new double[] { 1000, 700, 480 })
        {
            var before = KitWindow.UsableHeightOverride;
            KitWindow.UsableHeightOverride = usable;
            var window = new DiagnosticWindow(() => Task.FromResult(""), true, PreviewReport(model));
            try
            {
                window.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var under = window.BodyScroll.Bounds.Height - window.Body.Bounds.Bottom;
                checks.Check($"a caixa de texto ocupa a altura disponível ({usable} px úteis)",
                    Math.Abs(under - 20) <= 1.5 && window.BodyScroll.Extent.Height <= window.BodyScroll.Viewport.Height + 0.5,
                    $"vão={under} caixa={window.ReportBox.Bounds.Height} corpo={window.BodyScroll.Extent.Height}/{window.BodyScroll.Viewport.Height}");
            }
            finally
            {
                window.Close();
                KitWindow.UsableHeightOverride = before;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
        }
    }

    /// <summary>Every category the app writes today comes out whole; anything else is only the date and "Outro".</summary>
    private static void CheckCategories(ModuleChecks checks, string[] hostile)
    {
        const string head = "[2026-12-01 10:00:00 · core] ", date = "[2026-12-01 10:00:00] ";
        List<string> kinds =
        [
            "Início", "Início automático", "Bandeja", "Encerramento: janelas", "Encerramento: bandeja", "Encerramento: janela de módulo",
            "Instância única: socket", "Instância única: pedido", "Painel: atualização", "Painel: posição", "Painel: posicionador",
            "Animação: quadro", "Animação: estado", "Animação: intervalo", "Animação: primeiro quadro",
            "Aviso", "Aviso nativo", "Aviso próprio", "Aviso próprio: queda para Kit.Notice", "Aviso: fechamento", "Aviso: posição",
            "Claude: conferência dos ajustes", "Claude: restauração dos ajustes", "Claude hooks: restauração dos ajustes",
            "Codex: leitura da cota", "Codex e Work: não iniciou", "Claude Code: encerramento", "Antigravity: leitura",
            "Antigravity: sem acesso ao processo, usando PID e nome (aviso único)", "Histórico: leitura",
            "Módulo: tarefa de tela", "Módulo: comando connect", "Módulo avisos: início", "Módulo computador: leitura",
            "Módulo AvisosModule: não pôde ser criado", "Cartão de módulo: selo", "Cartão pc: desenho", "Cartão pc: detalhes",
            "Ajustes: temporário", "Cartão ComputadorCard", "Menu Histórico…: clique", "Configurações: id do cartão", "Configurações: cor de pc"
        ];
        // What is really in this build, so that a new module or menu entry cannot be forgotten here.
        foreach (var module in Modules.All)
            kinds.AddRange([$"Módulo {module.Id}: início", $"Módulo {module.Id}: encerramento", $"Módulo {module.GetType().Name}: não pôde ser criado"]);
        kinds.AddRange(Modules.MenuItems().Select(item => $"Menu {item.Header}: clique"));
        kinds.AddRange(Modules.Cards().SelectMany(card => new[] { $"Cartão {card.Id}: desenho", $"Cartão {card.GetType().Name}" }));
        var lost = kinds.Where(kind => DiagnosticoFilter.Line($"{head}{kind}: System.IO.IOException: {hostile[0]}")
            != $"{date}{kind} · falha de leitura ou gravação").ToArray();
        checks.Check("toda categoria do app sai com data, categoria e motivo", lost.Length == 0, string.Join(" | ", lost));
        checks.Check("categoria desconhecida vira Outro, só com a data",
            hostile.Concat(["PainelFalso: senha", "Módulo segredo: início: System.IO.IOException: x", "Menu /Users/fulano: clique: x", "Cartão fulano: desenho: x"])
                .All(text => DiagnosticoFilter.Line(head + text) == date + "Outro · [detalhe omitido]"));
        checks.Check("subcategoria e motivo desconhecidos não passam texto livre",
            hostile.All(text => DiagnosticoFilter.Line($"{head}Painel: {text}") == date + "Painel · [detalhe omitido]"
                && DiagnosticoFilter.Line($"{head}Bandeja: System.IO.IOException{text}") == date + "Bandeja · [detalhe omitido]"));
        checks.Check("motivo com código, aviso da bandeja e hora com ponto são reconhecidos",
            DiagnosticoFilter.Line(head + "Instância única: socket: System.Net.Sockets.SocketException (111): segredo") == date + "Instância única: socket · falha de conexão"
            && DiagnosticoFilter.Line($"{head}Bandeja: sem barramento de sessão ({hostile[1]})") == date + "Bandeja · sem barramento de sessão"
            && DiagnosticoFilter.Line("[2026-12-01 10.00.00 · core] Início: System.DllNotFoundException: segredo") == date + "Início · biblioteca do sistema não encontrada");
    }

    /// <summary>The app's own files carry no reference to a .pdb: it would hold the folders of the machine that built them.</summary>
    private static void CheckBuild(ModuleChecks checks)
    {
#if DESKTOP_BUNDLE
        // The uncompressed macOS bundle stores the managed DLLs in the executable. A
        // CodeView record would include its UTF-8 file name even with a mapped root.
        var bundle = File.ReadAllBytes(Environment.ProcessPath ?? throw new IOException("Executável indisponível."));
        foreach (var name in new[] { "QuotaDesk", "QuotaDesk.Core" })
        {
            var marker = System.Text.Encoding.UTF8.GetBytes(name + ".pdb");
            checks.Check($"{name} sem caminho de símbolos no executável", bundle.AsSpan().IndexOf(marker) < 0);
        }
#else
        foreach (var name in new[] { "QuotaDesk.dll", "QuotaDesk.Core.dll" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (!File.Exists(path)) { checks.Check($"{name} está ao lado do app", false); continue; }
            using var pe = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(path));
            var pdb = pe.ReadDebugDirectory().Any(e => e.Type == System.Reflection.PortableExecutable.DebugDirectoryEntryType.CodeView);
            checks.Check($"{name} não leva o caminho da máquina que compilou", !pdb);
        }
#endif
    }

    private sealed class DiagnosticWindow : KitWindow
    {
        private bool _saving;

        internal TextBox ReportBox { get; }

        public DiagnosticWindow(Func<Task<string>> read, bool canExport, string? initial = null)
            : base("Diagnóstico", "Relatório local para ajudar a investigar problemas.", 660, 580)
        {
            var report = new TextBox
            {
                Text = initial ?? "Preparando o relatório…",
                IsReadOnly = true,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                MinHeight = 120,
                FontSize = 13
            };
            ReportBox = report;
            var status = Kit.Text("Você escolhe se quer compartilhar este texto.", 12, Look.Dim);
            Body.Children.Add(report);
            Body.Children.Add(status);
            // The report takes what is left between the heading and the line under it; past that it scrolls by itself.
            void Fill() => report.Height = Math.Max(report.MinHeight,
                Math.Floor(BodyScroll.Bounds.Height - Body.Margin.Top - Body.Margin.Bottom - Body.Spacing - status.Bounds.Height));
            BodyScroll.SizeChanged += (_, _) => Fill();
            status.SizeChanged += (_, _) => Fill();

            var copy = Kit.Button("Copiar", () => Copy());
            var save = Kit.Button("Salvar .txt…", () => Save(), primary: true);
            Footer.Children.Add(Kit.Button("Fechar", Close));
            Footer.Children.Add(copy);
            Footer.Children.Add(save);
            copy.IsEnabled = save.IsEnabled = canExport && initial is not null;

            Opened += async (_, _) =>
            {
                if (initial is not null) return;
                try
                {
                    report.Text = await read();
                    copy.IsEnabled = save.IsEnabled = canExport;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    report.Text = "Não foi possível preparar o relatório.";
                }
            };

            async void Copy()
            {
                try
                {
                    if (Clipboard is not { } clipboard) throw new InvalidOperationException();
                    await clipboard.SetTextAsync(report.Text ?? "");
                    status.Text = "Relatório copiado.";
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    status.Text = "Não foi possível copiar. Você pode selecionar o texto ou salvar o arquivo.";
                }
            }

            async void Save()
            {
                if (_saving) return;
                _saving = true;
                try
                {
                    using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Salvar relatório de diagnóstico",
                        SuggestedFileName = "QuotaDesk-diagnostico.txt",
                        DefaultExtension = "txt",
                        FileTypeChoices = [FilePickerFileTypes.TextPlain]
                    });
                    if (file is null) return;
                    var bytes = Encoding.UTF8.GetBytes(report.Text ?? "");
                    await using (var stream = await file.OpenWriteAsync())
                    {
                        if (stream.CanSeek) stream.SetLength(0);
                        await stream.WriteAsync(bytes);
                    }
                    status.Text = "Relatório salvo.";
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    status.Text = "Não foi possível salvar o relatório.";
                }
                finally { _saving = false; }
            }
        }
    }
}
