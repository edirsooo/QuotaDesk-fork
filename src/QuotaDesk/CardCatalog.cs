namespace AIUsageMonitor;

/// <summary>
/// The six cards of the panel and of the Central, and the user's choice about them: their order (dragged on
/// screen or moved in Settings) and which ones stay off screen. Hiding a card only hides the drawing: the routine and the
/// computer are still switched on and off by their own settings, and while off their cards do not exist.
/// </summary>
internal static class CardCatalog
{
    private static readonly IReadOnlyList<string> Six = ["codex", "claude", "antigravity", "creative", "todo", "pc"];
    private static readonly IReadOnlyList<string> Seven = [.. Six, "mac"];
    /// <summary>Every card, in the default order. the Mac's only where there is one (MacConfig.Present).</summary>
    public static IReadOnlyList<string> All => MacOn ? Seven : Six;
    /// <summary>This computer reaches a Mac: its card exists (set before <see cref="Load"/>).</summary>
    public static bool MacOn { get; private set; }

    public static void SetMac(bool on)
    {
        if (MacOn == on) return;
        MacOn = on;
        Version++;
        Changed?.Invoke();
    }

    public const string LastOneHint = "Deixe pelo menos um cartão visível";
    public const string DragHint = "Marque para mostrar, desmarque para ocultar. Arraste no painel para mudar a ordem.";
    public const string SaveFailedText = "Não foi possível salvar a configuração dos cartões. Nada mudou.";
    public const string PositionSaveFailedText = "Não foi possível salvar a posição dos cartões. Nada mudou.";
    public const string SizeSaveFailedText = "Não foi possível salvar o tamanho dos cartões. Nada mudou.";

    // Display aliases are local. Billing, data providers and shortcuts still use stable ids.
    private static Dictionary<string, string> _titles = [];
    public static Dictionary<string, string>? TitleSetting => _titles.Count == 0 ? null : new(_titles);
    public static string Title(string id, string fallback) => _titles.GetValueOrDefault(id, fallback);
    public static string Name(string id, string? pcName = null) => Title(id, DefaultName(id, pcName));
    public static string DefaultName(string id, string? pcName = null) => id switch
    {
        "codex" => "Codex e Work",
        "claude" => "Claude Code",
        "antigravity" => "Antigravity",
        "creative" => "Criativos",
        "todo" => "Rotina",
        "pc" => pcName is { Length: > 0 } name && name != "PC" ? name : "Computador",
        "mac" => "Mac",
        _ => id
    };

    /// <summary>The saved order cleaned up: known cards once each, in that order, then the missing ones.</summary>
    public static List<string> Normalize(IEnumerable<string>? order) => Normalize(order, All);

    private static List<string> Normalize(IEnumerable<string>? order, IReadOnlyList<string> catalog)
    {
        var result = (order ?? []).Where(catalog.Contains).Distinct().ToList();
        result.AddRange(catalog.Where(id => !result.Contains(id)));
        return result;
    }

    private static List<string>? _order;
    private static HashSet<string> _hidden = [];

    /// <summary>Counts the changes: a layout computed before one is stale.</summary>
    public static int Version { get; private set; }
    public static event Action? Changed;
    /// <summary>Saves the choice (wired to settings.json by the app; nothing in previews and checks). False: not written.</summary>
    public static Func<bool>? Persist { get; set; }
    /// <summary>Tells the user that a choice was not saved (wired by the app).</summary>
    public static Action<string>? Warn { get; set; }
    /// <summary>The routine and the computer are switched on (their own settings); off, their cards do not exist.</summary>
    public static bool TodoOn { get; private set; } = true;
    public static bool PcOn { get; private set; } = true;

    /// <summary>The user's order, or null while it is the default one.</summary>
    public static List<string>? OrderSetting => _order?.ToList();
    /// <summary>The hidden cards, or null while there are none.</summary>
    public static List<string>? HiddenSetting => _hidden.Count == 0 ? null : Seven.Where(_hidden.Contains).ToList();

    /// <summary>All six cards in the order in use.</summary>
    public static List<string> Order => Normalize(_order);
    public static bool IsHidden(string id) => _hidden.Contains(id);
    public static bool IsAvailable(string id) => id switch { "todo" => TodoOn, "pc" => PcOn, "mac" => MacOn, _ => true };
    /// <summary>The available cards that are not hidden; with none left, every available one: the screen is never empty.</summary>
    public static List<string> EffectiveVisibleIds(IEnumerable<string> availableIds, IEnumerable<string>? hidden)
    {
        var available = availableIds.ToList();
        var off = (hidden ?? []).ToHashSet();
        var shown = available.Where(id => !off.Contains(id)).ToList();
        return shown.Count > 0 ? shown : available;
    }
    /// <summary>What shows on screen. The lists in Settings and in the menus mark exactly these.</summary>
    public static List<string> Visible() => EffectiveVisibleIds(Order.Where(IsAvailable), _hidden);
    /// <summary>False for the last card on screen.</summary>
    public static bool CanHide(string id) => Visible() is var shown && (!shown.Contains(id) || shown.Count > 1);
    public static bool IsCustom => _order is not null || _hidden.Count > 0 || _titles.Count > 0;

