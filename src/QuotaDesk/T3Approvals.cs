using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// What an AI in T3 Code asks permission for, answered with one click of the person. The
/// request is read from T3's database, read-only, only when the buttons are drawn and once more at the click; the answer
/// goes through the T3 page the person paired in the Central, as T3's own button sends it. Nothing comes in by file, by
/// Habblaud or by any local address: only QuotaDesk's own buttons call <see cref="CentralT3Host.AnswerAsync"/>. One
/// request, allowed once; never "always", never by itself. Questions are answered in T3.
/// </summary>
internal static class T3Approvals
{
    /// <param name="Text">What will run or change, as T3 shows it, whole.</param>
    /// <param name="OnMac">Read on the Mac (MacApprovals) and answered through the Central's "T3 Mac" tab.</param>
    internal sealed record Approval(string Id, string Thread, string Session, string Kind, string Created, string Text, string Reason, string Title, bool OnMac = false);

    internal const string Query = """
        select r.runtime_request_id, r.thread_id, json_extract(p.payload_json, '$.nativeThreadRef.nativeId'), r.kind, r.created_at,
               json_extract(i.payload_json, '$.prompt'), json_extract(i.payload_json, '$.reason'), json_extract(i.payload_json, '$.options'), t.title
        from orchestration_v2_projection_runtime_requests r
        join orchestration_v2_projection_nodes n on n.node_id = r.node_id
        join orchestration_v2_projection_provider_threads p on p.provider_thread_id = n.provider_thread_id
        join orchestration_v2_projection_turn_items i on i.thread_id = r.thread_id and i.type = 'approval_request' and json_extract(i.payload_json, '$.requestId') = r.runtime_request_id
        left join orchestration_v2_projection_threads t on t.thread_id = r.thread_id
        where r.status = 'pending' and r.resolved_at is null and r.kind in ('command', 'file-change', 'file-read')
          and json_extract(r.payload_json, '$.responseCapability.type') <> 'not_resumable'
        order by r.created_at
        limit 50
        """;

