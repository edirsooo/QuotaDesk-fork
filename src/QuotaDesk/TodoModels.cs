using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIUsageMonitor;

/// <summary>
/// One line of the routine. A dated task belongs to a day; an undated one is a goal. A repeating task comes back
/// unchecked on each day it is due. The reminder is a time of day on the task's own day.
/// </summary>
internal sealed class TodoItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>yyyy-MM-dd; null = goal without a day. For a repeating task, the day it starts.</summary>
    public string? Date { get; set; }
    /// <summary>HH:mm; null = no reminder.</summary>
    public string? Time { get; set; }
    /// <summary>none | daily | weekdays | weekly</summary>
    public string Repeat { get; set; } = "none";
    /// <summary>Routine day it was checked (yyyy-MM-dd). For a repeating task, the last day it was checked.</summary>
    public string? DoneOn { get; set; }
    /// <summary>
    /// Repeating task: every routine day it was checked (the last 120 days), so going back to a past day shows
    /// what was done on it. before this, only the last day was kept.
    /// </summary>
    public List<string>? DoneDays { get; set; }
    /// <summary>
    /// Repeating task from a file older than the per-day history: days before this one are unknown (neither done nor
    /// missed), so the week strip does not paint them red.
    /// </summary>
    public string? HistorySince { get; set; }

    /// <summary>Whether this task's state on <paramref name="day"/> is known (false only for old repeating days without history).</summary>
    public bool KnownOn(DateOnly day) => !Repeats || HistorySince is null || string.CompareOrdinal(TodoStore.Key(day), HistorySince) >= 0;
    /// <summary>Day its reminder last fired, so it rings once.</summary>
    public string? RemindedOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public int Order { get; set; }
    /// <summary>A goal that is reached little by little ("10 mil no mês"): the amount to reach; null = a plain goal.</summary>
    public double? Target { get; set; }
    /// <summary>How much of <see cref="Target"/> has been added so far.</summary>
    public double Progress { get; set; }

    [JsonIgnore] public bool Measured => Day is null && Target is > 0;
    /// <summary>0–100 of a measured goal.</summary>
    [JsonIgnore] public double Percent => Target is { } target && target > 0 ? Math.Clamp(Progress * 100.0 / target, 0, 100) : 0;

    [JsonIgnore] public bool Repeats => Repeat is "daily" or "weekdays" or "weekly";
    [JsonIgnore] public DateOnly? Day => DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    [JsonIgnore] public TimeOnly? At => TimeOnly.TryParseExact(Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>
    /// Done on <paramref name="day"/>? A repeating task is done day by day; a one-off task or a goal, once checked,
    /// stays done (on its own day too, even when it was finished later).
    /// </summary>
    public bool IsDone(DateOnly day)
    {
        if (!Repeats) return DoneOn is not null;
        var key = TodoStore.Key(day);
        return DoneOn == key || DoneDays?.Contains(key) == true;
    }

    /// <summary>One-off task checked on a later day than its own (it was late).</summary>
    [JsonIgnore] public bool DoneLate => !Repeats && Day is { } d && DoneOn is not null && string.CompareOrdinal(DoneOn, TodoStore.Key(d)) > 0;
    [JsonIgnore] public DateOnly? DoneDay => DateOnly.TryParseExact(DoneOn, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>
    /// Is this task on the list of <paramref name="day"/>? A one-off task lives on its own day. While undone and past
    /// its day it also shows on today's list, as late; finished late, it stays on today's list until the day turns
    /// (then it is only on its own day, ticked).
    /// </summary>
    public bool DueOn(DateOnly day, DateOnly today)
    {
        if (Day is not { } start) return false;
        if (!Repeats) return start == day || (day == today && start < today && (DoneOn is null || DoneOn == TodoStore.Key(today)));
        if (day < start) return false;
        return Repeat switch
        {
            "daily" => true,
            "weekdays" => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            _ => day.DayOfWeek == start.DayOfWeek
        };
    }

    public bool Late(DateOnly today) => !Repeats && Day is { } d && d < today && DoneOn is null;

    public TodoItem Copy()
    {
        var copy = (TodoItem)MemberwiseClone();
        copy.DoneDays = DoneDays?.ToList();
        return copy;
    }
}

/// <summary>
/// The routine's day does not turn at midnight: a task of Saturday checked
/// at 00:30 belongs to Saturday. Until <see cref="TurnHour"/> (Settings → Geral, 4h by default) the clock still
/// counts as the day before. Every "today" of the routine comes from here.
/// </summary>
internal static class TodoDay
{
    private static int _turn = -1;

    /// <summary>0–6: hour at which a new routine day begins.</summary>
    public static int TurnHour
    {
        get
        {
            if (_turn < 0) { try { _turn = Math.Clamp(AppSettings.Load().TodoDayTurnHour, 0, 6); } catch (Exception) { _turn = 4; } }
            return _turn;
        }
        set => _turn = Math.Clamp(value, 0, 6);
    }

    public static DateOnly Of(DateTime moment) => DateOnly.FromDateTime(moment.AddHours(-TurnHour));
    public static DateOnly Today => Of(DateTime.Now);

    /// <summary>The clock moment of a reminder at <paramref name="time"/> on routine day <paramref name="day"/>: a time before the turn belongs to the night after.</summary>
    public static DateTime Moment(DateOnly day, TimeOnly time) => day.ToDateTime(time).AddDays(time.Hour < TurnHour ? 1 : 0);

    /// <summary>
    /// Writing "hoje, 9h" at 01:30 means the coming morning: past midnight the routine's day is still yesterday, so
    /// a time of today that is already behind (and after the turn) moves to the next day.
    /// </summary>
    public static DateOnly? Normalize(DateOnly? day, TimeOnly? time, DateTime now)
    {
        if (day is not { } d || time is not { } t || d != Of(now) || DateOnly.FromDateTime(now) == d) return day;
        return Moment(d, t) < now ? d.AddDays(1) : day;
    }
}

/// <summary>
/// The routine, kept in %LOCALAPPDATA%\AIUsageMonitor\todo.json. The file is the interface: the window, the card,
/// the command line (--todo …) and any other program all read and write it, and a running QuotaDesk reloads it
/// when it changes on disk.
/// </summary>
internal sealed class TodoStore : IDisposable
{
    private sealed class Document
    {
        public List<TodoItem> Items { get; set; } = [];
        /// <summary>Minutes of finished focus sessions per day (yyyy-MM-dd).</summary>
        public Dictionary<string, int> Focus { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private readonly string _path;
    private readonly FileSystemWatcher? _watcher;
    private readonly object _gate = new();
    /// <summary>Only whoever holds it reads or writes the file (the saving thread and the watcher). Taken before _gate; the window never takes it.</summary>
    private readonly object _disk = new();
    private List<TodoItem> _items = [];
    private Dictionary<string, int> _focus = [];
    /// <summary>The app's changes not on disk yet, in order. <see cref="_items"/> already shows them; a reload applies them again on top.</summary>
    private readonly List<Action> _pending = [];
    private bool _saving;
    /// <summary>A thread is trying to read the file again (only touched with _disk held); it ends with <see cref="_closed"/>.</summary>
    private bool _rereading;
    private readonly ManualResetEventSlim _closed = new();
    /// <summary>The file as this store last read or wrote it: what tells its own save from someone else's change.</summary>
    private string? _text;
    /// <summary>True = the app (changes show at once and are saved in the background); false = the command line (saved before returning).</summary>
    private readonly bool _live;

    public event Action? Changed;
    public static string DefaultPath => Path.Combine(ClaudeIntegration.DataDirectory, "todo.json");
    public static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public TodoStore(string? path = null, bool watch = true)
    {
        _path = path ?? DefaultPath;
        _live = watch;
        Load();
        if (!watch) return;
        Prune(TodoDay.Today);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(_path)!, Path.GetFileName(_path)) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime };
            _watcher.Changed += (_, _) => Reload();
            _watcher.Created += (_, _) => Reload();
            _watcher.Renamed += (_, _) => Reload();   // every save arrives as a rename of the side copy
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
    }

    private void Reload()
    {
        Thread.Sleep(120); // let the writer finish
        // Our own save also raises the event; the same content is not a change.
        if (Load()) Changed?.Invoke();
    }

    /// <summary>The file exists and could not be read, or is not a list of tasks.</summary>
    public bool Unreadable => _unreadable || _unparsed;
    private volatile bool _unreadable, _unparsed;

    /// <summary>Reads the file when it is not what this store already has. True = something new was read.</summary>
    private bool Load()
    {
        lock (_disk)
        {
            var (error, news) = TryLoad();
            // Held by another program (antivirus, backup): the app reads it as soon as it is let go, without waiting
            // for a click or for another change of the file.
            if (error is not null && _live && !_rereading)
            {
                _rereading = true;
                new Thread(LoadLater) { IsBackground = true, Name = "Rotina: releitura" }.Start();
            }
            return news;
        }
    }

    /// <summary>One attempt; the error when the file could not be read. Called with _disk held.</summary>
    private (Exception? Error, bool News) TryLoad()
    {
        string? text;
        try { text = ReadText(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (ex, false); }
        lock (_gate) return (null, Take(text));
    }

    private void LoadLater()
    {
        for (var failures = 1; !_closed.Wait(Math.Min(5000, 200 * failures)); failures++)
        {
            Exception? error;
            bool news;
            lock (_disk)
            {
                (error, news) = TryLoad();
                if (error is null) _rereading = false;   // under the same lock as Load, so no failure goes without a thread
            }
            if (news) Changed?.Invoke();
            if (error is null) return;
            if (failures == 4 && _path == DefaultPath) ErrorLog.Write("rotina: leitura ainda não feita, tentando de novo", error);   // the 5th failure, with the one of Load
        }
    }

    /// <summary>What is on disk now; null = there is no file. Throws when it exists and cannot be read. Called with _disk held.</summary>
    private string? ReadText()
    {
        _unreadable = true;
        string? text;
        try
        {
            text = Retry(() =>
            {
                // Shared in full, so a reading never gets in the way of the other process's swap.
                using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { text = null; }
        _unreadable = false;
        return text;
    }

    /// <summary>Makes <paramref name="text"/> what this store has, with the pending changes on top. Called with _gate held.</summary>
    private bool Take(string? text)
    {
        if (text is null || text == _text) return false;
        _text = text;
        _broken = _unparsed = true;
        try
        {
            var document = JsonSerializer.Deserialize<Document>(text, Json);
            if (document is null) return true;
            _unparsed = false;
            _broken = Clean(document);
            (_items, _focus) = (document.Items, document.Focus);
            // Files from before kept only the last day a repeating task was checked: it opens its history,
            // and the days before it count as unknown.
            foreach (var item in _items.Where(i => i.Repeats && i.DoneDays is null))
            {
                item.DoneDays = item.DoneOn is { } last ? [last] : [];
                item.HistorySince = item.DoneOn ?? Key(TodoDay.Today);
            }
            foreach (var change in _pending) change();
        }
        catch (JsonException) { }   // edited by hand with a mistake: kept aside before the next save (see KeepBroken)
        return true;
    }

    /// <summary>
    /// Drops what a file edited by hand must not bring in: null tasks, tasks without text, null lists and
    /// marks, amounts JSON cannot hold. True = something was dropped or filled in, so the file counts as unreadable and is kept aside before a save.
    /// </summary>
    private static bool Clean(Document document)
    {
        var fixedUp = document.Items is null || document.Focus is null;
        document.Items ??= [];
        document.Focus ??= [];
        fixedUp |= document.Items.RemoveAll(i => i?.Text is null) > 0;
        var used = document.Items.Select(i => i.Id).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = 0; n < document.Items.Count; n++)
        {
            var item = document.Items[n];
            if (item.Id is null) fixedUp = true;
            // The same file always gives the same id (a pending change still finds its task after another reading), and
            // never one in use: an equal task may have got it, and kept it, when it was in this place.
            if (string.IsNullOrEmpty(item.Id))
            {
                var seed = n + "|" + item.Text;
                item.Id = IdFrom(seed);
                for (var salt = 1; !used.Add(item.Id); salt++) item.Id = IdFrom(seed + "|" + salt);
            }
            if (item.Target is { } target && !double.IsFinite(target)) { item.Target = null; fixedUp = true; }
            if (!double.IsFinite(item.Progress)) { item.Progress = 0; fixedUp = true; }
            if (item.Repeat is null) { item.Repeat = "none"; fixedUp = true; }
            fixedUp |= item.DoneDays?.RemoveAll(d => d is null) > 0;
        }
        return fixedUp;
    }

    private static string IdFrom(string seed) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..8].ToLowerInvariant();

    /// <summary>Another program may hold the file for an instant (the swap of a save, an editor, the antivirus).</summary>
    private static T Retry<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
            try { return action(); }
            catch (Exception ex) when (attempt < 3 && ex is (IOException or UnauthorizedAccessException) and not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(30); }
    }

    // A todo.json that could not be read must not be overwritten by what is in memory without a copy:
    // the next save first puts it aside as todo.json.ilegivel-<date>, next to it. Without the copy, nothing is saved.
    private volatile bool _broken;

    private void KeepBroken()
    {
        if (!_broken) return;
        var aside = _path + ".ilegivel-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var name = aside;
        for (var n = 2; File.Exists(name); n++) name = aside + "-" + n;
        try { File.Copy(_path, name, overwrite: false); }
        catch (FileNotFoundException) when (!File.Exists(_path)) { }   // it was removed meanwhile: nothing to keep
        _broken = false;
    }

    /// <summary>One name per file, whatever the process: the app and "--todo" take turns.</summary>
    internal static string LockName(string path) =>
        "Global\\QuotaDesk-rotina-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))[..24];

    /// <summary>
    /// Runs <paramref name="work"/> with the file's turn taken. False = the turn did not come in time and nothing was
    /// done: the file is never written without it, or the other process would erase the task.
    /// </summary>
    private bool WithTurn(int milliseconds, Action work)
    {
        using var turn = new Mutex(false, LockName(_path));
        try { if (!turn.WaitOne(milliseconds)) return false; }
        catch (AbandonedMutexException) { }   // the other process ended halfway: its turn is over
        try { lock (_disk) work(); }
        finally { turn.ReleaseMutex(); }
        return true;
    }

    /// <summary>
    /// Every change to the routine goes through here. In the app it is applied to what is in memory, at
    /// once, and goes to the queue of the saving thread; on the command line, <see cref="WriteNow"/>. A change may be
    /// applied again over what another process saved, so it must give the same result each time: ids, days, order and
    /// the state wanted are settled the first time. The result is the one of that first time.
    /// </summary>
    private T Write<T>(Func<(bool Changed, T Result)> change)
    {
        if (!_live) return WriteNow(change);
        bool changed;
        T result;
        lock (_gate)
        {
            (changed, result) = change();
            if (changed)
            {
                _pending.Add(() => change());
                if (!_saving)
                {
                    _saving = true;
                    new Thread(SavePending) { IsBackground = true, Name = "Rotina" }.Start();
                }
            }
        }
        if (changed) Changed?.Invoke();
        return result;
    }

    /// <summary>With the turn taken, reads the disk again, applies the change to it and saves. Any failure throws, with nothing changed.</summary>
    private T WriteNow<T>(Func<(bool Changed, T Result)> change)
    {
        var (reread, changed) = (false, false);
        var result = default(T)!;
        try
        {
            if (!WithTurn(5000, () =>
            {
                var text = ReadText();
                lock (_gate)
                {
                    reread = Take(text);
                    var before = Serialize();
                    (changed, result) = change();
                    if (!changed) return;
                    var after = Serialize();
                    try { Put(after); }
                    catch (Exception)
                    {
                        var document = JsonSerializer.Deserialize<Document>(before, Json)!;
                        (_items, _focus) = (document.Items, document.Focus);
                        throw;
                    }
                    Saved(after);
                }
            })) throw new TimeoutException("Outro programa está com a rotina há mais de 5 s.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or WaitHandleCannotBeOpenedException)
        {
            throw new TodoSaveException(ex);
        }
        if (reread || changed) Changed?.Invoke();
        return result;
    }

    /// <summary>The app's saving thread: one at a time, until there is nothing left to save. A failure is tried again, at most 5 s later.</summary>
    private void SavePending()
    {
        var failures = 0;
        while (true)
        {
            lock (_gate)
            {
                if (_pending.Count == 0) { _saving = false; Monitor.PulseAll(_gate); return; }
            }
            var (saved, reread) = (false, false);
            Exception? error = null;
            try
            {
                saved = WithTurn(250, () =>
                {
                    var text = ReadText();
                    string json;
                    int count;
                    lock (_gate)
                    {
                        reread = Take(text);
                        (json, count) = (Serialize(), _pending.Count);
                    }
                    Put(json);   // outside _gate: a slow disk does not hold a click
                    lock (_gate)
                    {
                        _pending.RemoveRange(0, count);   // clicks made meanwhile stay for the next round
                        Saved(json);
                    }
                });
            }
            catch (Exception ex) { error = ex; }
            if (reread) Changed?.Invoke();
            if (saved) { failures = 0; continue; }
            failures++;
            if (failures == 5 && _path == DefaultPath) ErrorLog.Write("rotina: gravação ainda não feita, tentando de novo", error);
            lock (_gate) Monitor.Wait(_gate, Math.Min(5000, 100 * failures));   // Flush wakes it up
        }
    }

    private string Serialize() => JsonSerializer.Serialize(new Document { Items = _items, Focus = _focus }, Json);

    /// <summary>What was just written is now what this store has. Called with _gate held.</summary>
    private void Saved(string text) => (_text, _unparsed) = (text, false);

    /// <summary>Replaces the file in one step; throws when it could not. Called with the turn and _disk held.</summary>
    private void Put(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        KeepBroken();
        var temp = _path + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";   // the app and "--todo" never share a side copy
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            Retry(() => { File.Move(temp, _path, true); return true; });
        }
        catch (Exception)
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Changes on screen that are not on disk yet.</summary>
    public bool Unsaved { get { lock (_gate) return _pending.Count > 0; } }

    /// <summary>
    /// Whether the app may close: with changes not on disk after a short wait, <paramref name="ask"/> decides
    /// — true = wait again, false = stay open, null = close anyway.
    /// </summary>
    public async Task<bool> MayLeaveAsync(Func<bool?> ask, int milliseconds = 1500)
    {
        while (Unsaved && !await Task.Run(() => Flush(milliseconds)))
            switch (ask())
            {
                case null: return true;
                case false: return !Unsaved;
            }
        return true;
    }

    /// <summary>Waits until everything is on disk; false = the time ran out (the saving thread goes on trying).</summary>
    public bool Flush(int milliseconds)
    {
        var limit = Environment.TickCount64 + milliseconds;
        lock (_gate)
        {
            while (_pending.Count > 0)
            {
                var left = limit - Environment.TickCount64;
                if (left <= 0) return false;
                Monitor.PulseAll(_gate);
                Monitor.Wait(_gate, (int)Math.Min(50, left));
            }
        }
        return true;
    }

    public IReadOnlyList<TodoItem> All { get { lock (_gate) return _items.ToList(); } }

    /// <summary>Today's list: what is due, late tasks first, then by reminder time and by the order they were written.</summary>
    public IReadOnlyList<TodoItem> Today(DateOnly today) => On(today, today);

    /// <summary>The list of any day (past, today or ahead): open first, late first, then by time and by order.</summary>
    public IReadOnlyList<TodoItem> On(DateOnly day, DateOnly today) => All.Where(i => i.DueOn(day, today))
        .OrderBy(i => i.IsDone(day)).ThenByDescending(i => day == today && i.Late(today)).ThenBy(i => i.At ?? TimeOnly.MaxValue).ThenBy(i => i.Order).ToList();

    /// <summary>
    /// How a day went: tasks done, tasks on it, and how many were left undone once it was over (a past day only).
    /// The week strip of the window paints one dot per day from this.
    /// </summary>
    public (int Done, int Total, int Missed) Summary(DateOnly day, DateOnly today)
    {
        var list = On(day, today);
        var done = list.Count(i => i.IsDone(day));
        // On its own day, a one-off task finished later counts as missed: it was not done that day.
        var missed = day < today ? list.Count(i => i.KnownOn(day) && (!i.IsDone(day) || i.DoneLate && i.Day == day)) : 0;
        return (done, list.Count, missed);
    }

    /// <summary>One-off tasks of the coming days, nearest first.</summary>
    public IReadOnlyList<TodoItem> Upcoming(DateOnly today) => All.Where(i => !i.Repeats && i.Day is { } d && d > today)
        .OrderBy(i => i.Day).ThenBy(i => i.At ?? TimeOnly.MaxValue).ThenBy(i => i.Order).ToList();

    /// <summary>Goals: no day attached.</summary>
    public IReadOnlyList<TodoItem> Goals() => All.Where(i => i.Day is null).OrderBy(i => i.DoneOn is not null).ThenBy(i => i.Order).ToList();

    /// <summary>Routine: the repeating tasks themselves, whatever the day.</summary>
    public IReadOnlyList<TodoItem> Routine() => All.Where(i => i.Repeats).OrderBy(i => i.At ?? TimeOnly.MaxValue).ThenBy(i => i.Order).ToList();

    public (int Done, int Total) Progress(DateOnly today)
    {
        var list = Today(today);
        return (list.Count(i => i.IsDone(today)), list.Count);
    }

    /// <summary>The next reminder still to ring today: the task and its time.</summary>
    public (TodoItem Item, TimeOnly At)? NextReminder(DateTime now)
    {
        var today = TodoDay.Of(now);
        return Today(today).Where(i => !i.IsDone(today) && !i.Late(today) && i.At is { } at && TodoDay.Moment(today, at) > now).OrderBy(i => TodoDay.Moment(today, i.At!.Value))
            .Select(i => ((TodoItem, TimeOnly)?)(i, i.At!.Value)).FirstOrDefault();
    }

    /// <summary>Minutes of focus finished on <paramref name="day"/>.</summary>
    public int FocusMinutes(DateOnly day) { lock (_gate) return _focus.GetValueOrDefault(Key(day)); }

    /// <summary>A focus session ended: its minutes count for the day (only the last 60 days are kept).</summary>
    public void AddFocus(DateOnly day, int minutes)
    {
        if (minutes <= 0) return;
        Write(() =>
        {
            _focus[Key(day)] = _focus.GetValueOrDefault(Key(day)) + minutes;
            var oldest = Key(day.AddDays(-60));
            foreach (var key in _focus.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) _focus.Remove(key);
            return (true, true);
        });
    }

    /// <summary>
    /// Adds to (or, with <paramref name="absolute"/>, sets) what a measured goal has reached. Reaching the target
    /// completes the goal; falling back under it reopens it. True = this call is the one that completed it.
    /// </summary>
    public bool AddProgress(string id, double amount, DateOnly today, bool absolute = false)
    {
        return Write(() =>
        {
            if (_items.FirstOrDefault(i => i.Id == id) is not { Measured: true } item) return (false, false);
            var total = Math.Max(0, absolute ? amount : item.Progress + amount);
            if (!double.IsFinite(total)) return (false, false);   // JSON cannot hold it: nothing else would be saved anymore
            item.Progress = total;
            var complete = item.Progress >= item.Target!.Value;
            var reached = complete && item.DoneOn is null;
            if (reached) item.DoneOn = Key(today);
            else if (!complete) item.DoneOn = null;
            return (true, reached);
        });
    }

    public TodoItem Add(string text, DateOnly? day, TimeOnly? time = null, string repeat = "none", double? target = null)
    {
        var item = new TodoItem { Id = Guid.NewGuid().ToString("N")[..8], Text = Clean(text), Date = day is { } d ? Key(d) : null, Time = time?.ToString("HH:mm", CultureInfo.InvariantCulture),
            Repeat = day is null ? "none" : repeat, Target = day is null && target is > 0 and <= double.MaxValue ? target : null };
        if (item.Repeats) item.DoneDays = [];
        int? order = null;
        return Write(() =>
        {
            order ??= _items.Count == 0 ? 0 : _items.Max(i => i.Order) + 1;
            var added = item.Copy();   // the list never shares its task with this recipe or with the caller
            added.Order = order.Value;
            if (_items.All(i => i.Id != item.Id)) _items.Add(added);
            return (true, added.Copy());
        });
    }

    private static string Clean(string text)
    {
        var clean = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length > 140 ? clean[..140] : clean;
    }

    public bool Update(string id, string text, DateOnly? day, TimeOnly? time, string repeat, double? target = null)
    {
        var today = Key(TodoDay.Today);
        return Write(() =>
        {
            if (_items.FirstOrDefault(i => i.Id == id) is not { } item) return (false, false);
            var newTime = time?.ToString("HH:mm", CultureInfo.InvariantCulture);
            var newDate = day is { } d ? Key(d) : null;
            // A new time or day is a new reminder: let it ring again.
            if (item.Time != newTime || item.Date != newDate) item.RemindedOn = null;
            (item.Text, item.Date, item.Time, item.Repeat) = (Clean(text), newDate, newTime, day is null ? "none" : repeat);
            item.Target = day is null && target is > 0 and <= double.MaxValue ? target : null;
            if (item.Target is null) item.Progress = 0;
            // A new target can complete or reopen a measured goal.
            else if (item.Progress >= item.Target) item.DoneOn ??= today;
            else item.DoneOn = null;
            return (true, true);
        });
    }

    /// <summary>
    /// Checks or unchecks a task on <paramref name="day"/> (today, or a past day being corrected). A repeating task
    /// keeps one mark per day; a one-off task records the day it was finished. <paramref name="done"/> is the state
    /// wanted by who saw the list: already marked meanwhile by another program, it is not turned back.
    /// </summary>
    public bool Toggle(string id, DateOnly day, bool? done = null)
    {
        return Write(() =>
        {
            if (_items.FirstOrDefault(i => i.Id == id) is not { } item) return (false, false);
            done ??= !item.IsDone(day);
            if (item.IsDone(day) == done) return (false, true);
            var key = Key(day);
            if (!item.Repeats) item.DoneOn = item.IsDone(day) ? null : key;
            else
            {
                var days = item.DoneDays ??= [];
                if (item.IsDone(day)) days.RemoveAll(d => d == key);
                else days.Add(key);
                days.Sort(StringComparer.Ordinal);
                item.DoneOn = days.Count > 0 ? days[^1] : null;
            }
            return (true, true);
        });
    }

    public bool Remove(string id) => Write(() => _items.RemoveAll(i => i.Id == id) > 0 ? (true, true) : (false, false));

    /// <summary>Puts a removed task back exactly as it was (the "undo" of the window).</summary>
    public void Restore(TodoItem item)
    {
        var kept = item.Copy();
        Write(() =>
        {
            if (_items.Any(i => i.Id == kept.Id)) return (false, false);
            _items.Add(kept.Copy());
            return (true, true);
        });
    }

    /// <summary>Moves a one-off task to another day (postpone to tomorrow, bring to today).</summary>
    public bool MoveTo(string id, DateOnly day)
    {
        var (now, today) = (DateTime.Now, TodoDay.Today);
        return Write(() =>
        {
            if (_items.FirstOrDefault(i => i.Id == id) is not { } item || item.Repeats) return (false, false);
            item.Date = Key(day);
            // Brought to today after its reminder time: it must not ring at once.
            item.RemindedOn = day == today && item.At is { } at && TodoDay.Moment(day, at) <= now ? Key(day) : null;
            return (true, true);
        });
    }

    /// <summary>Swaps the place of a task with its neighbour in the list it is shown in.</summary>
    public void Swap(string id, string otherId)
    {
        (int A, int B)? orders = null;
        Write(() =>
        {
            var a = _items.FirstOrDefault(i => i.Id == id);
            var b = _items.FirstOrDefault(i => i.Id == otherId);
            if (a is null || b is null) return (false, false);
            orders ??= (b.Order, a.Order);
            (a.Order, b.Order) = orders.Value;
            return (true, true);
        });
    }

    /// <summary>
    /// History is kept for 120 days: one-off tasks finished before that leave the file, and repeating tasks forget
    /// older marks. Runs when the app opens the routine; saves only when something went.
    /// </summary>
    public int Prune(DateOnly today)
    {
        var oldest = Key(today.AddDays(-120));
        return Write(() =>
        {
            var changed = 0;
            // A one-off task leaves once both its day and the day it was done are older than 120 days.
            changed += _items.RemoveAll(i => !i.Repeats && i.Day is not null && i.DoneOn is not null &&
                string.CompareOrdinal(i.DoneOn, oldest) < 0 && string.CompareOrdinal(i.Date, oldest) < 0);
            foreach (var item in _items.Where(i => i.Repeats))
            {
                if (item.DoneDays is { Count: > 0 } days) changed += days.RemoveAll(d => string.CompareOrdinal(d, oldest) < 0);
                // The last-checked day goes with the history (otherwise the next load would bring it back every time).
                if (item.DoneOn is not null && string.CompareOrdinal(item.DoneOn, oldest) < 0) { item.DoneOn = null; changed++; }
                if (item.HistorySince is not null && string.CompareOrdinal(item.HistorySince, oldest) < 0) item.HistorySince = oldest;
            }
            return (changed > 0, changed);
        });
    }

    /// <summary>
    /// Reminders whose time has come: due today, not done, not yet rung today. A reminder missed while the app was
    /// closed still rings when it opens, on the same day only.
    /// </summary>
    public IReadOnlyList<TodoItem> TakeDueReminders(DateTime now)
    {
        var today = TodoDay.Of(now);
        var key = Key(today);
        bool Rings(TodoItem item) => item.At is { } at && TodoDay.Moment(today, at) <= now && item.RemindedOn != key && !item.IsDone(today) && item.DueOn(today, today) && !item.Late(today);
        // Asked at every tick of the clock: the file is only touched when something is to ring.
        lock (_gate) { if (!_items.Any(Rings)) return []; }
        HashSet<string>? ids = null;   // only what rings now is marked, whatever another process adds meanwhile
        return Write(() =>
        {
            ids ??= _items.Where(Rings).Select(i => i.Id).ToHashSet();
            var due = _items.Where(i => ids.Contains(i.Id)).ToList();
            foreach (var item in due) item.RemindedOn = key;
            return (ids.Count > 0, due);
        });
    }

    /// <summary>Leaves the pending changes on disk, waiting a little at most; past that the saving thread goes on while the app lives.</summary>
    public void Dispose()
    {
        _watcher?.Dispose();
        _closed.Set();
        if (!Flush(1500) && _path == DefaultPath) ErrorLog.Note("rotina", "fechada com mudanças ainda não gravadas (o arquivo está ocupado por outro programa).");
    }
}

/// <summary>The change could not be saved and the file was left as it was.</summary>
internal sealed class TodoSaveException(Exception cause) : IOException("A rotina não pôde ser gravada: " + cause.Message, cause);

/// <summary>Words the window, the card and the command line share.</summary>
internal static class TodoText
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    public static string Day(DateOnly day, DateOnly today)
    {
        var delta = day.DayNumber - today.DayNumber;
        var name = Pt.TextInfo.ToTitleCase(day.ToString("ddd", Pt).Replace(".", ""));
        return delta switch { 0 => "Hoje", 1 => "Amanhã", -1 => "Ontem", _ => $"{name}, {day:dd/MM}" };
    }

    public static string Repeat(string repeat) => repeat switch { "daily" => "todo dia", "weekdays" => "dias úteis", "weekly" => "toda semana", _ => "" };

    /// <summary>"hoje", "amanha", "25/11", "2026-11-25", "sexta" → a day; null when it is not a date.</summary>
    public static DateOnly? ParseDay(string? text, DateOnly today)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace("ã", "a").Replace("á", "a").Replace("ç", "c");
        if (t.Length == 0) return null;
        if (t is "hoje" or "today") return today;
        if (t is "amanha" or "tomorrow") return today.AddDays(1);
        if (DateOnly.TryParseExact(t, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var full)) return full;
        if (DateOnly.TryParseExact(t + "/" + today.Year, ["dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var partial))
            return partial < today ? partial.AddYears(1) : partial;
        var days = new[] { "domingo", "segunda", "terca", "quarta", "quinta", "sexta", "sabado" };
        var index = Array.FindIndex(days, d => d.StartsWith(t, StringComparison.Ordinal) && t.Length >= 3);
        if (index < 0) return null;
        var ahead = ((index - (int)today.DayOfWeek) + 7) % 7;
        return today.AddDays(ahead == 0 ? 7 : ahead);
    }

    /// <summary>
    /// A day to look back at: "hoje", "ontem", "anteontem", "22/11" (this year, or last year if it is still ahead),
    /// "2026-11-22", "sexta" (the last one, today included). Null when it is not a date.
    /// </summary>
    public static DateOnly? ParsePastDay(string? text, DateOnly today)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace("ã", "a").Replace("á", "a").Replace("ç", "c");
        if (t.Length == 0) return null;
        if (t is "hoje" or "today") return today;
        if (t is "ontem" or "yesterday") return today.AddDays(-1);
        if (t is "anteontem") return today.AddDays(-2);
        if (DateOnly.TryParseExact(t, ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var full)) return full;
        if (DateOnly.TryParseExact(t + "/" + today.Year, ["dd/MM/yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var partial))
            return partial > today ? partial.AddYears(-1) : partial;
        var days = new[] { "domingo", "segunda", "terca", "quarta", "quinta", "sexta", "sabado" };
        var index = Array.FindIndex(days, d => d.StartsWith(t, StringComparison.Ordinal) && t.Length >= 3);
        if (index < 0) return null;
        return today.AddDays(-((((int)today.DayOfWeek - index) % 7 + 7) % 7));
    }

    /// <summary>"10k", "1,5k", "2.500", "R$ 10.000,50", "10 mil", "-200" → a number; null when it is not one.</summary>
    public static double? ParseAmount(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace("r$", "").Replace(" ", "");
        if (t.Length == 0) return null;
        var factor = 1.0;
        foreach (var (suffix, times) in new[] { ("milhoes", 1e6), ("milhões", 1e6), ("mil", 1e3), ("mi", 1e6), ("k", 1e3), ("m", 1e6) })
            if (t.EndsWith(suffix, StringComparison.Ordinal)) { t = t[..^suffix.Length]; factor = times; break; }
        if (t.Contains(',')) t = t.Replace(".", "").Replace(',', '.');
        else if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[+-]?\d{1,3}(\.\d{3})+$")) t = t.Replace(".", "");
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value * factor) ? value * factor : null;
    }

    /// <summary>10000 → "10.000"; 1250.5 → "1.250,5".</summary>
    public static string Amount(double value) => value.ToString(Math.Abs(value % 1) < 0.005 ? "#,##0" : "#,##0.##", Pt);

    /// <summary>"8", "08:30", "8h", "8h30", "14.15" → a time of day.</summary>
    public static TimeOnly? ParseTime(string? text)
    {
        var t = (text ?? "").Trim().ToLowerInvariant().Replace('h', ':').Replace('.', ':').TrimEnd(':');
        if (t.Length == 0) return null;
        var parts = t.Split(':');
        if (parts.Length > 2 || !int.TryParse(parts[0], out var hour) || hour is < 0 or > 23) return null;
        var minute = 0;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out minute) || minute is < 0 or > 59)) return null;
        return new TimeOnly(hour, minute);
    }
}

/// <summary>The reminder chime: two soft bell notes, synthesized once (no sound file to ship, nothing to license).</summary>
internal static class Chime
{
    private static byte[]? _wave;

    public static void Play()
    {
        try
        {
            _wave ??= Build();
            using var player = new System.Media.SoundPlayer(new MemoryStream(_wave));
            player.Play(); // returns at once; the sound plays on a system thread
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { }
    }

    /// <summary>"Plim-plom": E6 then C6, each a sine with two soft overtones and a quick bell decay; 16-bit mono, 44.1 kHz.</summary>
    internal static byte[] Build()
    {
        const int rate = 44100;
        (double Frequency, double Start, double Length)[] notes = [(1318.5, 0.00, 0.55), (1046.5, 0.17, 0.75)];
        var total = (int)(rate * 0.95);
        var samples = new double[total];
        foreach (var (frequency, start, length) in notes)
            for (var i = 0; i < (int)(rate * length); i++)
            {
                var index = (int)(start * rate) + i;
                if (index >= total) break;
                var t = i / (double)rate;
                var envelope = Math.Min(1, t / 0.004) * Math.Exp(-t * 6.5);
                samples[index] += envelope * (Math.Sin(2 * Math.PI * frequency * t) + 0.32 * Math.Sin(2 * Math.PI * frequency * 2 * t) + 0.12 * Math.Sin(2 * Math.PI * frequency * 3 * t));
            }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var bytes = total * 2;
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes);
        foreach (var sample in samples) writer.Write((short)Math.Clamp(sample * 0.42 * short.MaxValue, short.MinValue, short.MaxValue));
        writer.Flush();
        return stream.ToArray();
    }
}

/// <summary>
/// What happens outside QuotaDesk when a reminder rings or a task is finished: one JSON line appended to
/// todo-events.jsonl and, when a webhook address is configured, the same JSON posted to it. This is the door for
/// any other program: it reads the events; it adds tasks with "QuotaDesk.exe --todo add …".
/// </summary>
internal static class TodoEvents
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    public static string LogPath => Path.Combine(ClaudeIntegration.DataDirectory, "todo-events.jsonl");

    public static void Emit(string kind, TodoItem item, string? webhook)
    {
        var json = JsonSerializer.Serialize(new { @event = kind, id = item.Id, text = item.Text, date = item.Date, time = item.Time, at = DateTimeOffset.Now });
        try
        {
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 256 * 1024) File.Delete(LogPath);
            File.AppendAllText(LogPath, json + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (string.IsNullOrWhiteSpace(webhook) || !Uri.TryCreate(webhook, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        _ = Task.Run(async () =>
        {
            try { using var content = new StringContent(json, Encoding.UTF8, "application/json"); using var _ = await Http.PostAsync(uri, content); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { }
        });
    }
}

/// <summary>
/// Command line for scripts and other programs (the app has no console, so listings go to a file):
///   --todo add "texto" [--date hoje|amanha|sexta|25/11|2026-11-25] [--time 8|08:30|8h30] [--repeat daily|weekdays|weekly]
///   --todo add "meta" --date meta --target 10k        --todo progress &lt;id ou começo do texto&gt; &lt;500 | -200 | =3000&gt;
///   --todo done &lt;id ou começo do texto&gt;      --todo undo &lt;…&gt;      --todo remove &lt;…&gt;
///   --todo list &lt;arquivo.json&gt; [--day ontem|22/11]
/// Exit code 0 = done, 1 = not found, 2 = bad arguments, 3 = the file could not be read or saved (nothing changed).
/// </summary>
internal static class TodoCommand
{
    public static int Run(string[] args, string? path = null)
    {
        if (args.Length < 3) return 2;
        try { return Execute(args, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return 3; }
    }

    private static int Execute(string[] args, string? path)
    {
        using var store = new TodoStore(path, watch: false);
        // Without the list there is nothing to look in; "add" keeps a broken file aside and goes on (see KeepBroken).
        if (store.Unreadable && args[1] is ("progress" or "done" or "undo" or "remove" or "list")) return 3;
        var today = TodoDay.Today;
        string? Option(string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        TodoItem? Find(string key) => store.All.FirstOrDefault(i => i.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?? store.All.FirstOrDefault(i => i.Text.StartsWith(key, StringComparison.CurrentCultureIgnoreCase));
        switch (args[1])
        {
            case "add":
            {
                var text = args[2].Trim();
                if (text.Length == 0) return 2;
                var dateText = Option("--date");
                var day = dateText is null ? today : dateText.Trim().ToLowerInvariant() is "meta" or "sem" or "none" ? (DateOnly?)null : TodoText.ParseDay(dateText, today);
                if (dateText is not null && day is null && dateText.Trim().ToLowerInvariant() is not ("meta" or "sem" or "none")) return 2;
                var time = Option("--time") is { } timeText ? TodoText.ParseTime(timeText) : null;
                if (Option("--time") is not null && time is null) return 2;
                var repeat = Option("--repeat") is "daily" or "weekdays" or "weekly" ? Option("--repeat")! : "none";
                var target = Option("--target") is { } targetText ? TodoText.ParseAmount(targetText) : null;
                if (Option("--target") is not null && target is not > 0) return 2;
                store.Add(text, TodoDay.Normalize(day, time, DateTime.Now), time, repeat, target);
                return 0;
            }
            case "progress":
            {
                if (args.Length < 4) return 2;
                if (Find(args[2]) is not { Measured: true } goal) return 1;
                var absolute = args[3].StartsWith('=');
                if (TodoText.ParseAmount(absolute ? args[3][1..] : args[3]) is not { } amount) return 2;
                if (!absolute && !double.IsFinite(goal.Progress + amount)) return 2;   // AddProgress does not take it
                store.AddProgress(goal.Id, amount, today, absolute);
                return store.All.Any(i => i.Id == goal.Id && i.Measured) ? 0 : 1;   // gone meanwhile: nothing was added
            }
            case "done" or "undo":
            {
                if (Find(args[2]) is not { } item) return 1;
                return store.Toggle(item.Id, today, args[1] == "done") ? 0 : 1;
            }
            case "remove":
                return Find(args[2]) is { } gone && store.Remove(gone.Id) ? 0 : 1;
            case "list":
            {
                // "--day ontem|22/11|2026-11-22" lists another day (to see what was done on it).
                var day = today;
                if (Option("--day") is { } dayText)
                {
                    if (TodoText.ParsePastDay(dayText, today) is not { } asked) return 2;
                    day = asked;
                }
                var report = new
                {
                    today = TodoStore.Key(today),
                    day = TodoStore.Key(day),
                    tasks = store.On(day, today).Select(i => new { i.Id, i.Text, done = i.IsDone(day), i.Time, i.Repeat, late = day == today && i.Late(today), i.Date, i.DoneOn }),
                    upcoming = store.Upcoming(today).Select(i => new { i.Id, i.Text, i.Date, i.Time }),
                    goals = store.Goals().Select(i => new { i.Id, i.Text, done = i.DoneOn is not null, i.Target, i.Progress }),
                    focusMinutesToday = store.FocusMinutes(today)
                };
                try { File.WriteAllText(args[2], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 3; }
                return 0;
            }
            default: return 2;
        }
    }
}
