using System.Text.Json;

namespace AIUsageMonitor;

internal static class MacActivityChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        if (OperatingSystem.IsWindows())
            yield return ("T3 Mac encontra o vínculo pelo turno do filho antes de o subagente ter sessão própria", Projection());
        const string When = "2026-12-12T02:01:00.345Z";
        var start = DateTimeOffset.Parse(When).ToUnixTimeMilliseconds();
        var cache = new MacMirror.ActivityCache();
        string[] Row(string session, string parent = "", string driver = "codex", string state = "running") =>
            [driver, session, parent, state, When];
        var rows = new[] { Row("main"), Row("child", "main"), Row("child", "main"), Row("other", driver: "claudeAgent"),
            Row("ag", driver: "antigravity", state: "waiting"), Row("bad/id"), Row("invalid", driver: "x"),
            Row("done", state: "completed"), new[] { "codex", "bad", "", "running", "?" } };
        var wire = JsonSerializer.Serialize(new { activity = rows, rows = Array.Empty<string[]>() });
        var parsed = MacApprovals.Parse(wire, "activity", 5)!;
        cache.Update(parsed, [new("claude", "main", "question", start)], 1);
        var first = cache.Read(2);
        yield return ("T3 Mac reconhece principais e filhos sem arquivo, uma vez por sessão e provedor",
            first.Count == 4 && first.Contains(new("main", null, "codex", "working", start))
            && first.Contains(new("child", "main", "codex", "working", start))
            && first.Contains(new("other", null, "claude", "working", start))
            && first.Contains(new("ag", null, "antigravity", "waiting", start)));
        cache.Update(parsed, [new("codex", "child", "command", start)], 10_000);
        var mixed = cache.Read(39_999);
        yield return ("T3 Mac atribui a espera só à sessão certa e expira sem nova leitura",
            mixed.SingleOrDefault(t => t.State == "waiting" && t.Provider == "codex")?.Session == "child"
            && cache.Read(40_000).Count == 0);
        var many = JsonSerializer.Serialize(new { activity = Enumerable.Range(0, 110).Select(i => Row($"s-{i}")) });
        cache.Update(MacApprovals.Parse(many, "activity", 5)!, [], 50_000);
        yield return ("T3 Mac aceita várias conversas simultâneas com limite", cache.Read(50_001).Count == 100);
        cache.Update([], [], 50_002);
        yield return ("T3 Mac encerra sessões ausentes na próxima leitura", cache.Read(50_003).Count == 0);

#if WITH_CENTRAL
        var local = new AgentStatus("codex", "Codex e Work", ActivityState.Idle, true, "", "",
            ProviderSnapshot.Unavailable("Codex", "teste", "teste"));
        var running = CodexAgent.WithMac(local, first);
        yield return ("Codex no Mac ativa o cartão sem trocar a cota ou seus avisos",
            running is { State: ActivityState.Working, Phase: null } && ReferenceEquals(running.Quota, local.Quota)
            && running.ActivityAt?.ToUnixTimeMilliseconds() == start);
        yield return ("Codex no Mac supera conclusão local e respeita aprovações e alertas",
            CodexAgent.WithMac(local with { State = ActivityState.Waiting }, first).State == ActivityState.Working
            && CodexAgent.WithMac(local with { State = ActivityState.Working }, mixed) is { State: ActivityState.Waiting, Phase: "needs_user" }
            && CodexAgent.WithMac(local with { State = ActivityState.Waiting, Phase = "needs_user" }, first).Phase == "needs_user"
            && CodexAgent.WithMac(local with { Phase = "error" }, first).Phase == "error");
        yield return ("Codex ignora outros provedores e atividade expirada",
            CodexAgent.WithMac(local, [.. first.Where(t => t.Provider != "codex")]) == local
            && CodexAgent.WithMac(local, cache.Read(50_004)) == local);
#endif
    }

    // Supply synthetic projection tables to the real SELECT without opening a user database or creating files.
    internal static bool Projection()
    {
        const string Tables = """
            with orchestration_v2_projection_threads(thread_id, active_provider_thread_id, deleted_at, archived_at) as (
                values ('main','other',null,null), ('child','p2',null,null), ('old','p3',null,null)
            ), orchestration_v2_projection_provider_threads(provider_thread_id,driver,payload_json) as (
                values ('p1','codex','{"nativeThreadRef":{"nativeId":"main-session"}}'),
                       ('p2','codex','{"nativeThreadRef":{"nativeId":"child-session"}}'),
                       ('p3','codex','{"nativeThreadRef":{"nativeId":"inactive"}}')
            ), orchestration_v2_projection_runs(run_id,thread_id,provider_thread_id,status,requested_at,completed_at,payload_json) as (
                values ('r1','main','p1','running','2026-12-01T11:59:00Z',null,'{}'),
                       ('r2','child','p2','running','2026-12-01T12:00:00Z',null,'{}'),
                       ('r3','old','p3','completed','2026-12-01T10:00:00Z','2026-12-01T11:00:00Z','{}')
            ), orchestration_v2_projection_subagents(child_thread_id,provider_thread_id,status,started_at,completed_at,run_id,parent_node_id) as (
                values ('child',null,'running','2026-12-01T12:00:00Z',null,'r1','node')
            ), orchestration_v2_projection_nodes(node_id,provider_thread_id) as (values ('node','p1')),
            """;
        var sql = Tables + MacMirror.ActivityQuery["with ".Length..];
        return T3Waits.Ask(":memory:", sql, 5) is
            [["codex", "child-session", "main-session", "running", _], ["codex", "main-session", "", "running", _]];
    }
}