    /// <summary>Null = could not read. Only what T3 itself offers to allow once.</summary>
    internal static IReadOnlyList<Approval>? Read(string path, DateTimeOffset now)
    {
        try
        {
            if (!File.Exists(path) || T3Waits.Ask(path, Query, 9) is not { } rows) return null;
            return Filter(rows, now, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    internal static IReadOnlyList<Approval>? Read() => Read(T3Waits.DatabasePath, DateTimeOffset.Now);

    /// <summary>The rows of <see cref="Query"/>, from this PC's database or the Mac's: only what waits for the person.</summary>
    internal static List<Approval> Filter(IEnumerable<string[]> rows, DateTimeOffset now, bool onMac)
    {
        var list = new List<Approval>();
        foreach (var r in rows)
        {
            if (r is not { Length: 9 }) continue;
            // An automatic approval answers in about a second: younger than this is not waiting for the person yet.
            if (!DateTimeOffset.TryParse(r[4], null, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) || now - at < TimeSpan.FromSeconds(3) || now - at > TimeSpan.FromHours(48)) continue;
            if (r[0].Length is 0 or > 2000 || r[1].Length is 0 or > 400 || !Offers(r[7], "accept") || !Offers(r[7], "decline")) continue;
            list.Add(new(r[0], r[1], r[2], r[3], r[4], r[5], r[6], r[8], onMac));
        }
        return list;
    }

    private static bool Offers(string options, string decision)
    {
        if (options.Length == 0) return true;   // T3 draws its usual buttons
        try
        {
            using var doc = JsonDocument.Parse(options);
            return doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.Object && o.TryGetProperty("decision", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() == decision);
        }
        catch (JsonException) { return false; }
    }

    private const int Shown = 400;

    internal static string Title(Approval a, string? name)
    {
        var who = name is { Length: > 0 } ? HabblaudButton.Short(name, 24) : a.OnMac ? "Uma IA no Mac" : "Uma IA";
        var wants = a.Kind switch { "command" => "quer rodar um comando", "file-read" => "quer ler um arquivo", _ => "quer alterar arquivos" };
        return $"{who} {wants}" + (a.Title.Length > 0 ? " · " + HabblaudButton.Short(a.Title, 40) : "");
    }

    /// <summary>Anything not shown whole (or that T3 does not describe) says so: the button then reads "Ver tudo no T3".</summary>
    internal static (string Text, string? Warning, bool More) Describe(Approval a)
    {
        var text = a.Text.Trim();
        var more = text.Length > Shown || text.Count(c => c == '\n') > 2 || text.Length == 0 || a.Kind != "command";
        if (text.Length > Shown) text = text[..Shown] + "…";
        if (a.Kind != "command" && text is ("" or "Changed files")) text = "Veja os arquivos no T3.";
        else if (text.Length == 0) text = "O comando aparece inteiro no T3.";
        return (text, a.Reason.Trim() is { Length: > 0 } why ? HabblaudButton.Short(why, 220) : null, more);
    }

    /// <summary>The name in the open drawer of Habblaud, only to put that character's request first.</summary>
    internal const string ReadChosen = "(()=>{try{if(!document.querySelector('.ui-drawer.is-open'))return '';const n=[...document.querySelectorAll('.ui-agent-view .ui-hero__name')].find(e=>e.offsetParent);return n?n.textContent.slice(0,60):''}catch{return ''}})()";

    // ---------------------------------------------------------------- the answer

    internal enum Outcome { Done, Gone, NotPaired, Failed }

    /// <summary>T3's own message, over the page's own connection (its sign-in cookie): the same its button sends.</summary>
    internal static string Script(Approval a, bool allow) => Call("orchestration.dispatchCommand", JsonSerializer.Serialize(new
    {
        type = "runtime-request.respond", commandId = Guid.NewGuid().ToString(), threadId = a.Thread, requestId = a.Id, decision = allow ? "accept" : "decline"
    }));

    /// <summary>Reads nothing of anybody's: asks for the titles of no thread. Proves the sign-in and the protocol.</summary>
    internal static string ProbeScript => Call("orchestration.getThreadTitles", """{"threadIds":[]}""");

    private static string Call(string tag, string payload) => """
        (()=>new Promise(done=>{let s,t,over=false;const end=v=>{if(over)return;over=true;clearTimeout(t);try{s&&s.close()}catch{}done(v)};
        try{t=setTimeout(()=>end('timeout'),12000);
        s=new WebSocket(location.origin.replace(/^http/,'ws')+'/ws?orchestrationProtocol=2');
        s.onopen=()=>s.send(JSON.stringify({_tag:'Request',id:'1',tag:@TAG@,payload:@PAYLOAD@,headers:[]}));
        s.onerror=()=>end('refused');s.onclose=()=>end('refused');
        s.onmessage=e=>{let m;try{m=JSON.parse(e.data)}catch{return}
          for(const x of Array.isArray(m)?m:[m]){
            if(x._tag==='Exit'&&String(x.requestId)==='1')end(x.exit&&x.exit._tag==='Success'?'ok':'error:'+JSON.stringify(x.exit).slice(0,600));
            else if(x._tag==='Defect'||x._tag==='ClientProtocolError')end('error:'+JSON.stringify(x).slice(0,600))}};
        }catch(e){end('error:'+e)}}))()
        """.Replace("@TAG@", JsonSerializer.Serialize(tag)).Replace("@PAYLOAD@", payload);

    internal static Outcome Judge(string answer) =>
        answer == "ok" ? Outcome.Done
        : answer == "refused" ? Outcome.NotPaired
        : answer.StartsWith("error:", StringComparison.Ordinal) && Regex.IsMatch(answer, "was not found|is resolved|is expired|is cancelled") ? Outcome.Gone
        : answer.StartsWith("error:", StringComparison.Ordinal) && Regex.IsMatch(answer, "Authoriz|Forbidden|scope", RegexOptions.IgnoreCase) ? Outcome.NotPaired
        : Outcome.Failed;

    internal static (string Text, bool Error) Say(Outcome o, bool allow, bool onMac = false) => o switch
    {
        Outcome.Done => (allow ? "Aprovado." : "Recusado.", false),
        Outcome.Gone => ("Esse pedido já tinha sido respondido ou mudou. Nada foi enviado.", true),
        Outcome.NotPaired => (onMac ? "A aba T3 Mac da Central precisa estar aberta e conectada. Responda por lá desta vez." : "A aba T3 da Central precisa estar conectada. Responda por lá desta vez.", true),
        _ => ("Não deu para responder por aqui. Responda no T3.", true)
    };
}

/// <summary>The page's side: the only door through which an answer leaves.</summary>
internal sealed partial class CentralT3Host
{
    internal bool Connected => !Gone && _ready == _generation && _view is { CoreWebView2: not null } && _found is not null && _view.Tag is true;

    /// <summary>The page is T3's own, the verified instance still owns the port and this is its main document.</summary>
    internal async Task<T3Approvals.Outcome> AnswerAsync(T3Approvals.Approval a, bool allow, Func<IReadOnlyList<T3Approvals.Approval>?> read)
    {
        // What was shown must be exactly what is still waiting: another text, another request or an answered one is refused.
        if (await Task.Run(read) is not { } now) return T3Approvals.Outcome.Failed;
        if (!now.Contains(a)) return T3Approvals.Outcome.Gone;
        return T3Approvals.Judge(await AskPageAsync(T3Approvals.Script(a, allow)));
    }

    internal async Task<string> AskPageAsync(string script)
    {
        if (Gone || _ready != _generation || _found is not { Origin: { } origin } found || _view?.CoreWebView2 is not { } core) return "refused";
        var generation = _generation;
        if (!await Task.Run(() => Owned(found)) || Gone || generation != _generation) return "refused";
        try
        {
            if (!CentralT3Policy.IsAppPage(origin, core.Source)) return "refused";
            var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true })).WaitAsync(TimeSpan.FromSeconds(15));
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "error:sem resposta";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or TimeoutException or JsonException) { return "error:página"; }
    }
}

