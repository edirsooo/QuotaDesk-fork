using System.Diagnostics;

namespace AIUsageMonitor;

/// <summary>
/// --selftest-cleanup: builds a throwaway folder tree (in %TEMP% or QUOTADESK_TESTE_LIMPEZA) with a render's segments,
/// a frame sequence, a .blend and its .blend1, project files, a delivery, a file held open, a file outside the
/// authorized folder and a junction; then checks the classification, the protections, the default ticks and the
/// sending (Recycle Bin and the review-folder fallback). Only files this test created are ever touched.
/// "--selftest-cleanup &lt;file&gt; big" also times a scan of 50 000 files.
/// </summary>
internal static class CleanupChecks
{
    public static string Run(bool big = false)
    {
        var log = new List<string>();
        void Check(string name, bool ok, string detail = "") => log.Add($"{(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? " — " + detail : "")}");
        var baseDir = Environment.GetEnvironmentVariable("QUOTADESK_TESTE_LIMPEZA") is { Length: > 0 } custom ? custom : Path.Combine(Path.GetTempPath(), "QuotaDesk-limpeza-teste");
        var T = Path.Combine(baseDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var A = Path.Combine(T, "autorizada");
        var fora = Path.Combine(T, "fora");
        log.Add($"pasta de teste: {T}");
        // Every send of these checks has a journal of its own: the user's is not written.
        CleanupSender.JournalPathForTests = Path.Combine(T, "registro.jsonl");
        ClosedDoor(T, (name, ok, detail) => Check(name, ok, detail));
        CleanupGate.OpenForTests = true;
        try { return RunIn(big, log, T, A, fora, Check); }
        finally { CleanupSender.JournalPathForTests = null; CleanupGate.OpenForTests = false; }
    }

    /// <summary>As the app runs: work is only shown, a cache comes unticked, and a forged request with work in it moves nothing.</summary>
    private static void ClosedDoor(string T, Action<string, bool, string> check)
    {
        var root = Path.Combine(T, "porta");
        var old = DateTime.UtcNow.AddDays(-10);
        string Make(string rel, DateTime when)
        {
            var path = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[500]);
            File.SetLastWriteTimeUtc(path, when);
            return path;
        }
        var seg = Make(@"Projeto\_render_a\seg_0001.mp4", old);
        Make(@"Projeto\Projeto novo.mp4", old.AddDays(1));   // the newer neighbour that used to tick the render by itself
        foreach (var i in Enumerable.Range(1, 30)) Make($@"Projeto\quadros\Projeto novo_{i:0000}.png", old);
        Make(@"Projeto\Proxies\a.mov", old);
        var cache = Make(@"Projeto\Media Cache Files\a.cfa", old);
        CleanupScan Search()
        {
            var search = new CleanupScan();
            search.Run([new CleanupScan.Root(root, "porta", "vol", "porta")], CancellationToken.None);
            return search;
        }
        var items = Search().Found.ToList();
        var work = items.Where(i => CleanupGate.IsShown(i.Kind)).ToList();
        check("porta: render, quadros e proxies aparecem sem caixa", work.Select(i => i.Kind.Key).Distinct().Order(StringComparer.Ordinal).SequenceEqual(["info-frames", "info-proxy", "info-render"])
            && work.All(i => !i.Selectable && !i.Checked && i.Bytes > 0 && i.Why.StartsWith(CleanupGate.OnlyShown, StringComparison.Ordinal)), string.Join(", ", items.Select(i => i.Kind.Key)));
        check("porta: só o cache tem caixa, e vem desmarcado", items.Where(i => i.Selectable).ToList() is [{ Checked: false } only] && only.Files.Any(f => f.Path == cache), "");
        using (new FileStream(Path.Combine(root, @"Projeto\quadros\Projeto novo_0001.png"), FileMode.Open, FileAccess.Read, FileShare.None))
            check("porta: com o primeiro quadro aberto em outro programa, os outros continuam aparecendo", Search().Found.Any(i => i.Kind.Key == "info-frames" && i.Bytes >= 29 * 500), "");
        var forged = new CleanupItem { Kind = CleanupKinds.Render, Path = Path.GetDirectoryName(seg)!, IsFolder = true, PlaceKey = "porta", Volume = "vol", Checked = true, Files = [new CleanFile(seg, 500, old)] };
        var report = CleanupSender.Send([forged], [], [], null, CancellationToken.None, IntPtr.Zero);
        check("porta: pedido forjado com render não move nada", File.Exists(seg) && report.Recycled == 0 && report.Moved == 0 && report.Lines.Count == 0, "");
    }

