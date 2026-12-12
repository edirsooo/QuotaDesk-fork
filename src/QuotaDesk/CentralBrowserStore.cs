using System.Text;
using System.Text.Json;

namespace AIUsageMonitor;

internal sealed record BrowserBookmark(string Url, string Title, string Folder, DateTimeOffset AddedAt);

internal sealed record BrowserHistoryEntry(string Url, string Title, DateTimeOffset VisitedAt, int VisitCount);

/// <summary>
/// Local bookmarks and browsing history for the Central's regular browser tabs.
/// Stored separately from AI-isolated browsing, strips sensitive query parameters/fragments from history,
/// and writes atomically without using any delete command.
/// </summary>
internal sealed class CentralBrowserStore
{
    public const int MaxBookmarks = 500;
    public const int MaxHistory = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> SensitiveParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "code", "secret", "key", "apikey", "api_key", "password", "passwd",
        "auth", "session", "sig", "signature", "access_token", "refresh_token", "id_token"
    };

    private static readonly string[] SensitiveFragmentTokens =
        ["token=", "code=", "secret=", "password=", "access_token=", "id_token=", "refresh_token="];

    private readonly string? _bookmarksPath;
    private readonly string? _historyPath;
    private readonly bool _persist;
    private readonly List<BrowserBookmark> _bookmarks = [];
    private readonly List<BrowserHistoryEntry> _history = [];

    internal event Action? Changed;

    internal CentralBrowserStore(string? directory, bool persist)
    {
        _persist = persist && directory is { Length: > 0 };
        if (_persist)
        {
            _bookmarksPath = Path.Combine(directory!, "central-favoritos.json");
            _historyPath = Path.Combine(directory!, "central-historico.json");
            _bookmarksWritable = LoadList(_bookmarksPath, _bookmarks, b => b is { Url: { Length: > 0 } } && NormalizeUrl(b.Url) is not null, out var bookmarksNote);
            _historyWritable = LoadList(_historyPath, _history, h => h is { Url: { Length: > 0 } } && SanitizeForHistory(h.Url) is not null, out var historyNote);
            LoadProblem = bookmarksNote is null && historyNote is null ? null
                : string.Join(" ", new[] { bookmarksNote is null ? null : "Favoritos: " + bookmarksNote, historyNote is null ? null : "Histórico: " + historyNote }.Where(n => n is not null));
        }
    }

    // a list that could not be read is never saved over (a locked or broken file used to be replaced by an
    // empty list on the next visit). A broken file is first copied aside as "<nome>.quebrado-AAAAMMDD-HHmmss.json".
    private readonly bool _bookmarksWritable = true;
    private readonly bool _historyWritable = true;

    /// <summary>Short note for the Favoritos e histórico window when a list could not be read; null when all is fine.</summary>
    internal string? LoadProblem { get; }

    internal IReadOnlyList<BrowserBookmark> Bookmarks => _bookmarks;
    internal IReadOnlyList<BrowserHistoryEntry> History => _history;

    internal static string? NormalizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (!CentralForm.AllowedUrl(trimmed) || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;
        return uri.AbsoluteUri;
    }

    internal static string CanonicalKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url.Trim();
        return uri.AbsoluteUri;
    }

    /// <summary>Strips credentials/tokens from URLs before recording browsing history.</summary>
    internal static string? SanitizeForHistory(string? raw)
    {
        var normalized = NormalizeUrl(raw);
        if (normalized is null || !Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) return null;
        if (uri.Host.Equals("central.quotadesk", StringComparison.OrdinalIgnoreCase)) return null;

        var builder = new UriBuilder(uri) { UserName = "", Password = "" };
        if (builder.Query.Length > 1)
        {
            var rawQuery = builder.Query.TrimStart('?');
            var kept = new List<string>();
            foreach (var part in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var rawName = eq >= 0 ? part[..eq] : part;
                string decodedName;
                try { decodedName = Uri.UnescapeDataString(rawName); }
                catch (UriFormatException) { decodedName = rawName; }
                if (!SensitiveParams.Contains(decodedName)) kept.Add(part);
            }
            builder.Query = string.Join("&", kept);
        }
        if (builder.Fragment.Length > 0 && SensitiveFragmentTokens.Any(tok => builder.Fragment.Contains(tok, StringComparison.OrdinalIgnoreCase)))
            builder.Fragment = "";
        return builder.Uri.AbsoluteUri;
    }

    internal bool IsBookmarked(string? url)
    {
        if (NormalizeUrl(url) is not { } normalized) return false;
        var key = CanonicalKey(normalized);
        return _bookmarks.Any(b => string.Equals(CanonicalKey(b.Url), key, StringComparison.OrdinalIgnoreCase));
    }

    internal BrowserBookmark? FindBookmark(string? url)
    {
        if (NormalizeUrl(url) is not { } normalized) return null;
        var key = CanonicalKey(normalized);
        return _bookmarks.FirstOrDefault(b => string.Equals(CanonicalKey(b.Url), key, StringComparison.OrdinalIgnoreCase));
    }

    internal bool AddOrUpdateBookmark(string? url, string? title, string folder = "Barra")
    {
        var normalized = NormalizeUrl(url);
        if (normalized is null) return false;
        var cleanFolder = string.IsNullOrWhiteSpace(folder) ? "Barra" : folder.Trim();
        var cleanTitle = CleanTitle(title, normalized);
        var key = CanonicalKey(normalized);
        var idx = _bookmarks.FindIndex(b => string.Equals(CanonicalKey(b.Url), key, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            var existing = _bookmarks[idx];
            _bookmarks[idx] = existing with { Url = normalized, Title = cleanTitle, Folder = cleanFolder };
        }
        else
        {
            _bookmarks.Insert(0, new BrowserBookmark(normalized, cleanTitle, cleanFolder, DateTimeOffset.UtcNow));
            if (_bookmarks.Count > MaxBookmarks) _bookmarks.RemoveRange(MaxBookmarks, _bookmarks.Count - MaxBookmarks);
        }
        SaveBookmarks();
        Changed?.Invoke();
        return true;
    }

    internal bool RemoveBookmark(string? url)
    {
        var normalized = NormalizeUrl(url);
        if (normalized is null) return false;
        var key = CanonicalKey(normalized);
        var removed = _bookmarks.RemoveAll(b => string.Equals(CanonicalKey(b.Url), key, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
        {
            SaveBookmarks();
            Changed?.Invoke();
        }
        return removed;
    }

    internal bool ToggleBookmark(string? url, string? title, string folder = "Barra")
    {
        if (IsBookmarked(url))
        {
            RemoveBookmark(url);
            return false;
        }
        return AddOrUpdateBookmark(url, title, folder);
    }

    internal bool UpdateBookmark(string oldUrl, string newUrl, string title, string folder)
    {
        var normalizedOld = NormalizeUrl(oldUrl);
        var normalizedNew = NormalizeUrl(newUrl);
        if (normalizedOld is null || normalizedNew is null) return false;
        var oldKey = CanonicalKey(normalizedOld);
        var newKey = CanonicalKey(normalizedNew);
        var idx = _bookmarks.FindIndex(b => string.Equals(CanonicalKey(b.Url), oldKey, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return AddOrUpdateBookmark(normalizedNew, title, folder);
        var cleanFolder = string.IsNullOrWhiteSpace(folder) ? "Barra" : folder.Trim();
        var cleanTitle = CleanTitle(title, normalizedNew);
        var updated = _bookmarks[idx] with { Url = normalizedNew, Title = cleanTitle, Folder = cleanFolder };
        if (!string.Equals(oldKey, newKey, StringComparison.OrdinalIgnoreCase))
            _bookmarks.RemoveAll(b => string.Equals(CanonicalKey(b.Url), newKey, StringComparison.OrdinalIgnoreCase));
        idx = _bookmarks.FindIndex(b => string.Equals(CanonicalKey(b.Url), oldKey, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) _bookmarks[idx] = updated;
        else _bookmarks.Insert(0, updated);
        SaveBookmarks();
        Changed?.Invoke();
        return true;
    }

    internal void RecordVisit(string? url, string? title)
    {
        var sanitized = SanitizeForHistory(url);
        if (sanitized is null) return;
        var key = CanonicalKey(sanitized);
        var idx = _history.FindIndex(h => string.Equals(CanonicalKey(h.Url), key, StringComparison.OrdinalIgnoreCase));
        var count = idx >= 0 ? _history[idx].VisitCount + 1 : 1;
        var incoming = CleanTitle(title, sanitized);
        if (idx >= 0 && IsUrlLikeTitle(incoming, sanitized) && !IsUrlLikeTitle(_history[idx].Title, sanitized))
            incoming = _history[idx].Title;
        if (idx >= 0) _history.RemoveAt(idx);
        _history.Insert(0, new BrowserHistoryEntry(sanitized, incoming, DateTimeOffset.UtcNow, count));
        if (_history.Count > MaxHistory) _history.RemoveRange(MaxHistory, _history.Count - MaxHistory);
        SaveHistory();
        Changed?.Invoke();
    }

    internal void UpdateHistoryTitle(string? url, string? title)
    {
        var sanitized = SanitizeForHistory(url);
        if (sanitized is null || string.IsNullOrWhiteSpace(title)) return;
        var clean = CleanTitle(title, sanitized);
        if (IsUrlLikeTitle(clean, sanitized)) return;
        var key = CanonicalKey(sanitized);
        var idx = _history.FindIndex(h => string.Equals(CanonicalKey(h.Url), key, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _history[idx].Title == clean) return;
        _history[idx] = _history[idx] with { Title = clean };
        SaveHistory();
        Changed?.Invoke();
    }

    internal bool RemoveHistoryEntry(string? url)
    {
        var sanitized = SanitizeForHistory(url) ?? NormalizeUrl(url);
        if (sanitized is null) return false;
        var key = CanonicalKey(sanitized);
        var removed = _history.RemoveAll(h => string.Equals(CanonicalKey(h.Url), key, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
        {
            SaveHistory();
            Changed?.Invoke();
        }
        return removed;
    }

    internal void ClearHistory()
    {
        if (_history.Count == 0) return;
        _history.Clear();
        SaveHistory();
        Changed?.Invoke();
    }

    internal IReadOnlyList<BrowserBookmark> SearchBookmarks(string? query, string? folder = null)
    {
        var q = query?.Trim() ?? "";
        return _bookmarks.Where(b =>
            (string.IsNullOrWhiteSpace(folder) || folder == "Todas" || string.Equals(b.Folder, folder, StringComparison.OrdinalIgnoreCase)) &&
            (q.Length == 0 || b.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || b.Url.Contains(q, StringComparison.OrdinalIgnoreCase) || b.Folder.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    internal IReadOnlyList<BrowserHistoryEntry> SearchHistory(string? query)
    {
        var q = query?.Trim() ?? "";
        return _history.Where(h =>
            q.Length == 0 || h.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || h.Url.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    internal IReadOnlyList<string> BookmarkFolders() =>
        _bookmarks.Select(b => b.Folder).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

    private static string CleanTitle(string? title, string fallbackUrl)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            var single = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (single.Length > 0 && !single.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                return single.Length <= 140 ? single : single[..139] + "…";
        }
        return Uri.TryCreate(fallbackUrl, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : fallbackUrl;
    }

    private static bool IsUrlLikeTitle(string title, string url)
    {
        if (string.Equals(title, url, StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && string.Equals(title, u.Host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the file may be saved over: it was read, it does not exist, or it was broken and a copy was kept aside.
    /// A file that could not be opened (locked by a backup or antivirus) stays untouched for the whole session.
    /// </summary>
    private static bool LoadList<T>(string path, List<T> target, Func<T, bool> valid, out string? note)
    {
        note = null;
        try
        {
            if (!File.Exists(path)) return true;
            var items = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path));
            if (items is null) return true;
            foreach (var item in items) if (valid(item)) target.Add(item);
            return true;
        }
        catch (JsonException)
        {
            var aside = Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + ".quebrado-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json");
            try
            {
                File.Copy(path, aside, overwrite: false);
                // Revisão the broken file becomes an empty list right away, or every start of the Central
                // (with no new bookmark saved in between) kept one more ".quebrado" copy of the same file.
                try { File.WriteAllText(path, "[]"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                note ="o arquivo estava danificado; uma cópia ficou em " + Path.GetFileName(aside) + ".";
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                note = "o arquivo está danificado e não deu para guardar uma cópia; nada será gravado por cima.";
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            note = "o arquivo está em uso por outro programa; nada será gravado por cima até reabrir a Central.";
            return false;
        }
    }

    private void SaveBookmarks() { if (_bookmarksWritable) WriteAtomic(_bookmarksPath, _bookmarks); }
    private void SaveHistory() { if (_historyWritable) WriteAtomic(_historyPath, _history); }

    /// <summary>--selftest-navegador: a broken or locked list is never replaced by an empty one.</summary>
    internal static IEnumerable<(string Name, bool Ok)> SelfTestBrokenFiles(string folder)
    {
        var broken = Directory.CreateDirectory(Path.Combine(folder, "lista-quebrada")).FullName;
        var bookmarks = Path.Combine(broken, "central-favoritos.json");
        const string bad = "[{\"Url\":\"https://exemplo.com/\",\"Title\":\"Ex";
        File.WriteAllText(bookmarks, bad);
        var store = new CentralBrowserStore(broken, persist: true);
        store.AddOrUpdateBookmark("https://example.org/", "Novo");
        yield return ("favoritos danificados: cópia .quebrado guardada", Directory.GetFiles(broken, "central-favoritos.quebrado-*.json").Any(f => File.ReadAllText(f) == bad));
        yield return ("favoritos danificados: aviso curto", store.LoadProblem?.StartsWith("Favoritos:", StringComparison.Ordinal) == true);
        var idle = Directory.CreateDirectory(Path.Combine(folder, "lista-quebrada-sem-uso-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        File.WriteAllText(Path.Combine(idle, "central-favoritos.json"), bad);
        _ = new CentralBrowserStore(idle, persist: true);   // opened and closed without saving anything
        var again = new CentralBrowserStore(idle, persist: true);
        yield return ("favoritos danificados: reabrir sem salvar não cria outra cópia", again.LoadProblem is null && Directory.GetFiles(idle, "central-favoritos.quebrado-*.json").Length == 1);

        var locked = Directory.CreateDirectory(Path.Combine(folder, "lista-travada")).FullName;
        var history = Path.Combine(locked, "central-historico.json");
        const string good = "[{\"Url\":\"https://exemplo.com/\",\"Title\":\"Exemplo\",\"VisitedAt\":\"2026-12-01T10:00:00+00:00\",\"VisitCount\":3}]";
        File.WriteAllText(history, good);
        CentralBrowserStore lockedStore;
        using (new FileStream(history, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            lockedStore = new CentralBrowserStore(locked, persist: true);
        lockedStore.RecordVisit("https://example.org/pagina", "Página");
        yield return ("histórico travado: arquivo original intacto depois de navegar", File.ReadAllText(history) == good);
        yield return ("histórico travado: aviso curto", lockedStore.LoadProblem?.StartsWith("Histórico:", StringComparison.Ordinal) == true);
        yield return ("histórico destravado volta a ser lido", new CentralBrowserStore(locked, persist: true).History.Count == 1);
    }

    private void WriteAtomic<T>(string? path, T payload)
    {
        if (!_persist || path is null) return;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir is { Length: > 0 }) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..6];
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Bookmarks and History library window for the Central browser, styled in QuotaDesk's dark theme.
/// </summary>
internal sealed class BrowserLibraryForm : DarkForm
{
    private readonly CentralBrowserStore _store;
    private readonly Action<string, bool> _openUrl;
    private readonly DarkButton _bookmarksTab = new() { Text = "Favoritos" };
    private readonly DarkButton _historyTab = new() { Text = "Histórico" };
    private readonly TextBox _search = new();
    private readonly ListView _list = new();
    private readonly DarkButton _openBtn = new() { Text = "Abrir em nova aba" };
    private readonly DarkButton _editBtn = new() { Text = "Editar…" };
    private readonly DarkButton _removeBtn = new() { Text = "Remover" };
    private readonly DarkButton _clearBtn = new() { Text = "Limpar histórico" };
    private readonly Label _empty = new();
    private readonly Panel _bottomBar = new() { Dock = DockStyle.Bottom };
    private readonly float _scale;
    private bool _historyMode;

    internal BrowserLibraryForm(CentralBrowserStore store, Action<string, bool> openUrl, bool initialHistory = false)
        : base("Favoritos e histórico")
    {
        _store = store;
        _openUrl = openUrl;
        _historyMode = initialHistory;
        AllowMinimize();
        KeyPreview = true;
        StartPosition = FormStartPosition.CenterParent;

        var s = _scale = DeviceDpi / 96f;
        // the window grows with the screen scale like its columns, fonts and buttons (it stayed 860x560 at 150%).
        Size = new Size((int)(860 * s), (int)(560 * s));
        MinimumSize = new Size((int)(640 * s), (int)(420 * s));
        var root = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding((int)(14 * s)) };
        Controls.Add(root);
        root.BringToFront();

        var topBar = new Panel { Dock = DockStyle.Top, Height = (int)(44 * s), BackColor = Surface };
        _bookmarksTab.SetBounds(0, (int)(6 * s), (int)(120 * s), (int)(32 * s));
        _historyTab.SetBounds((int)(128 * s), (int)(6 * s), (int)(120 * s), (int)(32 * s));
        _search.BorderStyle = BorderStyle.FixedSingle;
        _search.BackColor = Theme.Skin(Color.FromArgb(18, 22, 36));
        _search.ForeColor = Theme.Text;
        _search.Font = Theme.Font("mono", 12f * s);
        _search.PlaceholderText = "Buscar por título, endereço ou pasta…";
        topBar.Controls.AddRange([_bookmarksTab, _historyTab, _search]);
        topBar.Resize += (_, _) =>
        {
            var sx = (int)(264 * s);
            _search.SetBounds(sx, (int)(8 * s), Math.Max(140, topBar.Width - sx), (int)(28 * s));
        };

        _bottomBar.Height = (int)(46 * s);
        _bottomBar.BackColor = Surface;
        _openBtn.Size = new Size((int)(156 * s), (int)(32 * s));
        _editBtn.Size = new Size((int)(96 * s), (int)(32 * s));
        _removeBtn.Size = new Size((int)(104 * s), (int)(32 * s));
        _clearBtn.Size = new Size((int)(142 * s), (int)(32 * s));
        _bottomBar.Controls.AddRange([_openBtn, _editBtn, _removeBtn, _clearBtn]);
        _bottomBar.Resize += (_, _) => LayoutBottomBar();

        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Skin(Color.FromArgb(14, 18, 30)), Padding = new Padding(1) };
        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _list.BorderStyle = BorderStyle.None;
        _list.BackColor = Theme.Skin(Color.FromArgb(15, 19, 32));
        _list.ForeColor = Theme.Text;
        _list.Font = Theme.Font("mono", 12f * s);
        _list.OwnerDraw = true;
        _list.DrawColumnHeader += (_, e) =>
        {
            using var back = new SolidBrush(Theme.Skin(Color.FromArgb(24, 30, 48)));
            e.Graphics.FillRectangle(back, e.Bounds);
            using var edge = new Pen(Theme.Skin(Color.FromArgb(40, 48, 72)));
            e.Graphics.DrawLine(edge, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            e.Graphics.DrawLine(edge, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 4);
            var textRect = Rectangle.Inflate(e.Bounds, -(int)(8 * s), 0);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", _list.Font, textRect, Theme.TextDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };
        _list.DrawItem += (_, e) =>
        {
            var backColor = e.Item.Selected ? Theme.Modern ? Theme.ModernSelected : Theme.Skin(Color.FromArgb(34, 52, 78)) : _list.BackColor;
            using var fill = new SolidBrush(backColor);
            e.Graphics.FillRectangle(fill, e.Bounds);
        };
        _list.DrawSubItem += (_, e) =>
        {
            if (e.Item is null || e.SubItem is null) return;
            var backColor = e.Item.Selected ? Theme.Modern ? Theme.ModernSelected : Theme.Skin(Color.FromArgb(34, 52, 78)) : _list.BackColor;
            using var fill = new SolidBrush(backColor);
            e.Graphics.FillRectangle(fill, e.Bounds);
            var foreColor = e.ColumnIndex == 0 ? Theme.Text : Theme.TextDim;
            var textRect = Rectangle.Inflate(e.Bounds, -(int)(8 * s), 0);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, _list.Font, textRect, foreColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };
        _list.Columns.Add("Título", (int)(260 * s));
        _list.Columns.Add("Endereço", (int)(370 * s));
        _list.Columns.Add("Pasta / Data", (int)(170 * s));

        _empty.Dock = DockStyle.Fill;
        _empty.TextAlign = ContentAlignment.MiddleCenter;
        _empty.ForeColor = Theme.TextDim;
        _empty.Font = Theme.Font("mono", 12.5f * s);
        _empty.Visible = false;

        listHost.Controls.Add(_list);
        listHost.Controls.Add(_empty);
        _empty.BringToFront();

        root.Controls.Add(listHost);
        if (_store.LoadProblem is { } problem)
            root.Controls.Add(new Label
            {
                Dock = DockStyle.Top, AutoSize = false, Height = (int)(30 * s), Text = problem, ForeColor = Theme.Amber,
                BackColor = Surface, Font = Theme.Font("mono", 11f * s), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
            });
        root.Controls.Add(topBar);
        root.Controls.Add(_bottomBar);
        listHost.BringToFront();
        Bar.SendToBack();

        _bookmarksTab.Click += (_, _) => SwitchMode(false);
        _historyTab.Click += (_, _) => SwitchMode(true);
        _search.TextChanged += (_, _) => RefreshItems();
        _list.SelectedIndexChanged += (_, _) => UpdateActionStates();
        _list.DoubleClick += (_, _) => OpenSelected(newTab: false);
        _openBtn.Click += (_, _) => OpenSelected(newTab: true);
        _editBtn.Click += (_, _) => EditSelectedBookmark();
        _removeBtn.Click += (_, _) => RemoveSelected();
        _clearBtn.Click += (_, _) =>
        {
            if (_store.History.Count == 0) return;
            if (MessageBox.Show(this, "Limpar todo o histórico de navegação da Central?", "QuotaDesk · Histórico",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                _store.ClearHistory();
        };

        _store.Changed += OnStoreChanged;
        FormClosed += (_, _) => _store.Changed -= OnStoreChanged;
        SwitchMode(_historyMode);
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string SearchTextForTests
    {
        get => _search.Text;
        set => _search.Text = value;
    }

    internal int VisibleCountForTests => _list.Items.Count;

    internal void SwitchModeForTests(bool history) => SwitchMode(history);

    internal string? OpenSelectedForTests(bool newTab = true)
    {
        if (_list.Items.Count == 0) return null;
        if (_list.SelectedItems.Count == 0) _list.Items[0].Selected = true;
        var url = _list.SelectedItems[0].Tag as string;
        if (url is not null) _openUrl(url, newTab);
        return url;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { Close(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        else if (e.KeyCode == Keys.Enter && !_search.Focused) { OpenSelected(newTab: false); e.Handled = true; }
        else if (e.KeyCode == Keys.Delete && !_search.Focused) { RemoveSelected(); e.Handled = true; }
    }

    private void OnStoreChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(RefreshItems);
    }

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        _bottomBar.BackColor = Surface;
        if (_bottomBar.Parent is { } root)
        {
            root.BackColor = Surface;
            foreach (Control c in root.Controls) c.BackColor = Surface;
        }
        if (_list.Parent is { } host) host.BackColor = Theme.Skin(Color.FromArgb(14, 18, 30));
        _search.BackColor = Theme.Skin(Color.FromArgb(18, 22, 36));
        _list.BackColor = Theme.Skin(Color.FromArgb(15, 19, 32));
        _list.ForeColor = _search.ForeColor = Theme.Text;
        _list.Font = _search.Font = Theme.Font("mono", 12f * _scale);
        _empty.Font = Theme.Font("mono", 12.5f * _scale);
        _empty.ForeColor = Theme.TextDim;
        _bookmarksTab.BackColor = Theme.Skin(_historyMode ? Color.FromArgb(22, 25, 40) : Color.FromArgb(30, 56, 76));
        _historyTab.BackColor = Theme.Skin(!_historyMode ? Color.FromArgb(22, 25, 40) : Color.FromArgb(30, 56, 76));
    }

    internal void SwitchMode(bool history)
    {
        _historyMode = history;
        Text = history ? "QuotaDesk · Histórico" : "QuotaDesk · Favoritos";
        _bookmarksTab.Highlighted = !history;
        _historyTab.Highlighted = history;
        _bookmarksTab.BackColor = !history ? Theme.Skin(Color.FromArgb(30, 56, 76)) : Theme.Skin(Color.FromArgb(22, 25, 40));
        _historyTab.BackColor = history ? Theme.Skin(Color.FromArgb(30, 56, 76)) : Theme.Skin(Color.FromArgb(22, 25, 40));
        _editBtn.Visible = !history;
        _clearBtn.Visible = history;
        _list.Columns[2].Text = history ? "Última visita" : "Pasta";
        LayoutBottomBar();
        RefreshItems();
        UpdateActionStates();
    }

    private void LayoutBottomBar()
    {
        var y = (_bottomBar.Height - _openBtn.Height) / 2;
        var x = 0;
        Control[] leftBtns = _historyMode ? [_openBtn, _removeBtn] : [_openBtn, _editBtn, _removeBtn];
        foreach (var b in leftBtns)
        {
            b.Location = new Point(x, y);
            x += b.Width + (int)(8 * _scale);
        }
        _clearBtn.Location = new Point(Math.Max(x + (int)(8 * _scale), _bottomBar.Width - _clearBtn.Width), y);
    }

    private void RefreshItems()
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            if (_historyMode)
            {
                foreach (var entry in _store.SearchHistory(_search.Text))
                {
                    var li = new ListViewItem(entry.Title) { Tag = entry.Url };
                    li.SubItems.Add(entry.Url);
                    var when = entry.VisitedAt.ToLocalTime().ToString("dd/MM HH:mm");
                    li.SubItems.Add(entry.VisitCount > 1 ? $"{when} ({entry.VisitCount}x)" : when);
                    _list.Items.Add(li);
                }
                _empty.Text = string.IsNullOrWhiteSpace(_search.Text) ? "Nenhuma página no histórico ainda." : "Nenhuma página encontrada no histórico.";
            }
            else
            {
                foreach (var bm in _store.SearchBookmarks(_search.Text))
                {
                    var li = new ListViewItem(bm.Title) { Tag = bm.Url };
                    li.SubItems.Add(bm.Url);
                    li.SubItems.Add(bm.Folder);
                    _list.Items.Add(li);
                }
                _empty.Text = string.IsNullOrWhiteSpace(_search.Text) ? "Nenhum favorito salvo ainda. Use a ☆ na barra ou Ctrl+D." : "Nenhum favorito encontrado.";
            }
            _empty.Visible = _list.Items.Count == 0;
        }
        finally { _list.EndUpdate(); }
        UpdateActionStates();
    }

    private void UpdateActionStates()
    {
        var hasSel = _list.SelectedItems.Count > 0;
        _openBtn.Enabled = hasSel;
        _editBtn.Enabled = !_historyMode && hasSel;
        _removeBtn.Enabled = hasSel;
        _clearBtn.Enabled = _historyMode && _store.History.Count > 0;
    }

    private void OpenSelected(bool newTab)
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not string url) return;
        _openUrl(url, newTab);
        if (!newTab) Close();
    }

    private void RemoveSelected()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not string url) return;
        if (_historyMode) _store.RemoveHistoryEntry(url);
        else _store.RemoveBookmark(url);
    }

    private void EditSelectedBookmark()
    {
        if (_historyMode || _list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not string url) return;
        if (_store.FindBookmark(url) is not { } current) return;
        using var dlg = new EditBookmarkDialog(current);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (!_store.UpdateBookmark(current.Url, dlg.BookmarkUrl, dlg.BookmarkTitle, dlg.BookmarkFolder))
            MessageBox.Show(this, "Informe um endereço http:// ou https:// válido.", "QuotaDesk · Favoritos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}

internal sealed class EditBookmarkDialog : DarkForm
{
    private readonly TextBox _titleBox = new();
    private readonly TextBox _urlBox = new();
    private readonly TextBox _folderBox = new();

    internal EditBookmarkDialog(BrowserBookmark bookmark) : base("Editar favorito")
    {
        var s = DeviceDpi / 96f;
        Size = new Size((int)(460 * s), (int)(260 * s));
        StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true;

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding((int)(16 * s)) };
        Controls.Add(body);
        body.BringToFront();
        Bar.SendToBack();

        void AddField(string labelText, TextBox box, string value, int y)
        {
            var lbl = new Label { Text = labelText, ForeColor = Theme.TextDim, Font = Theme.Font("mono", 11.5f * s), Left = (int)(16 * s), Top = y, Width = (int)(420 * s), Height = (int)(20 * s) };
            box.Text = value;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.BackColor = Theme.Skin(Color.FromArgb(18, 22, 36));
            box.ForeColor = Theme.Text;
            box.Font = Theme.Font("mono", 12f * s);
            box.SetBounds((int)(16 * s), y + (int)(22 * s), (int)(420 * s), (int)(26 * s));
            body.Controls.Add(lbl);
            body.Controls.Add(box);
        }

        AddField("Nome", _titleBox, bookmark.Title, (int)(10 * s));
        AddField("Endereço", _urlBox, bookmark.Url, (int)(66 * s));
        AddField("Pasta", _folderBox, bookmark.Folder, (int)(122 * s));

        var ok = new DarkButton { Text = "Salvar", DialogResult = DialogResult.OK };
        var cancel = new DarkButton { Text = "Cancelar", DialogResult = DialogResult.Cancel };
        ok.SetBounds((int)(230 * s), (int)(182 * s), (int)(100 * s), (int)(30 * s));
        cancel.SetBounds((int)(336 * s), (int)(182 * s), (int)(100 * s), (int)(30 * s));
        body.Controls.Add(ok);
        body.Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    internal string BookmarkTitle => _titleBox.Text;
    internal string BookmarkUrl => _urlBox.Text;
    internal string BookmarkFolder => _folderBox.Text;
}