/// <summary>The bar at the top of the Habblaud tab.</summary>
internal sealed partial class CentralForm
{
    private IReadOnlyList<T3Approvals.Approval> _approvals = [];
    private T3Approvals.Approval? _approvalShown;
    private bool _approvalBusy;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<T3Approvals.Approval, bool>? ApprovalAnswered { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action? ApprovalOpened { get; set; }
    internal CentralT3Host? T3Page => _t3Host;
    internal bool ApprovalShownOnMac => _approvalShown?.OnMac == true;

    private void WireApprovals(CentralHabblaudPanel panel)
    {
        void Answer(string id, bool allow) { if (!_approvalBusy && _approvalShown is { } a && a.Id == id) ApprovalAnswered?.Invoke(a, allow); }
        panel.Ask.Allowed += id => Answer(id, true);
        panel.Ask.Denied += id => Answer(id, false);
        panel.Ask.Opened += _ => ApprovalOpened?.Invoke();
        panel.ChosenChanged += () => ShowApprovals(_approvals);
    }

    internal string? NameOf(T3Approvals.Approval a) => _habblaudWaiting.FirstOrDefault(w => w.Session.Length > 0 && w.Session == a.Session)?.Name;

    internal void ShowApprovals(IReadOnlyList<T3Approvals.Approval> list)
    {
        _approvals = list;
        if (_habblaud is not { } panel || _approvalBusy) return;
        panel.WatchChosen = list.Count > 0;
        // The character he clicked first; without one, whoever is on the bar stays there, then the oldest.
        var a = (panel.Chosen.Length > 0 ? list.FirstOrDefault(x => NameOf(x) == panel.Chosen) : null) ?? list.FirstOrDefault(x => x == _approvalShown) ?? list.FirstOrDefault();
        _approvalShown = a;
        if (a is null) { panel.Ask.Put(null); return; }
        var (text, warning, more) = T3Approvals.Describe(a);
        panel.Ask.Put(new(a.Id, T3Approvals.Title(a, NameOf(a)), text, warning, more, list.Count - 1));
    }

    internal void ApprovalBusy(bool busy, T3Approvals.Outcome? outcome = null, bool allow = false)
    {
        _approvalBusy = busy;
        if (_habblaud is not { } panel) return;
        if (busy) panel.Ask.Busy(allow ? "Aprovando…" : "Recusando…");
        else if (outcome is { } o) { var (text, error) = T3Approvals.Say(o, allow, _approvalShown?.OnMac == true); panel.Ask.Note(text, error); }
    }
}

/// <summary>The notice with the buttons, and the one way an answer is sent.</summary>
internal sealed partial class MonitorContext
{
    private System.Windows.Forms.Timer? _approvalsTimer;
    private IReadOnlyList<T3Approvals.Approval> _approvals = [];
    private bool _approvalsReading, _answering;
    private readonly HashSet<string> _macAsked = new(StringComparer.Ordinal);

