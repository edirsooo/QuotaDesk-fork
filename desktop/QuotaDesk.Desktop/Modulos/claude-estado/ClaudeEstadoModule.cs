using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace QuotaDesk.Desktop.Modulos.ClaudeEstado;

/// <summary>
/// Stage 2 module: Claude Code live state hooks (Trabalhando / Aguardando / Ocioso).
/// Takes over the app's "connect" command so "Conectar o Claude Code…" opens a single unified window
/// covering both statusLine (quota limits) and local HTTP hooks (live state), with explicit consent and
/// visible clean removal.
/// </summary>
internal sealed class ClaudeEstadoModule : Module
{
    private ModuleHost? _host;

    public override string Id => "claude-estado";
    public override string Name => "Estado do Claude Code";
    public override int Order => 10;

    public override void Start(ModuleHost host)
    {
        _host = host;
        host.Handle("connect", OpenWindow);
    }

    /// <summary>What the window and the notice say when the port belongs to somebody else.</summary>
    public const string PortLost = "A porta local 32871 está ocupada por outro programa: o estado ao vivo não chega e os hooks não podem ser instalados. " +
                                   "Se eles já estiverem instalados, esse programa pode estar recebendo o conteúdo do Claude Code; remova-os.";

    private int _warned;

    /// <summary>Once per run: hooks in place and the port with another program is something the user has to know.</summary>
    public override void OnModel(PanelModel model)
    {
        if (_host is not { Sample: false } host || HostSystem.ReadOnly || ClaudeReceiver.Current is not { } receiver) return;
        if (Volatile.Read(ref _warned) != 0 || !MustWarn(receiver.Listening, () => ClaudeHooks.Check().HasAnyOurs)) return;
        if (Interlocked.Exchange(ref _warned, 1) == 0) host.Notify("Hooks do Claude Code", PortLost);
    }

    internal static bool MustWarn(bool listening, Func<bool> hooksInPlace) => !listening && hooksInPlace();

    private void OpenWindow()
    {
        if (_host is not { } host) return;
        host.ShowWindow("claude-estado", () => ClaudeEstadoWindow.CreateLive(host));
    }

    public override Window? PreviewWindow(ModulePreview context)
    {
        const string settingsPath = "~/.claude/settings.json";
        const string scriptPath = "~/Library/Application Support/AIUsageMonitor/claude-statusline.sh";

        return context.Variant switch
        {
            "conectado" => ClaudeEstadoWindow.CreatePreview(
                new ClaudeConnect.Status(ClaudeConnect.State.Connected, settingsPath, scriptPath),
                new ClaudeHooks.Status(ClaudeHooks.State.Connected, settingsPath, ClaudeHooks.Events.Length, ClaudeHooks.Events.Length, [], true),
                receiverInfo: "último evento há 12 s",
                feedback: "Pronto: 8 hooks HTTP ativos. Para desinstalar antes de apagar o app, use Remover hooks ou Remover tudo."),

            "parcial" => ClaudeEstadoWindow.CreatePreview(
                new ClaudeConnect.Status(ClaudeConnect.State.Connected, settingsPath, scriptPath),
                new ClaudeHooks.Status(ClaudeHooks.State.Partial, settingsPath, 5, ClaudeHooks.Events.Length,
                    ["UserPromptSubmit", "PermissionRequest", "StopFailure"], true),
                receiverInfo: "nenhum evento recebido ainda"),

            "erro" => ClaudeEstadoWindow.CreatePreview(
                new ClaudeConnect.Status(ClaudeConnect.State.Unreadable, settingsPath, scriptPath, Problem: "a chave \"model\" aparece duas vezes"),
                new ClaudeHooks.Status(ClaudeHooks.State.Unreadable, settingsPath, 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false,
                    Problem: "a chave \"model\" aparece duas vezes")),

            "sem-pasta" => ClaudeEstadoWindow.CreatePreview(
                new ClaudeConnect.Status(ClaudeConnect.State.NoClaudeFolder, settingsPath, scriptPath),
                new ClaudeHooks.Status(ClaudeHooks.State.NoClaudeFolder, settingsPath, 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false)),

            _ => ClaudeEstadoWindow.CreatePreview(
                new ClaudeConnect.Status(ClaudeConnect.State.NotConnected, settingsPath, scriptPath),
                new ClaudeHooks.Status(ClaudeHooks.State.NotConnected, settingsPath, 0, ClaudeHooks.Events.Length, ClaudeHooks.Events, false),
                receiverInfo: "nenhum evento recebido ainda")
        };
    }

