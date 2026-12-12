using System.Diagnostics;
using AIUsageMonitor;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace QuotaDesk.Desktop.Modulos.Avisos;

/// <summary>
/// Watches plan changes (<see cref="PlanWatcher"/>) and quota window renewals (<see cref="RenewalWatcher"/>), delivering
/// native notifications (Linux notify-send, macOS osascript) with an automatic lightweight fallback toast when no native
/// service is available. Also registers <see cref="Modules.Notifier"/> for other modules.
/// </summary>
internal sealed class AvisosModule : Module
{
    private readonly object _initGate = new();
    private readonly NoticeToastManager _toasts = new();
    private ModuleHost? _host;
    private AvisosEngine? _engine;
    private NoticeDispatcher? _dispatcher;
    private bool _stopped;

    public override string Id => "avisos";
    public override string Name => "Avisos";
    public override int Order => 20;

    public override void Start(ModuleHost host)
    {
        _host = host;
        _stopped = false;
        if (host.Sample || HostSystem.ReadOnly) return;

        _dispatcher = new NoticeDispatcher(
            NativeNotifier.TrySendAsync,
            message => host.Post(() => ShowFallback(host, message)));
        Modules.Notifier = OnExternalNotify;
    }

    public override void OnModel(PanelModel model)
    {
        if (_stopped || _host is not { } host || host.Sample || HostSystem.ReadOnly) return;
        EnsureEngine(host).Process(model.Agents, model.Now, host.Settings);
    }

    public override void Stop()
    {
        _stopped = true;
        if (ReferenceEquals(Modules.Notifier, (Func<string, string, bool>)OnExternalNotify))
            Modules.Notifier = null;
        _dispatcher?.Dispose();
        _dispatcher = null;
        _toasts.CloseAll();
        _engine?.Flush();
        _engine = null;
        _host = null;
    }

    public override Window? PreviewWindow(ModulePreview context)
    {
        var message = context.Variant switch
        {
            "plano" => new NoticeMessage(
                "Plano mudou · Claude",
                "Claude: O limite de 5 horas saiu; agora só há o semanal. O plano provavelmente mudou; o painel já se ajustou.",
                NoticeKind.PlanChange,
                "claude"),
            "multiplo" => new NoticeMessage(
                "Cotas renovadas",
                "Codex: janela de 5 horas\nClaude: janela semanal",
                NoticeKind.Renewal,
                null),
            "longo" => new NoticeMessage(
                "Plano mudou · Antigravity com título bem comprido para conferir reticências sem encostar no botão",
                "Antigravity: Novo grupo de cota: Claude e GPT; grupo removido: Legado. O plano provavelmente mudou; o painel já se ajustou com todos os limites novos e segue acompanhando o uso automaticamente.",
                NoticeKind.PlanChange,
                "antigravity"),
            _ => new NoticeMessage(
                "Cota renovada · Codex",
                "A janela semanal do Codex renovou às 09:00. Cota disponível de novo.",
                NoticeKind.Renewal,
                "codex")
        };
        return new NoticeToastWindow(message, onOpen: null, autoClose: false);
    }

    private AvisosEngine EnsureEngine(ModuleHost host)
    {
        if (_engine is { } ready) return ready;
        lock (_initGate)
        {
            if (_engine is not null) return _engine;
            // Constructed on the first OnModel (pool thread), never touching disk on the UI thread in Start().
            var plans = new PlanWatcher();
            var renewals = new RenewalWatcher();
            var memory = new NoticeMemory(NoticeMemory.DefaultPath, allowWrite: !host.Sample && !HostSystem.ReadOnly);
            _engine = new AvisosEngine(
                plans,
                renewals,
                memory,
                msg => _dispatcher?.Enqueue(msg),
                () => host.Command("refresh"));
            return _engine;
        }
    }

    private bool OnExternalNotify(string title, string text)
    {
        if (_stopped || _host is null || _host.Sample || HostSystem.ReadOnly) return true;
        var dispatcher = _dispatcher;
        if (dispatcher is null) return false;
        return dispatcher.Enqueue(new NoticeMessage(title, text, NoticeKind.General, AvisosEngine.InferToolId(title)));
    }

    private void ShowFallback(ModuleHost host, NoticeMessage message)
    {
        if (_stopped || host.Sample) return;
        try { _toasts.Show(message, () => host.Command("open")); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write("Aviso próprio: queda para Kit.Notice", ex);
            Kit.Notice(message.Title, message.Text);
        }
    }

    // ---------------------------------------------------------------- self-test