    private static string RunIn(bool big, List<string> log, string T, string A, string fora, Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        var old = DateTime.UtcNow.AddDays(-10);
        string Make(string rel, int bytes, DateTime? when = null, string root = "")
        {
            var path = Path.Combine(root.Length > 0 ? root : A, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, when ?? old);
            return path;
        }
        var segs = Enumerable.Range(1, 5).Select(i => Make($@"Projeto\_render_teste\seg_{i:0000}.mp4", 1000)).ToList();
        var renderProject = Make(@"Projeto\_render_teste\Projeto.prproj", 300);
        var final = Make(@"Projeto\Projeto final.mp4", 5000, old.AddDays(1));
        var frames = Enumerable.Range(1, 30).Select(i => Make($@"Projeto\quadros\Projeto_{i:0000}.png", 100)).ToList();
        // numbered images beside a newer video of something else, and a project whose folder has a temporary's name.
        var art = Enumerable.Range(1, 30).Select(i => Make($@"Assets\ilustra_{i:0000}.png", 100)).ToList();
        Make(@"Assets\outro.mp4", 900, old.AddDays(1));
        var bundle = Make(@"remotion-webpack-bundle-abc\bundle.js", 300);
        var webProject = Make(@"remotion-webpack-bundle-meu\video.js", 300);
        Make(@"remotion-webpack-bundle-meu\package.json", 60);
        var myVideos = Make(@"remotion-exemplo\arte.js", 300);
        var blend = Make(@"Projeto\cena.blend", 2000);
        var blend1 = Make(@"Projeto\cena.blend1", 2000);
        var orphan = Make(@"Projeto\orfao.blend1", 2000);
        var project = Make(@"Projeto\Projeto.prproj", 800);
        var cfa = Make(@"Projeto\Media Cache Files\a.cfa", 400);
        var pek = Make(@"Projeto\Media Cache Files\b.pek", 400);
        var sys = Make(@"Projeto\Media Cache Files\sistema.cfa", 400);
        File.SetAttributes(sys, FileAttributes.Hidden | FileAttributes.System);
        var proxy = Make(@"Projeto\Proxies\clip_Proxy.mov", 700);
        var autosave = Make(@"Projeto\Adobe Premiere Pro Auto-Save\Projeto--1.prproj", 600);
        var open = Make(@"Projeto\solto\aberto.cfa", 300);
        var free = Make(@"Projeto\solto\livre.cfa", 300);
        var fresh = Make(@"Novo\_render_novo\seg_0001.mp4", 500, DateTime.UtcNow);
        Make(@"Novo\Novo final.mp4", 900, DateTime.UtcNow.AddMinutes(1));
        var exr = Enumerable.Range(1, 30).Select(i => Make($@"SoQuadros\exr_{i:0000}.exr", 100)).ToList();
        var outside = Make(@"_render_fora\seg_0001.mp4", 1000, root: fora);
        Make("fora final.mp4", 1000, old.AddDays(1), fora);
        var link = Path.Combine(A, "atalho");
        var linked = Junction(link, fora);
        Check("junção de teste criada (mklink /J)", linked, linked ? "" : "sem junção, parte dos testes de link fica sem efeito");

        // ---- authorized folder: identity of the volume + path inside it
        var (place, problem) = CleanupPlaces.Create(A, []);
        Check("pasta autorizada aceita", place is not null, problem ?? "");
        if (place is null) return string.Join(Environment.NewLine, log);
        Check("guarda o GUID do volume", place.Volume.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase), place.Volume);
        Check("guarda o caminho relativo ao disco", A.EndsWith(place.Relative, StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(place.Relative), place.Relative);
        Check("recusa o disco inteiro", CleanupPlaces.FolderProblem(Path.GetPathRoot(A)) is not null);
        Check("recusa a pasta do Windows", CleanupPlaces.FolderProblem(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) is not null);
        Check("recusa pasta de rede", CleanupPlaces.FolderProblem(@"\\servidor\videos") is not null);
        Directory.CreateDirectory(Path.Combine(T, CleanupPlaces.ReviewName));
        Check("recusa a pasta de revisão", CleanupPlaces.FolderProblem(Path.Combine(T, CleanupPlaces.ReviewName)) is not null);
        if (linked) Check("recusa uma junção como pasta autorizada", CleanupPlaces.FolderProblem(link) is not null);
        Check("recusa pasta dentro de outra já autorizada", CleanupPlaces.Create(Path.Combine(A, "Projeto"), [place]).Problem is not null);
        var status = CleanupPlaces.Resolve([place]);
        Check("acha a pasta pelo volume", status[0].Ready && string.Equals(status[0].Path?.TrimEnd('\\'), A, StringComparison.OrdinalIgnoreCase), status[0].Path ?? status[0].State.ToString());
        var moved = new CleanupPlace { Volume = place.Volume, Relative = place.Relative, Label = place.Label, Letter = "Z:", Pc = place.Pc };
        var again = CleanupPlaces.Resolve([moved]);
        Check("disco que voltou com outra letra é achado sozinho", again[0].Ready && moved.Letter != "Z:", $"{again[0].State} {moved.Letter}");
        var gone = new CleanupPlace { Volume = @"\\?\Volume{00000000-0000-0000-0000-000000000000}\", Relative = "x", Label = "Arquivo", Letter = "Q:", Pc = Environment.MachineName };
        var goneStatus = CleanupPlaces.Resolve([gone])[0];
        Check("disco desconectado: 'HD <rótulo> · desconectado', sem caminho", goneStatus.State == PlaceState.Disconnected && goneStatus.Path is null && goneStatus.Title == "HD Arquivo · desconectado", goneStatus.Title);
        var otherPc = CleanupPlaces.Resolve([new CleanupPlace { Volume = gone.Volume, Relative = "x", Label = "Arquivo", Letter = "Q:", Pc = "OUTRO-PC-TESTE" }])[0];
        Check("outro computador: pede para vincular de novo", otherPc.State == PlaceState.OtherPc && otherPc.Title.Contains("vincular de novo"), otherPc.Title);
        var file = Path.Combine(T, "pastas.json");
        CleanupPlaces.Save([place], file);
        var loaded = CleanupPlaces.Load(file);
        Check("configuração gravada e lida de volta", loaded.Count == 1 && loaded[0].Key == place.Key);
        // a list that cannot be read is told apart from an empty one, and a save keeps the previous one.
        CleanupPlaces.Save([place], file);
        Check("gravar de novo guarda a lista anterior ao lado (.bak)", File.Exists(file + ".bak") && CleanupPlaces.Load(file + ".bak").Count == 1);
        var cut = Path.Combine(T, "pastas-cortada.json");
        File.WriteAllText(cut, File.ReadAllText(file)[..20]);
        var fromCut = CleanupPlaces.Load(cut, out var unreadable);
        CleanupPlaces.Load(file, out var readable);
        CleanupPlaces.Load(Path.Combine(T, "pastas-nenhuma.json"), out var missing);
        Check("lista cortada é ilegível; lista boa ou ausente, não", unreadable && fromCut.Count == 0 && !readable && !missing);
        CleanupPlaces.KeepUnreadable(cut);
        Check("a lista ilegível fica guardada antes de outra tomar o lugar", Directory.GetFiles(T, "pastas-cortada.json.ilegivel-*").Length == 1);

        // ---- scan
        List<CleanupItem> items;
        using (var hold = new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.Read))
            items = Scan(place, A, out var scan, log);
        CleanupItem? Item(string path) => items.FirstOrDefault(i => i.Selectable && string.Equals(i.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        CleanupItem? ItemWith(string path) => items.FirstOrDefault(i => i.Selectable && i.Files.Any(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)));
        bool Listed(string path) => items.Any(i => i.Selectable && i.Files.Any(f => f.Path.Equals(path, StringComparison.OrdinalIgnoreCase)));
        CleanupItem? NoteOf(string path) => items.FirstOrDefault(i => !i.Selectable && i.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        var render = Item(Path.Combine(A, @"Projeto\_render_teste"));
        Check("segmentos _render_ viram um item", render is { Kind.Key: "render", IsFolder: true } && render.Files.Count == 5, render is null ? "não achado" : $"{render.Files.Count} arquivos");
        Check("render com o vídeo final ao lado vem marcado", render is { Checked: true } && render.Why.Contains("Projeto final.mp4"), render?.Why ?? "");
        Check("o motivo diz que a idade é só indício", render?.Why.Contains("indício") == true);
        Check("arquivo de projeto dentro do render fica de fora", !Listed(renderProject) && NoteOf(renderProject)?.Kind == CleanupKinds.Protected);
        Check("entrega final protegida e mostrada como protegida", !Listed(final) && NoteOf(final)?.Kind == CleanupKinds.Protected);
        var seq = ItemWith(frames[0]);
        Check("sequência de quadros vira um item 'N quadros'", seq is { Kind.Key: "frames" } && seq.Files.Count == 30 && seq.Count == "30 quadros", seq?.Count ?? "não achado");
        Check("quadros com vídeo feito depois vêm marcados", seq?.Checked == true, seq?.Why ?? "");
        var artSeq = ItemWith(art[0]);
        Check("imagens numeradas ao lado de um vídeo de outra coisa vêm desmarcadas", artSeq is { Checked: false } && artSeq.Why.Contains("não dá para saber"), artSeq?.Why ?? "não achado");
        Check("nomes: só o vídeo com o nome dos quadros conta", CleanupKinds.NamesRelate("Aurora v3 final.mp4", "Aurora v3_") && CleanupKinds.NamesRelate("Aurora33.mp4", "Aurora33_frame_")
            && !CleanupKinds.NamesRelate("outro.mp4", "ilustra_") && !CleanupKinds.NamesRelate("frame a frame.mp4", "frame_") && !CleanupKinds.NamesRelate("Aurora v30.mp4", "Aurora v3_") && !CleanupKinds.NamesRelate("video final.mp4", ""));
        Check("temporários do Remotion e do navegador pelo nome completo", new[] { "remotion-webpack-bundle-x1", "remotion-v4-0-1-assets123", "react-motion-render99", "puppeteer_dev_chrome_profile-a" }.All(n => CleanupKinds.OfFolder(n) == CleanupKinds.WebTemp)
            && CleanupKinds.OfFolder("remotion-exemplo") is null && CleanupKinds.OfFolder("react-motion-site") is null && Listed(bundle));
        Check("pasta de projeto com nome de temporário fica protegida", !Listed(webProject) && !Listed(myVideos) && NoteOf(Path.GetDirectoryName(webProject)!)?.Kind == CleanupKinds.Protected);
        var exrSeq = ItemWith(exr[0]);
        Check("quadros sem vídeo feito com eles vêm desmarcados", exrSeq is { Checked: false } && exrSeq.Why.Contains("render principal"), exrSeq?.Why ?? "não achado");
        var b1 = Item(blend1);
        Check(".blend1 aparece desmarcado com explicação simples", b1 is { Kind.Key: "blend", Checked: false } && b1.Why.Contains("original continua"), b1?.Why ?? "não achado");
        Check(".blend original nunca entra", !Listed(blend));
        Check(".blend1 sem o original fica protegido", !Listed(orphan) && NoteOf(orphan)?.Kind == CleanupKinds.Protected);
        Check(".prproj do projeto nunca entra", !Listed(project));
        var cache = Item(Path.Combine(A, @"Projeto\Media Cache Files"));
        Check("Media Cache do Premiere vem marcado", cache is { Kind.Key: "premiere", Checked: true } && cache.Files.Count == 2, cache is null ? "não achado" : $"{cache.Files.Count} arquivos");
        Check("arquivo de sistema (oculto+sistema) é recusado", !Listed(sys));
        Check("proxies aparecem desmarcados", Item(Path.Combine(A, @"Projeto\Proxies")) is { Kind.Key: "proxy", Checked: false });
        Check("salvamento automático aparece desmarcado", Item(Path.Combine(A, @"Projeto\Adobe Premiere Pro Auto-Save")) is { Kind.Key: "autosave", Checked: false } && Listed(autosave));
        Check("arquivo em uso é pulado com motivo", !Listed(open) && NoteOf(open) is { Kind.Key: "skipped" } n && n.Why.Contains("em uso"), NoteOf(open)?.Why ?? "sem nota");
        Check("cache solto (.cfa) vira item da pasta", Listed(free));
        var novo = Item(Path.Combine(A, @"Novo\_render_novo"));
        Check("render mexido nas últimas 24 h vem desmarcado", novo is { Checked: false } && novo.Why.Contains("24 h"), novo?.Why ?? "não achado");
        Check("nada fora da pasta autorizada é listado", !items.Any(i => i.Selectable && i.Files.Any(f => !CleanupPlaces.IsInside(f.Path, A))) && !Listed(outside));
        if (linked)
        {
            Check("junção não é seguida", !items.Any(i => i.Path.StartsWith(link + "\\", StringComparison.OrdinalIgnoreCase)) && NoteOf(link)?.Why.Contains("não é seguido") == true);
        }

        // ---- sending: Recycle Bin
        foreach (var i in items) i.Checked = false;
        foreach (var i in new[] { render, seq, b1 }) if (i is not null) i.Checked = true;
        var chosen = items.Where(i => i.Checked).ToList();
        var plan = CleanupSender.Plan(chosen, DateTime.Now);
        Check("plano: um disco, com Lixeira do Windows", plan.Count == 1 && plan[0].Recycle, plan.Count == 1 ? plan[0].Why ?? "" : $"{plan.Count} planos");
        File.AppendAllText(frames[^1], "mudou");                        // changed after the scan
        SendReport report;
        using (var hold = new FileStream(segs[^1], FileMode.Open, FileAccess.Read, FileShare.Read))    // in use at send time
            report = CleanupSender.Send(chosen, status, plan, null, CancellationToken.None, IntPtr.Zero);
        var expected = 4 + 29 + 1;
        Check("enviados à Lixeira com confirmação por arquivo", report.Recycled == expected && report.Unconfirmed == 0, $"{report.Recycled} enviados, {report.Unconfirmed} sem confirmação, {report.Failed} falhas");
        Check("os enviados saíram da pasta", segs.Take(4).Concat(frames.Take(29)).Append(blend1).All(p => !File.Exists(p)));
        Check("arquivo que mudou depois da varredura ficou", File.Exists(frames[^1]) && report.Lines.Any(l => l.Path == frames[^1] && l.Outcome == SendOutcome.Skipped && l.Why.Contains("mudou")));
        Check("arquivo em uso no envio ficou", File.Exists(segs[^1]) && report.Lines.Any(l => l.Path == segs[^1] && l.Outcome == SendOutcome.Skipped && l.Why.Contains("em uso")));
        Check("nenhuma falha", report.Failed == 0, string.Join("; ", report.Lines.Where(l => l.Outcome == SendOutcome.Failed).Take(3).Select(l => l.Why)));
        Check("protegidos continuam (final, .blend, .prproj)", File.Exists(final) && File.Exists(blend) && File.Exists(project) && File.Exists(renderProject));
        Check("pasta do render fica enquanto tiver arquivo", Directory.Exists(Path.Combine(A, @"Projeto\_render_teste")));

        // ---- sending: disk without Recycle Bin → the review folder of the same disk
        var review = Path.Combine(T, "revisao-do-disco");
        CleanupSender.ForceReviewForTests = true;
        CleanupSender.ReviewRootForTests = review;
        try
        {
            foreach (var i in items) i.Checked = false;
            var proxyItem = Item(Path.Combine(A, @"Projeto\Proxies"))!;
            cache!.Checked = proxyItem.Checked = true;
            chosen = [cache, proxyItem];
            plan = CleanupSender.Plan(chosen, DateTime.Now);
            Check("plano: sem Lixeira, avisa e vai para a pasta de revisão", plan.Count == 1 && !plan[0].Recycle && plan[0].Why is not null && plan[0].ReviewFolder.StartsWith(review));
            var localPc = CleanupSender.ReviewPlan(chosen, DateTime.Today, new() { [cache.Volume] = Path.GetPathRoot(review)! });
            Check("Pc: seleção sempre vai à revisão datada", localPc.Count == 1 && !localPc[0].Recycle &&
                localPc[0].ReviewFolder == Path.Combine(review, DateTime.Today.ToString("yyyy-MM-dd")) && localPc[0].Bytes == chosen.Sum(i => i.Bytes));
            Check("Pc: outro disco fica no lugar", CleanupSender.ReviewPlan(chosen, DateTime.Today, new() { [cache.Volume] = "" }).All(p => !p.Recycle && p.Root.Length == 0));
            if (string.Equals(Path.GetPathRoot(A), Path.GetPathRoot(review), StringComparison.OrdinalIgnoreCase)) plan = localPc;
            report = CleanupSender.Send(chosen, status, plan, null, CancellationToken.None, IntPtr.Zero);
            var day = plan[0].ReviewFolder;
            var rootLen = Path.GetPathRoot(A)!.Length;
            Check("movidos mantendo o caminho relativo ao disco", report.Moved == 3 && File.Exists(Path.Combine(day, cfa[rootLen..])) && File.Exists(Path.Combine(day, proxy[rootLen..])) && !File.Exists(cfa),
                $"{report.Moved} movidos, {report.Failed} falhas");
            var note = Path.Combine(day, "LEIA-ME.txt");
            var lines = File.Exists(note) ? File.ReadAllLines(note) : [];
            Check("uma linha por item em 'LEIA-ME.txt'", lines.Length == 2 && lines.Any(l => l.Contains("Media Cache Files")) && lines.Any(l => l.Contains("Proxies")), $"{lines.Length} linhas");
        }
        finally { CleanupSender.ForceReviewForTests = false; CleanupSender.ReviewRootForTests = null; }

        // ---- a folder of a kind whose files all went follows them to the Bin
        foreach (var i in items) i.Checked = false;
        var autoItem = Item(Path.Combine(A, @"Projeto\Adobe Premiere Pro Auto-Save"))!;
        autoItem.Checked = true;
        report = CleanupSender.Send([autoItem], status, CleanupSender.Plan([autoItem], DateTime.Now), null, CancellationToken.None, IntPtr.Zero);
        Check("pasta que ficou vazia vai junto para a Lixeira", report.Recycled == 1 && !Directory.Exists(autoItem.Path) && File.Exists(project), $"{report.Recycled} enviados");

        // ---- refusals at send time: outside the folder, through a junction
        var fake = new CleanupItem { Kind = CleanupKinds.Render, Path = Path.Combine(fora, "_render_fora"), IsFolder = true, PlaceKey = place.Key, Volume = place.Volume, Checked = true,
            Files = [new CleanFile(outside, 1000, File.GetLastWriteTimeUtc(outside))] };
        report = CleanupSender.Send([fake], status, CleanupSender.Plan([fake], DateTime.Now), null, CancellationToken.None, IntPtr.Zero);
        Check("envio recusa arquivo fora da pasta autorizada", report.Skipped == 1 && report.Lines[0].Why.Contains("fora") && File.Exists(outside), report.Lines.FirstOrDefault()?.Why ?? "");
        if (linked)
        {
            var through = Path.Combine(link, @"_render_fora\seg_0001.mp4");
            var sneaky = new CleanupItem { Kind = CleanupKinds.Render, Path = Path.Combine(link, "_render_fora"), IsFolder = true, PlaceKey = place.Key, Volume = place.Volume, Checked = true,
                Files = [new CleanFile(through, 1000, File.GetLastWriteTimeUtc(outside))] };
            report = CleanupSender.Send([sneaky], status, CleanupSender.Plan([sneaky], DateTime.Now), null, CancellationToken.None, IntPtr.Zero);
            Check("envio recusa arquivo através de junção", report.Skipped == 1 && report.Lines[0].Why.Contains("atalho") && File.Exists(outside), report.Lines.FirstOrDefault()?.Why ?? "");
        }

        // ---- the title-bar bin: deletes only what was measured
        var bin = Path.Combine(T, CleanupPlaces.ReviewName);
        Make(@"2026-11-20\velho.txt", 10, root: bin);
        var measured = DiskCleanup.Take(bin);
        var late = Make(@"2026-11-20\chegou-depois.txt", 10, DateTime.UtcNow, bin);
        var result = DiskCleanup.Empty(bin, measured);
        Check("lixeira do título apaga só o que foi medido", result.Deleted == 1 && File.Exists(late) && !File.Exists(Path.Combine(bin, @"2026-11-20\velho.txt")), $"{result.Deleted} apagados");
        Check("a subpasta com arquivo novo fica", Directory.Exists(Path.Combine(bin, "2026-11-20")));
        if (linked)
        {
            var binLink = Path.Combine(T, "atalho-lixeira");
            if (Junction(binLink, bin)) Check("lixeira do título recusa pasta que é junção", DiskCleanup.FolderProblem(binLink) is not null);
        }
        SwappedTwin(Check);
        NoIdentity(log, Check);
        RealSend(log, Check);
        StopMidBatch(log, Check);
        JournalAndCollisionChecks(log, Check);
        StrandedChecks(log, Check);
        ListKeepsUnchangedGroups(Check);
        Check("nenhuma operação ficou marcada como em andamento", !DiskCleanup.Busy);

        if (big) Big(T, log, Check);
        log.Add($"{log.Count(l => l.StartsWith("ok"))} ok, {log.Count(l => l.StartsWith("FAIL"))} falhas");
        return string.Join(Environment.NewLine, log);
    }

    private static List<CleanupItem> Scan(CleanupPlace place, string path, out CleanupScan scan, List<string> log)
    {
        scan = new CleanupScan();
        scan.Run([new CleanupScan.Root(path, place.Key, place.Volume, Path.GetFileName(path))], CancellationToken.None);
        var items = new List<CleanupItem>();
        while (scan.Found.TryDequeue(out var i)) items.Add(i);
        log.Add($"info varredura: {scan.Files} arquivos, {scan.Folders} pastas, {items.Count(i => i.Selectable)} itens, {items.Count(i => !i.Selectable)} notas, {scan.Clock.ElapsedMilliseconds} ms");
        return items;
    }

    /// <summary>
    /// A measured file swapped for a twin of the same size and date is not deleted: the volume and file id
    /// differ. Uses only a new folder in %TEMP%.
    /// </summary>
    private static void SwappedTwin(Action<string, bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "QuotaDesk-limpeza-id-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var bin = Path.Combine(root, CleanupPlaces.ReviewName);
        Directory.CreateDirectory(bin);
        var path = Path.Combine(bin, "medido.bin");
        var twin = Path.Combine(root, "gemeo.bin");
        var when = DateTime.UtcNow.AddDays(-3);
        File.WriteAllBytes(path, new byte[64]);
        File.SetLastWriteTimeUtc(path, when);
        File.WriteAllBytes(twin, Enumerable.Repeat((byte)7, 64).ToArray());
        File.SetLastWriteTimeUtc(twin, when);
        var measured = DiskCleanup.Take(bin);
        check("lixeira do título guarda volume e id do arquivo", measured.Files.Count == 1 && measured.Files[0].Id is not null, measured.Files.FirstOrDefault()?.Id?.ToString() ?? "sem id");
        if (measured.Files.Count != 1) return;
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(twin, path, overwrite: true); break; }
            catch (Exception ex) when (attempt < 5 && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }
        File.SetLastWriteTimeUtc(path, when);
        var info = new FileInfo(path);
        var same = info.Length == measured.Files[0].Bytes && info.LastWriteTimeUtc == measured.Files[0].WriteUtc;
        var result = DiskCleanup.Empty(bin, measured);
        check("arquivo trocado por outro de mesmo tamanho e data não é apagado", same && result.Deleted == 0 && result.Changed == 1 && File.Exists(path),
            $"mesmo tamanho e data: {same}, {result.Deleted} apagados, {result.Changed} mudaram");
    }

    /// <summary>
    /// Without an identity nothing is erased or sent: the title-bar bin keeps a measured file and folder
    /// whose identity was not read (counted as changed and listed), and the send keeps a scanned file without one.
    /// Uses only new folders in %TEMP%.
    /// </summary>
    private static void NoIdentity(List<string> log, Action<string, bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "QuotaDesk-limpeza-semid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        var bin = Path.Combine(root, CleanupPlaces.ReviewName);
        var path = Path.Combine(bin, "sub", "sem-id.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[32]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
        var measured = DiskCleanup.Take(bin);
        var blind = measured with
        {
            Files = measured.Files.Select(f => f with { Id = null }).ToList(),
            Folders = measured.Folders.Select(d => d with { Id = null }).ToList(),
        };
        var result = DiskCleanup.Empty(bin, blind);
        check("lixeira do título: arquivo sem identidade não é apagado", result.Deleted == 0 && File.Exists(path) && result.Changed >= 1 && result.Kept?.Contains(path, StringComparer.OrdinalIgnoreCase) == true,
            $"{result.Deleted} apagados, {result.Changed} ficaram, existe: {File.Exists(path)}");
        check("lixeira do título: pasta sem identidade fica", Directory.Exists(Path.GetDirectoryName(path)), "");
        var whole = DiskCleanup.Empty(bin, measured);
        check("lixeira do título: com identidade, o mesmo arquivo é apagado", whole.Deleted == 1 && !File.Exists(path), $"{whole.Deleted} apagados, {whole.Changed} ficaram");

        // ---- the send: a scanned file whose identity is missing stays where it is
        var place = Path.Combine(root, "autorizada");
        var seg = Path.Combine(place, @"Projeto\_render_semid\seg_0001.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(seg)!);
        File.WriteAllBytes(seg, new byte[128]);
        File.SetLastWriteTimeUtc(seg, DateTime.UtcNow.AddDays(-10));
        var (authorized, problem) = CleanupPlaces.Create(place, []);
        if (authorized is null) { check("sem identidade: pasta aceita", false, problem ?? ""); return; }
        var status = CleanupPlaces.Resolve([authorized]);
        CleanupItem? item = null;
        for (var attempt = 0; attempt < 20 && item is null; attempt++)   // just written: the antivirus may be holding it
        {
            if (attempt > 0) Thread.Sleep(300);
            item = Scan(authorized, place, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Render);
        }
        if (item is null) { check("sem identidade: render achado", false, "não achado"); return; }
        check("varredura guarda a identidade de cada arquivo", item.Files.All(f => f.Id is not null), $"{item.Files.Count(f => f.Id is null)} sem identidade");
        for (var i = 0; i < item.Files.Count; i++) item.Files[i] = item.Files[i] with { Id = null };
        item.Checked = true;
        CleanupSender.ForceReviewForTests = true;
        CleanupSender.ReviewRootForTests = Path.Combine(root, "revisao");
        try
        {
            var report = CleanupSender.Send([item], status, CleanupSender.Plan([item], DateTime.Now), null, CancellationToken.None, IntPtr.Zero);
            check("envio: arquivo sem identidade fica onde estava", File.Exists(seg) && report.Moved == 0 && report.Lines.Any(l => l.Path == seg && l.Outcome == SendOutcome.Skipped && l.Why == CleanupSender.NoIdWhy),
                string.Join("; ", report.Lines.Select(l => $"{l.Outcome}: {l.Why}")));
        }
        finally { CleanupSender.ForceReviewForTests = false; CleanupSender.ReviewRootForTests = null; }
    }

    /// <summary>
    /// "Parar" in the middle of a Shell batch: a render of 5 .tmp in a new folder in %TEMP% goes to the real
    /// Recycle Bin; "Parar" is pressed while the Shell is about to take the second file. Only the first may leave; the
    /// other four stay and are reported as "parado antes de enviar".
    /// </summary>
    private static void StopMidBatch(List<string> log, Action<string, bool, string> check)
    {
        var tag = DateTime.Now.ToString("HHmmss-fff");
        var root = Path.Combine(Path.GetTempPath(), "qd-limpeza-parar-meio-" + tag);
        var old = DateTime.UtcNow.AddDays(-10);
        var files = new List<string>();
        for (var i = 1; i <= 5; i++)
        {
            var path = Path.Combine(root, $@"Projeto\_render_meio\qdmeio_{tag.Replace("-", "")}_seg{i}.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[256]);
            File.SetLastWriteTimeUtc(path, old);
            files.Add(path);
        }
        var final = Path.Combine(root, @"Projeto\Projeto final.mp4");
        File.WriteAllBytes(final, new byte[1024]);
        File.SetLastWriteTimeUtc(final, old.AddDays(1));
        var (place, problem) = CleanupPlaces.Create(root, []);
        if (place is null) { check("Parar no meio: pasta aceita", false, problem ?? ""); return; }
        var status = CleanupPlaces.Resolve([place]);
        // The antivirus or the indexer may be holding a file just written; the scan rightly leaves it out. Asked again, for a while.
        CleanupItem? item = null;
        for (var attempt = 0; attempt < 20 && item?.Files.Count != 5; attempt++)
        {
            if (attempt > 0) Thread.Sleep(300);
            item = Scan(place, root, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Render);
        }
        if (item is null || item.Files.Count != 5) { check("Parar no meio: render de 5 arquivos achado", false, item is null ? "não achado" : $"{item.Files.Count} arquivos; fora: " + string.Join(", ", files.Where(x => item.Files.All(i => i.Path != x)).Select(x => $"{Path.GetFileName(x)} existe {File.Exists(x)} {(File.Exists(x) ? File.GetAttributes(x) : 0)} {CleanupScan.InUse(x)}"))); return; }
        item.Checked = true;
        var plan = CleanupSender.Plan([item], DateTime.Now);
        if (plan.Count != 1 || !plan[0].Recycle) { check("Parar no meio: disco com Lixeira", false, plan.FirstOrDefault()?.Why ?? ""); return; }
        SendReport report;
        using var cts = new CancellationTokenSource();
        var calls = 0;
        CleanupSender.PreDeleteForTests = _ => { if (Interlocked.Increment(ref calls) == 2) cts.Cancel(); };
        try { report = CleanupSender.SendAsync([item], status, plan, null, cts.Token, IntPtr.Zero).GetAwaiter().GetResult(); }
        finally { CleanupSender.PreDeleteForTests = null; }
        var left = files.Count(File.Exists);
        var pending = report.Lines.Count(l => l.Outcome == SendOutcome.Skipped && l.Why == "parado antes de enviar");
        log.Add($"Parar no meio: {calls} chamadas antes de cada arquivo, {report.Recycled} na Lixeira, {pending} parados, {report.Failed} falhas");
        check("Parar no meio do lote: o resto não vai para a Lixeira", report.Stopped && report.Recycled <= 1 && left >= 4 && report.Failed == 0,
            $"parado: {report.Stopped}, {report.Recycled} enviados, {left} de 5 ficaram");
        check("Parar no meio do lote: os que ficaram aparecem como parados antes de enviar", pending == left && pending + report.Recycled == 5,
            $"{pending} parados, {report.Recycled} enviados");
        check("Parar no meio do lote: a pasta do render fica", Directory.Exists(item.Path), "");
        check("Parar no meio do lote: nenhuma pasta intermediária ficou", NoStaging(root), "");

        // "Parar" heard while the Shell's pre-item checks of the FIRST file run: that file is not
        // authorized either; all five go back to where they were.
        var tag2 = tag + "-b";
        var root2 = Path.Combine(Path.GetTempPath(), "qd-limpeza-parar-meio-" + tag2);
        var files2 = new List<string>();
        for (var i = 1; i <= 5; i++)
        {
            var path = Path.Combine(root2, $@"Projeto\_render_meio\qdmeio_{tag2.Replace("-", "")}_seg{i}.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[256]);
            File.SetLastWriteTimeUtc(path, old);
            files2.Add(path);
        }
        File.WriteAllBytes(Path.Combine(root2, @"Projeto\Projeto final.mp4"), new byte[1024]);
        File.SetLastWriteTimeUtc(Path.Combine(root2, @"Projeto\Projeto final.mp4"), old.AddDays(1));
        var (place2, problem2) = CleanupPlaces.Create(root2, []);
        if (place2 is null) { check("Parar na checagem: pasta aceita", false, problem2 ?? ""); return; }
        var status2 = CleanupPlaces.Resolve([place2]);
        CleanupItem? item2 = null;
        for (var attempt = 0; attempt < 20 && item2?.Files.Count != 5; attempt++)
        {
            if (attempt > 0) Thread.Sleep(300);
            item2 = Scan(place2, root2, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Render);
        }
        if (item2 is null || item2.Files.Count != 5) { check("Parar na checagem: render de 5 arquivos achado", false, item2 is null ? "não achado" : $"{item2.Files.Count} arquivos"); return; }
        item2.Checked = true;
        using var cts2 = new CancellationTokenSource();
        var seen = 0;
        CleanupSender.AfterCheckForTests = _ => { Interlocked.Increment(ref seen); cts2.Cancel(); };
        try { report = CleanupSender.SendAsync([item2], status2, CleanupSender.Plan([item2], DateTime.Now), null, cts2.Token, IntPtr.Zero).GetAwaiter().GetResult(); }
        finally { CleanupSender.AfterCheckForTests = null; }
        check("Parar durante a checagem do arquivo: nada vai para a Lixeira", seen >= 1 && report.Stopped && report.Recycled == 0 && report.Failed == 0 && files2.All(File.Exists),
            $"{seen} checagens, parado: {report.Stopped}, {report.Recycled} enviados, {report.Failed} falhas, {files2.Count(File.Exists)} de 5 no lugar");
        // "Parar" on the last empty folder right before deletion: folder must stay.
        var root3 = Path.Combine(Path.GetTempPath(), "qd-limpeza-pasta-" + tag);
        var sub3 = Path.Combine(root3, @"Projeto\Adobe Premiere Pro Auto-Save");
        var f3 = Path.Combine(sub3, "auto.prproj");
        Directory.CreateDirectory(sub3);
        File.WriteAllBytes(f3, new byte[128]);
        File.SetLastWriteTimeUtc(f3, old);
        var (place3, _) = CleanupPlaces.Create(root3, []);
        if (place3 is not null)
        {
            var status3 = CleanupPlaces.Resolve([place3]);
            CleanupItem? item3 = null;
        for (var attempt = 0; attempt < 20 && item3 is null; attempt++)
        {
            if (attempt > 0) Thread.Sleep(300);
            item3 = Scan(place3, root3, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Autosave);
        }
            if (item3 is not null)
            {
                item3.Checked = true;
                using var cts3 = new CancellationTokenSource();
                DiskCleanup.BeforeRemoveEmptyFolderForTests = p => { if (p.Equals(sub3, StringComparison.OrdinalIgnoreCase)) cts3.Cancel(); };
                try
                {
                    report = CleanupSender.SendAsync([item3], status3, CleanupSender.Plan([item3], DateTime.Now), null, cts3.Token, IntPtr.Zero).GetAwaiter().GetResult();
                    check("Parar na última pasta vazia: a pasta continua no lugar", report.Stopped && Directory.Exists(sub3), "");
                }
                finally { DiskCleanup.BeforeRemoveEmptyFolderForTests = null; }
            }
        }
    }

    /// <summary>
    /// Protected staging DACL (no inherited ACEs), persistent journal before stage,
    /// no-ACL volume fallback to review folder, PutBack collision keeps new file and leaves staged copy recoverable.
    /// </summary>
    private static void JournalAndCollisionChecks(List<string> log, Action<string, bool, string> check)
    {
        var tag = DateTime.Now.ToString("HHmmss-fff");
        var root = Path.Combine(Path.GetTempPath(), "qd-limpeza-item4-" + tag);
        var old = DateTime.UtcNow.AddDays(-10);
        var f1 = Path.Combine(root, @"Projeto\_render_j\seg_0001.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(f1)!);
        File.WriteAllBytes(f1, new byte[256]);
        File.SetLastWriteTimeUtc(f1, old);
        File.WriteAllBytes(Path.Combine(root, @"Projeto\Projeto final.mp4"), new byte[512]);
        var jPath = Path.Combine(root, "registro-limpeza.jsonl");
        var outer = CleanupSender.JournalPathForTests;
        CleanupSender.JournalPathForTests = jPath;
        try
        {
            // 1. Protected staging folder has no inherited ACLs.
            var stagedDir = CleanupSender.NewStagingFolder(Path.GetDirectoryName(f1)!);
            if (stagedDir is { } sd)
            {
                var sec = new DirectoryInfo(sd.Path).GetAccessControl();
                var hasInherited = sec.GetAccessRules(false, true, typeof(System.Security.Principal.SecurityIdentifier))
                    .Cast<System.Security.AccessControl.FileSystemAccessRule>().Any(r => r.IsInherited);
                check("Lixeira: pasta intermediária protegida não herda permissões do pai", !hasInherited, sd.Path);
                DiskCleanup.RemoveEmptyFolder(sd.Path, Path.GetDirectoryName(f1)!);
            }
            else check("Lixeira: pasta intermediária protegida criada", false, "null");

            // 2. Volume without persistent ACL falls back to review folder in Plan before confirmation.
            var (place, _) = CleanupPlaces.Create(root, []);
            if (place is not null)
            {
                var status = CleanupPlaces.Resolve([place]);
                CleanupItem? item = null;
                for (var attempt = 0; attempt < 5 && item is null; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(60);
                    item = Scan(place, root, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Render);
                }
                if (item is null) { check("Lixeira: render de teste achado para diário", false, "nenhum render retornado"); return; }
                item.Checked = true;
                CleanupSender.ForceNoAclsForTests = true;
                try
                {
                    var noAclPlan = CleanupSender.Plan([item], DateTime.Now);
                    check("Lixeira: disco sem proteção ACL oferece revisão antes de confirmar",
                        noAclPlan.Count == 1 && !noAclPlan[0].Recycle && noAclPlan[0].Why is { } w && w.Contains("protegida", StringComparison.Ordinal),
                        noAclPlan.FirstOrDefault()?.Why ?? "");
                }
                finally { CleanupSender.ForceNoAclsForTests = false; }

                // 3. Failure to write journal keeps source file untouched.
                CleanupSender.FailJournalForTests = true;
                try
                {
                    var repFail = CleanupSender.Send([item], status, CleanupSender.Plan([item], DateTime.Now), null, CancellationToken.None, IntPtr.Zero);
                    check("Lixeira: falha ao gravar registro mantém arquivo intacto no lugar",
                        File.Exists(f1) && repFail.Failed == 1 && repFail.Recycled == 0, "");
                }
                finally { CleanupSender.FailJournalForTests = false; }

                // 4. Rollback collision on PutBack keeps the newly arrived file at origin and preserves staged copy recoverable.
                var stagedHit = "";
                using var cts = new CancellationTokenSource();
                CleanupSender.AfterStageForTests = (orig, stagedAt) =>
                {
                    if (orig.Equals(f1, StringComparison.OrdinalIgnoreCase))
                    {
                        stagedHit = stagedAt;
                        File.WriteAllText(orig, "novo-arquivo-no-lugar");
                        cts.Cancel();
                    }
                };
                try
                {
                    var opens = CleanupSender.JournalOpens;
                    var repCol = CleanupSender.SendAsync([item], status, CleanupSender.Plan([item], DateTime.Now), null, cts.Token, IntPtr.Zero).GetAwaiter().GetResult();
                    opens = CleanupSender.JournalOpens - opens;
                    var origText = File.Exists(f1) ? File.ReadAllText(f1) : "";
                    var jText = File.Exists(jPath) ? File.ReadAllText(jPath) : "";
                    // the whole send (stage, put-back and its collision) opens the journal once, and lets go of it.
                    var jLines = jText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                    check("Lixeira: um envio abre o registro uma vez para todas as suas linhas e o solta no fim", opens == 1 && jLines >= 3, $"{opens} aberturas, {jLines} linhas");
                    check("Lixeira: colisão no retorno preserva arquivo novo na origem e mantém cópia recuperável registrada",
                        origText == "novo-arquivo-no-lugar" && File.Exists(stagedHit) && repCol.Lines.Any(l => l.Why.Contains("recuperável", StringComparison.Ordinal)) &&
                        jText.Contains("stage-pending", StringComparison.Ordinal) && jText.Contains("putback-collision", StringComparison.Ordinal),
                        $"orig='{origText}', stagedExists={(stagedHit.Length > 0 && File.Exists(stagedHit))}");
                }
                finally { CleanupSender.AfterStageForTests = null; }
            }
        }
        finally { CleanupSender.JournalPathForTests = outer; CleanupSender.FailJournalForTests = false; }
    }

    /// <summary>
    /// A send cut in the middle leaves files in the intermediate folder. The journal (with ".1" and broken
    /// lines) offers only what can really come back, the click gives it back without covering anything, and the send's
    /// task only ends after its put-back.
    /// </summary>
    private static void StrandedChecks(List<string> log, Action<string, bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "qd-limpeza-devolver-" + DateTime.Now.ToString("HHmmss-fff"));
        var home = Path.Combine(root, "Projeto");
        Directory.CreateDirectory(home);
        var journal = Path.Combine(root, "registro.jsonl");
        var max = CleanupSender.JournalMax;
        var outer = CleanupSender.JournalPathForTests;
        CleanupSender.JournalPathForTests = journal;
        try
        {
            if (CleanupSender.NewStagingFolder(home) is not { } folder) { check("devolver: pasta intermediária criada", false, "null"); return; }
            // As a send that ended abruptly leaves it: journaled, moved, nothing after.
            (string Origin, string At, DiskCleanup.FileIdentity Id) Strand(string name, string? phase = "stage-ok")
            {
                var origin = Path.Combine(home, name);
                File.WriteAllText(origin, "conteúdo de " + name);
                var id = DiskCleanup.ReadId(origin)!.Value;
                var at = Path.Combine(folder.Path, name);
                var bytes = new FileInfo(origin).Length;
                CleanupSender.WriteJournal("teste", "stage-pending", origin, at, id, bytes);
                File.Move(origin, at);
                if (phase is not null) CleanupSender.WriteJournal("teste", phase, origin, at, id, bytes);
                return (origin, at, id);
            }
            var first = Strand("antigo.tmp");
            File.Move(journal, journal + ".1");
            File.AppendAllText(journal, "{\"opId\":\"x\",\"phase\":\"stage-ok\",\"origin\":\"E:" + Environment.NewLine + "[1,2]" + Environment.NewLine + "{}" + Environment.NewLine);
            var cut = Strand("cortado.tmp", null);
            var busy = Strand("ocupado.tmp");
            File.WriteAllText(busy.Origin, "arquivo novo");
            var sent = Strand("enviado.tmp");
            CleanupSender.WriteJournal("teste", "recycled", sent.Origin, sent.At, sent.Id, 1);
            var returned = Strand("voltou.tmp");
            CleanupSender.WriteJournal("teste", "putback-ok", returned.At, returned.Origin, returned.Id, 1);
            var swapped = Strand("trocado.tmp");
            File.Move(swapped.At, swapped.At + ".outro");
            File.WriteAllText(swapped.At, "conteúdo de trocado.tmp");
            // Paths an edited journal could bring: outside an intermediate folder, or through a junction.
            var loose = Path.Combine(home, "solto", "solto.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(loose)!);
            File.WriteAllText(loose, "solto");
            CleanupSender.WriteJournal("teste", "stage-ok", Path.Combine(home, "solto.tmp"), loose, DiskCleanup.ReadId(loose), 5);
            var far = Path.Combine(root, "outro", "longe.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(far)!);
            var farAt = Path.Combine(folder.Path, "longe.tmp");
            File.WriteAllText(farAt, "longe");
            CleanupSender.WriteJournal("teste", "stage-ok", far, farAt, DiskCleanup.ReadId(farAt), 5);
            var link = Path.Combine(root, "atalho");
            using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{home}\"") { CreateNoWindow = true, UseShellExecute = false })!) mk.WaitForExit(5000);
            var linkedAt = Path.Combine(link, Path.GetFileName(folder.Path), "ligado.tmp");
            File.WriteAllText(Path.Combine(folder.Path, "ligado.tmp"), "ligado");
            CleanupSender.WriteJournal("teste", "stage-ok", Path.Combine(link, "ligado.tmp"), linkedAt, DiskCleanup.ReadId(linkedAt), 6);

            var offered = CleanupSender.FindStranded();
            var names = string.Join(",", offered.Select(s => Path.GetFileName(s.At)).Order(StringComparer.Ordinal));
            check("devolver: só o que saiu do lugar, continua o mesmo e tem o lugar livre (com .1 e linhas quebradas)", names == "antigo.tmp,cortado.tmp", names);
            check("devolver: só olhar não move nada", File.Exists(first.At) && File.Exists(cut.At) && !File.Exists(first.Origin), "");

            // The place taken between the look and the click: nothing is covered.
            File.WriteAllText(cut.Origin, "chegou depois");
            var (back, kept) = CleanupSender.PutBackAsync(offered).GetAwaiter().GetResult();
            check("devolver: o clique devolve e nunca grava por cima", back == 1 && kept == 1 && File.ReadAllText(first.Origin) == "conteúdo de antigo.tmp"
                && File.ReadAllText(cut.Origin) == "chegou depois" && File.Exists(cut.At) && File.ReadAllText(busy.Origin) == "arquivo novo" && File.Exists(busy.At), $"{back}/{kept}");
            check("devolver: o que voltou fica registrado e não é oferecido de novo", File.ReadAllText(journal).Contains("putback-ok", StringComparison.Ordinal) && CleanupSender.FindStranded().Count == 0, "");
            File.Move(cut.Origin, cut.Origin + ".outro");
            CleanupSender.FailJournalForTests = true;
            (back, kept) = CleanupSender.PutBackAsync(CleanupSender.FindStranded()).GetAwaiter().GetResult();
            CleanupSender.FailJournalForTests = false;
            check("devolver: sem registro não move; com o lugar livre é oferecido outra vez", back == 0 && kept == 1 && File.Exists(cut.At) && CleanupSender.FindStranded().Count == 1, $"{back}/{kept}");

            // The journal turns many times with an entry still open: it goes along, and only while open.
            CleanupSender.JournalMax = 600;
            void Turn() { for (var i = 0; i < 60; i++) CleanupSender.WriteJournal("giro", "review-ok", "origem " + i, "destino " + i, null, 1, new string('x', 80)); }
            Turn();
            var halves = File.ReadAllText(journal) + File.ReadAllText(journal + ".1");
            check("registro: o item preso continua oferecido depois de o registro girar várias vezes", !halves.Contains("\"origem 5\"", StringComparison.Ordinal)
                && CleanupSender.FindStranded() is [{ } again] && again.At == cut.At && again.Origin == cut.Origin, $"{halves.Length} caracteres");
            check("registro: o que já voltou ou foi para a Lixeira não é carregado adiante", !halves.Contains("enviado.tmp", StringComparison.Ordinal) && !halves.Contains("voltou.tmp", StringComparison.Ordinal), "");
            (back, kept) = CleanupSender.PutBackAsync(CleanupSender.FindStranded()).GetAwaiter().GetResult();
            Turn();
            halves = File.ReadAllText(journal) + File.ReadAllText(journal + ".1");
            check("registro: devolvido, sai do registro nas voltas seguintes", back == 1 && kept == 0 && File.Exists(cut.Origin) && !halves.Contains("cortado.tmp", StringComparison.Ordinal) && CleanupSender.FindStranded().Count == 0, $"{back}/{kept}");
            using (new FileStream(journal + ".1", FileMode.Open, FileAccess.Read, FileShare.None))
                check("registro: metade que não dá para ler não é trocada, e o registro continua gravando", CleanupSender.WriteJournal("giro", "review-ok", "depois", "depois", null, 1, new string('y', 700))
                    && CleanupSender.WriteJournal("giro", "review-ok", "depois", "depois", null, 1) && File.ReadAllText(journal).Contains("yyyy", StringComparison.Ordinal), "");
            CleanupSender.JournalMax = max;

            // while a send runs the journal stays open between its lines. Each line is in the file when
            // WriteJournal returns (another reader sees it), the journal still turns, a refusal is still a refusal, and
            // nothing is held once the send is over.
            // Another program (the antivirus, the indexer) may be looking at a file just written: an opening that it
            // would refuse is tried again for a moment. Null when it never came.
            FileStream? Open(FileAccess access, FileShare share)
            {
                for (var clock = Stopwatch.StartNew(); ;)
                {
                    try { return new FileStream(journal, FileMode.Open, access, share); }
                    catch (IOException) when (clock.ElapsedMilliseconds < 3000) { Thread.Sleep(50); }
                    catch (IOException) { return null; }
                }
            }
            string Shared()
            {
                using var stream = Open(FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream is null) return "";
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }
            bool Line(string origin) => CleanupSender.WriteJournal("aberto", "review-ok", origin, "destino", null, 1);
            bool Has(string origin) => Shared().Contains("\"" + origin + "\"", StringComparison.Ordinal);
            var opens = CleanupSender.JournalOpens;
            using (CleanupSender.KeepJournalOpen())
            {
                var each = true;
                for (var i = 0; i < 40; i++) each &= Line("linha " + i) && Has("linha " + i);
                check("registro: num envio, 40 linhas abrem o arquivo uma vez e cada uma já está nele na volta", each && CleanupSender.JournalOpens == opens + 1, $"{CleanupSender.JournalOpens - opens} aberturas");
                bool taken;
                try { using var other = new FileStream(journal, FileMode.Open, FileAccess.Write, FileShare.Read); taken = true; }
                catch (IOException) { taken = false; }
                check("registro: durante o envio, outro programa não grava no meio das linhas", !taken, "");
                using (CleanupSender.KeepJournalOpen()) Line("dentro");
                check("registro: dois envios juntos usam a mesma abertura, que dura até o último", Line("fora") && Has("dentro") && Has("fora") && CleanupSender.JournalOpens == opens + 1, $"{CleanupSender.JournalOpens - opens} aberturas");
                CleanupSender.FailJournalForTests = true;
                var refused = !Line("recusada");
                CleanupSender.FailJournalForTests = false;
                check("registro: recusa de teste continua valendo com ele aberto", refused && !Has("recusada"), "");
                CleanupSender.JournalMax = 600;
                Turn();
                CleanupSender.JournalMax = max;
                var turned = Shared() + File.ReadAllText(journal + ".1");
                check("registro: aberto, continua girando ao passar do tamanho", !turned.Contains("\"linha 3\"", StringComparison.Ordinal) && !turned.Contains("\"origem 5\"", StringComparison.Ordinal)
                    && turned.Contains("\"origem 59\"", StringComparison.Ordinal) && Line("depois do giro") && Has("depois do giro"), $"{turned.Length} caracteres");
            }
            bool free;
            using (var alone = Open(FileAccess.ReadWrite, FileShare.None)) free = alone is not null;
            check("registro: terminado o envio, o arquivo não fica preso", free && Has("depois do giro"), "");
            opens = CleanupSender.JournalOpens;
            check("registro: fora de um envio, cada linha abre e fecha como antes", Line("avulsa 1") && Line("avulsa 2") && CleanupSender.JournalOpens == opens + 2 && Has("avulsa 2"), "");
            using (CleanupSender.KeepJournalOpen())
            {
                // Held by another program before the first line: the line is refused (the caller then leaves the user's file where it is).
                bool? written = null;
                using (var holder = Open(FileAccess.Read, FileShare.None)) if (holder is not null) written = Line("preso");
                check("registro: preso por outro programa, a linha é recusada e a seguinte volta a gravar", written is null || written == false && Line("solto") && Has("solto") && !Has("preso"),
                    written is null ? "não conferido: outro programa estava com o arquivo" : "");
            }

            // The intermediate folder of a cut send is never offered for cleaning, loose or inside a render's folder.
            var scanRoot = Path.Combine(root, "varredura");
            foreach (var rel in new[] { @"Projeto\_render_v\seg_0001.tmp", $@"Projeto\_render_v\{CleanupSender.StagingPrefix}a1\seg_0002.tmp", $@"Projeto\{CleanupSender.StagingPrefix}a2\solto.cfa" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(scanRoot, rel))!);
                File.WriteAllBytes(Path.Combine(scanRoot, rel), new byte[32]);
            }
            var (scanPlace, _) = CleanupPlaces.Create(scanRoot, []);
            var scanned = scanPlace is null ? [] : Scan(scanPlace, scanRoot, out _, log);
            var listed = scanned.Where(i => i.Selectable).SelectMany(i => i.Files).Select(f => Path.GetFileName(f.Path)).ToList();
            check("varredura: pasta intermediária não entra na limpeza, só é citada", listed is ["seg_0001.tmp"] && scanned.Count(i => !i.Selectable && i.Why.Contains("envio interrompido", StringComparison.Ordinal)) == 2, string.Join(",", listed));

            // Closing the app waits on this task: it only ends with the file back in its place.
            var sendRoot = Path.Combine(root, "envio");
            var file = Path.Combine(sendRoot, @"Projeto\_render_s\seg_0001.tmp");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, new byte[64]);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-10));
            File.WriteAllBytes(Path.Combine(sendRoot, @"Projeto\Projeto final.mp4"), new byte[128]);
            var (place, _) = CleanupPlaces.Create(sendRoot, []);
            var item = place is null ? null : Scan(place, sendRoot, out _, log).FirstOrDefault(i => i.Selectable && i.Kind == CleanupKinds.Render);
            if (place is null || item is null) { check("sair: render de teste achado", false, ""); return; }
            item.Checked = true;
            var plan = CleanupSender.Plan([item], DateTime.Now);
            if (plan.Count != 1 || !plan[0].Recycle) { check("sair: disco do teste sem Lixeira, espera não conferida", true, ""); return; }
            using var cancel = new CancellationTokenSource();
            using var hold = new ManualResetEventSlim();
            using var staged = new ManualResetEventSlim();
            CleanupSender.AfterStageForTests = (_, _) => { staged.Set(); hold.Wait(10_000); };
            try
            {
                var send = CleanupSender.SendAsync([item], CleanupPlaces.Resolve([place]), plan, null, cancel.Token, IntPtr.Zero);
                staged.Wait(10_000);
                cancel.Cancel();
                var idle = CleanupSender.Idle();
                var early = idle.Wait(400);
                var working = CleanupSender.Busy && !File.Exists(file) && CleanupSender.FindStranded().Count == 0;
                hold.Set();
                var ended = idle.Wait(20_000);
                check("sair: espera a tarefa até devolver o arquivo, sem abandonar no meio", !early && working && ended && File.Exists(file) && !CleanupSender.Busy && send.IsCompletedSuccessfully,
                    $"cedo={early} trabalhando={working} fim={ended}");
            }
            finally { hold.Set(); CleanupSender.AfterStageForTests = null; }

            // An error nobody expected ends the send or the return: the window does not go on saying that it works.
            var placesFile = Path.Combine(root, "pastas.json");
            CleanupPlaces.Save([place], placesFile);
            using var form = new CleanupForm(null, () => null, placesFile);
            _ = form.Handle;
            bool Pump(Task task)
            {
                for (var clock = Stopwatch.StartNew(); !task.IsCompleted && clock.ElapsedMilliseconds < 20_000;) { Application.DoEvents(); Thread.Sleep(10); }
                return task.IsCompletedSuccessfully;
            }
            CleanupSender.AfterStageForTests = (_, _) => throw new ArgumentException("teste");
            var broken = Pump(form.SendChosenAsync([item], plan));
            CleanupSender.AfterStageForTests = null;
            check("sair: envio que termina com erro inesperado não deixa a janela marcada", broken && !form.Sending && !CleanupSender.Busy && Pump(CleanupSender.EndedAsync(() => form.Sending)) && !File.Exists(file),
                $"fim={broken} marca={form.Sending}");
            form.ShowStranded([null!]);
            broken = Pump(form.PutBackAsync());
            check("sair: devolução que termina com erro inesperado também não", broken && !form.Sending && !CleanupSender.Busy, $"fim={broken} marca={form.Sending}");
            check("sair: marca presa na janela não segura o app", Pump(CleanupSender.EndedAsync(() => true, 200)), "");
            form.ShowStranded(CleanupSender.FindStranded());
            check("sair: o arquivo do envio que falhou é oferecido e volta", Pump(form.PutBackAsync()) && File.Exists(file), "");
        }
        finally { CleanupSender.JournalPathForTests = outer; CleanupSender.FailJournalForTests = false; }
    }