    private void StartApprovals()
    {
        MacApprovals.Start();
        MacMirror.Start();
        _approvalsTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _approvalsTimer.Tick += (_, _) => _ = ReadApprovalsAsync();
        _approvalsTimer.Start();
    }

    private async Task ReadApprovalsAsync()
    {
        if (_approvalsReading || _exiting) return;
        var mac = MacApprovals.Current;
        var hadLocal = _approvals.Any(a => !a.OnMac);
        if (!T3Waits.Someone && !hadLocal && mac.Count == 0 && _approvals.Count == 0) return;   // nobody waits: not even the database is opened
        _approvalsReading = true;
        try
        {
            IReadOnlyList<T3Approvals.Approval> local = [];
            if (T3Waits.Someone || hadLocal)
            {
                if (await Task.Run(T3Approvals.Read) is not { } read || _exiting) return;
                local = read;
            }
            List<T3Approvals.Approval> now = [.. local, .. mac];
            foreach (var gone in _approvals.Where(a => !now.Contains(a))) NoticePopup.CloseKey(gone.Id);   // answered somewhere else
            // The Mac's sessions have no character in Habblaud: a new request there gets the notice with buttons by itself.
            foreach (var a in mac)
                if (_macAsked.Add(a.Id) && NoticePopup.MayAsk())
                {
                    var (text, warning, more) = T3Approvals.Describe(a);
                    var asked = a;
                    NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), a.Id, T3Approvals.Title(a, null), text, warning, more,
                        () => _ = AnswerApprovalAsync(asked, true), () => _ = AnswerApprovalAsync(asked, false), () => OpenCentral(CentralForm.T3MacId));
                }
            if (_macAsked.Count > 500) _macAsked.IntersectWith(mac.Select(a => a.Id));
            _approvals = now;
            if (_central is { IsDisposed: false } c) c.ShowApprovals(now);
        }
        catch (ObjectDisposedException) { }
        finally { _approvalsReading = false; }
    }

    /// <summary>Who just started waiting for a permission gets the notice with buttons; the others go on to the usual one.</summary>
    private IReadOnlyList<HabblaudClient.Waiting> AskFor(IReadOnlyList<HabblaudClient.Waiting> fresh)
    {
        if (!NoticePopup.MayAsk()) return fresh;
        var rest = new List<HabblaudClient.Waiting>();
        foreach (var w in fresh)
        {
            if (w.Session.Length == 0 || _approvals.FirstOrDefault(a => a.Session == w.Session) is not { } asked) { rest.Add(w); continue; }
            var (text, warning, more) = T3Approvals.Describe(asked);
            NoticePopup.ShowAsk(ToolToast.KindBitmap(NoticeKind.Habblaud, 64), asked.Id, T3Approvals.Title(asked, w.Name), text, warning, more,
                () => _ = AnswerApprovalAsync(asked, true), () => _ = AnswerApprovalAsync(asked, false), () => OpenCentral(CentralForm.T3Id));
        }
        return rest;
    }

    private async Task AnswerApprovalAsync(T3Approvals.Approval a, bool allow)
    {
        if (_answering || _exiting) return;
        _answering = true;
        var outcome = T3Approvals.Outcome.Failed;
        try
        {
            if (_central is { IsDisposed: false } open) open.ApprovalBusy(true, null, allow);
            if (a.OnMac)
            {
                // The Mac's request leaves through the Central's "T3 Mac" tab, signed in there: closed, it is opened and waited for.
                if (_central is not { IsDisposed: false, T3MacReady: true })
                {
                    OpenCentral(CentralForm.T3MacId);
                    for (var left = 100; left > 0 && !_exiting && _central is not { IsDisposed: false, T3MacReady: true }; left--) await Task.Delay(200);
                    await Task.Delay(1500);
                }
                outcome = _central is { IsDisposed: false } mc ? await mc.AnswerOnMacAsync(a, allow) : T3Approvals.Outcome.NotPaired;
            }
            else if (_central is not { IsDisposed: false, T3Page.Connected: true })
            {
                OpenCentral(CentralForm.T3Id);
                for (var left = 100; left > 0 && !_exiting && _central is not { IsDisposed: false, T3Page.Connected: true }; left--) await Task.Delay(200);
            }
            if (!a.OnMac) outcome = _central is { IsDisposed: false, T3Page: { Connected: true } page } ? await page.AnswerAsync(a, allow, T3Approvals.Read) : T3Approvals.Outcome.NotPaired;
        }
        finally
        {
            _answering = false;
            if (_central is { IsDisposed: false } c) c.ApprovalBusy(false, outcome, allow);
        }
        if (_exiting) return;
        NoticePopup.CloseKey(a.Id);
        if (outcome == T3Approvals.Outcome.Done) _approvals = [.. _approvals.Where(x => x != a)];
        if (outcome is T3Approvals.Outcome.NotPaired or T3Approvals.Outcome.Failed)
        {
            ToolToast.Notice(_icon, NoticeKind.Habblaud, "QuotaDesk · pedido não respondido", T3Approvals.Say(outcome, allow, a.OnMac).Text, ToolTipIcon.Info, 10_000);
            OpenCentral(a.OnMac ? CentralForm.T3MacId : CentralForm.T3Id);
        }
        else if (outcome == T3Approvals.Outcome.Gone && _central is not { IsDisposed: false, HabblaudInSight: true })
            ToolToast.Notice(_icon, NoticeKind.Habblaud, "QuotaDesk · pedido já respondido", T3Approvals.Say(outcome, allow).Text, ToolTipIcon.Info, 8_000);
        // The word stays a moment on the bar, then the next request takes its place.
        await Task.Delay(1500);
        if (!_exiting && _central is { IsDisposed: false } last) last.ShowApprovals(_approvals);
    }
}

