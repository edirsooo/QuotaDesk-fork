namespace AIUsageMonitor;

/// <summary>
/// The one door out of the Limpar. Which work file is disposable was guessed by name, date and neighbours, and a guess may take the only copy.
/// Nothing is guessed any more: only caches a program makes again may leave, and only when the person ticks them. Render pieces, frames,
/// proxies, copies and auto-saves are shown with their size. Asked by the search, by the windows and again by the send.
/// </summary>
internal static class CleanupGate
{
    /// <summary>The checks of what is behind the door (identity, links, journal) use files of any kind. Only --selftest-* sets it.</summary>
    internal static bool OpenForTests;

    internal const string OnlyShown = "Só informação: o Limpar não remove. Abra a pasta para conferir.";
    internal const string Hint = "só informação, não saem por aqui";
    private const string Prefix = "info-";

    /// <summary>The closed list for this computer: caches of Premiere, After Effects and DaVinci, and leftovers of Remotion and Chrome.</summary>
    internal static bool Leaves(CleanupKind kind) => OpenForTests
        || kind == CleanupKinds.Premiere || kind == CleanupKinds.AfterEffects || kind == CleanupKinds.DaVinci || kind == CleanupKinds.WebTemp;

    /// <summary>What the list has comes unticked; what it does not have loses its box and says so.</summary>
    internal static CleanupItem Close(CleanupItem item)
    {
        if (OpenForTests || !item.Selectable) return item;
        item.Checked = false;
        if (Leaves(item.Kind)) return item;
        item.Selectable = false;
        item.Kind = item.Kind with { Key = Prefix + item.Kind.Key, Order = item.Kind.Order + 100, Checked = false };
        item.Why = OnlyShown + " " + item.Why;
        return item;
    }

    internal static bool IsShown(CleanupKind kind) => kind.Key.StartsWith(Prefix, StringComparison.Ordinal);
}
