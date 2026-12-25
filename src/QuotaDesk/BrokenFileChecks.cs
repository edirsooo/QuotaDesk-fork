namespace AIUsageMonitor;

/// <summary>
/// Part of --selftest-todo: every list and setting the person makes, in the same situations. What could not
/// be read is never written over without a copy. Left out on purpose, because the app makes them again by itself: readings of quota
/// and credits, notices already given, the T3's appearance mirrored from it, and the update's state.
/// </summary>
internal static class BrokenFileChecks
{
    /// <summary><c>Open</c> reads the list as the app does and returns a change, never the same one, that saves it.</summary>
    private sealed record Store(string Name, string File, Func<string, Action> Open);

    private static string Any => Guid.NewGuid().ToString("N")[..6];

    private static readonly Store[] Stores =
    [
        new("Rotina", "todo.json", folder => () => { using var s = new TodoStore(Path.Combine(folder, "todo.json"), watch: false); s.Add("Nova " + Any, TodoDay.Today); }),
        new("Ajustes do painel", "settings.json", folder => { var s = AppSettings.Load(Path.Combine(folder, "settings.json")); return () => { s.PhonePort = Random.Shared.Next(2000, 60000); if (!s.Save()) throw new IOException("não gravou"); }; }),
        new("Pastas da limpeza", "limpeza-pastas-projetos.json", folder =>
        {
            var file = Path.Combine(folder, "limpeza-pastas-projetos.json");
            var list = CleanupPlaces.Load(file, out var unreadable);
            return () => { if (unreadable) CleanupPlaces.KeepUnreadable(file); list.Add(new() { Volume = Any, Relative = Any }); CleanupPlaces.Save(list, file); };
        }),
#if WITH_CENTRAL
        new("Favoritos", "central-favoritos.json", folder => { var s = new CentralBrowserStore(folder, persist: true); return () => s.AddOrUpdateBookmark("https://exemplo.com/" + Any, "Novo"); }),
        new("Histórico", "central-historico.json", folder => { var s = new CentralBrowserStore(folder, persist: true); return () => s.RecordVisit("https://exemplo.com/" + Any, "Novo"); }),
        new("Ajustes da Central", "central.json", folder =>
        {
            CentralSettings.FolderForTests = folder;
            CentralSettings s;
            try { s = CentralSettings.Load(); } finally { CentralSettings.FolderForTests = null; }
            return () => { CentralSettings.FolderForTests = folder; s.LastTab = Any; try { if (!s.Save()) throw new IOException("não gravou"); } finally { CentralSettings.FolderForTests = null; } };
        }),
        new("Nomes das conversas", "central-conversas.json", folder =>
        {
            var before = CentralLibrary.Folder;
            CentralLibrary.Folder = folder; CentralLibrary.Reset();
            _ = CentralLibrary.Apply("claude", [], archived: false);
            CentralLibrary.Folder = before;
            return () => { CentralLibrary.Folder = folder; try { CentralLibrary.Rename("claude", "x", "Nome " + Any); } finally { CentralLibrary.Folder = before; CentralLibrary.Reset(); } };
        }),
#endif
    ];