    /// <summary>
    /// A new batch of finds lays out again only the groups that changed. Two groups of 1 000
    /// lines each; the second batch is equal in the first group and has one more line in the second.
    /// </summary>
    private static void ListKeepsUnchangedGroups(Action<string, bool, string> check)
    {
        var items = Enumerable.Range(0, 2001).Select(i => new CleanupItem { Kind = CleanupKinds.Premiere, Path = $"x{i}" }).ToList();
        List<CleanupList.Group> Batch(int second) =>
        [
            new() { Key = "a", Title = "A", Selectable = true, Rows = items.Take(1000).Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = 1, Selectable = true }).ToList() },
            new() { Key = "b", Title = "B", Selectable = true, Rows = items.Skip(1000).Take(second).Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = 1, Selectable = true }).ToList() },
        ];
        using var list = new CleanupList { Width = 900, Height = 320 };
        list.SetGroups(Batch(1000));
        list.SetGroups(Batch(1000));
        var same = (list.Reused, list.Relaid);
        list.SetGroups(Batch(1001));
        check("lista: lote igual não refaz nenhuma linha", same == (2, 0), $"{same.Reused} grupos mantidos, {same.Relaid} linhas refeitas");
        check("lista: lote novo refaz só o grupo que mudou", list.Reused == 1 && list.Relaid == 1 + 1001, $"{list.Reused} grupos mantidos, {list.Relaid} linhas refeitas");

        // A and C change while large group B in the middle stays untouched; focus, selection and scroll keep.
        var midItems = Enumerable.Range(0, 1040).Select(i => new CleanupItem { Kind = CleanupKinds.Premiere, Path = $"m{i}" }).ToList();
        List<CleanupList.Group> Three(int outerCount) =>
        [
            new() { Key = "ga", Title = "A", Selectable = true, Rows = midItems.Take(outerCount).Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = 1, Selectable = true }).ToList() },
            new() { Key = "gb", Title = "B", Selectable = true, Rows = midItems.Skip(20).Take(1000).Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = 1, Selectable = true }).ToList() },
            new() { Key = "gc", Title = "C", Selectable = true, Rows = midItems.Skip(1020).Take(outerCount).Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = 1, Selectable = true }).ToList() },
        ];
        using var midList = new CleanupList { Width = 900, Height = 320 };
        midList.SetGroups(Three(10));
        var targetItem = midItems[20 + 25];
        targetItem.Checked = true;
        midList.FocusRowForTests(1 + 10 + 1 + 25);
        midList.ScrollOffsetForTests = 700;
        var scrollBefore = midList.ScrollOffsetForTests;
        midList.SetGroups(Three(12));
        check("lista: A e C mudam com B grande no meio mantendo B, foco, seleção e rolagem",
            midList.Reused == 1 && midList.Relaid == (1 + 12) + (1 + 12) &&
            midList.Current?.Item == targetItem && targetItem.Checked && midList.ScrollOffsetForTests > scrollBefore,
            $"reused={midList.Reused}, relaid={midList.Relaid}, scroll={scrollBefore}->{midList.ScrollOffsetForTests}");

        // "Selecionar tudo" / "Limpar seleção". Protected and skipped stay out; a locked list does not change.
        var pick = Enumerable.Range(0, 5).Select(i => new CleanupItem { Kind = CleanupKinds.Render, Path = $"s{i}", Bytes = 100 * (i + 1), Checked = i == 0 }).ToList();
        var guarded = CleanupItem.Note(CleanupKinds.Protected, "p0", "entrega final · protegido", "", "p0", 999);
        var skipped = CleanupItem.Note(CleanupKinds.Skipped, "k0", "em uso", "", "k0", 77);
        using var selList = new CleanupList { Width = 900, Height = 320 };
        selList.SetGroups(
        [
            new() { Key = "r", Title = "Render", Selectable = true, Rows = pick.Select(i => new CleanupList.Row { Item = i, Text = i.Path, Bytes = i.Bytes, Selectable = true }).ToList() },
            new() { Key = "p", Title = "Protegido", Selectable = false, Rows = [new CleanupList.Row { Item = guarded, Text = "p0", Bytes = 999, Selectable = false }] },
            new() { Key = "k", Title = "Pulado", Selectable = false, Rows = [new CleanupList.Row { Item = skipped, Text = "k0", Bytes = 77, Selectable = false }] },
        ]);
        var events = 0;
        selList.SelectionChanged += () => events++;
        selList.SetAll(true);
        var t = selList.Totals();
        check("selecionar tudo: marca todos os selecionáveis e só eles", pick.All(i => i.Checked) && !guarded.Checked && !skipped.Checked && t.Count == 5 && t.Tickable == 5 && t.Bytes == 1500 && events == 1,
            $"{t.Count} de {t.Tickable} marcados, {t.Bytes} bytes, protegido {guarded.Checked}, pulado {skipped.Checked}");
        selList.SetAll(false);
        check("limpar seleção: nada marcado, total zero", pick.All(i => !i.Checked) && selList.Totals() == (0, 0, 5), $"{selList.Totals()}");
        selList.ReadOnly = true;
        check("selecionar tudo: lista travada (enviando ou relatório) não muda", !selList.SetAll(true) && pick.All(i => !i.Checked), "");
        selList.ReadOnly = false;
        // Ctrl+A asks the window's lock too (preparing the send, returning files), as the links do.
        var ticksOpen = false;
        selList.CanSetAll = () => ticksOpen;
        var keyDown = typeof(CleanupList).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        keyDown.Invoke(selList, [new KeyEventArgs(Keys.Control | Keys.A)]);
        check("ctrl+A: com a janela travada (preparando o envio ou devolvendo) nada muda", pick.All(i => !i.Checked) && !selList.SetAll(true), "");
        ticksOpen = true;
        keyDown.Invoke(selList, [new KeyEventArgs(Keys.Control | Keys.A)]);
        check("ctrl+A: com a janela livre marca tudo", pick.All(i => i.Checked), "");
        check("botão principal mostra o total (como no Mac)", CleanupForm.SendLabel(0, false) == "Enviar à Lixeira…"
            && CleanupForm.SendLabel(16_750_000_000, false) == $"Enviar {DiskCleanup.Size(16_750_000_000)} à Lixeira…" && CleanupForm.SendLabel(1024, true).EndsWith("à revisão…", StringComparison.Ordinal),
            CleanupForm.SendLabel(16_750_000_000, false));
    }

    /// <summary>No intermediate folder of the Recycle Bin send is left anywhere under <paramref name="root"/>.</summary>
    private static bool NoStaging(string root) =>
        !Directory.Exists(root) || !Directory.EnumerateDirectories(root, CleanupSender.StagingPrefix + "*", SearchOption.AllDirectories).Any();

    /// <summary>
    /// Real use: a new folder in %TEMP% with a _render_cortes of 3 .tmp and a Premiere cache, scanned and
    /// sent like the window does (Plan + SendAsync on its STA thread) to the real Recycle Bin; then a second folder with
    /// "Parar" pressed before the send, where nothing may leave. Only files created here are touched.
    /// </summary>
    private static void RealSend(List<string> log, Action<string, bool, string> check)
    {
        var tag = DateTime.Now.ToString("HHmmss-fff");
        var old = DateTime.UtcNow.AddDays(-10);
        List<string> Build(string root, string prefix)
        {
            var made = new List<string>();
            string Put(string rel, int bytes, DateTime when)
            {
                var path = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, new byte[bytes]);
                File.SetLastWriteTimeUtc(path, when);
                return path;
            }
            for (var i = 1; i <= 3; i++) made.Add(Put($@"Projeto\_render_cortes\{prefix}_seg{i}.tmp", 512, old));
            made.Add(Put($@"Projeto\Media Cache Files\{prefix}_cache.cfa", 256, old));
            Put(@"Projeto\Projeto final.mp4", 2048, old.AddDays(1));
            return made;
        }
        List<CleanupItem>? Ready(string root, List<string> expected, out List<PlaceStatus> status)
        {
            status = [];
            var (place, problem) = CleanupPlaces.Create(root, []);
            if (place is null) { check("envio real: pasta aceita", false, problem ?? ""); return null; }
            status = CleanupPlaces.Resolve([place]);
            // New fixtures can briefly be held by another process. Never send a partial or unexpected set.
            var paths = StringComparer.OrdinalIgnoreCase;
            for (var attempt = 1; ; attempt++)
            {
                var items = Scan(place, root, out _, log);
                var chosen = items.Where(i => i.Selectable && (i.Kind == CleanupKinds.Render || i.Kind == CleanupKinds.Premiere)).ToList();
                var found = chosen.SelectMany(i => i.Files).Select(f => f.Path).ToList();
                var missing = expected.Except(found, paths).ToList();
                if (missing.Count == 0 && found.Count == expected.Count)
                {
                    foreach (var i in chosen) i.Checked = true;
                    return chosen;
                }
                var skipped = items.Where(i => i.Kind == CleanupKinds.Skipped).ToList();
                var busy = missing.Count > 0 && found.Count + missing.Count == expected.Count &&
                    missing.All(p => File.Exists(p) && skipped.Any(i => paths.Equals(i.Path, p)));
                if (!busy || attempt == 20)
                {
                    var reasons = skipped.Select(i => $"{Path.GetFileName(i.Path)} ({i.Why})");
                    check("envio real: conjunto exato antes de enviar", false,
                        $"{found.Count} de {expected.Count} arquivos em {attempt} varredura(s). " + string.Join(", ", reasons));
                    return null;
                }
                log.Add($"info envio real: aguardando {missing.Count} arquivo(s) de teste, tentativa {attempt}");
                Thread.Sleep(300);
            }
        }

        // ---- case 1: the real send
        var realRoot = Path.Combine(Path.GetTempPath(), "qd-limpeza-real-" + tag);
        var prefix = "qdreal_" + tag.Replace("-", "");
        var files = Build(realRoot, prefix);
        log.Add($"envio real: pasta {realRoot}, nomes {prefix}_*");
        var chosen = Ready(realRoot, files, out var status);
        if (chosen is null) return;
        check("envio real: render e cache achados", chosen.Count == 2 && chosen.Sum(i => i.Files.Count) == 4, $"{chosen.Count} itens, {chosen.Sum(i => i.Files.Count)} arquivos");
        var plan = CleanupSender.Plan(chosen, DateTime.Now);
        check("envio real: plano com Lixeira do Windows", plan.Count == 1 && plan[0].Recycle, plan.FirstOrDefault()?.Why ?? "");
        SendReport report;
        using (var cts = new CancellationTokenSource())
            report = CleanupSender.SendAsync(chosen, status, plan, null, cts.Token, IntPtr.Zero).GetAwaiter().GetResult();
        log.Add($"envio real: {report.Recycled} na Lixeira, {report.Unconfirmed} sem confirmação, {report.Skipped} pulados, {report.Failed} falhas");
        check("envio real: 4 arquivos confirmados na Lixeira pelo Windows", report.Recycled == 4 && report.Unconfirmed == 0 && report.Failed == 0,
            string.Join("; ", report.Lines.Where(l => l.Outcome != SendOutcome.Recycled).Take(3).Select(l => l.Why)));
        check("envio real: os arquivos saíram da pasta", files.All(p => !File.Exists(p)), "");
        check("envio real: o vídeo final ficou", File.Exists(Path.Combine(realRoot, @"Projeto\Projeto final.mp4")), "");
        // Each file went through its own intermediate folder, and none is left behind.
        check("envio real: as pastas intermediárias da Lixeira foram removidas", NoStaging(realRoot), "");
        check("envio real: o relatório mostra o caminho original", report.Lines.Where(l => l.Outcome == SendOutcome.Recycled).All(l => files.Contains(l.Path, StringComparer.OrdinalIgnoreCase)), "");

        // ---- case 1b: Windows Shell "Restaurar" on a sentinel returns it to _QuotaDesk-lixeira-* matching the journal.
        var sentRoot = Path.Combine(Path.GetTempPath(), "qd-limpeza-sentinela-" + tag);
        var sentTag = "qdsent_" + tag.Replace("-", "");
        var sentFile = Path.Combine(sentRoot, $@"Projeto\_render_cortes\{sentTag}_sentinel.tmp");
        var sentFinal = Path.Combine(sentRoot, @"Projeto\Projeto final.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(sentFile)!);
        File.WriteAllText(sentFile, "sentinela-restaurar-qd");
        File.SetLastWriteTimeUtc(sentFile, old);
        File.WriteAllBytes(sentFinal, new byte[1024]);
        File.SetLastWriteTimeUtc(sentFinal, old.AddDays(1));
        var sentJournal = Path.Combine(sentRoot, "limpeza-registro.jsonl");
        var outer = CleanupSender.JournalPathForTests;
        CleanupSender.JournalPathForTests = sentJournal;
        try
        {
            var sentChosen = Ready(sentRoot, [sentFile], out var sentStatus);
            if (sentChosen is not null && sentChosen.Count > 0)
            {
                var sentPlan = CleanupSender.Plan(sentChosen, DateTime.Now);
                var sentReport = CleanupSender.SendAsync(sentChosen, sentStatus, sentPlan, null, CancellationToken.None, IntPtr.Zero).GetAwaiter().GetResult();
                var restoredOk = false;
                var restoredPath = "";
                if (sentReport.Recycled == 1 && !File.Exists(sentFile) && Type.GetTypeFromProgID("Shell.Application") is { } shellType)
                {
                    dynamic? shell = Activator.CreateInstance(shellType);
                    dynamic? bin = shell?.NameSpace(10);
                    if (bin is not null)
                    {
                        var needle = sentTag + "_sentinel.tmp";
                        dynamic? foundItem = null;
                        foreach (var it in bin.Items())
                        {
                            string itemName = Convert.ToString(it?.Name) ?? "";
                            if (itemName.StartsWith(needle, StringComparison.OrdinalIgnoreCase)) { foundItem = it; break; }
                        }
                        if (foundItem is not null)
                        {
                            foreach (var v in foundItem.Verbs())
                            {
                                string vName = (Convert.ToString(v?.Name) ?? "").Replace("&", "");
                                if (vName.StartsWith("Restaur", StringComparison.OrdinalIgnoreCase) ||
                                    vName.StartsWith("Restore", StringComparison.OrdinalIgnoreCase))
                                {
                                    v.DoIt();
                                    break;
                                }
                            }
                            for (var w = 0; w < 30 && !restoredOk; w++)
                            {
                                System.Windows.Forms.Application.DoEvents();
                                Thread.Sleep(100);
                                if (Directory.Exists(sentRoot))
                                {
                                    var hits = Directory.GetFiles(sentRoot, needle, SearchOption.AllDirectories);
                                    if (hits.Length > 0 && hits[0].Contains(CleanupSender.StagingPrefix, StringComparison.OrdinalIgnoreCase))
                                    {
                                        restoredPath = hits[0];
                                        restoredOk = File.ReadAllText(restoredPath) == "sentinela-restaurar-qd";
                                    }
                                }
                            }
                        }
                    }
                }
                var sentJText = File.Exists(sentJournal) ? File.ReadAllText(sentJournal) : "";
                check("sentinela: Restaurar da Lixeira devolve a _QuotaDesk-lixeira-* com conteúdo e origem no registro",
                    restoredOk && sentJText.Contains(sentTag + "_sentinel.tmp", StringComparison.OrdinalIgnoreCase) &&
                    sentJText.Contains(CleanupSender.StagingPrefix, StringComparison.OrdinalIgnoreCase),
                    $"restored={restoredPath}");
            }
        }
        finally { CleanupSender.JournalPathForTests = outer; }

        // ---- case 2: "Parar" pressed before the send
        var stopRoot = Path.Combine(Path.GetTempPath(), "qd-limpeza-real-" + tag + "-parar");
        var stopFiles = Build(stopRoot, "qdparar_" + tag.Replace("-", ""));
        var stopChosen = Ready(stopRoot, stopFiles, out var stopStatus);
        if (stopChosen is null) return;
        var stopPlan = CleanupSender.Plan(stopChosen, DateTime.Now);
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            report = CleanupSender.SendAsync(stopChosen, stopStatus, stopPlan, null, cts.Token, IntPtr.Zero).GetAwaiter().GetResult();
        }
        check("Parar antes do envio: nada foi para a Lixeira", report.Stopped && report.Recycled == 0 && report.Moved == 0 && report.Failed == 0, $"parado: {report.Stopped}, {report.Recycled} enviados");
        check("Parar antes do envio: todos os arquivos continuam na pasta", stopFiles.All(File.Exists), $"{stopFiles.Count(File.Exists)} de {stopFiles.Count}");
    }

    /// <summary>A junction like Windows makes them (mklink /J needs no administrator).</summary>
    private static bool Junction(string link, string target)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            p?.WaitForExit(10000);
            return Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { return false; }
    }

    /// <summary>50 000 files in 500 folders (half Premiere cache files, half frame sequences): time to the first item and in all.</summary>
    private static void Big(string T, List<string> log, Action<string, bool, string> check)
    {
        var root = Path.Combine(T, "grande");
        var make = Stopwatch.StartNew();
        var old = DateTime.UtcNow.AddDays(-20);
        for (var d = 0; d < 500; d++)
        {
            var dir = Path.Combine(root, $"proj{d / 50:00}", $"pasta{d:000}");
            Directory.CreateDirectory(dir);
            for (var f = 0; f < 100; f++)
            {
                var path = Path.Combine(dir, d % 2 == 0 ? $"audio{f:000}.cfa" : $"quadro_{f:0000}.png");
                using (File.Create(path)) { }
                File.SetLastWriteTimeUtc(path, old);
            }
        }
        log.Add($"info 50 mil arquivos criados em {make.Elapsed.TotalSeconds:0.0} s");
        var (place, problem) = CleanupPlaces.Create(root, []);
        if (place is null) { check("pasta grande aceita", false, problem ?? ""); return; }
        var before = GC.GetTotalMemory(true);
        var scan = new CleanupScan();
        var items = 0;
        var t = new Thread(() => scan.Run([new CleanupScan.Root(root, place.Key, place.Volume, "grande")], CancellationToken.None));
        t.Start();
        var all = new List<CleanupItem>();
        while (!scan.Done || !scan.Found.IsEmpty) { while (scan.Found.TryDequeue(out var i)) { all.Add(i); items++; } Thread.Sleep(20); }
        t.Join();
        var after = GC.GetTotalMemory(false);
        log.Add($"info 50 mil: primeiro item em {scan.FirstItemMs} ms, total {scan.Clock.ElapsedMilliseconds} ms, {items} itens, {scan.Files} arquivos, ~{(after - before) / 1048576.0:0} MB a mais");
        check("50 mil arquivos: todos olhados e agrupados", scan.Files == 50_000 && all.Count(i => i.Selectable) == 500, $"{scan.Files} arquivos, {all.Count(i => i.Selectable)} itens");
        check("50 mil arquivos: primeiro lote em menos de 2 s", scan.FirstItemMs is >= 0 and < 2000, $"{scan.FirstItemMs} ms");
        // The list itself with 50 000 lines (one per file, the worst case): grouping and painting stay quick.
        using var list = new CleanupList { Width = 900, Height = 320 };
        var rows = Enumerable.Range(0, 50_000).Select(i => new CleanupList.Row { Text = $"pasta\\arquivo{i}.cfa", Chip = "cache do Premiere", Why = "teste", Bytes = i, Selectable = true,
            Item = new CleanupItem { Kind = CleanupKinds.Premiere, Path = $"x{i}" } }).ToList();
        var paint = Stopwatch.StartNew();
        list.SetGroups([new CleanupList.Group { Key = "premiere", Title = "Cache", Selectable = true, Rows = rows }]);
        using (var bmp = new Bitmap(900, 320)) list.DrawToBitmap(bmp, new Rectangle(0, 0, 900, 320));
        check("lista com 50 mil linhas monta e desenha em menos de 1 s", paint.ElapsedMilliseconds < 1000, $"{paint.ElapsedMilliseconds} ms");
    }
}