    // Reject controls, line breaks, directional overrides and overlong names from manually edited settings.
    internal static bool ValidTitle(string? text) => text is { Length: <= 24 } &&
        !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);

    public static bool Rename(string id, string label)
    {
        if (!All.Contains(id) || id == "pc") return false;
        var name = label.Trim();
        if (!ValidTitle(name)) return false;
        if (name == DefaultName(id)) name = "";
        if (name == Title(id, "")) return true;
        return Change(() => { if (name.Length == 0) _titles.Remove(id); else _titles[id] = name; });
    }

    // A preset changes only visibility, never the user's order, names, accounts or running services.
    public static bool SelectCards(IEnumerable<string> ids)
    {
        var keep = ids.Where(id => All.Contains(id) && IsAvailable(id)).ToHashSet();
        if (keep.Count == 0) return false;
        return Change(() =>
        {
            _hidden.ExceptWith(keep);
            _hidden.UnionWith(All.Where(id => IsAvailable(id) && !keep.Contains(id)));
        });
    }

    public static void Load(IEnumerable<string>? order, IEnumerable<string>? hidden, Dictionary<string, string>? titles = null)
    {
        _titles = (titles ?? []).Where(x => Seven.Contains(x.Key) && x.Key != "pc" &&
            !string.IsNullOrWhiteSpace(x.Value) && ValidTitle(x.Value)).ToDictionary(x => x.Key, x => x.Value.Trim());
        // A temporarily disabled SSH profile keeps its slot across settings saves and application restarts.
        var clean = order is null ? null : Normalize(order, Seven);
        _order = clean is null || clean.SequenceEqual(Seven) ? null : clean;
        _hidden = (hidden ?? []).Where(Seven.Contains).ToHashSet();
        if (All.All(_hidden.Contains)) _hidden.ExceptWith(All);
        Version++;
        Changed?.Invoke();
    }

    public static void SetAvailable(bool todo, bool pc)
    {
        if (TodoOn == todo && PcOn == pc) return;
        (TodoOn, PcOn) = (todo, pc);
        Version++;
        Changed?.Invoke();
    }

    /// <summary>Hides or shows a card. False when refused (the last card on screen stays) or not saved.</summary>
    public static bool SetHidden(string id, bool hidden)
    {
        if (!All.Contains(id)) return false;
        var shown = Visible();
        // Recovery: every chosen card is switched off, so hidden ones are on screen. A choice made then starts from
        // what is on screen; until one is made the saved list stays as it is.
        var recovering = shown.Contains(id) && shown.All(_hidden.Contains);
        if (recovering ? !hidden : _hidden.Contains(id) == hidden) return false;
        if (hidden && !CanHide(id)) return false;
        return Change(() =>
        {
            if (recovering) _hidden.ExceptWith(shown);
            if (hidden) _hidden.Add(id); else _hidden.Remove(id);
        });
    }

    /// <summary>The dragged card takes the place of the one it was dropped on.</summary>
    public static bool Move(string id, string target)
    {
        var order = Order;
        var to = order.IndexOf(target);
        if (id == target || to < 0 || !order.Remove(id)) return false;
        order.Insert(to, id);
        return SetOrder(order);
    }

    /// <summary>One place up (-1) or down (+1) in the list.</summary>
    public static bool Shift(string id, int step)
    {
        var order = Order;
        var from = order.IndexOf(id);
        var to = from + step;
        if (from < 0 || to < 0 || to >= order.Count) return false;
        (order[from], order[to]) = (order[to], order[from]);
        return SetOrder(order);
    }

    /// <summary>The six cards, all on screen, in the default order.</summary>
    public static void Reset()
    {
        if (IsCustom) Change(() => { _order = null; _hidden.Clear(); _titles.Clear(); });
    }

    /// <summary>Back to the default order; what is hidden stays hidden.</summary>
    public static void ResetOrder()
    {
        if (_order is not null) Change(() => _order = null);
    }

    private static bool SetOrder(List<string> order) => Change(() =>
    {
        if (!MacOn && _order?.IndexOf("mac") is >= 0 and var index) order.Insert(index, "mac");
        _order = order.SequenceEqual(All) || order.SequenceEqual(Seven) ? null : order;
    });

    /// <summary>
    /// One change of the choice: written first, announced after. When it cannot be written, the last saved choice
    /// comes back before any screen sees the new one, and the user is told.
    /// </summary>
    private static bool Change(Action apply)
    {
        var (order, hidden, titles) = (_order?.ToList(), _hidden.ToHashSet(), TitleSetting);
        apply();
        var saved = Persist?.Invoke() ?? true;
        if (!saved) (_order, _hidden, _titles) = (order, hidden, titles ?? []);
        Version++;
        Changed?.Invoke();
        if (!saved) Warn?.Invoke(SaveFailedText);
        return saved;
    }
}