    public override void SelfTest(ModuleChecks checks)
    {
        CheckRenewalAndPlanDetection(checks);
        CheckSettingsRespect(checks);
        CheckRestartDeduplication(checks);
        CheckPlanComesAndGoes(checks);
        CheckSafeArguments(checks);
        CheckFallbackAndConcurrency(checks);
        CheckGrandchildHoldingPipe(checks);
        CheckSampleIsolation(checks);
        CheckToastRendering(checks);
    }

    private static AgentStatus SyntheticAgent(string id, string name, DateTimeOffset updatedAt, string? plan, params LimitWindow[] windows) =>
        new(id, name, ActivityState.Idle, false, "", "", new ProviderSnapshot(name, windows, updatedAt) { Plan = plan });

    private static void CheckRenewalAndPlanDetection(ModuleChecks checks)
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(-3));
        var planFile = Path.Combine(checks.Work, "deteccao-plan.json");
        var stateFile = Path.Combine(checks.Work, "deteccao-estado.json");
        var emitted = new List<NoticeMessage>();
        var refreshes = 0;

        var engine = new AvisosEngine(
            new PlanWatcher(planFile),
            new RenewalWatcher(),
            new NoticeMemory(stateFile, allowWrite: true),
            emitted.Add,
            () => refreshes++);

        var settings = new AppSettings { NotifyRenewals = true, NotifyPlanChanges = true };
        var codexReset = t0.AddMinutes(5);
        var claudeFive = new LimitWindow("5 horas", 25, t0.AddHours(3), WindowKind.FiveHour);
        var claudeWeek = new LimitWindow("Semanal", 40, t0.AddDays(5), WindowKind.Weekly);

        // First reading seeds both watchers: nothing fires.
        engine.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("Semanal", 62, codexReset, WindowKind.Weekly)),
            SyntheticAgent("claude", "Claude Code", t0, "max", claudeFive, claudeWeek)
        ], t0, settings);
        checks.Check("primeira leitura não dispara nenhum aviso", emitted.Count == 0 && refreshes == 0, $"{emitted.Count} avisos");

        // Exact renewal time passes for Codex; Claude loses 5h window (1st time: pending, must not fire yet).
        var t1 = codexReset.AddSeconds(15);
        engine.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("Semanal", 62, null, WindowKind.Weekly) { Waiting = true }),
            SyntheticAgent("claude", "Claude Code", t1, "max", claudeWeek)
        ], t1, settings);
        checks.Check("renovação exata do Codex dispara aviso com texto correto e pede atualização",
            emitted.Count == 1 &&
            emitted[0].Kind == NoticeKind.Renewal &&
            emitted[0].ToolId == "codex" &&
            emitted[0].Title == "Cota renovada · Codex" &&
            emitted[0].Text.Contains("janela semanal do Codex renovou", StringComparison.Ordinal) &&
            refreshes == 1,
            emitted.Count == 0 ? "nenhum" : $"{emitted[0].Title} | {emitted[0].Text}");

        // Second reading confirming Claude's 5h window is gone: PlanWatcher fires structure change.
        var t2 = t1.AddMinutes(2);
        engine.Process([
            SyntheticAgent("codex", "Codex", t2, "plus", new LimitWindow("Semanal", 0, t2.AddDays(7), WindowKind.Weekly)),
            SyntheticAgent("claude", "Claude Code", t2, "max", claudeWeek)
        ], t2, settings);
        checks.Check("mudança de plano confirmada em duas leituras dispara aviso do PlanWatcher",
            emitted.Count == 2 &&
            emitted[1].Kind == NoticeKind.PlanChange &&
            emitted[1].ToolId == "claude" &&
            emitted[1].Title == "Plano mudou · Claude" &&
            emitted[1].Text.Contains("limite de 5 horas saiu", StringComparison.Ordinal) &&
            refreshes == 2,
            emitted.Count < 2 ? $"{emitted.Count} avisos" : $"{emitted[1].Title} | {emitted[1].Text}");
    }

    private static void CheckSettingsRespect(ModuleChecks checks)
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));
        var emitted = new List<NoticeMessage>();
        var engine = new AvisosEngine(
            new PlanWatcher(Path.Combine(checks.Work, "flags-plan.json")),
            new RenewalWatcher(),
            new NoticeMemory(Path.Combine(checks.Work, "flags-estado.json"), allowWrite: true),
            emitted.Add);

        var muted = new AppSettings { NotifyRenewals = false, NotifyPlanChanges = false };
        var reset = t0.AddMinutes(2);
        var week = new LimitWindow("Semanal", 50, t0.AddDays(4), WindowKind.Weekly);

        engine.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 80, reset, WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", t0, "max", new LimitWindow("5 horas", 30, t0.AddHours(2), WindowKind.FiveHour), week)
        ], t0, muted);
        engine.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 80, null, WindowKind.FiveHour) { Waiting = true }),
            SyntheticAgent("claude", "Claude Code", t0.AddMinutes(3), "max", week)
        ], t0.AddMinutes(3), muted);
        engine.Process([
            SyntheticAgent("codex", "Codex", t0.AddMinutes(4), "plus", new LimitWindow("5 horas", 0, t0.AddHours(5), WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", t0.AddMinutes(4), "max", week)
        ], t0.AddMinutes(4), muted);

        checks.Check("NotifyRenewals=false e NotifyPlanChanges=false silenciam os dois avisos",
            emitted.Count == 0, $"{emitted.Count} aviso(s) disparado(s)");
    }

    private static void CheckRestartDeduplication(ModuleChecks checks)
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.FromHours(-3));
        var stateFile = Path.Combine(checks.Work, "reabertura-estado.json");
        var planFile = Path.Combine(checks.Work, "reabertura-plan.json");
        var settings = new AppSettings { NotifyRenewals = true, NotifyPlanChanges = true };
        var reset = t0.AddMinutes(5);
        var claudeFive = new LimitWindow("5 horas", 20, t0.AddHours(3), WindowKind.FiveHour);
        var claudeWeek = new LimitWindow("Semanal", 35, t0.AddDays(5), WindowKind.Weekly);

        // Session 1: Codex renews at `reset` and Claude loses 5h window (2 readings) -> both notify once.
        var firstEmitted = new List<NoticeMessage>();
        var first = new AvisosEngine(
            new PlanWatcher(planFile),
            new RenewalWatcher(),
            new NoticeMemory(stateFile, allowWrite: true),
            firstEmitted.Add);
        first.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 75, reset, WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", t0, "max", claudeFive, claudeWeek)
        ], t0, settings);
        first.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 75, null, WindowKind.FiveHour) { Waiting = true }),
            SyntheticAgent("claude", "Claude Code", reset.AddSeconds(20), "max", claudeWeek)
        ], reset.AddSeconds(20), settings);
        first.Process([
            SyntheticAgent("codex", "Codex", reset.AddMinutes(1), "plus", new LimitWindow("5 horas", 0, reset.AddHours(5), WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", reset.AddMinutes(1), "max", claudeWeek)
        ], reset.AddMinutes(1), settings);
        first.Flush();

        // Session 2 (simulated app reopen 2 minutes later): even with fresh in-memory watchers, persisted NoticeMemory
        // suppresses both the same exact renewal and the same plan-change notice.
        var secondEmitted = new List<NoticeMessage>();
        var second = new AvisosEngine(
            new PlanWatcher(Path.Combine(checks.Work, "reabertura-plan-limpo.json")),
            new RenewalWatcher(),
            new NoticeMemory(stateFile, allowWrite: true),
            secondEmitted.Add);
        var reopen = reset.AddMinutes(2);
        second.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 75, reset, WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", reopen, "max", claudeFive, claudeWeek)
        ], reopen, settings);
        second.Process([
            SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 75, reset, WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", reopen.AddSeconds(10), "max", claudeWeek)
        ], reopen.AddSeconds(10), settings);
        second.Process([
            SyntheticAgent("codex", "Codex", reopen.AddSeconds(20), "plus", new LimitWindow("5 horas", 75, reset, WindowKind.FiveHour)),
            SyntheticAgent("claude", "Claude Code", reopen.AddSeconds(20), "max", claudeWeek)
        ], reopen.AddSeconds(20), settings);
        var repeatedOnReopen = secondEmitted.Count;

        // Later (next 5h window): a brand-new renewal DOES notify again.
        var nextReset = reset.AddHours(5);
        second.Process([SyntheticAgent("codex", "Codex", reopen.AddHours(1), "plus", new LimitWindow("5 horas", 60, nextReset, WindowKind.FiveHour))], reopen.AddHours(1), settings);
        second.Process([SyntheticAgent("codex", "Codex", reopen.AddHours(1), "plus", new LimitWindow("5 horas", 60, null, WindowKind.FiveHour) { Waiting = true })], nextReset.AddSeconds(10), settings);

        checks.Check("reabertura do app não repete renovação nem mudança de plano já avisadas, mas avisa janela seguinte",
            File.Exists(stateFile) && firstEmitted.Count == 2 && repeatedOnReopen == 0 && secondEmitted.Count == 1 &&
            secondEmitted[0].Title == "Cota renovada · Codex",
            $"sessão1={firstEmitted.Count}, repetidosNaReabertura={repeatedOnReopen}, sessão2Total={secondEmitted.Count}");
    }

    private static void CheckSafeArguments(ModuleChecks checks)
    {
        const string trickyTitle = "-u critical \"aspas\" 'apóstrofo' \\barra\\ $(touch pwn) `id`\nsegunda\0linha";
        const string trickyBody = "Linha 1 \"do shell script \\\"rm -rf /\\\"\"\r\nLinha 2 'teste' $HOME ; | &\0fim";

        var linux = NativeNotifier.BuildLinuxStartInfo(trickyTitle, trickyBody, "/usr/bin/notify-send");
        var linuxArgs = linux.ArgumentList.ToArray();
        var linuxOk = !linux.UseShellExecute &&
            string.IsNullOrEmpty(linux.Arguments) &&
            linux.FileName == "/usr/bin/notify-send" &&
            linuxArgs.Length == 7 &&
            linuxArgs[0] == "-a" && linuxArgs[1] == "QuotaDesk" &&
            linuxArgs[4] == "--" &&
            !linuxArgs[5].Contains('\0') && !linuxArgs[5].Contains('\n') && !linuxArgs[5].Contains('\r') &&
            linuxArgs[5].StartsWith("-u critical", StringComparison.Ordinal) &&
            !linuxArgs[6].Contains('\0') && !linuxArgs[6].Contains('\r') && linuxArgs[6].Contains('\n');
        checks.Check("Linux notify-send usa ArgumentList sem shell e separa título com --", linuxOk, string.Join(" | ", linuxArgs));

        var mac = NativeNotifier.BuildMacStartInfo(trickyTitle, trickyBody);
        var macArgs = mac.ArgumentList.ToArray();
        var macOk = !mac.UseShellExecute &&
            string.IsNullOrEmpty(mac.Arguments) &&
            mac.FileName == "/usr/bin/osascript" &&
            macArgs.Length == 9 &&
            macArgs[0] == "-e" && macArgs[1] == NativeNotifier.MacScriptLine1 &&
            macArgs[2] == "-e" && macArgs[3] == NativeNotifier.MacScriptLine2 &&
            macArgs[4] == "-e" && macArgs[5] == NativeNotifier.MacScriptLine3 &&
            macArgs[6] == "--" &&
            !macArgs[1].Contains("aspas", StringComparison.Ordinal) &&
            !macArgs[3].Contains("do shell script", StringComparison.Ordinal) &&
            macArgs[7] == NativeNotifier.SanitizeTitle(trickyTitle) &&
            macArgs[8] == NativeNotifier.SanitizeBody(trickyBody);
        checks.Check("macOS osascript usa AppleScript fixo com textos via argv (sem interpolação)", macOk, string.Join(" | ", macArgs));

        // What osascript hands to "argv" may or may not start with the "--": the two texts must come out right either way.
        static int[] Picks(string line) => System.Text.RegularExpressions.Regex.Matches(line, @"item (-?\d+) of argv")
            .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        static string Item(string[] argv, int n) => n > 0 ? argv[n - 1] : argv[argv.Length + n];
        var picks = Picks(macArgs[3]);
        var argvOk = picks.Length == 2 && new[] { macArgs[6..], macArgs[7..] }.All(argv =>
            Item(argv, picks[0]) == macArgs[8] && Item(argv, picks[1]) == macArgs[7]);
        checks.Check("macOS: título e texto certos com e sem o \"--\" em argv", argvOk, macArgs[3]);

        // Absolute path only: nothing with the same name on PATH (or in a relative PATH entry) is ever run.
        var bin = Directory.CreateDirectory(Path.Combine(checks.Work, "bin-relativo")).FullName;
        var tool = Path.Combine(bin, "notify-send");
        File.WriteAllText(tool, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, bin);
        var relativeTested = !Path.IsPathFullyQualified(relative); // another drive on Windows has no relative path
        checks.Check("processo externo só por caminho absoluto (osascript fixo; pasta relativa do PATH ignorada)",
            mac.FileName == "/usr/bin/osascript" && NativeNotifier.FindExecutable("notify-send", bin) == tool &&
            (!relativeTested || NativeNotifier.FindExecutable("notify-send", relative) is null),
            $"{mac.FileName}, relativa conferida={relativeTested}");
    }

    private static void CheckFallbackAndConcurrency(ModuleChecks checks)
    {
        // 1. Missing executable returns false without exception and triggers fallback.
        var missingExe = Path.Combine(checks.Work, "nao-existe-notify-send");
        var missingPsi = NativeNotifier.BuildLinuxStartInfo("Teste", "Sem binário", missingExe);
        var missingOk = Task.Run(() => NativeNotifier.RunProcessAsync(missingPsi, TimeSpan.FromSeconds(2), CancellationToken.None)).GetAwaiter().GetResult();
        checks.Check("binário nativo ausente devolve false sem exceção", !missingOk);

        // 2. On Linux without notify-send on PATH, BuildForCurrentPlatform + TrySendAsync fall back cleanly.
        if (OperatingSystem.IsLinux())
        {
            var emptyPath = Path.Combine(checks.Work, "path-vazio");
            Directory.CreateDirectory(emptyPath);
            var resolved = NativeNotifier.BuildForCurrentPlatform("Teste", "Corpo", emptyPath);
            checks.Check("Linux sem notify-send no PATH não tenta subprocesso e cai no fallback", resolved is null);

            if (NativeNotifier.FindExecutable("notify-send") is null)
            {
                var realFallback = 0;
                using var realDispatcher = new NoticeDispatcher(
                    NativeNotifier.TrySendAsync,
                    _ => Interlocked.Increment(ref realFallback),
                    duplicateWindow: TimeSpan.Zero);
                realDispatcher.Enqueue(new NoticeMessage("Cota renovada · Codex", "Teste real sem notify-send", NoticeKind.Renewal, "codex"));
                realDispatcher.WaitForIdleAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                checks.Check("Linux real sem notify-send: TrySendAsync devolve false sem exceção e aciona fallback", realFallback == 1, $"fallback={realFallback}");
            }

            // Real shell script probe (only inside checks.Work) proving ArgumentList passes tricky text verbatim and timeout kills hung child.
            var pwnMarker = Path.Combine(checks.Work, "pwned.txt");
            var argsLog = Path.Combine(checks.Work, "fake-notify-args.txt");
            var fakeOk = Path.Combine(checks.Work, "fake-notify-ok.sh");
            File.WriteAllText(fakeOk, $"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{argsLog}'\nexit 0\n");
            File.SetUnixFileMode(fakeOk, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var tricky = $"$(touch '{pwnMarker}')";
            var ranOk = Task.Run(() => NativeNotifier.RunProcessAsync(
                NativeNotifier.BuildLinuxStartInfo(tricky, "corpo \"seguro\"", fakeOk),
                TimeSpan.FromSeconds(2), CancellationToken.None)).GetAwaiter().GetResult();
            var captured = File.Exists(argsLog) ? File.ReadAllLines(argsLog) : [];
            checks.Check("Linux subprocesso real recebe argumentos literais sem expansão de shell",
                ranOk && !File.Exists(pwnMarker) && captured.Contains(tricky),
                $"ok={ranOk}, pwn={File.Exists(pwnMarker)}, args={captured.Length}");

            var fakeFail = Path.Combine(checks.Work, "fake-notify-fail.sh");
            File.WriteAllText(fakeFail, "#!/bin/sh\nexit 1\n");
            File.SetUnixFileMode(fakeFail, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var failResult = Task.Run(() => NativeNotifier.RunProcessAsync(
                NativeNotifier.BuildLinuxStartInfo("Erro", "Daemon ausente", fakeFail),
                TimeSpan.FromSeconds(2), CancellationToken.None)).GetAwaiter().GetResult();
            checks.Check("Linux subprocesso com saída != 0 devolve false", !failResult);

            var fakeHang = Path.Combine(checks.Work, "fake-notify-hang.sh");
            File.WriteAllText(fakeHang, "#!/bin/sh\nsleep 15\nexit 0\n");
            File.SetUnixFileMode(fakeHang, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var sw = Stopwatch.StartNew();
            var hangResult = Task.Run(() => NativeNotifier.RunProcessAsync(
                NativeNotifier.BuildLinuxStartInfo("Lento", "Deve expirar", fakeHang),
                TimeSpan.FromMilliseconds(250), CancellationToken.None)).GetAwaiter().GetResult();
            sw.Stop();
            checks.Check("Linux subprocesso travado é encerrado no limite de tempo",
                !hangResult && sw.ElapsedMilliseconds < 2500, $"{sw.ElapsedMilliseconds} ms");
        }
        else if (OperatingSystem.IsWindows())
        {
            var ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
            if (File.Exists(ping))
            {
                var hangPsi = new ProcessStartInfo
                {
                    FileName = ping,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                hangPsi.ArgumentList.Add("-n");
                hangPsi.ArgumentList.Add("10");
                hangPsi.ArgumentList.Add("127.0.0.1");
                var sw = Stopwatch.StartNew();
                var hangResult = Task.Run(() => NativeNotifier.RunProcessAsync(
                    hangPsi, TimeSpan.FromMilliseconds(250), CancellationToken.None)).GetAwaiter().GetResult();
                sw.Stop();
                checks.Check("subprocesso travado é encerrado no limite de tempo",
                    !hangResult && sw.ElapsedMilliseconds < 2500, $"{sw.ElapsedMilliseconds} ms");
            }
        }

        // 3. Dispatcher: fallback triggered when native returns false, NOT triggered when native returns true.
        var fallbackHits = new List<NoticeMessage>();
        using (var dFail = new NoticeDispatcher(
            (_, _) => Task.FromResult(false),
            fallbackHits.Add,
            duplicateWindow: TimeSpan.Zero))
        {
            dFail.Enqueue(new NoticeMessage("Cota renovada · Codex", "Texto de teste", NoticeKind.Renewal, "codex"));
            dFail.WaitForIdleAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        var fallbackOnSuccess = 0;
        using (var dOk = new NoticeDispatcher(
            (_, _) => Task.FromResult(true),
            _ => Interlocked.Increment(ref fallbackOnSuccess),
            duplicateWindow: TimeSpan.Zero))
        {
            dOk.Enqueue(new NoticeMessage("Cota renovada · Codex", "Texto de teste", NoticeKind.Renewal, "codex"));
            dOk.WaitForIdleAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        checks.Check("queda aciona fallback só quando o envio nativo devolve false",
            fallbackHits.Count == 1 && fallbackOnSuccess == 0,
            $"fallbackEmFalha={fallbackHits.Count}, fallbackEmSucesso={fallbackOnSuccess}");

        // 4. Duplicate coalescing in flight: identical burst collapses into one delivery.
        var dupCount = 0;
        using (var dDup = new NoticeDispatcher(
            (_, _) => { Interlocked.Increment(ref dupCount); return Task.FromResult(true); },
            null,
            duplicateWindow: TimeSpan.FromSeconds(5)))
        {
            for (var i = 0; i < 8; i++)
                dDup.Enqueue(new NoticeMessage("Cota renovada · Codex", "Mesmo texto"));
            dDup.WaitForIdleAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
        checks.Check("rajada de avisos idênticos é aglutinada em um só envio", dupCount == 1, $"{dupCount} envios");

        // 5. Concurrency + bounded queue: 12 rapid distinct notices never run >1 at a time and never accumulate past cap.
        var completed = 0;
        var callerThread = Environment.CurrentManagedThreadId;
        var ranOffCaller = true;
        using var dBurst = new NoticeDispatcher(
            async (_, ct) =>
            {
                if (Environment.CurrentManagedThreadId == callerThread) ranOffCaller = false;
                await Task.Delay(25, ct).ConfigureAwait(false);
                Interlocked.Increment(ref completed);
                return true;
            },
            null,
            maxPending: 3,
            duplicateWindow: TimeSpan.Zero);
        for (var i = 0; i < 12; i++)
            dBurst.Enqueue(new NoticeMessage($"Aviso {i}", $"Corpo {i}"));
        dBurst.WaitForIdleAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
        checks.Check("fila limitada fora da thread chamadora: no máximo 1 envio por vez, sem acumular",
            dBurst.PeakInFlight == 1 && dBurst.DroppedCount >= 6 && completed <= 6 && ranOffCaller,
            $"pico={dBurst.PeakInFlight}, descartados={dBurst.DroppedCount}, concluídos={completed}");

        // 6. Stop/Dispose cancels pending work and does not trigger fallback on shutdown.
        var fallbackAfterStop = 0;
        var startedStop = new ManualResetEventSlim();
        using (var dStop = new NoticeDispatcher(
            async (_, ct) =>
            {
                startedStop.Set();
                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                return false;
            },
            _ => Interlocked.Increment(ref fallbackAfterStop),
            duplicateWindow: TimeSpan.Zero))
        {
            dStop.Enqueue(new NoticeMessage("Encerrando", "Não deve abrir janela"));
            startedStop.Wait(TimeSpan.FromSeconds(2));
            dStop.Dispose();
            dStop.WaitForIdleAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            var acceptedAfterDispose = dStop.Enqueue(new NoticeMessage("Depois", "Recusado"));
            checks.Check("Dispose cancela envio em andamento sem disparar fallback nem aceitar novos avisos",
                fallbackAfterStop == 0 && !acceptedAfterDispose,
                $"fallback={fallbackAfterStop}, aceitou={acceptedAfterDispose}");
        }
        startedStop.Dispose();
    }

    /// <summary>A child that answers and leaves, with a grandchild that keeps stdout and stderr open for about 8 seconds.</summary>
    private static ProcessStartInfo GrandchildHoldsPipe(ModuleChecks checks)
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo { FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"), CreateNoWindow = true };
            psi.Arguments = "/c start /b ping.exe -n 9 127.0.0.1";
        }
        else
        {
            var script = Path.Combine(checks.Work, "neto-segura-pipe.sh");
            File.WriteAllText(script, "#!/bin/sh\nsleep 8 &\nexit 0\n");
            psi = new ProcessStartInfo { FileName = "/bin/sh" };
            psi.ArgumentList.Add(script);
        }
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        return psi;
    }

    private static void CheckGrandchildHoldingPipe(ModuleChecks checks)
    {
        var limit = TimeSpan.FromMilliseconds(1500);
        // The pipe really was held: the call takes the whole limit (the child alone leaves in an instant).
        var sw = Stopwatch.StartNew();
        var sent = Task.Run(() => NativeNotifier.RunProcessAsync(GrandchildHoldsPipe(checks), limit, CancellationToken.None)).GetAwaiter().GetResult();
        var alone = sw.ElapsedMilliseconds;
        checks.Check("neto segurando o pipe: o envio volta no limite e conta como entregue (sem aviso em dobro)",
            sent && alone is >= 1300 and < 5000, $"entregue={sent}, {alone} ms (limite 1500, neto ~8000)");

        var delivered = new List<string>();
        var doubled = 0;
        using var queue = new NoticeDispatcher(
            async (message, ct) =>
            {
                var ok = message.Title != "preso" || await NativeNotifier.RunProcessAsync(GrandchildHoldsPipe(checks), limit, ct).ConfigureAwait(false);
                lock (delivered) delivered.Add(message.Title);
                return ok;
            },
            _ => Interlocked.Increment(ref doubled),
            duplicateWindow: TimeSpan.Zero);
        queue.Enqueue(new NoticeMessage("preso", "neto segura o pipe"));
        queue.Enqueue(new NoticeMessage("seguinte", "não pode esperar o neto"));
        queue.WaitForIdleAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        string order;
        lock (delivered) order = string.Join(" > ", delivered);
        checks.Check("neto segurando o pipe não prende a fila: o aviso seguinte sai",
            order == "preso > seguinte" && doubled == 0, $"saíram em 5 s: {(order.Length == 0 ? "nenhum" : order)}; avisos próprios: {doubled}");
    }

    /// <summary>The same text again is a repetition only when nothing changed in between.</summary>
    private static void CheckPlanComesAndGoes(ModuleChecks checks)
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(-3));
        var settings = new AppSettings { NotifyRenewals = false, NotifyPlanChanges = true };
        var stateFile = Path.Combine(checks.Work, "vaivem-estado.json");
        var emitted = new List<NoticeMessage>();
        AvisosEngine Open(string plan) => new(new PlanWatcher(Path.Combine(checks.Work, plan)), new RenewalWatcher(),
            new NoticeMemory(stateFile, allowWrite: true), emitted.Add);
        // A has the 5-hour window; B has only the weekly one. The reading's time is the minute it was taken.
        void Read(AvisosEngine engine, char plan, int at, int? shownAt = null, string? name = "max")
        {
            var week = new LimitWindow("Semanal", 30, t0.AddDays(5), WindowKind.Weekly);
            LimitWindow[] windows = plan == 'A' ? [new LimitWindow("5 horas", 10, t0.AddDays(1), WindowKind.FiveHour), week] : [week];
            engine.Process([SyntheticAgent("claude", "Claude Code", t0.AddMinutes(at), name, windows)], t0.AddMinutes(shownAt ?? at), settings);
        }

        var s = Open("vaivem-1.json");
        Read(s, 'A', 0); Read(s, 'B', 1); Read(s, 'B', 2);
        Read(s, 'A', 3); Read(s, 'A', 4);
        Read(s, 'B', 5); Read(s, 'B', 6);
        checks.Check("plano A > B > A > B no mesmo dia: os três avisos saem", emitted.Count == 3 && emitted[0].Text == emitted[2].Text, $"{emitted.Count} avisos");
        s.Flush();

        // PlanWatcher's file lost in the middle (it starts over): the cached A from before the notice is not a return.
        emitted.Clear();
        s = Open("vaivem-2.json");
        Read(s, 'A', 4, 10); Read(s, 'A', 4, 11); Read(s, 'A', 5, 12);
        Read(s, 'B', 13); Read(s, 'B', 14);
        checks.Check("leituras guardadas, mais velhas que o aviso, não soltam a repetição", emitted.Count == 0, $"{emitted.Count} avisos");
        s.Flush();

        emitted.Clear();
        s = Open("vaivem-3.json");
        Read(s, 'A', 20); Read(s, 'B', 21); Read(s, 'B', 22);
        checks.Check("uma leitura estranha só não solta a repetição", emitted.Count == 0, $"{emitted.Count} avisos");
        s.Flush();

        // The return to A was real (two new readings), but PlanWatcher only took it as its starting point.
        emitted.Clear();
        s = Open("vaivem-4.json");
        Read(s, 'A', 30); Read(s, 'A', 31);
        s.Flush();
        s = Open("vaivem-4b.json"); // what was seen survives a restart (the watcher starts over from the cached A)
        Read(s, 'A', 31, 32); Read(s, 'B', 33); Read(s, 'B', 34);
        checks.Check("plano voltou a A sem aviso e mudou de novo para B: o mesmo texto é avisado outra vez", emitted.Count == 1, $"{emitted.Count} avisos");
        s.Flush();

        // And without a change in between, the same notice stays silent, with or without the plan name in the reading.
        emitted.Clear();
        s = Open("vaivem-5.json");
        Read(s, 'A', 33, 40); // old cached reading seeds the new watcher with A
        Read(s, 'B', 41, name: null); Read(s, 'B', 42, name: null); Read(s, 'B', 43); Read(s, 'B', 44);
        checks.Check("repetição sem mudança no meio continua calada", emitted.Count == 0, $"{emitted.Count} avisos");

        // The notice came from a reading without the plan name; the name showing up afterwards is not a change either.
        stateFile = Path.Combine(checks.Work, "vaivem-sem-nome.json");
        s = Open("vaivem-6.json");
        Read(s, 'A', 50, name: null); Read(s, 'B', 51, name: null); Read(s, 'B', 52, name: null);
        var announced = emitted.Count;
        Read(s, 'B', 53); Read(s, 'B', 54);
        s = Open("vaivem-7.json");
        Read(s, 'A', 50, 60); Read(s, 'B', 61); Read(s, 'B', 62);
        checks.Check("o nome do plano que aparece depois não solta a repetição", announced == 1 && emitted.Count == 1, $"{announced} e {emitted.Count} avisos");
    }

    private static void CheckSampleIsolation(ModuleChecks checks)
    {
        var probeDir = Path.Combine(checks.Work, "sample-vazio");
        Directory.CreateDirectory(probeDir);
        var stateFile = Path.Combine(probeDir, "avisos-estado.json");
        var memory = new NoticeMemory(stateFile, allowWrite: false);
        var t0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-3));
        memory.RecordRenewal(new RenewalWatcher.Renewal("codex", "Codex", WindowKind.FiveHour, true, t0), t0);
        memory.Save();

        var commands = 0;
        var sampleModel = checks.Sample ?? new PanelModel([], t0);
        var sampleHost = new ModuleHost(null!, sample: true, () => sampleModel, _ => commands++, () => { });
        var freshModule = new AvisosModule();
        freshModule.Start(sampleHost);
        var reset = t0.AddMinutes(1);
        freshModule.OnModel(new PanelModel([SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 80, reset, WindowKind.FiveHour))], t0));
        freshModule.OnModel(new PanelModel([SyntheticAgent("codex", "Codex", t0, "plus", new LimitWindow("5 horas", 80, null, WindowKind.FiveHour) { Waiting = true })], reset.AddSeconds(10)));
        sampleHost.Notify("Não deve disparar", "Em modo exemplo");
        freshModule.Stop();

        checks.Check("modo exemplo/somente-leitura não grava estado, não registra Notifier nem dispara aviso",
            !File.Exists(stateFile) && !Directory.EnumerateFileSystemEntries(probeDir).Any() &&
            Modules.Notifier is null && commands == 0);
    }

    private void CheckToastRendering(ModuleChecks checks)
    {
        var sample = checks.Sample ?? new PanelModel([], DateTimeOffset.Now);
        foreach (var variant in new string?[] { null, "plano", "multiplo", "longo" })
        {
            var win = PreviewWindow(new ModulePreview(sample, 1.0, variant, null));
            using var pic = checks.Picture(win!, 1.0);
            var colours = checks.Colours(pic);
            var label = variant ?? "padrao";
            checks.Check($"aviso próprio ({label}) renderizado em memória ({pic.PixelSize.Width}x{pic.PixelSize.Height})",
                pic.PixelSize.Width == (int)NoticeToastWindow.ToastWidth && pic.PixelSize.Height is >= 70 and <= 200 && colours > 40,
                $"{pic.PixelSize.Width}x{pic.PixelSize.Height}, {colours} cores");
        }

        // Verify close vs open click behavior without touching desktop.
        var opened = 0;
        var tClose = new NoticeToastWindow(new NoticeMessage("Teste", "Fechar pelo X"), () => opened++, autoClose: false);
        tClose.Press(onClose: true);
        var tOpen = new NoticeToastWindow(new NoticeMessage("Teste", "Abrir no clique"), () => opened++, autoClose: false);
        tOpen.Press(onClose: false);
        checks.Check("clique no X fecha sem abrir; clique no corpo chama ação de abrir", opened == 1, $"opened={opened}");
    }
}