    internal static void Run(string folder, Action<string, bool, string> check)
    {
        var root = Path.Combine(folder, "arquivo-com-defeito-" + Any);
        foreach (var store in Stores)
        {
            var n = 0;
            string New() => Directory.CreateDirectory(Path.Combine(root, store.File + "-" + ++n)).FullName;
            void Check(string name, bool ok, string detail = "") => check($"defeito · {store.Name}: {name}", ok, detail);
            static void Try(Action action) { try { action(); } catch (IOException) { } }
            string[] Copies(string where) => [.. Directory.GetFiles(where).Where(f => Path.GetFileName(f).Contains("ilegivel-") || Path.GetFileName(f).Contains("quebrado-")).Select(File.ReadAllText).Order(StringComparer.Ordinal)];
            const string one = "[{\"meu\":\"primeiro", two = "[{\"meu\":\"segundo";

            var place = New();
            var file = Path.Combine(place, store.File);
            File.WriteAllText(file, one);
            Try(() => store.Open(place)());
            Check("o arquivo com defeito fica guardado antes de gravar", Copies(place) is [one], string.Join(" | ", Copies(place)));
            File.WriteAllText(file, two);
            Try(() => store.Open(place)());
            Check("outro defeito no mesmo segundo ganha a sua cópia", Copies(place) is [one, two], string.Join(" | ", Copies(place)));
            File.WriteAllText(file, one);
            Try(() => store.Open(place)());
            Try(() => store.Open(place)());
            Check("o mesmo defeito de novo não vira mais uma cópia", Copies(place) is [one, two], string.Join(" | ", Copies(place)));
            Check("nenhuma cópia lateral sobra", Directory.GetFiles(place, "*.tmp").Length == 0);

            place = New();
            file = Path.Combine(place, store.File);
            File.WriteAllText(file, one);
            BrokenFile.FailForTests = true;
            try { Try(() => { var save = store.Open(place); Try(save); Try(save); }); } finally { BrokenFile.FailForTests = false; }
            Check("sem a cópia, nada é gravado por cima", File.ReadAllText(file) == one && Copies(place).Length == 0, File.ReadAllText(file));

            // Held by another program for an instant: it is read when freed, and it is not a broken file. The good file is one the app itself wrote.
            place = New();
            file = Path.Combine(place, store.File);
            Try(() => store.Open(place)());
            var good = File.ReadAllText(file);
            Check("gravação comum: sem cópia nenhuma", good.Length > 2 && Copies(place).Length == 0, good);
            var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            if (store.Name is "Rotina") hold.Dispose();   // it reads at the moment of saving, with a wait of its own (see "Turns")
            BrokenFile.WaitForTests = hold.Dispose;
            try { Try(() => store.Open(place)()); } finally { BrokenFile.WaitForTests = null; hold.Dispose(); }
            Check("arquivo bom, preso por um instante: lido e gravado, sem virar defeito", Copies(place).Length == 0 && File.ReadAllText(file) != good, string.Join(" | ", Copies(place)) + " / " + File.ReadAllText(file));

            // Held during the whole reading and free when saving: what was there may be good, so it is kept (or the save is refused).
            place = New();
            file = Path.Combine(place, store.File);
            File.WriteAllText(file, good);
            Action? later = null;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Try(() => later = store.Open(place));
            if (later is not null) Try(later);
            Check("arquivo bom, preso durante a leitura: o que estava nele não se perde", store.Name is "Rotina" || File.ReadAllText(file) == good || Copies(place).Contains(good), string.Join(" | ", Copies(place)));
        }

        // What the person reads when settings come back other than they were left.
        var other = Directory.CreateDirectory(Path.Combine(root, "aviso")).FullName;
        var settings = Path.Combine(other, "settings.json");
        check("defeito · aviso: ajustes bons não avisam nada", AppSettings.Load(settings).LoadProblem is null && AppSettings.Load(settings) is { IsNew: true } fresh && fresh.Save() && AppSettings.Load(settings).LoadProblem is null, "");
        File.WriteAllText(settings, "{quebrado");
        var said = AppSettings.Load(settings).LoadProblem ?? "";
        check("defeito · aviso: sem cópia boa, diz que vieram os de fábrica e onde ficou o arquivo", said.Contains("de fábrica") && said.Contains("ilegivel"), said);
        File.WriteAllText(settings + ".bak", """{"PhonePort":8791}""");
        var back = AppSettings.Load(settings);
        check("defeito · aviso: com cópia boa, voltam os da gravação anterior", back.PhonePort == 8791 && back.LoadProblem?.Contains("gravação anterior") == true, back.LoadProblem ?? "");
        // Good, but held while it was read: the notice says it is untouched, and it is; free again, it comes back whole.
        File.WriteAllText(settings, """{"PhonePort":8792}""");
        AppSettings during;
        using (new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.None)) during = AppSettings.Load(settings);
        during.PhonePort = 8793;
        check("defeito · aviso: ajustes bons, presos na leitura, não são trocados pelos antigos", during.LoadProblem?.Contains("não foi mexido") == true && !during.Save() && AppSettings.Load(settings) is { PhonePort: 8792, LoadProblem: null }, File.ReadAllText(settings));
#if WITH_CENTRAL
        CentralSettings.FolderForTests = other;
        try
        {
            File.WriteAllText(Path.Combine(other, "central.json"), "{quebrado");
            var central = CentralSettings.Load();
            check("defeito · aviso: a Central diz que abriu com os de fábrica", central.LoadProblem?.Contains("Central") == true, "");
            central.LastTab = "teste-depois";
            check("defeito · aviso: com a cópia guardada, a Central volta a gravar", central.Save() && CentralSettings.Load() is { LoadProblem: null, LastTab: "teste-depois" }, "");
        }
        finally { CentralSettings.FolderForTests = null; }
#endif
    }
}
