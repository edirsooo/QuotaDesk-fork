using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace QuotaDesk.Desktop;

/// <summary>
/// "--selftest arquivo [--home pasta-de-exemplo]": checks the pieces that can be checked without a screen and without
/// touching the user's files (everything is done in a folder made for the run). One line per check, "OK" or "FAIL";
/// the exit code is the number of failures.
/// </summary>
internal static class SelfTest
{
    private static readonly List<string> Lines = [];
    private static int _failures;

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (!ok) _failures++;
        Lines.Add((ok ? "OK   " : "FAIL ") + name + (detail is { Length: > 0 } && !ok ? " — " + detail : ""));
    }

    private static void Group(string name, Action body)
    {
        try { body(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Check(name + ": exceção", false, ex.GetType().Name + ": " + ex.Message); }
    }

    public static int Run(string report, string? sampleHome)
    {
        Lines.Clear();
        _failures = 0;
        // Nothing of this run may land in the user's own data folder (not even a line of the error log).
        HostSystem.ReadOnly = true;
        var work = Path.Combine(Path.GetTempPath(), "quotadesk-autoteste-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(work);
        try
        {
            PanelModel? sample = null;
            if (sampleHome is not null && Directory.Exists(sampleHome))
                sample = Task.Run(() => Board.SampleAsync(sampleHome, null)).GetAwaiter().GetResult();

            Group("Linha de status", () => ConnectChecks(Path.Combine(work, "claude")));
            Group("Início automático", AutostartChecks);
            if (OperatingSystem.IsLinux()) Group("Caminho do início automático", () => LinuxAutostartPathCheck(work));
            Group("Instância única", () => InstanceChecks(Path.Combine(work, "instancia")));
            Group("Regras do painel", PanelChecks);
            Group("Desenho", () => DrawingChecks(sample));
            Group("Início automático no modo de exemplo", () => AutostartLockChecks(Path.Combine(work, "autostart")));
            Group("Abertura", () => OpeningChecks(Path.Combine(work, "abertura"), Environment.GetEnvironmentVariable("QUOTADESK_TEST_SCREENSHOTS")));
            Group("Módulos", () => ModuleSeamChecks(Path.Combine(work, "seams"), sample));
            foreach (var module in Modules.All)
            {
                var id = module.Id;
                var dir = Path.Combine(work, "mod-" + id);
                Directory.CreateDirectory(dir);
                Group($"Módulo {id}", () => module.SelfTest(new ModuleChecks(id, Check, dir, sample)));
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        Lines.Insert(0, $"QuotaDesk (macOS/Linux) · autoteste · {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier} · {Lines.Count} verificações · FAIL {_failures}");
        var path = Path.GetFullPath(report);
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        File.WriteAllLines(path, Lines, new UTF8Encoding(false));
        Console.WriteLine(Lines[0]);
        foreach (var line in Lines.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal))) Console.WriteLine(line);
        return _failures;
    }

    // ---------------------------------------------------------------- Claude Code: settings.json

    private static void ConnectChecks(string root)
    {
        var now = new DateTime(2026, 12, 1, 10, 20, 30);
        var data = Path.Combine(root, "dados com espaço");

        // 1. No .claude folder: nothing is created.
        var none = Path.Combine(root, "sem-pasta", ".claude");
        Check("statusLine: sem a pasta .claude é 'NoClaudeFolder'", ClaudeConnect.Check(none, data).State == ClaudeConnect.State.NoClaudeFolder);
        Check("statusLine: sem a pasta .claude não conecta nem cria nada",
            !ClaudeConnect.Connect(none, data, now).Ok && !Directory.Exists(none) && !Directory.Exists(data));

        // 2. Folder without settings.json: the file is created with the entry alone, and there is nothing to copy.
        var fresh = Path.Combine(root, "novo", ".claude");
        Directory.CreateDirectory(fresh);
        Check("statusLine: sem settings.json é 'NotConnected'", ClaudeConnect.Check(fresh, data).State == ClaudeConnect.State.NotConnected);
        var first = ClaudeConnect.Connect(fresh, data, now);
        var script = ClaudeConnect.ScriptPath(data);
        Check("statusLine: conecta criando o arquivo", first.Ok && first.Backup is null, first.Message);
        Check("statusLine: depois de conectar é 'Connected'", ClaudeConnect.Check(fresh, data).State == ClaudeConnect.State.Connected);
        Check("statusLine: script gravado sem CR e com #!/bin/sh",
            File.Exists(script) && File.ReadAllText(script).StartsWith("#!/bin/sh\n", StringComparison.Ordinal) && !File.ReadAllText(script).Contains('\r'));
        if (!OperatingSystem.IsWindows())
            Check("statusLine: script com permissão de execução", (File.GetUnixFileMode(script) & UnixFileMode.UserExecute) != 0);
        var created = JsonNode.Parse(File.ReadAllText(Path.Combine(fresh, "settings.json")))!.AsObject();
        Check("statusLine: comando é sh com o caminho entre aspas simples",
            created["statusLine"]?["type"]?.GetValue<string>() == "command" && created["statusLine"]?["command"]?.GetValue<string>() == $"sh '{script}'");

        // 3. Settings with other things and another status line: everything else stays, a copy is made first.
        var full = Path.Combine(root, "cheio", ".claude");
        Directory.CreateDirectory(full);
        var settings = Path.Combine(full, "settings.json");
        const string original = """
            {
              "model": "opus",
              "permissions": { "allow": ["Bash(ls:*)", "Read"], "deny": [] },
              "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "echo fim" } ] } ] },
              "statusLine": { "type": "command", "command": "minha-linha --cor", "padding": 2 },
              "env": { "NOME": "ação" }
            }
            """;
        File.WriteAllText(settings, original, new UTF8Encoding(false));
        var before = ClaudeConnect.Check(full, data);
        Check("statusLine: outra linha de status é 'OtherStatusLine' e mostra o comando",
            before.State == ClaudeConnect.State.OtherStatusLine && before.OtherCommand == "minha-linha --cor");
        var second = ClaudeConnect.Connect(full, data, now);
        Check("statusLine: conecta sobre ajustes existentes", second.Ok, second.Message);
        Check("statusLine: cópia feita antes, idêntica ao original",
            second.Backup is { } copy && Path.GetFileName(copy) == "settings.json.quotadesk-20261201-102030" && File.ReadAllText(copy) == original);
        var merged = JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        Check("statusLine: as outras chaves ficaram como estavam",
            merged["model"]?.GetValue<string>() == "opus" && merged["permissions"]?["allow"]?.AsArray().Count == 2 &&
            merged["hooks"]?["Stop"]?[0]?["hooks"]?[0]?["command"]?.GetValue<string>() == "echo fim" && merged["env"]?["NOME"]?.GetValue<string>() == "ação");
        Check("statusLine: a entrada existente manteve o que tinha a mais (padding)",
            merged["statusLine"]?["padding"]?.GetValue<int>() == 2 && merged["statusLine"]?["command"]?.GetValue<string>() == ClaudeConnect.Command(script));
        Check("statusLine: acentos gravados como texto, sem \\u", File.ReadAllText(settings).Contains("ação", StringComparison.Ordinal));
        Check("statusLine: nenhum arquivo temporário sobrou", !File.Exists(settings + ".quotadesk-tmp"));

        // 4. A second change in the same second keeps both copies.
        var again = ClaudeConnect.Connect(full, data, now);
        Check("statusLine: segunda cópia no mesmo segundo não sobrescreve a primeira",
            again.Ok && again.Backup is { } other && other.EndsWith("-2", StringComparison.Ordinal) && File.ReadAllText(second.Backup!) == original);

        // 5. Disconnecting removes only the entry.
        var off = ClaudeConnect.Disconnect(full, data, now.AddSeconds(5));
        var after = JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        Check("statusLine: desconectar tira só a entrada", off.Ok && after["statusLine"] is null && after["model"]?.GetValue<string>() == "opus" && after["hooks"] is not null, off.Message);
        Check("statusLine: desconectar de novo não mexe em nada", !ClaudeConnect.Disconnect(full, data, now.AddSeconds(9)).Ok);

        // 6. A file that is not valid JSON is left byte for byte as it was.
        var broken = Path.Combine(root, "quebrado", ".claude");
        Directory.CreateDirectory(broken);
        var brokenFile = Path.Combine(broken, "settings.json");
        File.WriteAllText(brokenFile, "{ \"model\": ", new UTF8Encoding(false));
        Check("statusLine: JSON inválido é 'Unreadable'", ClaudeConnect.Check(broken, data).State == ClaudeConnect.State.Unreadable);
        Check("statusLine: JSON inválido não é alterado",
            !ClaudeConnect.Connect(broken, data, now).Ok && File.ReadAllText(brokenFile) == "{ \"model\": " && Directory.GetFiles(broken).Length == 1);

        // 7. A settings file that is a list, not an object.
        File.WriteAllText(brokenFile, "[1, 2]", new UTF8Encoding(false));
        Check("statusLine: ajustes que não são um objeto não são alterados", !ClaudeConnect.Connect(broken, data, now).Ok && File.ReadAllText(brokenFile) == "[1, 2]");

        // 7b. Comments or trailing commas are refused instead of silently stripping user comments on write.
        foreach (var (kind, text, expectedHint) in new[]
                 {
                     ("comentário //", "{\n  // nota pessoal\n  \"model\": \"opus\"\n}", "comentários"),
                     ("comentário /* */", "{ /* nota */ \"model\": \"opus\" }", "comentários"),
                     ("vírgula sobrando", "{ \"model\": \"opus\", }", "vírgula sobrando")
                 })
        {
            File.WriteAllText(brokenFile, text, new UTF8Encoding(false));
            var st = ClaudeConnect.Check(broken, data);
            Check($"statusLine: {kind} é recusado e mantém arquivo intacto byte a byte",
                st.State == ClaudeConnect.State.Unreadable &&
                (st.Problem?.Contains(expectedHint, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !ClaudeConnect.Connect(broken, data, now).Ok &&
                !ClaudeConnect.Disconnect(broken, data, now).Ok &&
                File.ReadAllText(brokenFile) == text &&
                Directory.GetFiles(broken).Length == 1,
                st.State + " · " + st.Problem);
        }

        // 8. 01/12/2026: a key written twice, which Claude Code accepts. It used to surface as an exception far from the
        // reading and take the app down; now it is a problem said in the window and the file stays byte for byte.
        foreach (var (where, text, key) in new[]
                 {
                     ("na raiz", "{\"model\":\"a\",\"model\":\"b\"}", "model"),
                     ("dentro de statusLine", "{\"statusLine\":{\"type\":\"command\",\"command\":\"x\",\"command\":\"y\"}}", "command"),
                     ("dentro de uma lista", "{\"hooks\":[{\"a\":1},{\"b\":1,\"b\":2}]}", "b")
                 })
        {
            File.WriteAllText(brokenFile, text, new UTF8Encoding(false));
            var repeated = ClaudeConnect.Check(broken, data);
            Check($"statusLine: chave repetida {where} é 'Unreadable' e diz qual",
                repeated.State == ClaudeConnect.State.Unreadable && repeated.Problem == $"a chave \"{key}\" aparece duas vezes", repeated.State + " · " + repeated.Problem);
            Check($"statusLine: chave repetida {where}: nem conectar nem desconectar alteram o arquivo",
                !ClaudeConnect.Connect(broken, data, now).Ok && !ClaudeConnect.Disconnect(broken, data, now).Ok &&
                File.ReadAllText(brokenFile) == text && Directory.GetFiles(broken).Length == 1);
        }
        // The same key in two different objects is not a repetition.
        File.WriteAllText(brokenFile, "{\"a\":{\"x\":1},\"b\":{\"x\":2},\"c\":[{\"x\":3},{\"x\":4}]}", new UTF8Encoding(false));
        Check("statusLine: a mesma chave em objetos diferentes não é repetição", ClaudeConnect.Check(broken, data).State == ClaudeConnect.State.NotConnected);
        // A "statusLine" that is not an object, or whose command is not a text: not connected, and no exception.
        File.WriteAllText(brokenFile, "{\"statusLine\":\"texto\"}", new UTF8Encoding(false));
        var odd = ClaudeConnect.Check(broken, data).State == ClaudeConnect.State.NotConnected;
        File.WriteAllText(brokenFile, "{\"statusLine\":{\"command\":123}}", new UTF8Encoding(false));
        Check("statusLine: entrada que não é objeto, ou comando que não é texto, é 'NotConnected'", odd && ClaudeConnect.Check(broken, data).State == ClaudeConnect.State.NotConnected);

        // 9. 01/12/2026: the look the panel takes once a minute: a check that fails costs the offer, never the app.
        Check("painel: conferência dos ajustes que falha não oferece a conexão (e não derruba o app)", !Board.Offer(() => throw new InvalidOperationException("teste")));
        Check("painel: não conectado ou ajustes ilegíveis oferecem a conexão (a janela diz o problema)",
            Board.Offer(() => ClaudeConnect.Check(broken, data)) && Board.Offer(() => new ClaudeConnect.Status(ClaudeConnect.State.Unreadable, "", "")));
        Check("painel: conectado não oferece a conexão", !Board.Offer(() => ClaudeConnect.Check(fresh, data)));

        Check("statusLine: apóstrofo no caminho é escapado para o sh", ClaudeConnect.Command("/home/d'avila/x.sh") == @"sh '/home/d'\''avila/x.sh'");
    }

    // ---------------------------------------------------------------- start with the system

    private static void AutostartChecks()
    {
        Check("início: macOS usa ~/Library/LaunchAgents",
            Autostart.FilePath("/Users/ana", true, null).Replace('\\', '/') == "/Users/ana/Library/LaunchAgents/com.quotadesk.desktop.plist");
        Check("início: Linux usa ~/.config/autostart",
            Autostart.FilePath("/home/ana", false, null).Replace('\\', '/') == "/home/ana/.config/autostart/quotadesk.desktop");
        Check("início: Linux respeita XDG_CONFIG_HOME absoluto",
            Autostart.FilePath("/home/ana", false, Path.GetFullPath(Path.Combine(Path.GetTempPath(), "cfg"))).Replace('\\', '/')
                .EndsWith("/cfg/autostart/quotadesk.desktop", StringComparison.Ordinal));
        Check("início: XDG_CONFIG_HOME relativo é ignorado",
            Autostart.FilePath("/home/ana", false, "cfg").Replace('\\', '/') == "/home/ana/.config/autostart/quotadesk.desktop");

        var plist = Autostart.MacPlist("/Applications/Meus & Apps/QuotaDesk.app/Contents/MacOS/QuotaDesk");
        Check("início: plist com rótulo, programa escapado e --oculto",
            plist.Contains("<string>com.quotadesk.desktop</string>", StringComparison.Ordinal) &&
            plist.Contains("<string>/Applications/Meus &amp; Apps/QuotaDesk.app/Contents/MacOS/QuotaDesk</string>", StringComparison.Ordinal) &&
            plist.Contains("<string>--oculto</string>", StringComparison.Ordinal) && plist.Contains("<key>RunAtLoad</key>", StringComparison.Ordinal));
        Check("início: plist sem CR e é XML válido", !plist.Contains('\r') && ParsesAsXml(plist));

        var entry = Autostart.LinuxEntry("/opt/Quota Desk/QuotaDesk", null);
        Check("início: .desktop com Exec entre aspas e --oculto",
            entry.Contains("\nExec=\"/opt/Quota Desk/QuotaDesk\" --oculto\n", StringComparison.Ordinal) && entry.StartsWith("[Desktop Entry]\nType=Application\n", StringComparison.Ordinal));
        Check("início: .desktop sem CR e com Icon", !entry.Contains('\r') && entry.Contains("\nIcon=quotadesk\n", StringComparison.Ordinal));
        Check("início: Exec, primeira camada: aspas, crase, cifrão, barra e %",
            Autostart.QuoteExec("/a\"b`c$d\\e%f") == "\"/a\\\"b\\`c\\$d\\\\e%%f\"");
        // 01/12/2026: the second layer, written out: $ with two bars in the file, a bar in the path with four.
        var odd = Autostart.LinuxEntry("/home/ana/Projetos $2026/QuotaDesk", @"/home/ana/a\b.png");
        Check("início: Exec com as duas camadas da especificação (cifrão com duas barras no arquivo)",
            odd.Contains("\nExec=\"/home/ana/Projetos " + @"\\$2026/QuotaDesk" + "\" --oculto\n", StringComparison.Ordinal), odd);
        Check("início: Icon com a barra invertida dobrada", odd.Contains("\nIcon=" + @"/home/ana/a\\b.png" + "\n", StringComparison.Ordinal), odd);
        const string nasty = "/home/ana/a\"b`c$d\\e%f 'g/QuotaDesk";
        Check("início: desfeitas as duas camadas, o programa é o mesmo", ProgramOf(Autostart.LinuxEntry(nasty, null)) is (nasty, "--oculto"));
    }

    private static void LinuxAutostartPathCheck(string work)
    {
        var file = Path.Combine(work, "percent-autostart", "quotadesk.desktop");
        Autostart.FileForTests = file;
        Autostart.ReadOnlyForTests = false;
        Autostart.ProgramForTests = "/tmp/cem%por/QuotaDesk";
        try
        {
            Check("início: caminho com % é recusado com instrução e sem gravar atalho",
                !Autostart.Set(true, out var problem) && problem?.Contains("pasta sem %", StringComparison.Ordinal) == true &&
                !Directory.Exists(Path.GetDirectoryName(file)));
        }
        finally
        {
            Autostart.ProgramForTests = null;
            Autostart.ReadOnlyForTests = null;
            Autostart.FileForTests = null;
        }
    }

    /// <summary>What a launcher does with the Exec of an entry, by the specification: the text's rule, then the quotes, then "%".</summary>
    private static (string Program, string After) ProgramOf(string entry)
    {
        var value = entry.Split('\n').First(l => l.StartsWith("Exec=", StringComparison.Ordinal))[5..];
        var text = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
            text.Append(value[i] == '\\' && i + 1 < value.Length ? value[++i] switch { 's' => ' ', 'n' => '\n', 't' => '\t', 'r' => '\r', var c => c } : value[i]);
        var line = text.ToString();
        var program = new StringBuilder();
        var at = 1;
        for (; at < line.Length && line[at] != '"'; at++) program.Append(line[at] == '\\' && at + 1 < line.Length ? line[++at] : line[at]);
        return (program.ToString().Replace("%%", "%"), line[Math.Min(line.Length, at + 2)..]);
    }

    private static bool ParsesAsXml(string text)
    {
        try
        {
            var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
            using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
            while (reader.Read()) { }
            return true;
        }
        catch (System.Xml.XmlException) { return false; }
    }

    // ---------------------------------------------------------------- one instance

    private static void InstanceChecks(string folder)
    {
        using var asked = new ManualResetEventSlim();
        var first = SingleInstance.TryAcquire(folder, () => { asked.Set(); return Task.FromResult(true); }, out _);
        Check("instância: a primeira fica com a trava", first is not null);
        var second = SingleInstance.TryAcquire(folder, () => Task.FromResult(true), out var answered);
        Check("instância: a segunda é recusada", second is null);
        second?.Dispose();
        Check("instância: a segunda sabe que o pedido foi entregue", answered);
        Check("instância: a primeira recebe o pedido de abrir o painel", asked.Wait(TimeSpan.FromSeconds(4)));

        // 01/12/2026: the request arrives in pieces, and the answer can be read whole.
        asked.Reset();
        var pieces = Task.Run(async () =>
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(SingleInstance.SocketPath(folder)), limit.Token);
            foreach (var piece in new[] { "ab", "ri", "r", "\n" })
            {
                await socket.SendAsync(Encoding.ASCII.GetBytes(piece), limit.Token);
                await Task.Delay(120, limit.Token);
            }
            return await SingleInstance.ReadLineAsync(socket, limit.Token);
        });
        var answer = "";
        try { answer = pieces.GetAwaiter().GetResult(); }
        catch (Exception ex) when (ex is OperationCanceledException or System.Net.Sockets.SocketException) { answer = ex.Message; }
        Check("instância: pedido que chega em pedaços é entendido e respondido", answer == "ok" && asked.IsSet, answer ?? "(conexão fechada)");

        // A program that connects and says nothing does not hold the next request.
        using (var silent = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            silent.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(SingleInstance.SocketPath(folder)));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var heard = SingleInstance.Ask(SingleInstance.SocketPath(folder), TimeSpan.FromSeconds(4));
            Check("instância: quem conecta e não fala não segura o pedido seguinte", heard == SingleInstance.Heard.Shown && watch.ElapsedMilliseconds < 1900, $"{heard} {watch.ElapsedMilliseconds}");
        }
        first?.Dispose();
        var third = SingleInstance.TryAcquire(folder, () => Task.FromResult(true), out _);
        Check("instância: liberada ao sair, a trava pode ser pega de novo", third is not null);
        third?.Dispose();

        // The screen of the first one does not answer: "called" is only said after it was shown.
        var stuck = Path.Combine(folder, "presa");
        var screen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (SingleInstance.TryAcquire(stuck, () => screen.Task, out _))
        {
            var early = SingleInstance.Ask(SingleInstance.SocketPath(stuck), TimeSpan.FromMilliseconds(600));
            Check("instância: pedido recebido e ainda não atendido não é 'painel chamado'", early == SingleInstance.Heard.Silent, early.ToString());
            var waiting = Task.Run(() => SingleInstance.Ask(SingleInstance.SocketPath(stuck), TimeSpan.FromSeconds(4)));
            screen.SetResult(true);
            Check("instância: a confirmação vem depois de o painel aparecer", waiting.Wait(TimeSpan.FromSeconds(5)) && waiting.Result == SingleInstance.Heard.Shown);
        }

        // The first one is leaving: it refuses, and the second start takes its place when the lock is freed.
        var leavingAt = Path.Combine(folder, "saindo");
        var leaving = SingleInstance.TryAcquire(leavingAt, () => Task.FromResult(false), out _);
        var said = SingleInstance.Ask(SingleInstance.SocketPath(leavingAt), TimeSpan.FromSeconds(4));
        Check("instância: quem está saindo diz que está saindo", said == SingleInstance.Heard.Leaving, said.ToString());
        // Longer than the wait of the case "nobody listening": only who heard "saindo" insists this much.
        var free = Task.Run(async () => { await Task.Delay(2500); leaving?.Dispose(); });
        var heir = SingleInstance.TryAcquire(leavingAt, () => Task.FromResult(true), out var heirAnswered);
        free.Wait();
        Check("instância: com a primeira saindo, a segunda espera a trava e abre no lugar dela", heir is not null && !heirAnswered);
        Check("instância: e a que abriu no lugar atende os pedidos seguintes",
            heir is not null && SingleInstance.Ask(SingleInstance.SocketPath(leavingAt), TimeSpan.FromSeconds(4)) == SingleInstance.Heard.Shown);
        heir?.Dispose();

        // The connection was accepted and cut (the first one ended in the middle): not heard, and the lock looked at again.
        var cut = Path.Combine(folder, "cortada");
        var dying = SingleInstance.TryAcquire(cut, () => throw new InvalidOperationException("terminou"), out _);
        var gone = Task.Run(async () => { await Task.Delay(500); dying?.Dispose(); });
        var after = SingleInstance.TryAcquire(cut, () => Task.FromResult(true), out var cutAnswered);
        gone.Wait();
        Check("instância: conexão cortada sem resposta não é 'painel chamado' e a trava é tentada de novo", after is not null && !cutAnswered);
        after?.Dispose();

        // It took the connection and ended without a word (and without cutting it): the place is free after the wait.
        var lost = Path.Combine(folder, "perdida");
        Directory.CreateDirectory(lost);
        var held = new FileStream(SingleInstance.LockPath(lost), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using (var deaf = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            deaf.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(SingleInstance.SocketPath(lost)));
            deaf.Listen(4);
            var ended = Task.Run(async () => { await Task.Delay(800); held.Dispose(); });
            var taken = SingleInstance.TryAcquire(lost, () => Task.FromResult(true), out var lostAnswered);
            ended.Wait();
            Check("instância: primeira que some sem responder não deixa a segunda sem abrir", taken is not null && !lostAnswered);
            taken?.Dispose();
        }

        // 01/12/2026: the lock taken by somebody who does not listen (here a plain open file): the second start must
        // not say that the panel was called.
        var mute = Path.Combine(folder, "muda");
        Directory.CreateDirectory(mute);
        using (new FileStream(SingleInstance.LockPath(mute), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var unheard = SingleInstance.TryAcquire(mute, () => Task.FromResult(true), out var reached);
            Check("instância: trava ocupada sem ninguém escutando não é 'painel chamado'", unheard is null && !reached);
            unheard?.Dispose();
        }

        // 01/12/2026: two starts almost together: the request reaches the first one, on a thread of the pool, before
        // its screen exists. It may only be noted; touching the screen's dispatcher from there took the app down
        // (the drawing checks further on start the screen and fail if this one touched it).
        _earlyRequest = Task.Factory.StartNew(App.RequestShow, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default).Result;
        Check("instância: pedido que chega antes de a tela existir fica anotado", App.ShowPending && _earlyRequest is { IsCompleted: false });
        var deep = Path.Combine(folder, new string('á', 120));
        var deepPath = SingleInstance.SocketPath(deep);
        Check("instância: socket curto e estável mesmo com TMPDIR comprido",
            System.Text.Encoding.UTF8.GetByteCount(deepPath) <= 100 &&
            deepPath == SingleInstance.SocketPath(deep) && deepPath != SingleInstance.SocketPath(deep + "2"));
    }

    private static Task<bool>? _earlyRequest;

    // ---------------------------------------------------------------- sample data and the start with the system

    private static void AutostartLockChecks(string folder)
    {
        Offscreen.Start();
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "entrada", "quotadesk.desktop");
        Autostart.FileForTests = file;
        try
        {
            // The real thing first, over a file of this run: without the lock it is written and removed.
            Autostart.ReadOnlyForTests = false;
            var on = Autostart.Set(true, out var why) && File.Exists(file) && Autostart.Known;
            var off = Autostart.Toggle(out _) && !File.Exists(file) && !Autostart.Known;
            Check("início: fora do modo de exemplo liga e desliga (arquivo de teste)", on && off, why);
            using (var tray = new TrayHost(Application.Current!))
                Check("início: fora do modo de exemplo os dois menus oferecem a opção",
                    tray.AutostartItemForTests.IsEnabled && new PanelWindow(PanelMode.WindowOnly).AutostartItemForTests is { IsEnabled: true });

            Autostart.ReadOnlyForTests = null;   // HostSystem.ReadOnly, which this whole run has, as "--home" does
            Check("início: no modo de exemplo não liga", !Autostart.Set(true, out var first) && first is { Length: > 0 } && !File.Exists(file) && !Directory.EnumerateFiles(Path.GetDirectoryName(file)!).Any());
            File.WriteAllText(file, "entrada da pessoa");
            Check("início: no modo de exemplo não desliga", !Autostart.Set(false, out _) && !Autostart.Toggle(out _) && File.ReadAllText(file) == "entrada da pessoa");
            using var board = Board.Fixed(new PanelModel([], DateTimeOffset.Now));
            App.CommandForTests(board, "autostart");
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Check("início: no modo de exemplo o comando dos menus não mexe no arquivo", File.Exists(file) && File.ReadAllText(file) == "entrada da pessoa");
            using (var tray = new TrayHost(Application.Current!))
                Check("início: no modo de exemplo a entrada da bandeja fica desligada e desmarcada", tray.AutostartItemForTests is { IsEnabled: false, IsChecked: false });
            Check("início: no modo de exemplo a entrada do menu do painel fica desligada e desmarcada",
                new PanelWindow(PanelMode.WindowOnly).AutostartItemForTests is { IsEnabled: false, IsChecked: false });

            // What the menus show comes from memory; the file is looked at on another thread.
            Autostart.ReadOnlyForTests = false;
            var panel = new PanelWindow(PanelMode.WindowOnly);
            var item = panel.AutostartItemForTests!;
            for (var i = 0; i < 100 && !item.IsChecked; i++) { Thread.Sleep(20); Avalonia.Threading.Dispatcher.UIThread.RunJobs(); }
            Check("início: a marcação do menu segue o arquivo, lido fora da thread da tela", item.IsChecked && Autostart.Known);
            using var held = new ManualResetEventSlim();
            SlowWork.Shared.Run("teste", () => held.Wait(TimeSpan.FromSeconds(5)), false, _ => { });
            App.CommandForTests(board, "autostart");
            var still = File.Exists(file);
            held.Set();
            SlowWork.Shared.Finish(TimeSpan.FromSeconds(10));
            Check("início: o clique do menu grava fora da thread da tela", still && !File.Exists(file));
        }
        finally
        {
            Autostart.FileForTests = null;
            Autostart.ReadOnlyForTests = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    // ---------------------------------------------------------------- the app opening

    private sealed class WatchedModule(List<string> seen) : Module
    {
        public override string Id => "vigia";
        public override string Name => "Vigia";
        public override void Start(ModuleHost host) { seen.Add("start " + host.Settings.PcName); host.Handle("connect", () => seen.Add("connect")); }
        public override void Stop() => seen.Add("stop");
    }

    private static bool Until(Func<bool> done, int milliseconds = 5000)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (watch.ElapsedMilliseconds > milliseconds) return false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        return true;
    }

    /// <summary>The real start of the app, over a reading that answers when this says so (a folder on a slow volume).</summary>
    private static void OpeningChecks(string folder, string? evidence)
    {
        Offscreen.Start();
        Directory.CreateDirectory(folder);
        var settingsBefore = Modules.Settings;
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));
        var model = new PanelModel([Agent("codex", new LimitWindow("Semanal", 40, now.AddDays(3), WindowKind.Weekly))], now);
        var ui = Environment.CurrentManagedThreadId;

        if (evidence is not null) Directory.CreateDirectory(evidence);
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            using var picture = Offscreen.Paint(Modules.Dress(App.Loading(now), []), new PanelState(), scale);
            var cards = Enumerable.Range(0, 3).Select(i =>
            {
                var card = PanelPainter.CardRect(i, 3);
                var icon = new PixelRect((int)((card.X + 12) * scale), (int)((card.Y + 10) * scale),
                    (int)(46 * scale), (int)(52 * scale));
                return Offscreen.Colours(picture, icon);
            }).ToArray();
            var label = scale.ToString(CultureInfo.InvariantCulture);
            Check($"abertura: o painel de espera mostra os três ícones nas posições esperadas em {label}x",
                picture.PixelSize == new PixelSize((int)(888 * scale), (int)(390 * scale)) && cards.All(count => count > 16),
                string.Join(", ", cards));
            if (evidence is not null) picture.Save(Path.Combine(evidence, $"espera-{label}x.png"), PngBitmapEncoderOptions.Default);
        }

        IDisposable Open(ManualResetEventSlim disk, List<string> seen, Action<int>? thread = null, bool tray = false, bool hidden = false) =>
            App.BeginForTests(new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime(),
                new StartOptions { Tray = tray, Hidden = hidden, Sample = model },
                () =>
                {
                    thread?.Invoke(Environment.CurrentManagedThreadId);
                    disk.Wait(TimeSpan.FromSeconds(8));   // (back on the screen's thread this ends by itself and the checks fail)
                    return new App.Loaded(new AppSettings { PcName = "lido" }, Board.Fixed(model));
                }, [new WatchedModule(seen)]);

        // 1. The reading is stuck: the screen goes on, and what needs the reading waits for it.
        using (var disk = new ManualResetEventSlim())
        {
            var seen = new List<string>();
            var readOn = -1;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var open = Open(disk, seen, t => Volatile.Write(ref readOn, t));
            Check("abertura: a tela não espera a primeira leitura", watch.ElapsedMilliseconds < 4000 && !App.AdoptedForTests, $"{watch.ElapsedMilliseconds} ms");
            Check("abertura: o pedido anotado antes de a tela existir é atendido e respondido", Until(() => _earlyRequest is { IsCompletedSuccessfully: true, Result: true }));
            var window = App.WindowForTests;
            Check("abertura: com a leitura parada o painel aparece, dizendo que espera",
                Until(() => window is { IsVisible: true }) && window!.View.Model is { Refreshing: true, Cards.Count: 3 } && !App.AdoptedForTests);
            var request = Task.Run(App.RequestShow);
            Check("abertura: com a leitura parada um segundo início é atendido", Until(() => request.IsCompleted) && request.Result);
            App.CommandForTests("connect");
            App.CommandForTests("refresh");
            Check("abertura: antes da leitura nenhum módulo começou", seen.Count == 0);
            disk.Set();
            Check("abertura: a leitura chega e o painel passa a mostrá-la", Until(() => App.AdoptedForTests) && window!.View.Model is { Refreshing: false, Agents.Count: 1 });
            Check("abertura: os módulos começam com os ajustes lidos, e o comando pedido antes é atendido", seen.SequenceEqual(["start lido", "connect"]), string.Join(" | ", seen));
            Check("abertura: a leitura rodou fora da thread da tela", readOn != -1 && readOn != ui, $"{readOn}");

            // 2. Leaving: who asks from here on hears that, also the one that was waiting.
            var pending = Task.Run(App.RequestShow);
            pending.Wait(TimeSpan.FromMilliseconds(300));   // posted to this thread, which is busy here
            var beforeLeave = pending.IsCompleted;
            App.LeaveForTests();
            Check("instância: pedido aceito e não atendido antes de sair é recusado, não perdido", !beforeLeave && pending.Wait(2000) && !pending.Result);
            Check("instância: pedido que chega durante a saída é recusado na hora", App.RequestShow() is { IsCompleted: true, Result: false });
            Check("abertura: os módulos param ao sair", seen[^1] == "stop");
            open.Dispose();
        }

        // 2b. Nobody asked for anything: the panel does not wait for the reading to show itself.
        using (var disk = new ManualResetEventSlim())
        {
            var open = Open(disk, []);
            Check("abertura: sem ninguém pedir, o painel de espera aparece sozinho", Until(() => App.WindowForTests is { IsVisible: true }, 3000) && !App.AdoptedForTests);
            disk.Set();
            Until(() => App.AdoptedForTests);
            open.Dispose();
        }

        // 2c. "Conectar" with Claude's settings on a disk that does not answer.
        using (var disk = new ManualResetEventSlim())
        {
            var look = App.LookAtClaude;
            using var board = Board.Fixed(model);
            var readOn = -1;
            App.LookAtClaude = () => { readOn = Environment.CurrentManagedThreadId; disk.Wait(TimeSpan.FromSeconds(4)); return new(ClaudeConnect.State.NotConnected, "/x/settings.json", "/x/s.sh"); };
            try
            {
                App.CommandForTests(board, "connect");
                var held = Until(() => Volatile.Read(ref readOn) != -1) &&
                    App.ConnectForTests is { IsVisible: true, StateForTests: "Lendo…" };
                disk.Set();
                Check("abertura: Conectar aparece enquanto lê os ajustes do Claude fora da thread da tela",
                    held && readOn != -1 && readOn != ui &&
                    Until(() => App.ConnectForTests is { ConnectButton.IsEnabled: true }), $"{held} {readOn}");
                App.ConnectForTests?.Close();
            }
            finally { App.LookAtClaude = look; }
        }

        // 3. The reading arrives at once: one show, with everything in place.
        using (var disk = new ManualResetEventSlim(true))
        {
            var open = Open(disk, []);
            Check("abertura: com a leitura pronta o painel abre já com ela", Until(() => App.AdoptedForTests) && App.WindowForTests is { IsVisible: true, View.Model.Agents.Count: 1 });
            open.Dispose();
        }

        // 4. Started by the system, with a tray: nothing appears by itself, before or after the reading.
        using (var disk = new ManualResetEventSlim())
        {
            var open = Open(disk, [], tray: true, hidden: true);
            Until(() => false, 700);
            var quiet = App.WindowForTests is { IsVisible: false } && App.TrayForTests is not null;
            disk.Set();
            Check("abertura: com --oculto e bandeja nada aparece sozinho, com a leitura lenta ou não",
                Until(() => App.AdoptedForTests) && quiet && App.WindowForTests is { IsVisible: false });
            open.Dispose();
        }

        // 5. Left before the reading arrived: what it started is ended and no module starts.
        using (var disk = new ManualResetEventSlim())
        {
            var seen = new List<string>();
            Board? late = null;
            var open = App.BeginForTests(new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime(),
                new StartOptions { Tray = false, Sample = model },
                () => { disk.Wait(TimeSpan.FromSeconds(8)); return new App.Loaded(new AppSettings(), late = Board.Fixed(model)); }, [new WatchedModule(seen)]);
            App.LeaveForTests();
            disk.Set();
            Until(() => Volatile.Read(ref late) is not null);
            Until(() => false, 200);
            // A board that was ended gathers nothing any more.
            var gathered = 0;
            if (late is not null) { late.Updated += _ => Interlocked.Increment(ref gathered); late.CollectSoon(); }
            Until(() => false, 300);
            Check("abertura: sair antes de a leitura chegar encerra o que ela abriu", late is not null && gathered == 0 && seen.Count == 0 && !App.AdoptedForTests);
            open.Dispose();
        }

        // 6. A click still on its way to the disk when the app leaves.
        using (var disk = new ManualResetEventSlim(true))
        {
            var open = Open(disk, []);
            Until(() => App.AdoptedForTests);
            var saved = false;
            SlowWork.Shared.Run("teste", () => { Thread.Sleep(300); return saved = true; }, false, _ => { });
            App.LeaveForTests();
            Check("abertura: ao sair, a última gravação pedida termina antes", saved);
            open.Dispose();
        }
        Modules.UseSettings(settingsBefore);
    }

    // ---------------------------------------------------------------- the panel's rules

    private static AgentStatus Agent(string id, params LimitWindow[] windows) =>
        new(id, id, ActivityState.Idle, false, "", "", new ProviderSnapshot(id, windows, DateTimeOffset.Now));

    private static void PanelChecks()
    {
        Check("ritmo: +4 é ACIMA +4", Look.PaceLabel(4) == "ACIMA +4");
        Check("ritmo: -6 é FOLGA 6", Look.PaceLabel(-6) == "FOLGA 6");
        Check("ritmo: de -3 a +3 é NO RITMO", Look.PaceLabel(3) == "NO RITMO" && Look.PaceLabel(-3) == "NO RITMO" && Look.PaceLabel(0) == "NO RITMO");
        Check("estado: só a primeira letra maiúscula", PanelPainter.CardStatusLabel("TRABALHANDO") == "Trabalhando");

        var now = new DateTimeOffset(2026, 11, 30, 23, 57, 0, TimeSpan.FromHours(-3));
        var week = new LimitWindow("Semanal", 60, now.AddDays(3), WindowKind.Weekly);
        var five = new LimitWindow("5 horas", 10, now.AddHours(2), WindowKind.FiveHour);
        var view = new Dictionary<string, WindowKind>();
        var both = PanelPainter.Pick(Agent("codex", five, week), now, view);
        Check("cartão: com os dois períodos mostra o que tem menos sobra", both is (_, WindowKind.Weekly, true) && ReferenceEquals(both.Main, week));
        view["codex"] = WindowKind.FiveHour;
        Check("cartão: o clique troca o período mostrado", PanelPainter.Pick(Agent("codex", five, week), now, view) is (_, WindowKind.FiveHour, true));
        Check("cartão: só semanal não oferece troca", PanelPainter.Pick(Agent("claude", week), now, view) is (_, WindowKind.Weekly, false));
        Check("cartão: sem leitura não tem janela", PanelPainter.Pick(Agent("claude"), now, view).Main is null);

        var size = PanelPainter.SizeFor(3);
        Check("painel: três cartões medem 888 x 390", size is { Width: 888, Height: 390 });
        var model = new PanelModel([Agent("codex", week), Agent("claude", week), Agent("antigravity")], now);
        var state = new PanelState();
        Check("painel: toque no botão de atualizar", PanelPainter.HitTest(PanelPainter.ButtonRect(888, 2, 0).Center, model, state) == "refresh");
        Check("painel: toque no botão do menu", PanelPainter.HitTest(PanelPainter.ButtonRect(888, 2, 1).Center, model, state) == "menu");
        Check("painel: toque em cada cartão",
            Enumerable.Range(0, 3).All(i => PanelPainter.HitTest(PanelPainter.CardRect(i).Center, model, state) == "card" + i.ToString(CultureInfo.InvariantCulture)));
        Check("painel: toque entre dois cartões não acerta nada", PanelPainter.HitTest(new Point(PanelPainter.CardRect(0).Right + 7, 200), model, state) is null);
        state.ShowClose = true;
        Check("painel: o × só existe no modo sem barra de título", PanelPainter.HitTest(PanelPainter.ButtonRect(888, 3, 2).Center, model, state) == "close");
        Check("bandeja: dica com o que resta de cada ferramenta", TrayHost.Hint(model).StartsWith("QuotaDesk · restante: codex 40%", StringComparison.Ordinal), TrayHost.Hint(model));
        Check("cartão: os cartões não passam da borda do painel", PanelPainter.CardRect(2).Right == 888 - PanelPainter.Margin);
    }

    // ---------------------------------------------------------------- drawing (Skia, no screen)

    private static void DrawingChecks(PanelModel? sample)
    {
        Offscreen.Start();

        var found = FontManager.Current.TryGetGlyphTypeface(Look.Strong, out var face);
        Check("fonte: a Inter embutida é a que desenha (não a do sistema)", found && face is not null && face.FamilyName.StartsWith("Inter", StringComparison.Ordinal), found ? face?.FamilyName : "não encontrada");
        var regular = Look.Width("QuotaDesk", 26, false);
        var strong = Look.Width("QuotaDesk", 26, true);
        Check("fonte: o negrito é mais largo que o normal", strong > regular && regular > 60, $"{regular:0.0} / {strong:0.0}");
        Check("fonte: acentos do português têm desenho", Look.Width("Período · Amanhã · ação", 13, true) > 100);

        foreach (var name in new[] { "codex", "claude", "antigravity" })
            Check($"logo: {name} embutido", Images.Logo(name) is { PixelSize.Width: > 16 });
        Check("script: claude-statusline.sh embutido", Images.Text("claude-statusline.sh") is { Length: > 500 });

        using (var mark = Mark.Render(64, Mark.Logo))
            Check("marca: 64 px com as duas barras (azul e laranja)", Offscreen.Colours(mark) >= 6 && mark.PixelSize == new PixelSize(64, 64));

        var icns = Icns.Build(null);
        Check("icns: cabeçalho e tamanho declarado conferem",
            icns.Length > 2000 && Encoding.ASCII.GetString(icns, 0, 4) == "icns" && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(icns.AsSpan(4)) == icns.Length);

        if (sample is null) { Lines.Add("OK   exemplo: (sem --home, pintura dos dados de exemplo não conferida)"); return; }
        Check("exemplo: três cartões na ordem Codex, Claude, Antigravity",
            sample.Agents.Select(a => a.Id).SequenceEqual(["codex", "claude", "antigravity"]), string.Join(",", sample.Agents.Select(a => a.Id)));
        Check("exemplo: todos com leitura", sample.Agents.All(a => (a.AllWindows ?? a.Quota.Windows).Count > 0),
            string.Join(" · ", sample.Agents.Select(a => $"{a.Id}={a.Quota.Windows.Count}")));
        foreach (var scale in new[] { 1.0, 1.5, 2.0 })
        {
            using var picture = Offscreen.Paint(sample, new PanelState(), scale);
            var colours = Offscreen.Colours(picture);
            Check(string.Create(CultureInfo.InvariantCulture, $"exemplo: painel pintado em {scale}x ({picture.PixelSize.Width}x{picture.PixelSize.Height})"),
                picture.PixelSize == new PixelSize((int)Math.Round(888 * scale), (int)Math.Round(390 * scale)) && colours > 200, $"{colours} cores");
        }
    }

    // ---------------------------------------------------------------- stage 2: module seams

    private sealed class ThrowingCard(string id, bool failAvailable) : ModuleCard
    {
        public override string Id => id;
        public override string Name => "Falha";
        public override bool Available => failAvailable ? throw new InvalidOperationException("disponibilidade falhou") : true;
        public override void Paint(DrawingContext g, Rect card, CardContext context) => throw new InvalidOperationException("pintura falhou");
        public override string? Details(DateTimeOffset now) => throw new InvalidOperationException("detalhes falharam");
        public override void Clicked() => throw new InvalidOperationException("clique falhou");
        public override void Wheel(int step) => throw new InvalidOperationException("rolagem falhou");
    }

    /// <summary>The rule of every secondary window, and the fallback window of the connection.</summary>
    private static void WindowChecks()
    {
        var seam = new ModuleChecks("janelas", Check, "", null);
        KitWindow Tall(double? height, int lines = 60)
        {
            var window = new KitWindow("Teste", "Uma linha", 500, height);
            for (var i = 0; i < lines; i++) window.Body.Children.Add(Kit.Line("Linha " + i.ToString(CultureInfo.InvariantCulture)));
            window.Footer.Children.Add(Kit.Button("Fechar", window.Close, primary: true));
            return window;
        }
        seam.FitsShortScreen("altura pelo conteúdo", () => Tall(null), 700);
        seam.FitsShortScreen("altura fixa de 1042", () => Tall(1042), 700);
        KitWindow.UsableHeightOverride = 1000;
        try
        {
            var window = Tall(null, 16);
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Check("janelas: com tela alta não há rolagem", window.BodyScroll.Extent.Height <= window.BodyScroll.Viewport.Height + 0.5 && window.ClientSize.Height is > 500 and < 936,
                window.ClientSize.ToString());
            window.Close();
        }
        finally { KitWindow.UsableHeightOverride = null; }

        var status = new ClaudeConnect.Status(ClaudeConnect.State.NotConnected, "/x/settings.json", "/x/s.sh");
        seam.FitsShortScreen("Conectar o Claude Code", () => new ConnectWindow(() => status, () => new(true, ""), () => new(true, "")), 480);

        var ui = Environment.CurrentManagedThreadId;
        int ran = -1, undone = -1;
        using var done = new ManualResetEventSlim();
        var connect = new ConnectWindow(() => status, () => { ran = Environment.CurrentManagedThreadId; done.Set(); return new(true, ""); }, () => new(true, ""));
        connect.Show();
        Check("janelas: Conectar carrega os ajustes", Until(() => connect.ConnectButton.IsEnabled));
        connect.ConnectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        done.Wait(TimeSpan.FromSeconds(5));
        connect.Close();
        done.Reset();
        var on = status with { State = ClaudeConnect.State.Connected };
        var disconnect = new ConnectWindow(() => on, () => new(true, ""), () => { undone = Environment.CurrentManagedThreadId; done.Set(); return new(true, ""); });
        disconnect.Show();
        Check("janelas: Desconectar carrega os ajustes", Until(() => disconnect.DisconnectButton.IsEnabled));
        disconnect.DisconnectButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        done.Wait(TimeSpan.FromSeconds(5));
        disconnect.Close();
        Check("janelas: conectar e desconectar rodam fora da thread da tela", ran != -1 && ran != ui && undone != -1 && undone != ui, $"tela={ui} {ran} {undone}");

        // The offer of the connection: kept for a minute, looked at again at once after the connection changed.
        var looks = 0;
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var connected = false;
        var offer = new Board.ConnectOffer(() => { looks++; return !connected; }, () => at);
        var first = offer.Look() && offer.Look();
        connected = true;
        var kept = offer.Look() && looks == 1;
        offer.Forget();
        Check("painel: a oferta de conectar fica 1 minuto em memória e some na hora depois de conectar", first && kept && !offer.Look() && looks == 2, $"{looks}");
        Board.ConnectOffer? racing = null;
        var races = 0;
        racing = new Board.ConnectOffer(() => { if (races++ == 0) racing!.Forget(); return races == 1; }, () => at);
        Check("painel: mudança durante a conferência não deixa resposta velha guardada", racing.Look() && !racing.Look(), $"{races}");

        using var board = Board.Fixed(new PanelModel([], DateTimeOffset.Now));
        using var gathered = new ManualResetEventSlim();
        board.Updated += _ => gathered.Set();
        var before = board.Connect.Version;
        App.CommandForTests(board, "connection-changed");
        Check("painel: o comando connection-changed limpa a oferta e coleta de novo", board.Connect.Version == before + 1 && gathered.Wait(TimeSpan.FromSeconds(4)));
    }

    private sealed class HaloCard(string id, Color? halo) : ModuleCard
    {
        public double? Given = -1;
        public override string Id => id;
        public override string Name => "Selo";
        public override Color? Halo => halo;
        public override void Paint(DrawingContext g, Rect card, CardContext context)
        {
            Given = context.Pulse;
            CardKit.Status(g, CardKit.StatusRect(card), "Trabalhando", Look.Purple, halo ?? Look.Dim, halo is not null, context.Pulse);
        }
    }

    // (no constructor without parameters: the discovery by type must not take it for a module of the app)
    private sealed class FakeModule(string id, bool fails, List<string> stopped) : Module
    {
        public override string Id => id;
        public override string Name => id;
        public override void Start(ModuleHost host) { if (fails) throw new InvalidOperationException("início falhou"); }
        public override void Stop() => stopped.Add(id);
    }

    private static void StartChecks()
    {
        var stopped = new List<string>();
        Module[] modules = [new FakeModule("um", false, stopped), new FakeModule("dois", true, stopped), new FakeModule("tres", false, stopped)];
        var before = Modules.StartedIds.Count;
        var host = new ModuleHost(null!, true, () => new PanelModel([], DateTimeOffset.Now), _ => { }, () => { });
        Modules.Start(host, modules);
        var started = Modules.StartedIds;
        Check("costura: só entram na lista de iniciados os módulos cuja Start concluiu",
            before == 0 && started.SequenceEqual(["um", "tres"]), string.Join(",", started));
        var closed = false;
        try { ((IList<string>)started)[0] = "x"; } catch (NotSupportedException) { closed = true; }
        Modules.Stop(modules);
        Check("costura: a lista é somente leitura e fica vazia ao parar", closed && Modules.StartedIds.Count == 0 && stopped.Count == 3 && Modules.Host is null);
        Check("costura: os módulos de faz de conta não entram na descoberta", Modules.Find("um") is null);
    }

    private static void ModuleHaloChecks(DateTimeOffset now)
    {
        var working = new HaloCard("extra", Look.Red);
        var resting = new HaloCard("parado", null);
        PanelModel Model() => Modules.Dress(new PanelModel([Agent("codex") with { State = ActivityState.Working }, Agent("claude")], now), [working, resting]);
        var previous = Modules.Animator;
        var view = new PanelView { Model = Model() };
        var window = new Avalonia.Controls.Window { Content = view, SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight };
        try
        {
            window.Show();
            Draw();
            Check("selo de módulo: sem animação, o cartão desenha o selo parado", working.Given is null && view.Halos.Count == 0);
            var animator = new FakeAnimator(Model()) { Next = null };
            Modules.Animator = animator;
            view.SyncAnimation();
            Draw();
            using var dim = Shot(window);
            var paints = view.Paints;
            var places = view.Halos.Select(h => h.Place).ToArray();
            animator.Pulse = 1;
            view.TickForTests();
            Draw();
            using var bright = Shot(window);
            Check("selo de módulo: o cartão que trabalha ganha selo à parte; o parado não", places.Length == 2 && working.Given == 0 && resting.Given is null,
                $"{places.Length} selos, {working.Given}, {resting.Given}");
            var whereabouts = new List<Point>();
            var (pa, pb) = (Pixels(dim), Pixels(bright));
            for (var i = 0; i + 3 < pa.Length; i += 4)
                if (pa[i] != pb[i] || pa[i + 1] != pb[i + 1] || pa[i + 2] != pb[i + 2])
                    whereabouts.Add(new Point(i / 4 % dim.PixelSize.Width, i / 4 / dim.PixelSize.Width));
            var counts = places.Select(p => whereabouts.Count(w => p.Inflate(1).Contains(w))).ToArray();
            // Two halos far apart are one redrawn strip: the letters its edge cuts may differ a little there (seen: 2 pixels, 14 of 255).
            int Step(Point w) => Enumerable.Range(0, 3).Max(c => Math.Abs(pa[((int)w.Y * dim.PixelSize.Width + (int)w.X) * 4 + c] - pb[((int)w.Y * dim.PixelSize.Width + (int)w.X) * 4 + c]));
            var strip = whereabouts.Where(w => !places.Any(p => p.Inflate(1).Contains(w))).Select(w =>
                w.Y <= places[0].Y || w.Y >= places[0].Bottom - 1 ? Step(w) : 255).DefaultIfEmpty(0).Max();
            Check("selo de módulo: pulsa na tela sem redesenhar o painel", view.Paints == paints && counts is [> 20, > 20] && strip <= 24 && whereabouts.Count - counts.Sum() <= 6,
                $"{string.Join("/", counts)} fora: {strip} em {string.Join(" ", places)} {paints}->{view.Paints}");
        }
        finally
        {
            Modules.Animator = previous;
            window.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>The panel's own calls to CoreGraphics: the sizes the system's headers give on 64 bits (CGFloat is a double).</summary>
    private static void NativeChecks()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        Type Of(string name) => typeof(PanelWindow).GetNestedType(name, System.Reflection.BindingFlags.NonPublic)!;
        System.Reflection.MethodInfo Call(string name) => typeof(PanelWindow).GetMethod(name, hidden)!;
        Check("nativo: CGPoint tem 16 bytes, CGRect 32, e as assinaturas são as da Apple",
            System.Runtime.InteropServices.Marshal.SizeOf(Of("CGPoint")) == 16 && System.Runtime.InteropServices.Marshal.SizeOf(Of("CGRect")) == 32 &&
            Call("CGEventGetLocation").ReturnType == Of("CGPoint") && Call("CGDisplayBounds").ReturnType == Of("CGRect") &&
            Call("CGEventCreate").ReturnType == typeof(IntPtr) && Call("CGMainDisplayID").ReturnType == typeof(uint) && Call("CFRelease").ReturnType == typeof(void));
    }

    private sealed class FakeAnimator(PanelModel first) : IPanelAnimator
    {
        public double Pulse = 0.2;
        public PanelModel? Next = first;
        public TimeSpan Interval => TimeSpan.FromHours(1);
        public bool Active(PanelModel target, PanelState state) => true;
        public PanelModel Frame(PanelModel target, PanelState state, TimeSpan elapsed) { state.Pulse = Pulse; return Next ?? target; }
    }

    private static void AnimationChecks(DateTimeOffset now)
    {
        PanelModel Model(double used) => Modules.Dress(new PanelModel(
            [Agent("codex", new LimitWindow("Semanal", used, now.AddDays(3), WindowKind.Weekly)) with { State = ActivityState.Working }, Agent("claude")], now), []);
        var previous = Modules.Animator;
        var view = new PanelView { Model = Model(10) };
        var window = new Avalonia.Controls.Window { Content = view, SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight };
        try
        {
            window.Show();
            Draw();
            var onTheWay = Model(10);
            var animator = new FakeAnimator(onTheWay);
            Modules.Animator = animator;
            view.Model = Model(80);
            Check("animação: a suavização começa pelo quadro do animador, não pelo valor final", ReferenceEquals(view.Painted, onTheWay));

            animator.Next = null;
            view.TickForTests();
            Draw();
            var paints = view.Paints;
            using var dim = Shot(window);
            animator.Pulse = 1;
            view.TickForTests();
            Draw();
            using var bright = Shot(window);
            Check("animação: quadro em que só o pulso mudou não redesenha o painel", view.Paints == paints && view.Halos.Count == 1, $"{paints} -> {view.Paints}");
            var place = view.Halos.Count == 1 ? view.Halos[0].Place : default;
            var (inside, outside) = Differences(dim, bright, place);
            Check("animação: o pulso muda só a área do selo", inside > 20 && outside == 0, $"dentro={inside} fora={outside} {place}");
            using var whole = Offscreen.Paint(view.Model, new PanelState { Pulse = 1 }, 1);
            var far = Worst(whole, bright, place);
            Check("animação: o selo à parte fica igual ao desenho do painel inteiro", far <= 40, $"maior diferença={far}");

            Modules.Animator = null;
            view.SyncAnimation();
            Draw();
            Check("animação: ao parar, os selos à parte somem e o painel volta inteiro",
                view.Halos.Count == 0 && !view.State.HalosApart && view.State.Pulse is null && view.Paints > paints);
        }
        finally
        {
            Modules.Animator = previous;
            window.Close();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Draw()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static Bitmap Shot(Avalonia.Controls.Window window) =>
        Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window) ?? throw new InvalidOperationException("sem quadro");

    // Always the same order of bytes, whatever the picture keeps inside.
    internal static byte[] Pixels(Bitmap picture)
    {
        using var copy = new WriteableBitmap(picture.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = copy.Lock();
        picture.CopyPixels(target);
        var bytes = new byte[target.RowBytes * target.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(target.Address, bytes, 0, bytes.Length);
        return bytes;
    }

    private static (int Inside, int Outside) Differences(Bitmap a, Bitmap b, Rect place)
    {
        var (pa, pb, w) = (Pixels(a), Pixels(b), a.PixelSize.Width);
        int inside = 0, outside = 0;
        for (var i = 0; i + 3 < Math.Min(pa.Length, pb.Length); i += 4)
        {
            if (pa[i] == pb[i] && pa[i + 1] == pb[i + 1] && pa[i + 2] == pb[i + 2]) continue;
            if (place.Inflate(1).Contains(new Point(i / 4 % w, i / 4 / w))) inside++; else outside++;
        }
        return (inside, outside);
    }

    private static int Worst(Bitmap a, Bitmap b, Rect place)
    {
        var (pa, pb, w) = (Pixels(a), Pixels(b), a.PixelSize.Width);
        var worst = 0;
        for (var y = (int)place.Y; y < place.Bottom; y++)
            for (var x = (int)place.X; x < place.Right; x++)
                for (var c = 0; c < 3; c++)
                    worst = Math.Max(worst, Math.Abs(pa[(y * w + x) * 4 + c] - pb[(y * w + x) * 4 + c]));
        return worst;
    }

    private static void ModuleSeamChecks(string folder, PanelModel? sample)
    {
        Directory.CreateDirectory(folder);
        var now = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(-3));
        var agents = new[] { Agent("codex"), Agent("claude"), Agent("antigravity") };
        var pc = new ThrowingCard("pc", failAvailable: false);
        var brokenAvail = new ThrowingCard("quebrado", failAvailable: true);
        var custom = new ThrowingCard("extra", failAvailable: false);

        var arranged = PanelLayout.Arrange(agents, [pc, brokenAvail, custom], ["pc", "claude", "codex", "antigravity"], ["antigravity"]);
        Check("costura: ordem e ocultação respeitadas e cartão com exceção em Available é ignorado",
            arranged.Select(c => c.Id).SequenceEqual(["pc", "claude", "codex", "extra"]),
            string.Join(",", arranged.Select(c => c.Id)));

        var neverEmpty = PanelLayout.Arrange(agents, [], null, ["codex", "claude", "antigravity"]);
        Check("costura: ocultar todos os cartões nunca deixa o painel vazio", neverEmpty.Count == 3);

        Check("costura: grade de 4 cartões (1 linha) mede 1178 x 390", PanelPainter.SizeFor(4) is { Width: 1178, Height: 390 });
        Check("costura: grade de 5 cartões (3 + 2 centralizados) mede 888 x 688",
            PanelPainter.SizeFor(5) is { Width: 888, Height: 688 } && PanelPainter.CardRect(3, 5).X > PanelPainter.CardRect(0, 5).X);

        // Painting a throwing module card must not crash the panel.
        var modelWithFaulty = new PanelModel(agents, now) { Cards = PanelLayout.Arrange(agents, [custom], null, null) };
        using (var pic = Offscreen.Paint(modelWithFaulty, new PanelState(), 1))
            Check("costura: exceção no Paint de um módulo não derruba o painel", pic.PixelSize.Width == 1178 && Offscreen.Colours(pic) > 20);

        // Saving settings.json through Modules.SaveSettings preserves unknown keys.
        var settingsPath = Path.Combine(folder, "settings.json");
        File.WriteAllText(settingsPath, """{"ChaveFutura":{"valor":42},"NotifyRenewals":true}""", new UTF8Encoding(false));
        var loaded = Modules.LoadSettings(settingsPath);
        loaded.NotifyRenewals = false;
        var saved = Modules.SaveSettings(loaded, extra => extra["DesktopRefreshSeconds"] = 10, settingsPath);
        var after = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Check("costura: settings.json preserva chaves desconhecidas ao salvar",
            saved && after["ChaveFutura"]?["valor"]?.GetValue<int>() == 42 &&
            after["NotifyRenewals"]?.GetValue<bool>() == false &&
            after["DesktopRefreshSeconds"]?.GetValue<int>() == 10);

        // Guarded helpers catch exceptions from modules cleanly.
        var survived = true;
        Modules.RunGuarded("teste", () => throw new InvalidOperationException("falha controlada"));
        var fallback = Modules.EvalGuarded("teste", () => throw new InvalidOperationException("falha controlada"), 7);
        Check("costura: exceção de módulo em ação ou consulta é contida", survived && fallback == 7);

        WindowChecks();
        AnimationChecks(now);
        ModuleHaloChecks(now);
        StartChecks();
        NativeChecks();

        Check("janela que cresce aberta sobe o bastante para o rodapé ficar na tela, e só então",
            KitWindow.TopInside(67, 736, 0, 800, 16) == 48 && KitWindow.TopInside(67, 600, 0, 800, 16) == 67
            && KitWindow.TopInside(60, 900, 25, 800, 16) == 25);

        Check("costura: descoberta de módulos consistente", Modules.All.All(m => ReferenceEquals(Modules.Find(m.Id), m)));
    }
}