internal static class T3ApprovalsChecks
{
    internal static IEnumerable<(string Name, bool Ok)> Run()
    {
        var folder = Directory.CreateTempSubdirectory("qd-t3pedidos-").FullName;
        var db = Path.Combine(folder, "t3.sqlite");
        var now = DateTimeOffset.Parse("2026-12-01T12:00:00Z");
        const string Both = """[{"decision":"decline","label":"Decline"},{"decision":"accept","label":"Approve"}]""";
        string Q(string id, string kind, string status, string at, string prompt, string? options, string type = "live") =>
            $"insert into orchestration_v2_projection_runtime_requests values('{id}','t1','n1','{kind}','{status}','{at}',null,'{{\"responseCapability\":{{\"type\":\"{type}\"}}}}');"
            + $"insert into orchestration_v2_projection_turn_items values('t1','approval_request','{JsonSerializer.Serialize(new { requestId = id, prompt, reason = "cuidado" }).TrimEnd('}')}{(options is null ? "" : ",\"options\":" + options)}}}');";
        var made = T3Waits.Create(db, "create table orchestration_v2_projection_runtime_requests(runtime_request_id,thread_id,node_id,kind,status,created_at,resolved_at,payload_json);create table orchestration_v2_projection_nodes(node_id,provider_thread_id);create table orchestration_v2_projection_provider_threads(provider_thread_id,driver,payload_json);create table orchestration_v2_projection_turn_items(thread_id,type,payload_json);create table orchestration_v2_projection_threads(thread_id,title);"
            + "insert into orchestration_v2_projection_nodes values('n1','p1');insert into orchestration_v2_projection_provider_threads values('p1','claudeAgent','{\"nativeThreadRef\":{\"nativeId\":\"s-1\"}}');insert into orchestration_v2_projection_threads values('t1','Projeto B');"
            + Q("a", "command", "pending", "2026-12-01T11:59:00Z", "npm test", Both) + Q("b", "command", "resolved", "2026-12-01T11:59:00Z", "x", Both)
            + Q("c", "user_input", "pending", "2026-12-01T11:59:00Z", "x", Both) + Q("d", "command", "pending", "2026-12-01T11:59:59Z", "x", Both)
            + Q("e", "command", "pending", "2026-12-01T11:59:10Z", "x", """[{"decision":"acceptAlways","label":"x"},{"decision":"decline","label":"y"}]""")
            + Q("f", "file-change", "pending", "2026-12-01T11:59:20Z", "Changed files", null) + Q("g", "command", "pending", "2026-12-01T11:59:00Z", "x", Both, "not_resumable"));
        var list = T3Approvals.Read(db, now);
        yield return ("Pedidos do T3: só o que espera, com permitir e recusar; nem pergunta, nem respondido, nem recém-chegado", made && list is [{ Id: "a", Thread: "t1", Session: "s-1", Text: "npm test", Reason: "cuidado", Title: "Projeto B" }, { Id: "f" }]);
        yield return ("Pedidos do T3: banco ausente não vira 'nenhum pedido'", T3Approvals.Read(Path.Combine(folder, "nada"), now) is null);
        if (list is not [var one, var files]) yield break;
        yield return ("Pedidos do T3: texto ou conversa diferente do mostrado não é o mesmo pedido", !list.Contains(one with { Text = "rm -rf /" }) && !list.Contains(one with { Thread = "t2" }) && list.Contains(one with { }));
        var sent = T3Approvals.Script(one with { Id = "x\"');alert(1)//</script>" }, true);
        yield return ("Pedidos do T3: permite uma vez só, nunca sempre, e o id não vira código", sent.Contains("\"decision\":\"accept\"") && !sent.Contains("acceptAlways") && !sent.Contains("acceptForSession") && !sent.Contains("x\"');") && T3Approvals.Script(one, false).Contains("\"decision\":\"decline\""));
        yield return ("Pedidos do T3: respostas do servidor", T3Approvals.Judge("ok") == T3Approvals.Outcome.Done && T3Approvals.Judge("refused") == T3Approvals.Outcome.NotPaired && T3Approvals.Judge("error:Runtime request x is resolved.") == T3Approvals.Outcome.Gone
            && T3Approvals.Judge("timeout") == T3Approvals.Outcome.Failed && T3Approvals.Judge("error:{\"_tag\":\"EnvironmentAuthorizationError\"}") == T3Approvals.Outcome.NotPaired && T3Approvals.Judge("") == T3Approvals.Outcome.Failed && T3Approvals.Judge("okx") == T3Approvals.Outcome.Failed);
        yield return ("Pedidos do T3: comando cortado avisa que tem mais", T3Approvals.Describe(one) is ("npm test", "cuidado", false) && T3Approvals.Describe(one with { Text = new string('a', 2000) }) is { More: true, Text.Length: < 420 } && T3Approvals.Describe(one with { Text = "a\nb\nc\nd" }).More && T3Approvals.Describe(files).More);
        yield return ("Pedidos do T3: título", T3Approvals.Title(one, "Agente A") == "Agente A quer rodar um comando · Projeto B" && T3Approvals.Title(files with { Title = "" }, null) == "Uma IA quer alterar arquivos");
        using var snapshot = JsonDocument.Parse("""{"agents":[{"id":"x","name":"Agente A","status":"waiting","sessionId":"s-1"}]}""");
        yield return ("Pedidos do T3: o personagem é achado pela conversa", HabblaudClient.ReadSnapshot(snapshot.RootElement) is { Who: [{ Session: "s-1" }] });
    }

    /// <summary>--t3-answer-check: the paired page asked for the titles of no conversation, and an answer to a request that does not exist (T3 refuses it).</summary>
    internal static int Live(string file)
    {
        var lines = new List<string>();
        using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), Size = new Size(900, 600) };
        var host = new CentralT3Host { Dock = DockStyle.Fill };
        form.Controls.Add(host);
        form.Shown += async (_, _) =>
        {
            try
            {
                await host.ConnectAsync();
                for (var left = 60; left > 0 && !host.Connected; left--) await Task.Delay(250);
                await Task.Delay(2500);
                var answer = await host.AskPageAsync(T3Approvals.ProbeScript);
                lines.Add((answer == "ok" ? "ok   " : "FAIL ") + "leitura pela página pareada: " + answer);
                var ghost = new T3Approvals.Approval("runtime-request:quotadesk-inexistente", "thread:quotadesk-inexistente", "", "command", "", "", "", "");
                var reply = await host.AskPageAsync(T3Approvals.Script(ghost, false));
                lines.Add((T3Approvals.Judge(reply) is T3Approvals.Outcome.Gone or T3Approvals.Outcome.Failed && reply.StartsWith("error:", StringComparison.Ordinal) ? "ok   " : "FAIL ") + "pedido inexistente recusado pelo T3: " + reply);
            }
            catch (Exception ex) { lines.Add("FAIL " + ex.GetType().Name + " " + ex.Message); }
            form.Close();
        };
        Application.Run(form);
        File.WriteAllLines(file, lines);
        return lines.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }
}