using System.Text.Json;

namespace AIUsageMonitor;

/// <summary>
/// Who just started waiting for the user. Pure: readings go in, the ones worth a notice come out. Someone
/// already waiting at the first reading, or seen on Habblaud's own screen, is not announced; a wait only counts when it
/// lasts two readings, so what is answered at once (an automatic approval) says nothing.
/// </summary>
internal sealed class HabblaudNotices
{
    private HashSet<string> _told = [], _seen = [];
    private long? _started;

    private static string Key(HabblaudClient.Waiting w) => (w.Id.Length > 0 ? w.Id : w.Name) + "|" + w.Since;

    /// <summary>Habblaud starting again dates every wait at its start: only what began clearly after it is new.</summary>
    private static bool FromBoot(HabblaudClient.Waiting w, long started) => !long.TryParse(w.Since, out var since) || since < started + 10_000;

    /// <summary>Null = the reading failed: nothing changes, so a wait that began meanwhile is announced when it answers.</summary>
    internal IReadOnlyList<HabblaudClient.Waiting> Fresh(HabblaudClient.Reading? reading, bool looking)
    {
        if (reading is not { Who: var now, Started: var started }) return [];
        var keys = now.Select(Key).ToHashSet();
        var (first, restarted) = (_started is null, _started is { } before && before != started);
        _started = started;
        if (first || looking)
        {
            _told = keys;
            _seen = [.. keys];
            return [];
        }
        if (restarted) _told = now.Where(w => FromBoot(w, started)).Select(Key).ToHashSet();
        _told.IntersectWith(keys);
        var fresh = now.Where(w => _seen.Contains(Key(w)) && _told.Add(Key(w))).ToList();
        _seen = keys;
        return fresh;
    }

    /// <summary>The texts come from the agents, with any size: one short line each.</summary>
    internal static (string Title, string Text) Describe(IReadOnlyList<HabblaudClient.Waiting> fresh)
    {
        if (fresh.Count == 1)
            return ($"Habblaud · {HabblaudButton.Short(fresh[0].Name, 28)} precisa de você",
                HabblaudButton.Short(fresh[0].Reason, 160) is { Length: > 0 } why ? char.ToUpperInvariant(why[0]) + why[1..] : "Clique para abrir o Habblaud.");
        return ($"Habblaud · {fresh.Count} agentes precisam de você", HabblaudButton.Short(string.Join(", ", fresh.Select(w => HabblaudButton.Short(w.Name, 28))), 160));
    }

    /// <summary>Habblaud's own switch ("Notificações do navegador"), as its page keeps it. Null = could not tell.</summary>
    internal const string ReadSwitch = "(()=>{try{return JSON.parse(localStorage.getItem('habblaud:prefs')||'{}').browserNotifications===true}catch{return null}})()";
    internal static bool? Switch(string? json) => json switch { "true" => true, "false" => false, _ => null };
}

/// <summary>
/// Habblaud's notices, given by QuotaDesk itself: they come out also with its page asleep or closed, with the Central in
/// the tray or closed. The switch is the one in Habblaud's settings; nothing is read while it is off.
/// </summary>
internal sealed partial class MonitorContext
{
    private System.Windows.Forms.Timer? _habblaudTimer;
    private System.Threading.Timer? _t3WaitsTimer;
    private HabblaudNotices _habblaudNotices = new();
    private bool _habblaudReading;
    private int _habblaudMisses;
#if PRO || SALE
    private bool _habblaudAllowed;   // only once the Central opened with a valid licence: the switch is in there
#else
    private bool _habblaudAllowed = true;
#endif

    private void AllowHabblaud(bool allowed)
    {
        _habblaudAllowed = allowed;
        ApplyHabblaudNotices();
    }
    private DateTime _habblaudNext = DateTime.MinValue;

    private void ApplyHabblaudNotices()
    {
        var wanted = _settings.NotifyHabblaud && _habblaudAllowed && HabblaudClient.Installed && !_exiting;
        if (wanted == _habblaudTimer is not null) return;
        _habblaudTimer?.Dispose();
        _habblaudTimer = null;
        if (!wanted) return;
        _habblaudNotices = new();
        _habblaudMisses = 0;
        _habblaudNext = DateTime.MinValue;
        _habblaudTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        _habblaudTimer.Tick += (_, _) => _ = ReadHabblaudAsync();
        _habblaudTimer.Start();
    }

    private void HabblaudSwitched(bool on)
    {
        if (_exiting || on == _settings.NotifyHabblaud) return;
        _settings.NotifyHabblaud = on;
        _settings.Save();
        ApplyHabblaudNotices();
        if (on) ToolToast.Notice(_icon, NoticeKind.Habblaud, "Habblaud · avisos ligados", "O QuotaDesk avisa aqui quando um agente precisar de você.", ToolTipIcon.Info, 8_000);
    }

    private async Task ReadHabblaudAsync()
    {
        if (_habblaudReading || _exiting || DateTime.Now < _habblaudNext) return;
        _habblaudReading = true;
        try
        {
            var mine = _habblaudTimer;
            var waiting = await Task.Run(() => HabblaudClient.TryWaitingAsync(HabblaudClient.Local, CancellationToken.None));
            if (_exiting || mine is null || !ReferenceEquals(mine, _habblaudTimer)) return;   // turned off meanwhile
            _habblaudMisses = waiting is null ? _habblaudMisses + 1 : 0;
            _habblaudNext = _habblaudMisses >= 2 ? DateTime.Now.AddSeconds(8) : DateTime.MinValue;
            var fresh = _habblaudNotices.Fresh(waiting, _central is { IsDisposed: false } c && c.HabblaudInSight);
            if (fresh.Count == 0) return;
            var (title, text) = HabblaudNotices.Describe(fresh);
            ToolToast.Notice(_icon, NoticeKind.Habblaud, title, text, ToolTipIcon.Info, 15_000);
        }
        catch (ObjectDisposedException) { }
        finally { _habblaudReading = false; }
    }
}
