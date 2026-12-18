using System.Text.RegularExpressions;

namespace AIUsageMonitor;

/// <summary>
/// Two people share the Mac and each must always see that the other is rendering, also when
/// the render did not go through the gate. The Mac's script lists, per gate participant
/// with an engine at work, "worker &lt;Who&gt; &lt;unix start&gt; &lt;ffmpeg|blender&gt;" and, for the reader, "me &lt;Who&gt;"; here: how
/// MacMonitor.Parse reads those rows (as strict as the gate's others), what both accounts' cards say, how long a
/// worker stays when a reading misses it and that nothing but name, start and engine crosses between accounts. No
/// window, no drawing: runs anywhere (also on the Mac, through the QA runner, where the script's own rule is run
/// by the Mac's python3); part of --selftest-mac, where MacChecks draws the same readings.
/// </summary>
internal static class MacGateLogicChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 21, 0, 0, TimeSpan.FromHours(-3));
    private static readonly long T = Now.ToUnixTimeSeconds();

    // The reader's own ffmpeg (from the sample answer), headless Chrome drawing frames, and Blender with its window open.
    private const string Ffmpeg = " 4321 812.5 1048576   03:12 /opt/homebrew/bin/ffmpeg -y -i entrada.mov -c:v h264_videotoolbox \"/Users/demo/Mac-Exchange/Saida/Exemplo A_final.mp4\"";
    private const string Headless = "   77  50.0  204800   05:00 /Applications/Google Chrome.app/Contents/MacOS/Google Chrome --headless --remote-debugging-port=0";
    private const string BlenderOpen = "  900 350.0 2048000   10:00 /Applications/Blender.app/Contents/MacOS/Blender";

    /// <summary>A quiet Mac (the recorded answer without its render) plus the reader's own processes and the gate's rows.</summary>
    private static PcSnapshot? Read(string gate, string heavy = "", string top = "", HashSet<string>? before = null) =>
        Read(gate, 0, before ?? [], out _, heavy, top);

    /// <summary>The same reading <paramref name="after"/> seconds later, with what the reading before left and what this one leaves.</summary>
    private static PcSnapshot? Read(string gate, int after, HashSet<string> before, out HashSet<string> seen, string heavy = "", string top = "") =>
        MacMonitor.Parse(MacChecks.Sample.Split("@@TOP")[0] + "@@TOP\n" + top + (top.Length > 0 ? "\n" : "") + "@@HEAVY\n" + heavy + (heavy.Length > 0 ? "\n" : "")
            + "@@GATE\n" + gate + "@@END\n", Now.AddSeconds(after), before, out seen);

    /// <summary>The card's footer line, as PcPaint.TaskBox composes it.</summary>
    private static TaskFooter.Line Foot(PcSnapshot pc)
    {
        var line = TaskFooter.Compose(pc.Task, pc.Alerts.FirstOrDefault(), Now, pc.Task is null ? null : TaskFooter.Raw(pc.Task, Now));
        return TaskFooter.Gate(line, pc, Now) ?? line;
    }

    private static string Said(PcSnapshot? pc) => pc is null ? "sem leitura" : $"{Foot(pc).Label} | {Foot(pc).Rest}";
    private static bool Quiet(PcSnapshot? pc) => pc is { GateOwner: null, GateOutside: false, GateAlso.Count: 0, GateOutsiders.Count: 0, Task: null, Verdict: PcVerdict.Free };
    /// <summary>
    /// The script's own rule, run by the Mac's python3: shared_workers() against an invented ps answer, one engine of
    /// root at a time (the only participant of an invented gate; nothing real is read, nothing is started). Each case
    /// is the program, its CPU as ps writes it and its age in seconds; the answer has one digit per case, 1 when it
    /// became a worker row. Null: no python3 here (Windows), where only the script's text can be checked.
    /// </summary>
    private static string? Listed(params (string Engine, string Cpu, int Age)[] cases)
    {
        const string python = "/usr/bin/python3", from = "<<'QD_SENSOR' 2>/dev/null || true\n", to = "print('@@GATE')";
        if (OperatingSystem.IsWindows() || !File.Exists(python)) return null;
        var script = MacMonitor.Script.ReplaceLineEndings("\n");
        int a = script.IndexOf(from, StringComparison.Ordinal), b = script.IndexOf(to, StringComparison.Ordinal);
        if (a < 0 || b < a) return "o script mudou de forma";
        var program = script[(a + from.Length)..b] + $$"""
            import io,contextlib
            class Lock:
                def __truediv__(self,name):return self
                def lstat(self):return os.stat('/usr/bin/python3')
                def __str__(self):return '/nowhere/portao.lock'
            os.getuid=lambda:0
            answer=''
            for engine,cpu,age in [{{string.Join(",", cases.Select(c => $"('{c.Engine}','{c.Cpu}',{c.Age})"))}}]:
                start=time.strftime('%a %b %e %H:%M:%S %Y',time.localtime(time.time()-age))
                ps='    0 %6s %s     /x/%s\n'%(cpu,start,engine)
                subprocess.check_output=lambda cmd,**kw:'-rw-------  1 root  wheel  0 Dec  8 18:19 portao.lock\n' if cmd[0]=='/bin/ls' else ps
                got=io.StringIO()
                with contextlib.redirect_stdout(got):shared_workers(Lock(),{})
                rows=got.getvalue().split('\n')
                answer+='1' if rows[0]=='me Root' and [r for r in rows if r.startswith('worker Root ') and r.endswith(' '+engine.lower())] else '0'
            print(answer)

            """;
        try
        {
            using var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(python, "-I -")
                { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true });
            if (run is null) return "o python3 não abriu";
            var (said, failed) = (run.StandardOutput.ReadToEndAsync(), run.StandardError.ReadToEndAsync());
            run.StandardInput.Write(program);
            run.StandardInput.Close();
            if (!run.WaitForExit(20000)) { run.Kill(); return "o python3 não terminou"; }
            return said.Result.Trim() is { Length: > 0 } answer ? answer : "erro: " + failed.Result.Trim().Split('\n')[^1];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or AggregateException) { return "erro: " + ex.GetType().Name; }
    }

    /// <summary>Whether a footer text, in any of its wordings, says the render is outside the gate.</summary>
    private static bool SaysOutside(string rest) => rest.Contains("ora da fila", StringComparison.Ordinal) || rest.StartsWith("Fora · ", StringComparison.Ordinal);

    /// <summary>
    /// The script's python calls that start a program, and among them the ones without a time limit. Only
    /// subprocess.check_output, run, call and check_call take "timeout=", which must be written as whole seconds
    /// (1 to 99) inside the call (not in a string, not None); Popen, getoutput, os.system and the like, and any other
    /// use of the module (an alias, "from subprocess import", a function passed along) cannot be bounded here and
    /// count as without a limit. So a new call without one fails the check, wherever it is in the script.
    /// </summary>
    internal static (int Calls, List<string> Untimed) ExternalCalls(string script)
    {
        script = script.ReplaceLineEndings("\n");
        var (calls, untimed) = (0, new List<string>());
        foreach (Match m in Regex.Matches(script, @"\b(?<mod>subprocess|os)\s*\.\s*(?<fn>\w+)\s*(?<open>\()?|\bsubprocess\b"))
        {
            var fn = m.Groups["fn"].Value;
            var line = script[(script.LastIndexOf('\n', m.Index) + 1)..].Split('\n')[0].Trim();
            if (m.Groups["mod"].Value == "os")
            {
                if (!Regex.IsMatch(fn, "^(system|popen|startfile|spawn.*|exec.*|posix_spawn.*|fork.*)$")) continue;
            }
            else if (fn.Length == 0)
            {
                // The module's name alone: only its plain import.
                if (line.StartsWith("import ", StringComparison.Ordinal) && !line.Contains(" as ", StringComparison.Ordinal)) continue;
            }
            else if (fn is "SubprocessError" or "TimeoutExpired" or "CalledProcessError" && !m.Groups["open"].Success) continue;
            else if (fn is "check_output" or "run" or "call" or "check_call" && m.Groups["open"].Success)
            {
                calls++;
                var call = Call(script, m.Groups["open"].Index);
                var bare = Regex.Replace(call, @"'(?:\\.|[^'\\])*'|""(?:\\.|[^""\\])*""", "''");
                if (!Regex.IsMatch(bare, @"[,(]\s*timeout\s*=\s*[1-9]\d?\s*[,)]")) untimed.Add(fn + call.Split('\n')[0]);
                continue;
            }
            calls++;
            untimed.Add(line);
        }
        return (calls, untimed);
    }

    /// <summary>The text of a call from its opening parenthesis to the one that closes it (quotes are skipped).</summary>
    private static string Call(string text, int open)
    {
        var (depth, quote) = (0, '\0');
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0') { if (c == '\\') i++; else if (c == quote) quote = '\0'; }
            else if (c is '\'' or '"') quote = c;
            else if (c == '(') depth++;
            else if (c == ')' && --depth == 0) return text[open..(i + 1)];
        }
        return text[open..];
    }

    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        // ---- no worker rows: everything as before
        var none = Read("");
        yield return ($"sem portão: nada inventado, Mac livre ({Said(none)})", Quiet(none) && none!.GateQueue.Count == 0 && Said(none) == "TAREFA PESADA | nenhuma agora");
        yield return ("só a linha do próprio leitor (me): nada muda", Quiet(Read("me Ana\n")));
        var queued = Read("me Ana\nwait Luna\nwait Alex\n");
        yield return ($"só espera na fila: sem dono, sem tarefa ({Said(queued)})", queued is { GateOwner: null, Task: null, GateOutside: false } && queued.GateQueue.SequenceEqual(["Luna", "Alex"])
            && Said(queued) == "ESPERA | Fila: Luna +1");
        var turn = Read($"active Luna {T - 128}\n");
        yield return ($"a vez pelo portão, como antes ({Said(turn)})", turn is { GateOwner: "Luna", GateOutside: false, GateAlso.Count: 0, Task: { Kind: TaskKind.Render, Label: "Render · Luna", Process: "fila", Progress: null } }
            && Said(turn) == "LUNA | Render · 2min" && turn.Verdict == PcVerdict.Rendering);
        var turnQueue = Read($"active Luna {T - 128}\nwait Alex\n");
        yield return ($"a vez e a fila, como antes ({Said(turnQueue)})", turnQueue is { GateOwner: "Luna", GateOutside: false } && Said(turnQueue) == "LUNA | Fila: Alex");
        const string progress = "progress 0.7 -";
        var turnProgress = Read($"active Alex {T - 130}\n{progress}\nwait Luna\n");
        yield return ($"a vez com progresso e fila, como antes ({Said(turnProgress)})", turnProgress is { GateOwner: "Alex", Task.Progress: 0.7 } && Said(turnProgress) == "ALEX 70% | Fila: Luna");
        var alone = Read("", Ffmpeg);
        yield return ($"render próprio num Mac sem portão: o rodapé de sempre ({Said(alone)})", alone is { GateOwner: null, GateOutside: false, Task: { Process: "ffmpeg", Title: "Exemplo A_final" } }
            && Said(alone) == "FFMPEG | rodando há 3min" && TaskFooter.Gate(TaskFooter.Compose(alone.Task, null, Now, null), alone, Now) is null);

        // ---- another account's worker only
        var other = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\n");
        yield return ($"render da outra conta fora da fila: ela aparece como quem renderiza ({Said(other)})",
            other is { GateOwner: "Bruno", GateOutside: true, GateAlso.Count: 0, Task: { Kind: TaskKind.Render, Label: "Render · Bruno", Process: "ffmpeg", } }
            && other.Task.Origin == MacConfig.Name && other.Task.Since == DateTimeOffset.FromUnixTimeSeconds(T - 480) && Said(other) == "BRUNO | Render fora da fila · 8min" && other.GateOutsiders.SequenceEqual(["Bruno"]));
        yield return ("render da outra conta: status Renderizando, nunca \"livre\"", other is { Verdict: PcVerdict.Rendering, VerdictLabel: "RENDERIZANDO" }
            && PcSnapshot.Judge(4, 0, 30, other.Task, []) == PcVerdict.Rendering && PcSnapshot.Judge(4, 0, 30, null, []) == PcVerdict.Free);
        yield return ("render da outra conta: só nome, início e motor (sem título, percentual ou tempo que falta)",
            other?.Task is { Title: null, Progress: null, Eta: null, FromScript: false } && Foot(other) is { Progress: null, Percent: "", Accent: true, Alert: false });
        var blender = Read($"me Ana\nworker Bruno {T - 3900} blender\n");
        yield return ($"render da outra conta no Blender ({Said(blender)})", blender is { GateOwner: "Bruno", Task.Process: "Blender" } && Said(blender) == "BRUNO | Render fora da fila · 1h 05min");
        var text = other is null ? "" : MacMonitor.Describe(new MacState(true, other, Now, null));
        yield return ("texto da leitura: \"Fora da fila · Bruno\" e a tarefa pelo nome", text.Contains("Fora da fila · Bruno", StringComparison.Ordinal)
            && text.Contains("Tarefa: Render · Bruno · ffmpeg", StringComparison.Ordinal) && !text.Contains("Fila: ", StringComparison.Ordinal));
        var stray = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\n{progress}\n");
        yield return ("percentual do portão não é emprestado a um render fora da fila", stray is { GateOwner: "Bruno", Task.Progress: null });
        var heavy = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\n", top: BlenderOpen, before: ["heavy:900"]);
        var heavyAlone = Read("me Ana\n", top: BlenderOpen, before: ["heavy:900"]);
        yield return ("carga pesada do leitor não esconde o render da outra conta", heavyAlone is { Task.Kind: TaskKind.Heavy, GateOwner: null }
            && heavy is { GateOwner: "Bruno", Task: { Kind: TaskKind.Render, Label: "Render · Bruno" }, GateAlso.Count: 0 });
        // with somebody waiting at the gate the footer said "BRUNO | Fila: Luna", exactly
        // like the gate's own turn ("LUNA | Fila: Alex"); it keeps saying the render is outside the gate.
        var withQueue = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\nwait Luna\n");
        yield return ($"render fora da fila com alguém esperando no portão: continua dizendo \"fora da fila\" ({Said(withQueue)})",
            withQueue is { GateOwner: "Bruno", GateOutside: true } && withQueue.GateQueue.SequenceEqual(["Luna"]) && Said(withQueue) == "BRUNO | Render fora da fila · Fila: Luna");
        yield return ($"com a mesma fila, a vez do portão e o render por fora não se confundem ({Said(turnQueue)} / {Said(withQueue)})",
            turnQueue is not null && withQueue is not null && !SaysOutside(Foot(turnQueue).Rest) && SaysOutside(Foot(withQueue).Rest) && Foot(turnQueue).Rest == "Fila: Alex");
        var queueText = withQueue is null ? "" : MacMonitor.Describe(new MacState(true, withQueue, Now, null));
        yield return ("texto da leitura com fila: \"Fora da fila · Bruno\" e \"Fila de renderização · Luna\", cada um na sua linha",
            queueText.Split(Environment.NewLine).Contains("Fora da fila · Bruno") && queueText.Split(Environment.NewLine).Contains("Fila de renderização · Luna")
            && withQueue is { GateOutsiders: ["Bruno"], Verdict: PcVerdict.Rendering });
        // a narrow card: shorter wordings, longest first, each still saying "fora da fila" and keeping the queue's name while it fits
        var queueRest = withQueue is null ? "" : Foot(withQueue).Rest;
        yield return ("cartão estreito: as formas curtas do rodapé, da maior para a menor, sempre \"fora da fila\"",
            TaskFooter.RestWordings(queueRest).SequenceEqual(["Render fora da fila · Fila: Luna", "Fora da fila · Fila: Luna", "Fora · Fila: Luna", "Fora da fila"])
            && TaskFooter.RestWordings("Render fora da fila · 8min").SequenceEqual(["Render fora da fila · 8min", "Fora da fila · 8min", "Fora da fila"])
            && TaskFooter.RestWordings(queueRest).All(SaysOutside) && TaskFooter.RestWordings("Fila: Luna").SequenceEqual(["Fila: Luna"])
            && TaskFooter.RestWordings("Render · 8min").Count == 1);
        yield return ("cartão estreito: escolhe a maior forma que cabe; nada cabe, a menor",
            TaskFooter.Fit(queueRest, 1000, t => t.Length * 7f) == queueRest
            && TaskFooter.Fit(queueRest, "Fora · Fila: Luna".Length * 7f, t => t.Length * 7f) == "Fora · Fila: Luna"
            && TaskFooter.Fit(queueRest, 10, t => t.Length * 7f) == "Fora da fila");
        var queuedTwo = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\nwait Luna\nwait Alex\n");
        yield return ($"render fora da fila com dois esperando ({Said(queuedTwo)})", Said(queuedTwo) == "BRUNO | Render fora da fila · Fila: Luna +1");

        // ---- the reader's own worker only
        var own = Read($"me Ana\nworker Ana {T - 192} ffmpeg\n", Ffmpeg);
        yield return ($"render próprio fora da fila: o nome do dono, a leitura rica dos próprios processos fica ({Said(own)})",
            own is { GateOwner: "Ana", GateOutside: true, GateAlso.Count: 0, Task: { Label: "Renderizando", Process: "ffmpeg", Title: "Exemplo A_final" } } && Said(own) == "ANA | Render fora da fila · 3min");
        var seenByOther = Read($"me Bruno\nworker Ana {T - 192} ffmpeg\n");
        yield return ($"os dois cartões dizem o mesmo ({Said(own)} / {Said(seenByOther)})", Said(own) == Said(seenByOther)
            && seenByOther is { GateOwner: "Ana", GateOutside: true, Task: { Label: "Render · Ana", Title: null, Progress: null }, Verdict: PcVerdict.Rendering } && own?.Verdict == PcVerdict.Rendering);
        var ownBare = Read($"me Ana\nworker Ana {T - 600} blender\n");
        yield return ($"motor próprio sem render reconhecido nos processos (Blender aberto): igual ao que a outra conta vê ({Said(ownBare)})",
            ownBare is { GateOwner: "Ana", GateOutside: true, Task: { Kind: TaskKind.Render, Label: "Render · Ana", Process: "Blender" } }
            && Said(ownBare) == Said(Read($"me Bruno\nworker Ana {T - 600} blender\n")) && Said(ownBare) == "ANA | Render fora da fila · 10min");
        var ownHeavy = Read($"me Ana\nworker Ana {T - 600} blender\n", top: BlenderOpen, before: ["heavy:900"]);
        yield return ("motor próprio com carga pesada: conta como render, com o nome", ownHeavy is { GateOwner: "Ana", Task: { Kind: TaskKind.Render, Label: "Render · Ana" }, Verdict: PcVerdict.Rendering });
        yield return ("sem a linha \"me\", o motor de quem quer que seja aparece pelo nome", Read($"worker Ana {T - 192} ffmpeg\n", Ffmpeg) is { GateOwner: "Ana", GateOutside: true, Task.Label: "Render · Ana" });

        // ---- the reader's own render that no row lists : the same name line as the other card's
        var ownLocal = Read("me Ana\n", Ffmpeg);
        yield return ($"render próprio visto só pelos próprios processos (sem linha worker): o nome do dono, como no outro cartão ({Said(ownLocal)} / {Said(seenByOther)})",
            ownLocal is { GateOwner: "Ana", GateOutside: true, GateAlso.Count: 0, GateOutsiders: ["Ana"], Verdict: PcVerdict.Rendering, Task: { Label: "Renderizando", Process: "ffmpeg", Title: "Exemplo A_final" } }
            && Said(ownLocal) == "ANA | Render fora da fila · 3min" && Said(ownLocal) == Said(seenByOther) && Said(ownLocal) == Said(own));
        var ownHeadless = Read("me Ana\n", Headless);
        yield return ($"render próprio por uma ferramenta que o Mac não lista (Chrome headless): também pelo nome ({Said(ownHeadless)})",
            ownHeadless is { GateOwner: "Ana", GateOutside: true, Task.Kind: TaskKind.Render } && Said(ownHeadless) == "ANA | Render fora da fila · 5min");
        var ownLocalText = ownLocal is null ? "" : MacMonitor.Describe(new MacState(true, ownLocal, Now, null));
        yield return ("texto da leitura do render próprio sem linha worker: \"Fora da fila · Ana\" e a tarefa com o arquivo",
            ownLocalText.Contains("Fora da fila · Ana", StringComparison.Ordinal) && ownLocalText.Contains("Tarefa: Renderizando · ffmpeg Exemplo A_final", StringComparison.Ordinal));
        var ownLocalQueue = Read("me Ana\nwait Luna\n", Ffmpeg);
        yield return ($"render próprio sem linha worker e alguém esperando no portão ({Said(ownLocalQueue)})",
            ownLocalQueue is { GateOwner: "Ana", GateOutside: true } && Said(ownLocalQueue) == "ANA | Render fora da fila · Fila: Luna");
        var ownTurn = Read($"me Ana\nactive Ana {T - 128}\n", Ffmpeg);
        yield return ($"com a vez do portão, o render do leitor é o do portão, não fica por fora ({Said(ownTurn)})",
            ownTurn is { GateOwner: "Ana", GateOutside: false, GateOutsiders.Count: 0, Task.Process: "fila" } && Said(ownTurn) == "ANA | Render · 2min");
        var othersTurn = Read($"me Ana\nactive Luna {T - 128}\n", Ffmpeg);
        yield return ($"a vez de outra pessoa continua mandando no cartão ({Said(othersTurn)})", othersTurn is { GateOwner: "Luna", GateOutside: false } && Said(othersTurn) == "LUNA | Render · 2min");
        yield return ("carga pesada do leitor (não é render) e Mac sem portão: ninguém é nomeado",
            heavyAlone is { GateOwner: null, GateOutside: false } && alone is { GateOwner: null, GateOutside: false } && !MacMonitor.OwnOutside(null, null, alone.Task)
            && MacMonitor.OwnOutside(null, "Ana", alone.Task) && !MacMonitor.OwnOutside("Luna", "Ana", alone.Task) && !MacMonitor.OwnOutside(null, "Ana", heavyAlone.Task) && !MacMonitor.OwnOutside(null, "Ana", null));

        // ---- the gate's turn + a worker
        var sameOwner = Read($"me Alex\nactive Luna {T - 128}\nworker Luna {T - 120} ffmpeg\n");
        yield return ($"o ffmpeg de quem tem a vez é o render do portão, não se repete ({Said(sameOwner)})",
            sameOwner is { GateOwner: "Luna", GateOutside: false, GateAlso.Count: 0, GateOutsiders.Count: 0, Task.Process: "fila" } && Said(sameOwner) == "LUNA | Render · 2min");
        var both = Read($"me Alex\nactive Luna {T - 128}\nworker Luna {T - 120} ffmpeg\nworker Alex {T - 300} blender\nwait Bia\n", BlenderOpen + " -b cena.blend -a");
        yield return ($"a vez do portão manda; quem renderiza por fora vem depois ({Said(both)})",
            both is { GateOwner: "Luna", GateOutside: false, Task: { Label: "Render · Luna", Process: "fila" } } && both.Task.Since == DateTimeOffset.FromUnixTimeSeconds(T - 128)
            && both.GateAlso.SequenceEqual(["Alex"]) && both.GateOutsiders.SequenceEqual(["Alex"]) && both.GateQueue.SequenceEqual(["Bia"]) && Said(both) == "LUNA | Também: Alex");
        var bothText = both is null ? "" : MacMonitor.Describe(new MacState(true, both, Now, null));
        yield return ("texto da leitura: quem está fora da fila e a fila, as duas linhas", bothText.Contains("Fora da fila · Alex", StringComparison.Ordinal) && bothText.Contains("Fila de renderização · Bia", StringComparison.Ordinal));
        var bothProgress = Read($"active Luna {T - 130}\n{progress}\nworker Alex {T - 300} blender\n");
        yield return ($"a vez com progresso e alguém por fora ({Said(bothProgress)})", bothProgress is { GateOwner: "Luna", Task.Progress: 0.7 } && Said(bothProgress) == "LUNA 70% | Também: Alex");
        var workerFirst = Read($"worker Alex {T - 300} blender\nactive Luna {T - 128}\n");
        yield return ("a ordem das linhas não muda quem tem a vez", workerFirst is { GateOwner: "Luna", GateOutside: false } && workerFirst.GateAlso.SequenceEqual(["Alex"]));

        // ---- several workers
        var two = Read($"me Ana\nworker Ana {T - 192} ffmpeg\nworker Bruno {T - 900} blender\n", Ffmpeg);
        yield return ($"dois por fora: o mais antigo primeiro, o outro como na fila ({Said(two)})",
            two is { GateOwner: "Bruno", GateOutside: true, Task: { Label: "Render · Bruno", Process: "Blender", Title: null, Progress: null } }
            && two.GateAlso.SequenceEqual(["Ana"]) && two.GateOutsiders.SequenceEqual(["Bruno", "Ana"]) && Said(two) == "BRUNO | Também: Ana");
        var twoByOther = Read($"me Bruno\nworker Bruno {T - 900} blender\nworker Ana {T - 192} ffmpeg\n", BlenderOpen + " -b cena.blend -a");
        yield return ($"dois por fora, lido pela outra conta: o mesmo rodapé ({Said(twoByOther)})", Said(two) == Said(twoByOther)
            && twoByOther is { GateOwner: "Bruno", Task: { Process: "Blender", Label: "Renderizando" } } && twoByOther.GateAlso.SequenceEqual(["Ana"]));
        var twice = Read($"me Ana\nworker Bruno {T - 100} ffmpeg\nworker Bruno {T - 700} blender\nworker bruno {T - 50} ffmpeg\n");
        yield return ("dois motores da mesma pessoa: uma linha só, desde o mais antigo", twice is { GateOwner: "Bruno", GateAlso.Count: 0, Task.Process: "Blender" } && twice.Task.Since == DateTimeOffset.FromUnixTimeSeconds(T - 700));
        var three = Read($"me Ana\nworker Bia {T - 60} ffmpeg\nworker Bruno {T - 900} blender\nworker Alex {T - 300} ffmpeg\n");
        yield return ($"três por fora ({Said(three)})", three is { GateOwner: "Bruno" } && three.GateAlso.SequenceEqual(["Alex", "Bia"]) && Said(three) == "BRUNO | Também: Alex +1");
        var hidden = Read($"me Ana\nworker Bruno {T - 480} ffmpeg\n", Headless);
        yield return ($"render do leitor por uma ferramenta que o Mac não lista (Chrome headless) não some do próprio cartão ({Said(hidden)})",
            hidden is { GateOwner: "Bruno", Task.Label: "Render · Bruno" } && hidden.GateAlso.SequenceEqual(["Ana"]) && Said(hidden) == "BRUNO | Também: Ana");
        var many = Read("me Ana\n" + string.Concat(Enumerable.Range(1, 12).Select(i => $"worker P{i} {T - 1000 + i} ffmpeg\n")));
        yield return ($"linhas demais: só {MacMonitor.MaxWorkers} são lidas", many is { GateOwner: "P1" } && many.GateAlso.Count == MacMonitor.MaxWorkers - 1);

        // ---- a reading that misses a worker (its engine under the cut at that instant): it stays, on both cards
        {
            var bruno = $"me Ana\nworker Bruno {T - 480} blender\n";
            bool Kept(PcSnapshot? pc) => pc is { GateOwner: "Bruno", GateOutside: true, GateAlso.Count: 0, Verdict: PcVerdict.Rendering, Task: { Label: "Render · Bruno", Process: "Blender", Title: null, Progress: null } }
                && pc.Task.Since == DateTimeOffset.FromUnixTimeSeconds(T - 480);
            bool Memory(HashSet<string> set) => set.Any(k => k.StartsWith("worker:", StringComparison.Ordinal));
            var r1 = Read(bruno, 0, [], out var m1);
            var r2 = Read("me Ana\n", 7, m1, out var m2);
            var r3 = Read("me Ana\n", 14, m2, out var m3);
            var r4 = Read("me Ana\n", 21, m3, out var m4);
            yield return ($"motor abaixo do corte numa leitura: a outra conta continua aparecendo como quem renderiza ({Said(r2)})", Kept(r1) && Kept(r2) && Said(r2) == Said(r1) && Said(r2) == "BRUNO | Render fora da fila · 8min");
            yield return ($"fica por {MacMonitor.HoldReadings} leituras; na seguinte o Mac está livre e nada fica lembrado", Kept(r3) && Memory(m3) && Quiet(r4) && !Memory(m4) && Quiet(Read("me Ana\n", 28, m4, out _)));
            var far2 = Read("me Ana\n", 62, m1, out var f2);
            yield return ($"painel escondido (uma leitura por minuto): uma leitura só, nunca além de {MacMonitor.HoldSeconds} s",
                Kept(far2) && Quiet(Read("me Ana\n", 124, f2, out _)) && Quiet(Read("me Ana\n", MacMonitor.HoldSeconds + 1, m1, out _)) && Kept(Read("me Ana\n", MacMonitor.HoldSeconds, m1, out _)));
            var back = Read(bruno, 14, m2, out var b1);
            var back2 = Read("me Ana\n", 21, b1, out var b2);
            var back3 = Read("me Ana\n", 28, b2, out var b3);
            yield return ("listado de novo, a contagem recomeça", Kept(back) && Kept(back2) && Kept(back3) && Quiet(Read("me Ana\n", 35, b3, out _)));
            var again = Read($"me Ana\nworker Bruno {T - 3} blender\n", 7, m1, out var a1);
            yield return ("motor reaberto: vale o início novo, o lembrado não volta", again is { GateOwner: "Bruno", GateAlso.Count: 0, Task: not null }
                && again.Task.Since == DateTimeOffset.FromUnixTimeSeconds(T - 3) && a1.Count(k => k.StartsWith("worker:", StringComparison.Ordinal)) == 1);
            var heldTurn = Read($"me Ana\nactive Luna {T - 128}\n", 7, m1, out _);
            yield return ("a vez do portão manda também sobre um motor lembrado", heldTurn is { GateOwner: "Luna", GateOutside: false, Task.Process: "fila" } && heldTurn.GateAlso.SequenceEqual(["Bruno"]));
            yield return ("quem entrou no portão não fica também por fora", Read($"me Ana\nactive Bruno {T - 2}\n", 7, m1, out _) is { GateOwner: "Bruno", GateOutside: false, GateAlso.Count: 0, GateOutsiders.Count: 0 });
            var joined = Read($"me Ana\nworker Ana {T - 100} ffmpeg\n", 7, m1, out _, Ffmpeg);
            yield return ("lembrado e listado juntos: o mais antigo primeiro, como sempre", joined is { GateOwner: "Bruno", GateOutside: true } && joined.GateAlso.SequenceEqual(["Ana"]));

            // The case of the review: Ana's Blender renders in the background outside the gate and, at one reading,
            // is at 60% of a core. His own card keeps it (Detect); Bruno's must say the same, by the name.
            const string render = " -b cena.blend -a", app = " /Applications/Blender.app/Contents/MacOS/Blender";
            var row = $"worker Ana {T - 600} blender\n";
            var mine1 = Read("me Ana\n" + row, 0, [], out var mineSeen, "  900 450.0 2048000   10:00" + app + render);
            var hers1 = Read("me Bruno\n" + row, 0, [], out var hersSeen);
            var mine2 = Read("me Ana\n", 7, mineSeen, out _, "  900  60.0 2048000   10:07" + app + render);
            var hers2 = Read("me Bruno\n", 7, hersSeen, out _);
            yield return ($"Blender do Ana a 60% numa leitura: os dois cartões continuam dizendo o mesmo ({Said(mine2)} / {Said(hers2)})",
                Said(mine1) == Said(hers1) && Said(mine2) == Said(hers2) && Said(mine2) == "ANA | Render fora da fila · 10min"
                && mine2 is { GateOwner: "Ana", GateOutside: true, Verdict: PcVerdict.Rendering, Task: { Label: "Renderizando", Process: "Blender", Title: "cena" } }
                && hers2 is { GateOwner: "Ana", GateOutside: true, Verdict: PcVerdict.Rendering, Task: { Label: "Render · Ana", Process: "Blender", Title: null, Progress: null } });
            yield return ("sem a memória, a mesma leitura deixava a outra conta ver o Mac livre (o que a memória conserta)", Quiet(Read("me Bruno\n", 7, [], out _)));

            // The memory is read back as strictly as a row of the script.
            var forged = new HashSet<string>
            {
                $"worker:Bru/no:ffmpeg:{T - 60}:{T}:0", $"worker:Bruno Silva:ffmpeg:{T - 60}:{T}:0", $"worker:Bruno:remotion:{T - 60}:{T}:0", $"worker:Bruno:FFMPEG:{T - 60}:{T}:0",
                $"worker:Bruno:ffmpeg:{T + 3600}:{T}:0", $"worker:Bruno:ffmpeg:-{T - 60}:{T}:0", $"worker:Bruno:ffmpeg:{T - 400L * 86400}:{T}:0", $"worker:Bruno:ffmpeg:{T - 60}:{T + 600}:0",
                $"worker:Bruno:ffmpeg:{T - 60}:{T - MacMonitor.HoldSeconds - 1}:0", $"worker:Bruno:ffmpeg:{T - 60}:agora:0", $"worker:Bruno:ffmpeg:{T - 60}:{T}:-1", $"worker:Bruno:ffmpeg:{T - 60}:{T}:{MacMonitor.HoldReadings}",
                $"worker:Bruno:ffmpeg:{T - 60}:{T}:x", $"worker:Bruno:ffmpeg:{T - 60}:{T}:0:/Users/demo/Exemplo/video-final.mp4", $"worker:Bruno:ffmpeg:{T - 60}:{T}", $"Worker:Bruno:ffmpeg:{T - 60}:{T}:0",
                $"worker Bruno {T - 60} ffmpeg", "worker:", "worker:::::", "ffmpeg:4321", "heavy:900",
            };
            yield return ("memória malformada (nome, motor, hora, contagem, campos a mais) não vira render", Quiet(Read("me Ana\n", 0, forged, out var f1)) && !Memory(f1));
            var crowd = Enumerable.Range(1, 12).Select(i => $"worker:P{i:00}:ffmpeg:{T - 1000 + i}:{T}:0").ToHashSet();
            var held = Read("me Ana\n", 7, crowd, out var c1);
            yield return ($"memória demais: só {MacMonitor.MaxWorkers} voltam", held is { GateOwner: "P01" } && held.GateAlso.Count == MacMonitor.MaxWorkers - 1 && c1.Count == MacMonitor.MaxWorkers);
            yield return ("a memória dos processos do leitor (Detect) segue no mesmo conjunto", mineSeen.Contains("Blender:900") && mineSeen.Contains($"worker:Ana:blender:{T - 600}:{T}:0") && mineSeen.Count == 2);
        }

        // ---- malformed rows: none of them is a worker
        var bad = new List<string>();
        foreach (var row in new[]
                 {
                     // name
                     $"worker Bru/no {T - 60} ffmpeg", $"worker ../../etc {T - 60} ffmpeg", $"worker Brúno {T - 60} ffmpeg", $"worker {new string('a', 33)} {T - 60} ffmpeg",
                     $"worker Bru\u0007no {T - 60} ffmpeg", $"worker Bruno\u0000 {T - 60} ffmpeg", $"worker Bru\u001b[31mno {T - 60} ffmpeg", $"worker Bruno\u00a0Silva {T - 60} ffmpeg",
                     $"worker Bruno;rm {T - 60} ffmpeg", $"worker $(id) {T - 60} ffmpeg", $"worker <b>Bruno</b> {T - 60} ffmpeg", $"worker {T - 60} ffmpeg",
                     // engine
                     $"worker Bruno {T - 60} remotion", $"worker Bruno {T - 60} FFMPEG", $"worker Bruno {T - 60} ffmpegx", $"worker Bruno {T - 60} ffmpeg;rm", $"worker Bruno {T - 60} /usr/bin/ffmpeg",
                     $"worker Bruno {T - 60} ffmpeg\tx", $"worker Bruno {T - 60}",
                     // time
                     $"worker Bruno {T + 3600} ffmpeg", "worker Bruno 0 ffmpeg", $"worker Bruno -{T - 60} ffmpeg", $"worker Bruno +{T - 60} ffmpeg", "worker Bruno 1e9 ffmpeg",
                     $"worker Bruno {T - 60}.5 ffmpeg", "worker Bruno 0x6A0B0C0D ffmpeg", "worker Bruno 99999999999999999999 ffmpeg", $"worker Bruno {T - 400L * 86400} ffmpeg", "worker Bruno agora ffmpeg",
                     $"worker Bruno {T - 60}\u0000 ffmpeg", "worker Bruno 1 ffmpeg",
                     // extra fields, other separators, other words
                     $"worker Bruno {T - 60} ffmpeg /Users/demo/Exemplo/video-final.mp4", $"worker Bruno Silva {T - 60} ffmpeg", $"worker Bruno {T - 60} ffmpeg blender",
                     $"worker\tBruno\t{T - 60}\tffmpeg", $"Worker Bruno {T - 60} ffmpeg", $"workers Bruno {T - 60} ffmpeg", $"\u001b[2Jworker Bruno {T - 60} ffmpeg", $"worker,Bruno,{T - 60},ffmpeg",
                     $"active Bruno {T - 60} ffmpeg", $"me Bruno {T - 60} ffmpeg",
                 })
            if (!Quiet(Read("me Ana\n" + row + "\n"))) bad.Add(row.Replace('\t', '→').Replace("\u0000", "\\0").Replace("\u001b", "\\e").Replace("\u0007", "\\a"));
        yield return ($"linhas malformadas (nome, motor, hora, campos a mais, injeção) não viram render{(bad.Count > 0 ? " · " + string.Join(" ¦ ", bad) : "")}", bad.Count == 0);
        var mixed = Read($"me Ana\nworker Bruno {T - 60} ffmpeg /Users/demo/Exemplo/video-final.mp4\nworker Alex {T - 300} blender\nlixo\nworker Bia {T + 9000} ffmpeg\n");
        var mixedText = mixed is null ? "" : MacMonitor.Describe(new MacState(true, mixed, Now, null)) + Said(mixed);
        yield return ("uma linha boa entre as ruins é lida; das ruins nada aparece (nem caminho, nem nome)", mixed is { GateOwner: "Alex", GateAlso.Count: 0 }
            && !mixedText.Contains("Bruno", StringComparison.Ordinal) && !mixedText.Contains("Cliente", StringComparison.Ordinal) && !mixedText.Contains("Bia", StringComparison.Ordinal));
        yield return ("hora: até 90 s do relógio do Mac adiantado vale; um ano atrás, não",
            MacMonitor.Worker(["worker", "Bruno", (T + 60).ToString(), "ffmpeg"], Now) is { Who: "Bruno", Engine: "ffmpeg" } && MacMonitor.Worker(["worker", "Bruno", (T + 91).ToString(), "ffmpeg"], Now) is null
            && MacMonitor.Worker(["worker", "Bruno", (T - 365L * 86400).ToString(), "blender"], Now) is { Engine: "blender" } && MacMonitor.Worker(["worker", "Bruno", (T - 367L * 86400).ToString(), "blender"], Now) is null);
        yield return ("nome: letras, números, hífen e sublinhado, até 32", MacMonitor.GateName("joao-silva_2") && MacMonitor.GateName(new string('a', 32)) && !MacMonitor.GateName("") && !MacMonitor.GateName("a b")
            && !MacMonitor.GateName("a.b") && MacMonitor.Worker(["worker", "a.b", (T - 60).ToString(), "ffmpeg"], Now) is null && MacMonitor.Worker(["worker", "Bruno", (T - 60).ToString(), "ffmpeg", "x"], Now) is null);
        yield return ("\"me\" com campos a mais não vale: o motor do leitor aparece como o de qualquer um", Read($"me Ana x\nworker Ana {T - 192} ffmpeg\n", Ffmpeg) is { GateOwner: "Ana", Task.Label: "Render · Ana" });

        // ---- an alert's precedence
        var alert = new PcAlert("gpu-temp", "GPU quente", "GPU a 97°C há 2 min");
        yield return ("um alerta continua tomando a linha", other is not null && TaskFooter.Gate(TaskFooter.Compose(other.Task, alert, Now, null), other with { Alerts = [alert] }, Now) is null);

        // ---- the Mac's script: what it asks of the system and what it prints
        const string script = MacMonitor.Script;
        yield return ("script: de todos os usuários, só uid, CPU, início e nome do programa (nunca argumentos)",
            script.Split("'/bin/ps','-A','-o','").Skip(1).All(x => x.StartsWith("uid=,pcpu=,lstart=,comm='", StringComparison.Ordinal) || x.StartsWith("pid=,uid=,lstart='", StringComparison.Ordinal))
            && script.Split("'/bin/ps','-A'").Length == 3 && !script.Contains("ps -A", StringComparison.Ordinal) && !script.Contains("ps aux", StringComparison.Ordinal));
        yield return ("script: a lista de processos com argumentos é só a do próprio usuário",
            script.Split("args=").Length == 3 && script.Split("ps -U \"$(id -un)\" -o pid=,pcpu=,rss=,etime=,args=").Length == 3);
        yield return ("script: a linha que cruza entre contas é \"worker <quem> <início> <motor>\", com motor ffmpeg ou blender",
            script.Contains("print('worker',who,born,engine)", StringComparison.Ordinal) && script.Split("print('worker'").Length == 2
            && script.Contains("if engine not in ('ffmpeg','blender'):continue", StringComparison.Ordinal) && script.Contains("print('me',me)", StringComparison.Ordinal));
        // the reader's own card keeps a quiet ffmpeg; the row of the other account must not ask more.
        yield return ("script: ffmpeg a partir de 5% de CPU ou com dez segundos de vida; Blender a partir de um núcleo inteiro",
            script.Contains("if not (cpu>=100 if engine=='blender' else cpu>=5 or now-born>=10):continue", StringComparison.Ordinal)
            && script.Contains("if not cpu>=0 or not 0<born<=now+1:continue", StringComparison.Ordinal));
        var listed = Listed(("ffmpeg", "812.5", 600), ("ffmpeg", "4.9", 600), ("ffmpeg", "0.0", 600), ("ffmpeg", "4.9", 3), ("ffmpeg", "5.0", 3), ("Blender", "99.9", 600),
            ("Blender", "100.0", 600), ("Blender", "100.0", 3), ("ffmpeg", "nan", 600), ("ffmpeg", "50.0", -3600), ("remotion", "800.0", 600));
        yield return ("script rodado pelo python3 do Mac: ffmpeg parado conta depois de dez segundos (antes, só com 5%); Blender, só com 100%; lixo e hora futura, nunca"
            + (listed is null ? " (sem python3 aqui: vale só o texto)" : " · " + listed), listed is null or "11101011000");
        // every call of the script, not the first three (the fourth, sysctl, had no limit).
        var (calls, untimed) = ExternalCalls(script);
        yield return ($"script: quem não participa do portão não recebe linha nenhuma; toda chamada externa ({calls}) tem limite de tempo{(untimed.Count > 0 ? " · sem limite: " + string.Join(" ¦ ", untimed) : "")}",
            script.IndexOf("if me is None:return", StringComparison.Ordinal) is > 0 and var gateOnly && gateOnly < script.IndexOf("uid=,pcpu=,lstart=,comm=", StringComparison.Ordinal)
            && calls > 0 && untimed.Count == 0);
        const string sysctl = "['/usr/sbin/sysctl','-n','machdep.cpu.brand_string'],text=True,timeout=2)";
        var unbound = ExternalCalls(script.Replace(sysctl, sysctl.Replace(",timeout=2", "")));
        yield return ("script: a chamada do sysctl sem limite (como estava) reprova a verificação",
            script.Split(sysctl).Length == 2 && unbound.Calls == calls && unbound.Untimed.Count == 1 && unbound.Untimed[0].Contains("sysctl", StringComparison.Ordinal));
        bool Fails(string python) => ExternalCalls("import subprocess,os\n" + python + "\n") is { Calls: > 0, Untimed.Count: > 0 };
        yield return ("script: uma chamada nova sem limite reprova (check_output, run, Popen, os.system, apelido do módulo, limite só no texto, None ou zero)",
            ExternalCalls("import subprocess\nx=subprocess.check_output(['a'],text=True,timeout=2)\ntry:subprocess.run(['a',\n'b'],\n timeout=30)\nexcept subprocess.SubprocessError:pass\n") is { Calls: 2, Untimed.Count: 0 }
            && Fails("subprocess.check_output(['a'],text=True)") && Fails("subprocess.run(['a'])") && Fails("p=subprocess.Popen(['a'])") && Fails("subprocess.Popen(['a'],timeout=2)")
            && Fails("os.system('a')") && Fails("os.popen('a').read()") && Fails("subprocess.getoutput('a')") && Fails("subprocess.run(['a','timeout=2'])") && Fails("subprocess.run(['a'],timeout=None)")
            && Fails("subprocess.run(['a'],timeout=0)") && Fails("go=subprocess.run\ngo(['a'])") && Fails("import subprocess as sp\nsp.run(['a'])") && Fails("from subprocess import run\nrun(['a'])")
            && ExternalCalls("import os\nos.open('a',os.O_RDONLY)\nos.getuid()\n") is { Calls: 0, Untimed.Count: 0 });
    }
}