    public override void SelfTest(ModuleChecks checks)
    {
        var now = new DateTime(2026, 12, 1, 11, 22, 33);
        var root = checks.Work;
        var data = Path.Combine(root, "dados");
        ClaudeHooks.Status Check(string home) => ClaudeHooks.Check(home, data);
        ClaudeHooks.Result Install(string home, DateTime at) => ClaudeHooks.Install(home, data, at, () => true);
        ClaudeHooks.Result Remove(string home, DateTime at) => ClaudeHooks.Remove(home, data, at);

        // 1. No .claude folder: detects NoClaudeFolder, refuses install/remove, creates nothing.
        var noDir = Path.Combine(root, "sem-pasta", ".claude");
        checks.Check("sem pasta .claude é NoClaudeFolder",
            Check(noDir).State == ClaudeHooks.State.NoClaudeFolder);
        checks.Check("sem pasta .claude não instala nem cria pasta",
            !Install(noDir, now).Ok && !Directory.Exists(noDir));
        checks.Check("sem pasta .claude não remove nem cria pasta",
            !Remove(noDir, now).Ok && !Directory.Exists(noDir));

        // 2. Folder exists, no settings.json: detects NoSettingsFile, installs cleanly without backup, removes back to empty object.
        var noFile = Path.Combine(root, "sem-arquivo", ".claude");
        Directory.CreateDirectory(noFile);
        var noFilePath = Path.Combine(noFile, "settings.json");
        checks.Check("sem settings.json é NoSettingsFile",
            Check(noFile).State == ClaudeHooks.State.NoSettingsFile);
        checks.Check("sem settings.json: remover não cria arquivo",
            !Remove(noFile, now).Ok && !File.Exists(noFilePath));
        var installedNew = Install(noFile, now);
        checks.Check("sem settings.json: instalar cria o arquivo com os 8 hooks e sem cópia",
            installedNew.Ok && installedNew.Backup is null && installedNew.AddedCount == 8 && File.Exists(noFilePath),
            installedNew.Message);
        var afterNew = Check(noFile);
        checks.Check("depois de instalar do zero é Connected (8/8)",
            afterNew.State == ClaudeHooks.State.Connected && afterNew.InstalledCount == 8 && afterNew.MissingEvents.Count == 0);
        var newJson = JsonNode.Parse(File.ReadAllText(noFilePath))!.AsObject();
        var allMatchSpec = ClaudeHooks.Events.All(ev =>
            newJson["hooks"]?[ev]?[0]?["hooks"]?[0]?["type"]?.GetValue<string>() == "http" &&
            newJson["hooks"]?[ev]?[0]?["hooks"]?[0]?["url"]?.GetValue<string>() == $"http://127.0.0.1:{ClaudeIntegration.Port}/claude/{ev}" &&
            newJson["hooks"]?[ev]?[0]?["hooks"]?[0]?["timeout"]?.GetValue<int>() == 1 &&
            newJson["hooks"]?[ev]?[0]?["hooks"]?[0]?["headers"]?["Authorization"]?.GetValue<string>() == "Bearer " + ClaudeSecret.Read(data));
        checks.Check("formato JSON dos 8 hooks confere com type=http, url=127.0.0.1:32871/claude/<Evento> timeout=1 e a chave da instalação", allMatchSpec);
        checks.Check("nenhum arquivo temporário .quotadesk-tmp sobrou", Directory.GetFiles(noFile, "*.tmp").Length == 0);
        var removedNew = Remove(noFile, now.AddSeconds(3));
        var afterRemovedNew = JsonNode.Parse(File.ReadAllText(noFilePath))!.AsObject();
        checks.Check("remover de arquivo que só tinha hooks do QuotaDesk remove a chave hooks inteira",
            removedNew.Ok && removedNew.RemovedCount == 8 && afterRemovedNew["hooks"] is null && Check(noFile).State == ClaudeHooks.State.NotConnected,
            removedNew.Message);

        // 3. Existing settings with user hooks on Stop, PreToolUse (with matcher), custom empty event, statusLine and accented values.
        var rich = Path.Combine(root, "usuario", ".claude");
        Directory.CreateDirectory(rich);
        var richPath = Path.Combine(rich, "settings.json");
        const string richOriginal = """
            {
              "model": "opus",
              "env": { "SAUDACAO": "ação e coração" },
              "statusLine": { "type": "command", "command": "sh '/opt/linha.sh'" },
              "hooks": {
                "Stop": [
                  {
                    "hooks": [
                      { "type": "command", "command": "echo fim-do-usuario" },
                      { "type": "http", "url": "http://127.0.0.1:9999/claude/Stop", "timeout": 5 }
                    ]
                  }
                ],
                "PreToolUse": [
                  {
                    "matcher": "Bash",
                    "hooks": [
                      { "type": "command", "command": "echo bash-guard" }
                    ]
                  }
                ],
                "UserEmpty": []
              }
            }
            """;
        File.WriteAllText(richPath, richOriginal, new UTF8Encoding(false));
        checks.Check("settings existente sem nossos hooks é NotConnected",
            Check(rich).State == ClaudeHooks.State.NotConnected && !Check(rich).HasAnyOurs);

        var installedRich = Install(rich, now);
        checks.Check("instalar sobre settings existente cria cópia exata byte a byte",
            installedRich.Ok && installedRich.Backup is { } copy1 &&
            Path.GetFileName(copy1) == "settings.json.quotadesk-20261201-112233" &&
            File.ReadAllText(copy1) == richOriginal,
            installedRich.Message);

        var mergedRichText = File.ReadAllText(richPath);
        var mergedRich = JsonNode.Parse(mergedRichText)!.AsObject();
        checks.Check("instalar preserva hooks do usuário em Stop (command e outra porta), PreToolUse (com matcher), UserEmpty, statusLine e acentos",
            mergedRich["model"]?.GetValue<string>() == "opus" &&
            mergedRich["env"]?["SAUDACAO"]?.GetValue<string>() == "ação e coração" &&
            mergedRichText.Contains("ação e coração", StringComparison.Ordinal) &&
            mergedRich["statusLine"]?["command"]?.GetValue<string>() == "sh '/opt/linha.sh'" &&
            mergedRich["hooks"]?["Stop"]?.AsArray().Count == 2 &&
            mergedRich["hooks"]?["Stop"]?[0]?["hooks"]?[0]?["command"]?.GetValue<string>() == "echo fim-do-usuario" &&
            mergedRich["hooks"]?["Stop"]?[0]?["hooks"]?[1]?["url"]?.GetValue<string>() == "http://127.0.0.1:9999/claude/Stop" &&
            mergedRich["hooks"]?["PreToolUse"]?.AsArray().Count == 2 &&
            mergedRich["hooks"]?["PreToolUse"]?[0]?["matcher"]?.GetValue<string>() == "Bash" &&
            mergedRich["hooks"]?["UserEmpty"]?.AsArray().Count == 0);

        // Idempotency: installing again does not duplicate any hook.
        var idempotent = Install(rich, now);
        var afterIdempotent = JsonNode.Parse(File.ReadAllText(richPath))!.AsObject();
        checks.Check("instalar de novo quando já conectado é idempotente e não duplica entradas",
            idempotent.Ok && idempotent.AddedCount == 0 && afterIdempotent["hooks"]?["SessionStart"] is null && afterIdempotent["hooks"]?["Stop"]?.AsArray().Count == 2);

        // 4. Partial state: remove 3 events manually (leaving 6) -> detects Partial, then completing adds only the 3 missing.
        var partialJson = JsonNode.Parse(File.ReadAllText(richPath))!.AsObject();
        var partialHooks = partialJson["hooks"]!.AsObject();
        partialHooks.Remove("PermissionRequest");
        partialHooks.Remove("StopFailure");
        partialHooks.Remove("UserPromptSubmit");
        File.WriteAllText(richPath, partialJson.ToJsonString() + "\n", new UTF8Encoding(false));
        var partialStatus = Check(rich);
        checks.Check("5 de 8 hooks instalados é detectado como Partial com os 3 faltantes exatos",
            partialStatus.State == ClaudeHooks.State.Partial &&
            partialStatus.InstalledCount == 5 &&
            partialStatus.MissingEvents.SequenceEqual(["UserPromptSubmit", "PermissionRequest", "StopFailure"]),
            $"{partialStatus.State} ({partialStatus.InstalledCount}/8): {string.Join(",", partialStatus.MissingEvents)}");

        // Second backup in the same second gets -2 suffix and keeps first backup intact.
        var completed = Install(rich, now);
        checks.Check("completar hooks parciais adiciona só os 3 faltantes e não sobrescreve cópia no mesmo segundo",
            completed.Ok && completed.AddedCount == 3 &&
            completed.Backup is { } copy2 && copy2.EndsWith("-2", StringComparison.Ordinal) &&
            File.ReadAllText(installedRich.Backup!) == richOriginal,
            completed.Message);

        // Also test removing when our hook shares the SAME matcher group with a user's hook.
        var sharedGroupJson = JsonNode.Parse(File.ReadAllText(richPath))!.AsObject();
        sharedGroupJson["hooks"]!["Stop"]![0]!["hooks"]!.AsArray().Add(new JsonObject
        {
            ["type"] = "http",
            ["url"] = "http://127.0.0.1:32871/claude/LegacyExtra",
            ["timeout"] = 2
        });
        File.WriteAllText(richPath, sharedGroupJson.ToJsonString() + "\n", new UTF8Encoding(false));

        // 5. Clean removal: removes all QuotaDesk hooks (including shared group & legacy URL), preserves user hooks and UserEmpty.
        var removedRich = Remove(rich, now.AddSeconds(5));
        var afterRemoveRich = JsonNode.Parse(File.ReadAllText(richPath))!.AsObject();
        var stopGroups = afterRemoveRich["hooks"]?["Stop"]?.AsArray();
        var preToolGroups = afterRemoveRich["hooks"]?["PreToolUse"]?.AsArray();
        checks.Check("remover limpa todos os hooks do QuotaDesk (inclusive em grupo misto) e devolve hooks alheios intactos",
            removedRich.Ok && removedRich.RemovedCount == 9 &&
            Check(rich).State == ClaudeHooks.State.NotConnected &&
            !Check(rich).HasAnyOurs &&
            afterRemoveRich["model"]?.GetValue<string>() == "opus" &&
            afterRemoveRich["statusLine"]?["command"]?.GetValue<string>() == "sh '/opt/linha.sh'" &&
            stopGroups is { Count: 1 } &&
            stopGroups[0]?["hooks"]?.AsArray().Count == 2 &&
            stopGroups[0]?["hooks"]?[0]?["command"]?.GetValue<string>() == "echo fim-do-usuario" &&
            stopGroups[0]?["hooks"]?[1]?["url"]?.GetValue<string>() == "http://127.0.0.1:9999/claude/Stop" &&
            preToolGroups is { Count: 1 } &&
            preToolGroups[0]?["matcher"]?.GetValue<string>() == "Bash" &&
            afterRemoveRich["hooks"]?["SessionStart"] is null &&
            afterRemoveRich["hooks"]?["SessionEnd"] is null &&
            afterRemoveRich["hooks"]?["UserEmpty"]?.AsArray().Count == 0,
            removedRich.Message);

        // Removing again changes nothing and creates no backup.
        var filesBeforeSecondRemove = Directory.GetFiles(rich).Length;
        checks.Check("remover quando não há hooks do QuotaDesk falha sem alterar nem criar cópia",
            !Remove(rich, now.AddSeconds(9)).Ok && Directory.GetFiles(rich).Length == filesBeforeSecondRemove);

        // 6. Invalid JSON, non-object root, malformed hooks shape, and duplicate keys: refuse and keep file byte-for-byte intact.
        var broken = Path.Combine(root, "quebrado", ".claude");
        Directory.CreateDirectory(broken);
        var brokenPath = Path.Combine(broken, "settings.json");

        const string invalidJson = "{ \"hooks\": { \"Stop\": [";
        File.WriteAllText(brokenPath, invalidJson, new UTF8Encoding(false));
        checks.Check("JSON inválido é Unreadable e não é alterado nem copiado",
            Check(broken).State == ClaudeHooks.State.Unreadable &&
            !Install(broken, now).Ok &&
            !Remove(broken, now).Ok &&
            File.ReadAllText(brokenPath) == invalidJson &&
            Directory.GetFiles(broken).Length == 1);

        const string arrayRoot = "[1, 2, 3]";
        File.WriteAllText(brokenPath, arrayRoot, new UTF8Encoding(false));
        checks.Check("raiz que não é objeto é Unreadable e fica intacta",
            Check(broken).State == ClaudeHooks.State.Unreadable &&
            !Install(broken, now).Ok &&
            File.ReadAllText(brokenPath) == arrayRoot &&
            Directory.GetFiles(broken).Length == 1);

        const string hooksNotObject = "{\"hooks\":[\"invalido\"]}";
        File.WriteAllText(brokenPath, hooksNotObject, new UTF8Encoding(false));
        checks.Check("chave hooks que não é objeto é Unreadable e fica intacta",
            Check(broken).State == ClaudeHooks.State.Unreadable &&
            !Install(broken, now).Ok &&
            File.ReadAllText(brokenPath) == hooksNotObject &&
            Directory.GetFiles(broken).Length == 1);

        foreach (var (where, text, key) in new[]
                 {
                     ("na raiz", "{\"model\":\"a\",\"model\":\"b\"}", "model"),
                     ("dentro de hooks", "{\"hooks\":{\"Stop\":[],\"Stop\":[]}}", "Stop"),
                     ("dentro de uma lista", "{\"hooks\":{\"Stop\":[{\"hooks\":[{\"type\":\"http\",\"type\":\"command\"}]}]}}", "type")
                 })
        {
            File.WriteAllText(brokenPath, text, new UTF8Encoding(false));
            var rep = Check(broken);
            checks.Check($"chave repetida {where} é Unreadable, informa \"{key}\" e mantém arquivo intacto byte a byte",
                rep.State == ClaudeHooks.State.Unreadable &&
                rep.Problem == $"a chave \"{key}\" aparece duas vezes" &&
                !Install(broken, now).Ok &&
                !Remove(broken, now).Ok &&
                File.ReadAllText(brokenPath) == text &&
                Directory.GetFiles(broken).Length == 1,
                $"{rep.State} · {rep.Problem}");
        }

        // 6b. Comments or trailing commas are refused instead of silently stripping user comments on write.
        foreach (var (kind, text, expectedHint) in new[]
                 {
                     ("comentário //", "{\n  // comentário do usuário\n  \"model\": \"opus\"\n}", "comentários"),
                     ("comentário /* */", "{ /* nota */ \"model\": \"opus\" }", "comentários"),
                     ("vírgula sobrando", "{ \"model\": \"opus\", }", "vírgula sobrando")
                 })
        {
            File.WriteAllText(brokenPath, text, new UTF8Encoding(false));
            var st = Check(broken);
            checks.Check($"{kind} é recusado (Unreadable) e mantém settings.json intacto byte a byte",
                st.State == ClaudeHooks.State.Unreadable &&
                (st.Problem?.Contains(expectedHint, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !Install(broken, now).Ok &&
                !Remove(broken, now).Ok &&
                File.ReadAllText(brokenPath) == text &&
                Directory.GetFiles(broken).Length == 1,
                $"{st.State} · {st.Problem}");
        }

        // Same key in different objects is allowed.
        File.WriteAllText(brokenPath, "{\"a\":{\"x\":1},\"b\":{\"x\":2}}", new UTF8Encoding(false));
        checks.Check("mesma chave em objetos diferentes não é repetição",
            Check(broken).State == ClaudeHooks.State.NotConnected);

        // 7. The receiver over real HTTP, always on a free port of the system (never the one of the app in use).
        RunReceiverChecks(checks, Path.Combine(root, "receptor-home"));
        RunTransportChecks(checks);

        // 7a. Whoever else writes the same files: barrier right before and right after the swap.
        RunConcurrencyChecks(checks, Path.Combine(root, "concorrencia"), now);
        if (!OperatingSystem.IsWindows()) RunUnixFileChecks(checks, Path.Combine(root, "unix"), now);

        // 7b. Verify Install/Remove button clicks run off the UI thread (Write retries use Thread.Sleep).
        RunOffUiActionChecks(checks);

        // 8. Offscreen window rendering checks (all main variants, and the rule of the short screen).
        foreach (var variant in new string?[] { null, "conectado", "parcial", "erro" })
        {
            var win = PreviewWindow(new ModulePreview(checks.Sample ?? new PanelModel([], DateTimeOffset.Now), 1, variant, null));
            using var pic = checks.Picture(win!);
            var colours = checks.Colours(pic);
            var label = variant ?? "padrao";
            checks.Check($"janela ({label}) renderizada em memória",
                pic.PixelSize.Width >= 600 && pic.PixelSize.Height >= 300 && colours > 100,
                $"{pic.PixelSize.Width}x{pic.PixelSize.Height} · {colours} cores");
        }
        checks.FitsShortScreen("conectar",
            () => (KitWindow)PreviewWindow(new ModulePreview(new PanelModel([], DateTimeOffset.Now), 1, "parcial", null))!, 560);
        var plain = (ClaudeEstadoWindow)PreviewWindow(new ModulePreview(new PanelModel([], DateTimeOffset.Now), 1, null, null))!;
        checks.Check("texto com o QuotaDesk fechado não promete mais que a documentação",
            plain.ClosedAppTextForTests is { } closed && closed.Contains("aviso de erro de hook", StringComparison.Ordinal) &&
            !closed.Contains("recusa na hora", StringComparison.Ordinal));
        plain.Close();

        // A comment sign inside a text is not a comment.
        File.WriteAllText(brokenPath, "{\"url\":\"http://x/*y*/\"}", new UTF8Encoding(false));
        checks.Check("// e /* dentro de um texto não são comentário", Check(broken).State == ClaudeHooks.State.NotConnected);
    }

    private static void RunOffUiActionChecks(ModuleChecks checks)
    {
        Offscreen.Start();
        var uiThread = Environment.CurrentManagedThreadId;
        var installThread = -1;
        var removeThread = -1;
        var installed = false;
        var told = 0;
        using var installDone = new ManualResetEventSlim();
        using var removeDone = new ManualResetEventSlim();

        ClaudeConnect.Status CheckConnect() => new(ClaudeConnect.State.Connected, "~/.claude/settings.json", "/tmp/s.sh");
        ClaudeHooks.Status CheckHooks() => installed
            ? new(ClaudeHooks.State.Connected, "~/.claude/settings.json", 8, 8, [], true)
            : new(ClaudeHooks.State.NotConnected, "~/.claude/settings.json", 0, 8, ClaudeHooks.Events, false);

        var win = ClaudeEstadoWindow.CreateForTests(
            CheckConnect(),
            CheckHooks(),
            CheckConnect,
            CheckHooks,
            doInstallHooks: () =>
            {
                installThread = Environment.CurrentManagedThreadId;
                installed = true;
                installDone.Set();
                return new ClaudeHooks.Result(true, "ok", AddedCount: 8);
            },
            doRemoveHooks: () =>
            {
                removeThread = Environment.CurrentManagedThreadId;
                installed = false;
                removeDone.Set();
                return new ClaudeHooks.Result(true, "ok", RemovedCount: 8);
            },
            onChanged: () => told++);

        try
        {
            win.InstallHooksButtonForTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var okInstall = installDone.Wait(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 40 && !win.RemoveHooksButtonForTests.IsVisible; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(15);
            }
            win.RemoveHooksButtonForTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            win.Close();   // closing before the answer must not lose the notice
            var okRemove = removeDone.Wait(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 40 && told < 2; i++)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(15);
            }

            checks.Check("instalar e remover hooks rodam fora da thread da tela",
                okInstall && okRemove && installThread != -1 && removeThread != -1 &&
                installThread != uiThread && removeThread != uiThread,
                $"ui={uiThread} install={installThread} remove={removeThread}");
            checks.Check("depois de mudar a conexão o painel é avisado, mesmo com a janela já fechada", told == 2, $"avisos={told}");
        }
        finally
        {
            win.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static int Post(int port, string eventName, string json, string? secret, double seconds = 5)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(seconds) };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/claude/{eventName}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (secret is not null) request.Headers.TryAddWithoutValidation("Authorization", ClaudeHooks.Authorization(secret));
        using var response = http.Send(request);
        return (int)response.StatusCode;
    }

    private static void RunReceiverChecks(ModuleChecks checks, string fakeHome)
    {
        Directory.CreateDirectory(fakeHome);
        var previousHome = HostSystem.HomeOverride;
        HostSystem.HomeOverride = fakeHome;
        try
        {
            var data = HostSystem.DataDirectory;
            using var receiver = new ClaudeReceiver(0, data);
            checks.Check("receptor abre numa porta livre (o transporte é testado por HTTP, sem atalho)", receiver.Listening && receiver.Port != ClaudeIntegration.Port);
            const string ok = """{"session_id":"s-test-1"}""";
            ActivityState State() => receiver.GetStatus(DateTimeOffset.Now).State;

            checks.Check("sem chave criada, nenhum evento é aceito", Post(receiver.Port, "UserPromptSubmit", ok, "") == 401 && Post(receiver.Port, "UserPromptSubmit", ok, null) == 401 && State() == ActivityState.Idle);
            var secret = ClaudeSecret.Create(data);
            var other = ClaudeSecret.Create(Path.Combine(fakeHome, "outra-instalacao"));
            checks.Check("chave aleatória de 32 bytes, diferente em cada instalação e relida do arquivo",
                secret.Length == 64 && secret != other && ClaudeSecret.Read(data) == secret);
            var near = secret[..^1] + (secret[^1] == '0' ? '1' : '0');
            var refused = new[] { null, "", other, near, secret + "0", secret[..63] }.Select(s => Post(receiver.Port, "UserPromptSubmit", ok, s)).ToArray();
            checks.Check("evento de outro programa (sem a chave, com outra, quase igual, maior, menor) é recusado e não muda o estado",
                refused.All(c => c == 401) && State() == ActivityState.Idle, $"[{string.Join(",", refused)}] {State()}");
            checks.Check("comparação da chave: igual passa; diferente, vazia e ausente não",
                ClaudeSecret.Matches(secret, secret) && !ClaudeSecret.Matches(near, secret) && !ClaudeSecret.Matches(null, secret) && !ClaudeSecret.Matches("", null));

            int Send(string ev, string json) => Post(receiver.Port, ev, json, secret);
            var s0 = Send("SessionStart", ok); var st0 = receiver.GetStatus(DateTimeOffset.Now);
            var s1 = Send("UserPromptSubmit", ok); var st1 = receiver.GetStatus(DateTimeOffset.Now);
            var s2 = Send("PreToolUse", """{"session_id":"s-test-1","tool_name":"Bash"}"""); var st2 = receiver.GetStatus(DateTimeOffset.Now);
            var s3 = Send("PermissionRequest", ok); var st3 = receiver.GetStatus(DateTimeOffset.Now);
            var s4 = Send("Stop", ok); var st4 = receiver.GetStatus(DateTimeOffset.Now);
            var s5 = Send("StopFailure", ok); var st5 = receiver.GetStatus(DateTimeOffset.Now);
            var s6 = Send("SessionEnd", ok); var st6 = receiver.GetStatus(DateTimeOffset.Now);
            var badEvent = Send("UnknownEvent", ok);
            var badPayload = Send("Stop", "{}");
            checks.Check("receptor com a chave transita Ocioso -> Trabalhando -> Aguardando -> Ocioso (HTTP real)",
                s0 == 200 && st0.State == ActivityState.Idle &&
                s1 == 200 && st1.State == ActivityState.Working &&
                s2 == 200 && st2.State == ActivityState.Working && st2.Tool == "Bash" && st2.Phase == "tool" &&
                s3 == 200 && st3.State == ActivityState.Waiting && st3.Phase == "needs_user" &&
                s4 == 200 && st4.State == ActivityState.Waiting &&
                s5 == 200 && st5.State == ActivityState.Waiting && st5.Phase == "error" &&
                s6 == 200 && st6.State == ActivityState.Idle &&
                badEvent == 404 && badPayload == 400,
                $"codes=[{s0},{s1},{s2},{s3},{s4},{s5},{s6},{badEvent},{badPayload}] states=[{st0.State},{st1.State},{st2.State}/{st2.Tool},{st3.State}/{st3.Phase},{st4.State},{st5.State}/{st5.Phase},{st6.State}]");

            checks.Check("receptor do próprio app reconhece a si mesmo pela rede", receiver.Verify());

            // An answer is not enough: another program at the port says 200 to everything.
            var liar = new TcpListener(IPAddress.Loopback, 0);
            liar.Start();
            var answered = liar.AcceptTcpClientAsync().ContinueWith(task =>
            {
                using var client = task.Result;
                _ = client.GetStream().Read(new byte[4096]);
                client.GetStream().Write("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8);
            });
            var foreign = ((IPEndPoint)liar.LocalEndpoint).Port;
            var fooled = receiver.VerifyAt(foreign);
            answered.Wait(3000);
            liar.Stop();
            checks.Check("outro programa que responde 200 a tudo não passa pelo receptor do app", !fooled && answered.IsCompletedSuccessfully);

            // Somebody else has the port: no listening, no identity, no hooks written.
            using var late = new ClaudeReceiver(receiver.Port, data);
            checks.Check("porta já de outro: o receptor não abre, não se reconhece e diz que está ocupada",
                !late.Listening && !late.Verify() && late.GetStatus(DateTimeOffset.Now).StateSource.Contains("ocupada", StringComparison.Ordinal));
            var home = Path.Combine(fakeHome, "porta-de-outro", ".claude");
            Directory.CreateDirectory(home);
            var file = Path.Combine(home, "settings.json");
            const string original = "{ \"model\": \"opus\" }";
            File.WriteAllText(file, original);
            var keyBefore = ClaudeSecret.Read(data);
            var no = ClaudeHooks.Install(home, data, DateTime.Now, late.Verify);
            checks.Check("porta já de outro: instalar hooks é recusado sem tocar nos ajustes nem na chave",
                !no.Ok && no.Message.Contains("porta", StringComparison.Ordinal) && File.ReadAllText(file) == original &&
                Directory.GetFiles(home).Length == 1 && ClaudeSecret.Read(data) == keyBefore, no.Message);
            var asked = 0;
            no = ClaudeHooks.Install(home, data, DateTime.Now, () => ++asked == 1);
            checks.Check("porta perdida entre o clique e a gravação: nada é gravado", !no.Ok && asked == 2 && File.ReadAllText(file) == original, no.Message);
            using (var live = Board.ClaudeSource())
                checks.Check("o painel usa o receptor com chave", live is ClaudeReceiver && ReferenceEquals(ClaudeReceiver.Current, live));
            checks.Check("app sem receptor (prévia, amostra) não instala hooks", ClaudeReceiver.Current is null && !ClaudeHooks.Install().Ok);
            checks.Check("aviso de porta tomada só com hooks instalados", MustWarn(false, () => true) && !MustWarn(false, () => false) && !MustWarn(true, () => true));

            // Hooks of the version before (no secret, 2 s) are incomplete, and completing them replaces them.
            File.WriteAllText(file, "{\"hooks\":{" + string.Join(",", ClaudeHooks.Events.Select(ev =>
                $"\"{ev}\":[{{\"hooks\":[{{\"type\":\"http\",\"url\":\"{ClaudeHooks.EventUrl(ev)}\",\"timeout\":2}}]}}]")) + "}}");
            var old = ClaudeHooks.Check(home, data);
            var fixedUp = ClaudeHooks.Install(home, data, DateTime.Now, receiver.Verify);
            var now = ClaudeHooks.Check(home, data);
            checks.Check("hooks antigos sem a chave contam como incompletos e são trocados, sem duplicar",
                old is { State: ClaudeHooks.State.Partial, InstalledCount: 0 } && fixedUp is { Ok: true, AddedCount: 8 } && now.State == ClaudeHooks.State.Connected &&
                File.ReadAllText(file).Split("/claude/Stop\"").Length == 2, fixedUp.Message);
            checks.Check("instalar do zero troca a chave; a antiga deixa de valer", ClaudeSecret.Read(data) is { } fresh && fresh != secret &&
                Post(receiver.Port, "Stop", ok, secret) == 401 && Post(receiver.Port, "Stop", ok, fresh) == 200);

            // The linked receiver (no secret) must not be answering beside this one.
            using var alone = new ClaudeReceiver(0, data);
            var openBeside = false;
            if (ClaudeIntegration.Port != alone.Port)
            {
                try
                {
                    using var probe = new TcpListener(IPAddress.Loopback, ClaudeIntegration.Port);
                    probe.Start();
                }
                catch (SocketException) { openBeside = true; }
            }
            // With the port taken by an app in use on this computer nothing can be said here.
            if (!openBeside) checks.Check("o receptor sem chave do arquivo ligado não fica aberto ao lado deste", true);
            else if (OperatingSystem.IsLinux()) checks.Check("o receptor sem chave do arquivo ligado não fica aberto ao lado deste", false);
        }
        finally
        {
            HostSystem.HomeOverride = previousHome;
        }

        // The button of the window follows the port.
        Offscreen.Start();
        var status = new ClaudeHooks.Status(ClaudeHooks.State.NotConnected, "~/.claude/settings.json", 0, 8, ClaudeHooks.Events, false);
        foreach (var lost in new[] { PortLost, null })
        {
            var win = ClaudeEstadoWindow.CreateForTests(new(ClaudeConnect.State.NotConnected, "x", "y"), status,
                () => new(ClaudeConnect.State.NotConnected, "x", "y"), () => status, () => new(false, ""), () => new(false, ""), receiverError: lost);
            checks.Check(lost is null ? "com a porta do QuotaDesk, o botão Instalar hooks fica ativo" : "com a porta de outro, o botão Instalar hooks fica desligado",
                win.InstallHooksButtonForTests.IsEnabled == lost is null);
            win.Close();
        }
    }

    /// <summary>
    /// What a hook can cost the Claude Code, as a client with the hook's own timeout sees it: a receiver that accepts and
    /// never answers, and nobody at the port. The wait itself is Claude Code's; here it is the limit written in the hook.
    /// </summary>
    private static void RunTransportChecks(ModuleChecks checks)
    {
        var deaf = new TcpListener(IPAddress.Loopback, 0);
        deaf.Start();
        try
        {
            var port = ((IPEndPoint)deaf.LocalEndpoint).Port;
            var clock = Stopwatch.StartNew();
            var timedOut = false;
            try { Post(port, "PreToolUse", "{}", "x", ClaudeHooks.HookTimeoutSeconds); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { timedOut = true; }
            checks.Check("receptor que aceita e não responde custa no máximo cerca de 1 s por evento",
                timedOut && clock.ElapsedMilliseconds is >= 800 and < 1800, $"{clock.ElapsedMilliseconds} ms");
            deaf.Stop();
            clock.Restart();
            var refused = false;
            try { Post(port, "PreToolUse", "{}", "x", 10); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { refused = true; }
            // Windows itself retries a refused loopback connection for about 2 seconds.
            checks.Check("receptor ausente recusa a conexão sem esperar o limite", refused && clock.ElapsedMilliseconds < (OperatingSystem.IsWindows() ? 5000 : 500), $"{clock.ElapsedMilliseconds} ms");
        }
        finally { deaf.Stop(); }
    }

    /// <summary>Runs the change with another thread writing exactly at the barrier.</summary>
    private static T WithWriter<T>(Action write, bool after, Func<T> change)
    {
        using var reached = new ManualResetEventSlim();
        using var written = new ManualResetEventSlim();
        var done = false;
        var writer = new Thread(() => { reached.Wait(); try { write(); } finally { written.Set(); } });
        writer.Start();
        void Barrier(string _) { if (done) return; done = true; reached.Set(); written.Wait(); }
        if (after) SettingsFile.AfterCommitForTests = Barrier; else SettingsFile.BeforeCommitForTests = Barrier;
        try { return change(); }
        finally
        {
            SettingsFile.BeforeCommitForTests = SettingsFile.AfterCommitForTests = null;
            reached.Set();
            writer.Join();
        }
    }

    private static void RunConcurrencyChecks(ModuleChecks checks, string root, DateTime now)
    {
        var data = Path.Combine(root, "dados");
        (string Home, string File) Folder(string name, string? text)
        {
            var home = Path.Combine(root, name, ".claude");
            Directory.CreateDirectory(home);
            var file = Path.Combine(home, "settings.json");
            if (text is not null) File.WriteAllText(file, text, new UTF8Encoding(false));
            return (home, file);
        }
        const string a = "{ \"model\": \"A\" }", b = "{ \"model\": \"B\", \"novo\": 1 }", c = "{ \"model\": \"C\" }";
        var changes = new (string Name, Func<string, (bool Ok, string Message)> Run, string Start)[]
        {
            ("instalar hooks", h => { var r = ClaudeHooks.Install(h, data, now, () => true); return (r.Ok, r.Message); }, a),
            ("conectar limites", h => { var r = ClaudeConnect.Connect(h, data, now); return (r.Ok, r.Message); }, a),
        };
        var n = 0;
        foreach (var (name, run, start) in changes)
        {
            var (home, file) = Folder("antes" + ++n, start);
            var r = WithWriter(() => File.WriteAllText(file, b), false, () => run(home));
            checks.Check($"{name}: outro programa grava antes da troca: aborta, o que ele gravou fica, sem temporário",
                !r.Ok && File.ReadAllText(file) == b && Directory.GetFiles(home, "*.tmp").Length == 0, r.Message);
            (home, file) = Folder("depois" + n, start);
            r = WithWriter(() => File.WriteAllText(file, c), true, () => run(home));
            checks.Check($"{name}: outro programa grava depois da troca: nada é desfeito por cima dele", !r.Ok && File.ReadAllText(file) == c, r.Message);
            (home, file) = Folder("nasceu" + n, null);
            r = WithWriter(() => File.WriteAllText(file, b), false, () => run(home));
            checks.Check($"{name}: arquivo que nasce durante a operação fica como o outro programa fez", !r.Ok && File.ReadAllText(file) == b, r.Message);
        }

        foreach (var (name, install) in new[] { ("remover hooks", true), ("desconectar limites", false) })
        {
            var (home, file) = Folder("tirar" + install, a);
            if (install) ClaudeHooks.Install(home, data, now, () => true); else ClaudeConnect.Connect(home, data, now);
            var ok = WithWriter(() => File.WriteAllText(file, b), false, () => install ? ClaudeHooks.Remove(home, data, now).Ok : ClaudeConnect.Disconnect(home, data, now).Ok);
            checks.Check($"{name}: outro programa grava antes da troca: aborta e o que ele gravou fica", !ok && File.ReadAllText(file) == b);
        }

        // The undo, only of this change.
        var (undoHome, undoFile) = Folder("desfazer", a);
        var undone = SettingsFile.Commit(undoFile, _ => SettingsFile.Edit.To(b), null, () => false);
        checks.Check("gravação não confirmada volta byte a byte ao que era", undone.State == SettingsFile.State.Undone && File.ReadAllText(undoFile) == a && Directory.GetFiles(undoHome).Length == 1, undone.ToString());
        undone = SettingsFile.Commit(undoFile, _ => SettingsFile.Edit.To(b), null, () => { File.WriteAllText(undoFile, c); return false; });
        checks.Check("gravação não confirmada não desfaz por cima de quem gravou durante a conferência", undone.State == SettingsFile.State.ChangedAfter && File.ReadAllText(undoFile) == c, undone.ToString());
        File.WriteAllText(undoFile, a);
        undone = WithWriter(() => File.WriteAllText(undoFile, c), true, () => SettingsFile.Commit(undoFile, _ => SettingsFile.Edit.To(b), null));
        checks.Check("sem conferência própria, quem grava logo depois também é percebido", undone.State == SettingsFile.State.ChangedAfter && File.ReadAllText(undoFile) == c, undone.ToString());
        var failed = SettingsFile.Commit(undoFile, _ => throw new IOException("teste"), null);
        checks.Check("falha antes da troca não toca no arquivo", failed.State == SettingsFile.State.Failed && File.ReadAllText(undoFile) == c);
        var latin = new byte[] { (byte)'{', (byte)'"', 0xE7, (byte)'"', (byte)':', (byte)'1', (byte)'}' };
        File.WriteAllBytes(undoFile, latin);
        checks.Check("arquivo que não é UTF-8 não é regravado", !ClaudeHooks.Install(undoHome, data, now, () => true).Ok && File.ReadAllBytes(undoFile).AsSpan().SequenceEqual(latin));

        // Two operations of the app at once (two windows): both end up in the file.
        for (var round = 0; round < 12; round++)
        {
            var (home, file) = Folder("duas" + round, a);
            using var together = new Barrier(2);
            var results = new string[2];
            var threads = new[]
            {
                new Thread(() => { together.SignalAndWait(); var r = ClaudeHooks.Install(home, data, now, () => true); results[0] = r.Ok ? "ok" : r.Message; }),
                new Thread(() => { together.SignalAndWait(); var r = ClaudeConnect.Connect(home, data, now); results[1] = r.Ok ? "ok" : r.Message; })
            };
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            var good = results.All(x => x == "ok") && ClaudeHooks.Check(home, data).State == ClaudeHooks.State.Connected &&
                       ClaudeConnect.Check(home, data).State == ClaudeConnect.State.Connected && Directory.GetFiles(home, "*.tmp").Length == 0;
            if (good && round < 11) continue;
            checks.Check("duas operações ao mesmo tempo: as duas ficam no arquivo (12 rodadas)", good, $"rodada {round}: {results[0]}/{results[1]}");
            break;
        }
        // The same, deterministic: the second one starts while the first is at the barrier, and has to wait for it.
        {
            var (home, _) = Folder("fila", a);
            Task<bool>? second = null;
            SettingsFile.BeforeCommitForTests = _ =>
            {
                SettingsFile.BeforeCommitForTests = null;
                second = Task.Run(() => ClaudeConnect.Connect(home, data, now).Ok);
                second.Wait(400);
            };
            var first = ClaudeHooks.Install(home, data, now, () => true).Ok;
            SettingsFile.BeforeCommitForTests = null;
            checks.Check("a segunda operação espera a primeira terminar e as duas valem",
                first && second!.Result && ClaudeHooks.Check(home, data).State == ClaudeHooks.State.Connected && ClaudeConnect.Check(home, data).State == ClaudeConnect.State.Connected);
        }

        // QuotaDesk's own settings.json: another writer is merged, not lost.
        var (_, own) = Folder("proprio", """{"NotifyRenewals":true,"WeatherEnabled":false,"Futura":{"v":1}}""");
        var settings = Modules.LoadSettings(own);
        settings.CustomPath = own;
        var before = Modules.Known(settings);
        settings.NotifyRenewals = false;
        var saved = WithWriter(() => File.WriteAllText(own, """{"NotifyRenewals":true,"WeatherEnabled":true,"Futura":{"v":2},"Outra":3}"""), false,
            () => Modules.SaveSettings(settings, extra => extra["Minha"] = 4, own, before));
        var after = JsonNode.Parse(File.ReadAllText(own))!;
        checks.Check("settings.json do QuotaDesk: gravação concorrente é relida e as duas mudanças ficam",
            saved && !after["NotifyRenewals"]!.GetValue<bool>() && after["WeatherEnabled"]!.GetValue<bool>() &&
            after["Futura"]!["v"]!.GetValue<int>() == 2 && after["Outra"]!.GetValue<int>() == 3 && after["Minha"]!.GetValue<int>() == 4, after.ToJsonString());
        checks.Check("settings.json do QuotaDesk: o valor em memória passa a ser o que ficou no disco", Modules.SavedSettings(settings) is { NotifyRenewals: false, WeatherEnabled: true });
        var backup = File.ReadAllText(own + ".bak");
        checks.Check("settings.json do QuotaDesk: o .bak é o arquivo de antes da troca", backup.Contains("\"Outra\":3", StringComparison.Ordinal));
        File.WriteAllText(own, "{ quebrado");
        saved = Modules.SaveSettings(settings, null, own);
        checks.Check("settings.json do QuotaDesk: arquivo quebrado não substitui a última cópia boa", saved && File.ReadAllText(own + ".bak") == backup && JsonNode.Parse(File.ReadAllText(own))!["Outra"]!.GetValue<int>() == 3);
        var (busyHome, busyFile) = Folder("claude-ocupado", a);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        SettingsFile.BeforeCommitForTests = path =>
        {
            if (path != busyFile) return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("tempo de espera do teste");
        };
        var busy = Task.Run(() => ClaudeHooks.Install(busyHome, data, now, () => true).Ok);
        Task<bool>? ownSave = null;
        var savedWhileBusy = false;
        try
        {
            if (entered.Wait(TimeSpan.FromSeconds(5)))
            {
                ownSave = Task.Run(() => Modules.SaveSettings(settings, null, own));
                savedWhileBusy = ownSave.Wait(TimeSpan.FromSeconds(2)) && ownSave.Result;
            }
        }
        finally { release.Set(); SettingsFile.BeforeCommitForTests = null; }
        checks.Check("settings do QuotaDesk salva enquanto a transação do Claude está pausada",
            busy.Result && savedWhileBusy);
        ownSave?.Wait();

        var always = 0;
        SettingsFile.BeforeCommitForTests = _ => File.WriteAllText(own, $"{{\"vez\":{++always}}}");
        try { saved = Modules.SaveSettings(settings, null, own); } finally { SettingsFile.BeforeCommitForTests = null; }
        checks.Check("settings.json do QuotaDesk: quem muda sem parar faz o salvamento desistir, sem perder o dele",
            !saved && always == 4 && File.ReadAllText(own) == "{\"vez\":4}", $"{saved} {always}");
    }

    /// <summary>Modes and links of real Unix files (macOS and Linux only).</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static void RunUnixFileChecks(ModuleChecks checks, string root, DateTime now)
    {
        const UnixFileMode priv = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var data = Path.Combine(root, "dados");
        Directory.CreateDirectory(data);

        (bool Ok, UnixFileMode Temp, string? Backup) Run(string kind, string home, string file, Action? atBarrier = null)
        {
            var temp = UnixFileMode.None;
            SettingsFile.BeforeCommitForTests = path =>
            {
                var target = SettingsFile.Resolve(path);
                foreach (var f in Directory.GetFiles(Path.GetDirectoryName(target)!, Path.GetFileName(target) + ".quotadesk-*.tmp")) temp = File.GetUnixFileMode(f);
                atBarrier?.Invoke();
            };
            try
            {
                switch (kind)
                {
                    case "hooks": { var r = ClaudeHooks.Install(home, data, now, () => true); return (r.Ok, temp, r.Backup); }
                    case "statusLine": { var r = ClaudeConnect.Connect(home, data, now); return (r.Ok, temp, r.Backup); }
                    default: return (Modules.SaveSettings(new AppSettings { NotifyRenewals = false }, null, file), temp, file + ".bak");
                }
            }
            finally { SettingsFile.BeforeCommitForTests = null; }
        }

        foreach (var kind in new[] { "hooks", "statusLine", "settings do QuotaDesk" })
        {
            var slug = kind.Split(' ')[0];
            foreach (var mode in new[] { priv, priv | UnixFileMode.GroupRead, priv | UnixFileMode.GroupRead | UnixFileMode.OtherRead })
            {
                var home = Path.Combine(root, $"{slug}-{(int)mode}", ".claude");
                Directory.CreateDirectory(home);
                var file = Path.Combine(home, "settings.json");
                File.WriteAllText(file, "{\"model\":\"opus\"}");
                File.SetUnixFileMode(file, mode);
                var r = Run(kind, home, file);
                var backupMode = kind == "settings do QuotaDesk" ? mode : priv;
                checks.Check($"{kind}: modo {Convert.ToString((int)mode, 8)} fica no arquivo e no temporário; cópia em {Convert.ToString((int)backupMode, 8)}",
                    r.Ok && r.Temp == mode && File.GetUnixFileMode(file) == mode && File.GetUnixFileMode(r.Backup!) == backupMode,
                    $"{r.Ok} temp={r.Temp} final={File.GetUnixFileMode(file)}");
            }

            // A link of dotfiles, relative and in two steps: it stays a link, and the repository's file is what changes.
            var linked = Path.Combine(root, slug + "-link", ".claude");
            var repo = Path.Combine(root, slug + "-link", "dotfiles");
            Directory.CreateDirectory(linked);
            Directory.CreateDirectory(repo);
            var real = Path.Combine(repo, "claude.json");
            File.WriteAllText(real, "{\"model\":\"opus\"}");
            File.SetUnixFileMode(real, priv);
            File.CreateSymbolicLink(Path.Combine(repo, "atual.json"), "claude.json");
            var link = Path.Combine(linked, "settings.json");
            File.CreateSymbolicLink(link, "../dotfiles/atual.json");
            var l = Run(kind, linked, link);
            checks.Check($"{kind}: symlink (relativo, em dois passos) continua symlink e o arquivo do repositório é o que muda, em 600",
                l.Ok && new FileInfo(link).LinkTarget == "../dotfiles/atual.json" && new FileInfo(Path.Combine(repo, "atual.json")).LinkTarget == "claude.json" &&
                File.ReadAllText(real).Contains(kind == "hooks" ? "Authorization" : kind == "statusLine" ? "claude-statusline.sh" : "NotifyRenewals", StringComparison.Ordinal) &&
                File.GetUnixFileMode(real) == priv && Directory.GetFiles(repo, "*.tmp").Length == 0);

            // The link is pointed elsewhere during the operation.
            var otherFile = Path.Combine(repo, "outro.json");
            File.WriteAllText(otherFile, "{\"outro\":1}");
            var realBefore = File.ReadAllText(real);
            if (kind != "settings do QuotaDesk")
            {
                File.WriteAllText(real, realBefore = "{\"model\":\"opus\"}");
                var moved = Run(kind, linked, link, () => { File.Move(link, link + ".velho"); File.CreateSymbolicLink(link, "../dotfiles/outro.json"); });
                checks.Check($"{kind}: symlink trocado durante a operação aborta, sem mudar nenhum dos dois arquivos",
                    !moved.Ok && File.ReadAllText(real) == realBefore && File.ReadAllText(otherFile) == "{\"outro\":1}");
            }

            // A folder that is itself a link: the relative link below it means another place for the system.
            var odd = Path.Combine(root, slug + "-estranho");
            Directory.CreateDirectory(Path.Combine(odd, "longe", "fundo"));
            Directory.CreateSymbolicLink(Path.Combine(odd, ".claude"), Path.Combine(odd, "longe", "fundo"));
            const string sameBytes = "{\"certo\":1}";
            var actual = Path.Combine(odd, "longe", "certo.json");
            var decoy = Path.Combine(odd, "certo.json");
            File.WriteAllText(actual, sameBytes);
            File.WriteAllText(decoy, sameBytes);
            File.SetUnixFileMode(actual, priv | UnixFileMode.GroupRead);
            File.CreateSymbolicLink(Path.Combine(odd, "longe", "fundo", "settings.json"), "../certo.json");
            var alias = Path.Combine(odd, ".claude", "settings.json");
            var undone = SettingsFile.Commit(alias, _ => SettingsFile.Edit.To("{}"), null, () =>
                File.ReadAllText(actual) != "{}" || File.ReadAllText(decoy) != sameBytes);
            checks.Check($"{kind}: rollback pelo pai symlink restaura o destino físico e seu modo",
                undone.State == SettingsFile.State.Undone && File.ReadAllText(actual) == sameBytes &&
                File.ReadAllText(decoy) == sameBytes && File.GetUnixFileMode(actual) == (priv | UnixFileMode.GroupRead));
            var o = Run(kind, Path.GetDirectoryName(alias)!, alias);
            checks.Check($"{kind}: pai symlink leva ao alvo físico mesmo com bytes idênticos em outro arquivo",
                o.Ok && File.ReadAllText(actual) != sameBytes && File.ReadAllText(decoy) == sameBytes &&
                new FileInfo(alias).LinkTarget == "../certo.json");

            var dangling = Path.Combine(odd, "pendente.json");
            var missing = Path.Combine(odd, "ausente.json");
            File.CreateSymbolicLink(dangling, missing);
            var refused = SettingsFile.Commit(dangling, _ => SettingsFile.Edit.To("{}"), null);
            checks.Check($"{kind}: destino não confirmado é recusado sem substituir o symlink pendente",
                refused.State == SettingsFile.State.Failed && new FileInfo(dangling).LinkTarget == missing && !File.Exists(missing));

            // A change of permission made by the user meanwhile is not undone.
            var chmod = Path.Combine(root, slug + "-chmod", ".claude");
            Directory.CreateDirectory(chmod);
            var cf = Path.Combine(chmod, "settings.json");
            File.WriteAllText(cf, "{}");
            File.SetUnixFileMode(cf, priv | UnixFileMode.GroupRead);
            var ch = Run(kind, chmod, cf, () => File.SetUnixFileMode(cf, priv));
            checks.Check($"{kind}: modo mudado durante a operação não é perdido", (kind == "settings do QuotaDesk" || !ch.Ok) && File.GetUnixFileMode(cf) == priv);

            var fresh = Path.Combine(root, slug + "-novo", ".claude");
            Directory.CreateDirectory(fresh);
            var nf = Path.Combine(fresh, "settings.json");
            var f = Run(kind, fresh, nf);
            checks.Check($"{kind}: arquivo novo nasce só para o usuário (600)", f.Ok && f.Temp == priv && File.GetUnixFileMode(nf) == priv);
        }
        checks.Check("chave dos hooks só para o usuário (600)", File.GetUnixFileMode(ClaudeSecret.FilePath(data)) == priv);
    }
}
