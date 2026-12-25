using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>Checks of the T3 discovery with simulated files. No network, no real T3 needed.</summary>
internal static class CentralT3Checks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        const string good = """{"version":1,"pid":4242,"host":"127.0.0.1","port":3773,"origin":"http://127.0.0.1:3773","serverVersion":"0.1.13","ownerId":"x"}""";
        var rt = CentralT3Discovery.ReadRuntime(good);
        yield return ("T3: registro do servidor lido (porta, PID, versão)", rt.Port == 3773 && rt.Pid == 4242 && rt.ServerVersion == "0.1.13");
        yield return ("T3: origem em loopback aceita", CentralT3Discovery.CheckOrigin(rt) is null);

        CentralT3Discovery.Runtime With(string host, int port, string origin, int version = 1) => rt with { Host = host, Port = port, Origin = origin, Version = version };
        yield return ("T3: endereço da rede local recusado", CentralT3Discovery.CheckOrigin(With("192.168.0.10", 3773, "http://192.168.0.10:3773")) is not null);
        yield return ("T3: endereço genérico 0.0.0.0 recusado", CentralT3Discovery.CheckOrigin(With("0.0.0.0", 3773, "http://0.0.0.0:3773")) is not null);
        yield return ("T3: origem com usuário e senha recusada", CentralT3Discovery.CheckOrigin(With("127.0.0.1", 3773, "http://a:b@127.0.0.1:3773")) is not null);
        yield return ("T3: origem com porta diferente do registro recusada", CentralT3Discovery.CheckOrigin(With("127.0.0.1", 3773, "http://127.0.0.1:4000")) is not null);
        yield return ("T3: origem https ou com caminho recusada",
            CentralT3Discovery.CheckOrigin(With("127.0.0.1", 3773, "https://127.0.0.1:3773")) is not null &&
            CentralT3Discovery.CheckOrigin(With("127.0.0.1", 3773, "http://127.0.0.1:3773/pair#token=x")) is not null);
        yield return ("T3: versão de registro desconhecida recusada", CentralT3Discovery.CheckOrigin(With("127.0.0.1", 3773, "http://127.0.0.1:3773", 2)) is not null);
        yield return ("T3: porta fora da faixa recusada", CentralT3Discovery.CheckOrigin(With("127.0.0.1", 80, "http://127.0.0.1:80")) is not null);

        var partial = false;
        try { CentralT3Discovery.ReadRuntime("""{"version":1,"host":"127.0.0.1"}"""); }
        catch (FormatException) { partial = true; }
        yield return ("T3: registro incompleto vira estado recuperável (sem PID/porta)", partial);

        var d = CentralT3Discovery.ReadDescriptor("""{"environmentId":"00001111-1111-4222-8333-444455556666","serverVersion":"0.1.13","orchestrationProtocolVersion":2,"label":"x"}""");
        yield return ("T3: descritor do ambiente lido (id, versão, protocolo)", d.EnvironmentId == Guid.Parse("00001111-1111-4222-8333-444455556666") && d.Protocol == 2);
        bool Refused(string json) { try { CentralT3Discovery.ReadDescriptor(json); return false; } catch (JsonException) { return true; } }
        yield return ("T3: descritor sem id, com id curto ou raiz não-objeto é recusado",
            Refused("""{"serverVersion":"0.1.13"}""") && Refused("""{"environmentId":"00001111"}""") && Refused("""[1]"""));
        var hugeProtocol = CentralT3Discovery.ReadDescriptor("""{"environmentId":"00001111-1111-4222-8333-444455556666","orchestrationProtocolVersion":99999999999}""");
        yield return ("T3: protocolo fora da faixa vira 0 (incompatível), sem exceção", hugeProtocol.Protocol == 0);
        yield return ("T3: identificador do ambiente exige GUID inteiro",
            CentralT3Discovery.TryEnvironmentId(" 00001111-1111-4222-8333-444455556666\n", out _) && !CentralT3Discovery.TryEnvironmentId("00001111", out _) &&
            !CentralT3Discovery.TryEnvironmentId("00000000-0000-0000-0000-000000000000", out _) && !CentralT3Discovery.TryEnvironmentId(null, out _));
        var rootArray = false;
        try { CentralT3Discovery.ReadRuntime("[]"); } catch (FormatException) { rootArray = true; }
        yield return ("T3: registro com raiz não-objeto vira estado recuperável", rootArray);
        yield return ("T3: registro com host localhost recusado (só 127.0.0.1)", CentralT3Discovery.CheckOrigin(With("localhost", 3773, "http://127.0.0.1:3773")) is not null);

        var origin = new Uri("http://127.0.0.1:3773");
        yield return ("T3: navegação só dentro da mesma origem",
            CentralT3Discovery.SameOrigin(origin, "http://127.0.0.1:3773/pair") &&
            !CentralT3Discovery.SameOrigin(origin, "http://127.0.0.1:3774/") &&
            !CentralT3Discovery.SameOrigin(origin, "http://localhost:3773/") &&
            !CentralT3Discovery.SameOrigin(origin, "https://app.t3.codes/") &&
            !CentralT3Discovery.SameOrigin(origin, "http://u:p@127.0.0.1:3773/"));
        var lo = System.Net.IPAddress.Loopback;
        var one = CentralT3Discovery.Pick([(lo, 3773, 10), (lo, 5000, 11)], 3773);
        yield return ("T3: dono exato de 127.0.0.1:porta", one is { Pid: 10, Exposed: false });
        var wild = CentralT3Discovery.Pick([(lo, 3773, 10), (System.Net.IPAddress.Any, 3773, 10)], 3773);
        yield return ("T3: mesma porta em 0.0.0.0 marca exposição à rede", wild.Exposed);
        var other = CentralT3Discovery.Pick([(System.Net.IPAddress.Parse("127.0.0.2"), 3773, 12)], 3773);
        yield return ("T3: outro endereço de loopback não conta como dono", other.Pid is null && other.Exposed);
        yield return ("T3: dois donos diferentes = ambíguo (sem dono)", CentralT3Discovery.Pick([(lo, 3773, 10), (lo, 3773, 13)], 3773).Pid is null);
        yield return ("T3: barra de fábrica embutida e aceita (três emojis e a bolinha)", CentralT3Look.Accepts(CentralT3Look.BuiltIn) && new[] { "🤖", "⏰", "✅", "barra-t3-pisca" }.All(CentralT3Look.BuiltIn.Contains));
        yield return ("T3: folha que carrega de fora é recusada",
            !CentralT3Look.Accepts("@import 'x'") && !CentralT3Look.Accepts("a{background:url(https://x)}") && !CentralT3Look.Accepts("a{background:UrL /**/ (x)}") &&
            !CentralT3Look.Accepts("a{background:u\\72l(x)}") && !CentralT3Look.Accepts("a{background:image-set('x' 1x)}") && !CentralT3Look.Accepts("@font-face{src:local(x)}") && !CentralT3Look.Accepts(new string(' ', CentralT3Look.MaxLength + 1)));
        yield return ("T3: folha ausente = a de fábrica", CentralT3Look.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "x.css")) == CentralT3Look.BuiltIn);
        // 21/12/2026: an endless animation with a smooth curve draws at every refresh of the screen, all day.
        var endless = System.Text.RegularExpressions.Regex.Matches(System.Text.RegularExpressions.Regex.Replace(CentralT3Look.BuiltIn, @"/\*[\s\S]*?\*/", ""), @"([^{}]+)\{[^{}]*\binfinite\b[^{}]*\}")
            .SelectMany(m => m.Groups[1].Value.Split(',')).Select(x => x.Trim()).ToList();
        yield return ("T3: toda animação sem fim da barra anda em degraus", endless.Count >= 2 && endless.All(CentralT3Look.Economy.Contains) && CentralT3Look.Economy.Contains("steps(3, end) !important"));
        var dressed = CentralT3Look.Script(origin, "a{color:red}");
        yield return ("T3: os degraus vêm depois da folha da pessoa", CentralT3Look.Accepts(CentralT3Look.Economy)
            && dressed.IndexOf("a{color:red}", StringComparison.Ordinal) is > 0 and var own && dressed.IndexOf("steps(3, end)", StringComparison.Ordinal) > own);
        const string stateOk = """{"version":4,"appAsar":{"size":100,"mtimeMs":5000},"serverAsar":{"size":200,"mtimeMs":9000}}""";
        yield return ("T3: estado instalado confere versão 4 e arquivos iguais",
            CentralT3Look.MatchesState(stateOk, 100, 5500, 200, 8500) &&
            !CentralT3Look.MatchesState("""{"version":3,"appAsar":{"size":100,"mtimeMs":5000},"serverAsar":{"size":200,"mtimeMs":9000}}""", 100, 5000, 200, 9000) &&
            !CentralT3Look.MatchesState(stateOk, 101, 5000, 200, 9000) &&
            !CentralT3Look.MatchesState(stateOk, 100, 5000, 200, 15000) &&
            !CentralT3Look.MatchesState(null, 100, 5000, 200, 9000) &&
            !CentralT3Look.MatchesState("{", 100, 5000, 200, 9000));
        foreach (var check in CentralT3PolicyChecks.Run()) yield return check;
        // The guide's pure rules also run on Windows (System.Uri parses some inputs differently there).
        foreach (var check in CentralT3GuideLogicChecks.Run()) yield return check;
        foreach (var check in CentralT3SyncChecks.Run()) yield return check;
        foreach (var check in CentralHabblaudNoticesChecks.Run()) yield return check;
        yield return ("T3: porta sem ninguém = sem dono", CentralT3Discovery.Pick([], 3773) is { Pid: null, Exposed: false });
        // on screen the watch looks at every tick (3 s); out of sight, only every 15 s.
        yield return ("T3: vigia a cada tique na tela e a cada 15 s fora da vista",
            CentralT3Host.WatchDue(true, TimeSpan.Zero) && !CentralT3Host.WatchDue(false, TimeSpan.FromSeconds(12)) && CentralT3Host.WatchDue(false, TimeSpan.FromSeconds(15)));
    }
}
