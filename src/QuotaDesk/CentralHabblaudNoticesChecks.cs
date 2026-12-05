namespace AIUsageMonitor;

internal static class CentralHabblaudNoticesChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        static HabblaudClient.Waiting W(string id, string since = "1", string reason = "aprovar um comando") => new("Nome " + id, reason, id, since);
        static HabblaudClient.Reading At(long started, params HabblaudClient.Waiting[] who) => new(started, who);
        HabblaudClient.Reading none = At(0);
        var n = new HabblaudNotices();
        yield return ("Habblaud avisos: quem já esperava ao abrir não vira aviso", n.Fresh(At(0, W("a")), false).Count == 0 && n.Fresh(At(0, W("a")), false).Count == 0);
        var first = n.Fresh(At(0, W("a"), W("b")), false).Count;
        yield return ("Habblaud avisos: avisa na segunda leitura, só quem é novo", first == 0 && n.Fresh(At(0, W("a"), W("b")), false) is [{ Id: "b" }]);
        yield return ("Habblaud avisos: uma vez por espera, mesmo mudando o motivo", n.Fresh(At(0, W("a"), W("b", reason: "outro")), false).Count == 0 && n.Fresh(At(0, W("b")), false).Count == 0);
        yield return ("Habblaud avisos: uma leitura perdida não repete", n.Fresh(null, false).Count == 0 && n.Fresh(At(0, W("b")), false).Count == 0 && n.Fresh(At(0, W("b")), false).Count == 0);
        var again = n.Fresh(At(0, W("b", "2")), false).Count;
        yield return ("Habblaud avisos: respondeu e esperou de novo, avisa de novo", again == 0 && n.Fresh(At(0, W("b", "2")), false).Count == 1);
        var quick = n.Fresh(At(0, W("b", "2"), W("c")), false).Count + n.Fresh(At(0, W("b", "2")), false).Count + n.Fresh(At(0, W("b", "2"), W("c", "9")), false).Count;
        yield return ("Habblaud avisos: aprovado na hora não avisa", quick == 0);
        n = new();
        n.Fresh(none, false);
        n.Fresh(At(0, W("d")), true);
        yield return ("Habblaud avisos: olhando para o Habblaud não avisa, nem depois de sair", n.Fresh(At(0, W("d")), false).Count == 0 && n.Fresh(At(0, W("d")), false).Count == 0);
        for (var i = 0; i < 5; i++) n.Fresh(null, false);
        n.Fresh(At(0, W("d"), W("e")), false);
        yield return ("Habblaud avisos: quem passou a esperar durante a falha é avisado depois", n.Fresh(At(0, W("d"), W("e")), false) is [{ Id: "e" }]);
        var boot = At(100_000, W("d", "100200"), W("e", "100900"), W("f", "130000"));
        var silent = n.Fresh(boot, false).Count;
        yield return ("Habblaud avisos: reinício do Habblaud não repete os antigos, só o que veio depois", silent == 0 && n.Fresh(boot, false) is [{ Id: "f" }] && n.Fresh(boot, false).Count == 0);
        n = new();
        n.Fresh(none, false);
        n.Fresh(At(0, W("x"), W("y")), false);
        yield return ("Habblaud avisos: dois juntos viram um só aviso", n.Fresh(At(0, W("x"), W("y")), false) is { Count: 2 } two && HabblaudNotices.Describe(two) is { Title: "Habblaud · 2 agentes precisam de você", Text: "Nome x, Nome y" });
        var (title, text) = HabblaudNotices.Describe([new(new string('n', 500), "linha\n" + new string('m', 900))]);
        yield return ("Habblaud avisos: texto enorme cabe no Windows", title.Length <= 63 && text.Length <= 255 && !text.Contains('\n') && text.StartsWith("Linha"));
        yield return ("Habblaud avisos: sem motivo, diz o que fazer", HabblaudNotices.Describe([W("z", reason: "")]).Text.Length > 0);
        yield return ("Habblaud avisos: só sim ou não vale como chave", HabblaudNotices.Switch("true") == true && HabblaudNotices.Switch("false") == false && HabblaudNotices.Switch("null") is null && HabblaudNotices.Switch("\"true\"") is null && HabblaudNotices.Switch(null) is null);
        yield return ("Habblaud avisos: quem é e desde quando vêm da resposta", HabblaudClient.ReadWaiting("""{"agents":[{"id":"k1","name":"A","status":"waiting","waitingFor":"x","statusSince":1732850000123},{"name":"B","status":"waiting","statusSince":"?"}]}""")
            is [{ Id: "k1", Since: "1732850000123" }, { Id: "", Since: "" }]);
        using (var doc = System.Text.Json.JsonDocument.Parse("""{"agents":[],"meta":{"startedAt":1795927967345}}"""))
        using (var odd = System.Text.Json.JsonDocument.Parse("""{"agents":[],"meta":{"startedAt":"x"}}"""))
            yield return ("Habblaud avisos: desde quando ele está no ar", HabblaudClient.ReadSnapshot(doc.RootElement) is { Started: 1795927967345, Who.Count: 0 } && HabblaudClient.ReadSnapshot(odd.RootElement) is { Started: 0 });
        var folder = Directory.CreateTempSubdirectory("qd-t3waits-").FullName;
        var db = Path.Combine(folder, "t3 é teste.sqlite");
        var now = DateTimeOffset.Parse("2026-11-29T12:00:00Z");
        string Request(string id, string node, string kind, string status, string at) => $"insert into orchestration_v2_projection_runtime_requests values('{id}','{node}','{kind}','{status}','{at}',{(status == "resolved" ? "'x'" : "null")});";
        var made = T3Waits.Create(db, "create table orchestration_v2_projection_runtime_requests(id,node_id,kind,status,created_at,resolved_at);create table orchestration_v2_projection_nodes(node_id,provider_thread_id);create table orchestration_v2_projection_provider_threads(provider_thread_id,driver,payload_json);"
            + "insert into orchestration_v2_projection_nodes values('n1','p1'),('n2','p2'),('n3','p3');insert into orchestration_v2_projection_provider_threads values('p1','antigravity','{\"nativeThreadRef\":{\"nativeId\":\"75ab-1\"}}'),('p2','claudeAgent','{\"nativeThreadRef\":{\"nativeId\":\"c-2\"}}'),('p3','codex','{\"nativeThreadRef\":{\"nativeId\":\"../x\"}}');"
            + Request("r1", "n1", "file-change", "pending", "2026-11-29T11:59:30.000Z") + Request("r2", "n2", "user_input", "pending", "2026-11-29T11:59:00.000Z") + Request("r3", "n1", "command", "resolved", "2026-11-29T11:59:00.000Z")
            + Request("r4", "n2", "command", "pending", "2026-11-29T11:59:59.000Z") + Request("r5", "n2", "command", "pending", "2026-11-27T11:00:00.000Z") + Request("r6", "n3", "command", "pending", "2026-11-29T11:59:00.000Z"));
        var waits = T3Waits.Read(db, now);
        yield return ("Esperas do T3: só as pendentes, nem recém-criadas, nem velhas, nem com nome estranho", made && waits is [{ Provider: "antigravity", Session: "75ab-1", Kind: "file-change" }, { Provider: "claude", Session: "c-2", Kind: "question" }]);
        var target = Path.Combine(folder, "sub", "t3-waits.json");
        T3Waits.Write(target, waits ?? [], now);
        using (var written = System.Text.Json.JsonDocument.Parse(File.ReadAllText(target)))
            yield return ("Esperas do T3: o arquivo só tem conversa, tipo e horário", written.RootElement.GetProperty("at").GetInt64() == now.ToUnixTimeMilliseconds()
                && written.RootElement.GetProperty("waits").GetArrayLength() == 2 && written.RootElement.GetProperty("waits")[0].EnumerateObject().Select(p => p.Name).SequenceEqual(["provider", "session", "kind", "since"]));
        File.WriteAllText(Path.Combine(folder, "lixo.sqlite"), new string('x', 5000));
        yield return ("Esperas do T3: banco ausente ou ilegível não vira 'ninguém espera'", T3Waits.Read(Path.Combine(folder, "nada.sqlite"), now) is null && T3Waits.Read(Path.Combine(folder, "lixo.sqlite"), now) is null);
        yield return ("Habblaud avisos: desligado de fábrica", !new AppSettings().NotifyHabblaud);

        // the switch and the sound in one trip to the page; one reading for the tray and the Central.
        yield return ("Habblaud avisos: chave e som lidos numa ida só à página", HabblaudNotices.Both("[true,\"1|60\"]") is ("true", "\"1|60\"") && HabblaudNotices.Both("[null,null]") is ("null", "null")
            && HabblaudNotices.Both("null") is null && HabblaudNotices.Both("[true]") is null && HabblaudNotices.Both("x") is null && HabblaudNotices.Both(null) is null
            && HabblaudNotices.Switch(HabblaudNotices.Both("[false,null]")?.Switch) == false
            && HabblaudNotices.ReadBoth.Contains(HabblaudNotices.ReadSwitch) && HabblaudNotices.ReadBoth.Contains(HabblaudSound.Read));
        yield return ("Habblaud avisos: página lida a cada 700 ms em uso e a cada 2,5 s em outra janela", HabblaudNotices.SwitchInterval(true) == 700 && HabblaudNotices.SwitchInterval(false) == 2500);
        var origin = new Uri("http://127.0.0.1:9/");
        var gate = new TaskCompletionSource<HabblaudClient.Look>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (asked, told) = (0, 0);
        void Told(Uri at, HabblaudClient.Look look) { if (at == origin) Interlocked.Increment(ref told); }
        var reading = At(5, W("a"));
        bool shared, mapped;
        HabblaudClient.Looked += Told;
        try
        {
            HabblaudClient.LookOverrideForTests = at => { if (at != origin) return null; Interlocked.Increment(ref asked); return gate.Task; };
            var tray = HabblaudClient.TryWaitingAsync(origin, CancellationToken.None);
            var central = HabblaudClient.WaitingAsync(origin, CancellationToken.None);
            var third = HabblaudClient.LookAsync(origin);
            gate.SetResult(new(HabblaudClient.Status.Ready, reading));
            var (up, who) = central.GetAwaiter().GetResult();
            shared = ReferenceEquals(tray.GetAwaiter().GetResult(), reading) && up && ReferenceEquals(who, reading.Who) && ReferenceEquals(third.GetAwaiter().GetResult().Reading, reading)
                && Volatile.Read(ref asked) == 1 && Volatile.Read(ref told) == 1;
            HabblaudClient.LookOverrideForTests = at => at != origin ? null : Task.FromResult(new HabblaudClient.Look(HabblaudClient.Status.Ready, null));
            var noCount = HabblaudClient.WaitingAsync(origin, CancellationToken.None).GetAwaiter().GetResult();
            var trayNoCount = HabblaudClient.TryWaitingAsync(origin, CancellationToken.None).GetAwaiter().GetResult();
            HabblaudClient.LookOverrideForTests = at => at != origin ? null : Task.FromResult(new HabblaudClient.Look(HabblaudClient.Status.OtherProgram, null));
            var other = HabblaudClient.WaitingAsync(origin, CancellationToken.None).GetAwaiter().GetResult();
            HabblaudClient.LookOverrideForTests = at => at != origin ? null : throw new HttpRequestException("fora do ar");
            var broken = HabblaudClient.LookAsync(origin).GetAwaiter().GetResult();
            var trayBroken = HabblaudClient.TryWaitingAsync(origin, CancellationToken.None).GetAwaiter().GetResult();
            mapped = noCount is (true, { Count: 0 }) && trayNoCount is null && other is (false, { Count: 0 })
                && broken is { Up: false, Status: HabblaudClient.Status.NotAnswering, Reading: null } && trayBroken is null;
        }
        finally
        {
            HabblaudClient.LookOverrideForTests = null;
            HabblaudClient.Looked -= Told;
        }
        yield return ("Habblaud avisos: bandeja e Central pedindo juntas fazem uma leitura só, entregue às duas", shared);
        yield return ("Habblaud avisos: contagem que falha não vira 'fora do ar'; outro programa ou erro não acende nada", mapped);
        // an error nobody expected ends that reading only. Were it kept as "in flight", every later look would
        // get the same broken answer until the app was opened again.
        var unlucky = new Uri("http://127.0.0.1:10/");
        var (tries, failed, recovered) = (0, 0, false);
        try
        {
            HabblaudClient.LookOverrideForTests = at =>
            {
                if (at != unlucky) return null;
                // Once before there is a task to wait for, once inside it.
                return Interlocked.Increment(ref tries) switch
                {
                    1 => throw new NotSupportedException("teste"),
                    2 => Task.FromException<HabblaudClient.Look>(new NotSupportedException("teste")),
                    _ => Task.FromResult(new HabblaudClient.Look(HabblaudClient.Status.Ready, reading))
                };
            };
            for (var i = 0; i < 3; i++)
                try { recovered = ReferenceEquals(HabblaudClient.LookAsync(unlucky).GetAwaiter().GetResult().Reading, reading); }
                catch (NotSupportedException) { failed++; }
        }
        finally { HabblaudClient.LookOverrideForTests = null; }
        yield return ("Habblaud avisos: um erro inesperado não prende a leitura seguinte", tries == 3 && failed == 2 && recovered);
        yield return ("Habblaud avisos: a Central lê a cada 3,5 s (30 s com ele fora e o painel fechado) e espera 5 s depois da leitura de outro",
            CentralForm.HabblaudWait(true, true) == 3.5 && CentralForm.HabblaudWait(false, true) == 30 && CentralForm.HabblaudWait(true, false) == 5 && CentralForm.HabblaudWait(false, false) == 30);
        yield return ("Habblaud avisos: duas falhas seguidas continuam separadas por 3,5 s, venha a leitura de quem vier",
            CentralForm.HabblaudMissCounts(true, TimeSpan.Zero) && !CentralForm.HabblaudMissCounts(false, TimeSpan.FromSeconds(1)) && CentralForm.HabblaudMissCounts(false, TimeSpan.FromSeconds(4)));
    }
}
