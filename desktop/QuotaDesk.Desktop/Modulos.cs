using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

// Etapa 2 (01/12/2026): the seams of the app. Everything that is not the panel of stage 1 lives in a MODULE, a folder of
// its own (Modulos\<id>\) with one class derived from Module. A module is found by itself (no list to edit) and reaches
// the app only through what is in this file, in CardKit.cs and in Kit.cs. The rules for writing one are in
// Modulos\LEIA-ME.md.

/// <summary>
/// One feature of the app outside the panel of stage 1. Every member has an answer that does nothing, so a module
/// overrides only what it has. No member may throw for a reason of its own machine or files: a module that fails is
/// written to error.log and the rest of the app goes on.
/// </summary>
internal abstract class Module
{
    /// <summary>The folder's name: lower case, no accents, hyphens ("claude-estado").</summary>
    public abstract string Id { get; }

    /// <summary>The name a person reads, in Portuguese ("Histórico").</summary>
    public abstract string Name { get; }

    /// <summary>Lower comes first in the menus and in the report of the self-test.</summary>
    public virtual int Order => 100;

    /// <summary>False keeps the module out of the running app (its preview and its checks still run).</summary>
    public virtual bool InApp => true;

    /// <summary>
    /// Once, on the screen's thread, when the app itself starts (never in "--preview", "--preview-modulo" or
    /// "--selftest"). The panel, the board and the tray already exist. Keep it light: no file bigger than a few
    /// kilobytes read here, no program started; anything slow goes to a task of the module's own.
    /// </summary>
    public virtual void Start(ModuleHost host) { }

    /// <summary>
    /// Every time the picture is gathered again (a quota file changed, the slow clock ticked), on a thread of the pool,
    /// never two at once. With "--home" (sample data) the picture is fixed and this is still called: a module that
    /// writes files must look at <see cref="ModuleHost.Sample"/> first.
    /// </summary>
    public virtual void OnModel(PanelModel model) { }

    /// <summary>The module's entries in the tray's menu and in the panel's menu, asked each time a menu is built.</summary>
    public virtual IEnumerable<ModuleMenuItem> MenuItems() => [];

    /// <summary>The module's cards. The same objects every time: a card keeps its own state and paints what it has.</summary>
    public virtual IEnumerable<ModuleCard> Cards() => [];

    /// <summary>
    /// What "--preview-modulo &lt;id&gt; arquivo.png" renders: a window of the module, built without touching the user's
    /// files (the picture comes in <paramref name="context"/>). Null: the panel with the module's cards, when it has any.
    /// </summary>
    public virtual Window? PreviewWindow(ModulePreview context) => null;

    /// <summary>The module's part of "--selftest": pure rules and drawing, in the folder the checks are given.</summary>
    public virtual void SelfTest(ModuleChecks checks) { }

    /// <summary>The app is leaving: timers stopped, files flushed. Called once, on the screen's thread.</summary>
    public virtual void Stop() { }
}

/// <summary>One entry of the menus. <see cref="Checked"/> not null makes it a check item, asked when the menu opens.</summary>
internal sealed record ModuleMenuItem(string Header, Action Click)
{
    public Func<bool>? Checked { get; init; }
    public Func<bool>? Enabled { get; init; }
}

/// <summary>
/// A card a module adds to the panel. The panel draws the frame (<see cref="CardKit.Frame"/>) and calls
/// <see cref="Paint"/> with the card's rectangle; the header and the body are the card's, made of CardKit's pieces.
/// Paint runs on the screen's thread and must only draw what the card already knows (no reading there).
/// </summary>
internal abstract class ModuleCard
{
    /// <summary>The card's id in the user's order and hidden list (CardCatalog: "pc" is the computer's).</summary>
    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual Color Accent => Look.Purple;
    /// <summary>False while the card has nothing to show at all (switched off in the settings): it takes no place.</summary>
    public virtual bool Available => true;
    /// <summary>
    /// The colour of the status dot while the card is working (null: at rest). The panel's halo pulses with it, drawn
    /// apart as the tools' are; the card passes <see cref="CardContext.Pulse"/> on to CardKit.Status. Screen's thread.
    /// </summary>
    public virtual Color? Halo => null;
    public abstract void Paint(DrawingContext g, Rect card, CardContext context);
    /// <summary>What the hint says when the pointer rests on the card.</summary>
    public virtual string? Details(DateTimeOffset now) => null;
    /// <summary>A left click on the card.</summary>
    public virtual void Clicked() { }
    /// <summary>The wheel over the card: -1 up, +1 down.</summary>
    public virtual void Wheel(int step) { }
}

/// <summary>Draws the frames of the panel while something moves (the "animacoes" module is the one that has it).</summary>
internal interface IPanelAnimator
{
    /// <summary>How often a frame is wanted while <see cref="Active"/>.</summary>
    TimeSpan Interval { get; }

    /// <summary>
    /// Whether frames are wanted for this picture now. Asked on the screen's thread whenever the picture, the pointer
    /// or the panel's visibility changes, and after every frame. False stops the clock: at rest nothing ticks.
    /// </summary>
    bool Active(PanelModel target, PanelState state);

    /// <summary>
    /// One frame: may set <see cref="PanelState.Pulse"/> and returns the picture to paint, which is
    /// <paramref name="target"/> or a copy of it with numbers on their way (same cards, same order).
    /// </summary>
    PanelModel Frame(PanelModel target, PanelState state, TimeSpan elapsed);
}

/// <summary>Chooses where the panel opens (the "animacoes" module: near the icon, when the system says where it is).</summary>
internal interface IPanelPlacer
{
    /// <summary>
    /// Called on the screen's thread right before the panel is shown. <paramref name="size"/> is the panel in its own
    /// units. Null leaves the place to the app (macOS: under the menu bar; Linux: the window manager).
    /// </summary>
    PixelPoint? Place(Window panel, Size size, bool popup);
}

/// <summary>What a module can do in the running app.</summary>
internal sealed class ModuleHost
{
    private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly Action<string> _command;
    private readonly Action _redress;
    private readonly Func<PanelModel> _current;
    private readonly Action<TimeSpan, TimeSpan>? _setIntervals;

    internal ModuleHost(PanelWindow panel, bool sample, Func<PanelModel> current, Action<string> command, Action redress,
        Action<TimeSpan, TimeSpan>? setIntervals = null)
    {
        Panel = panel;
        Sample = sample;
        _current = current;
        _command = command;
        _redress = redress;
        _setIntervals = setIntervals;
    }

    /// <summary>
    /// The app was opened over a folder of sample data ("--home"): nothing of the user may be read, written, asked or
    /// notified. Every module looks at this before touching a file, a port, a process or the desktop.
    /// </summary>
    public bool Sample { get; }

    /// <summary>The panel's window (events, opacity, position). The panel's drawing is <c>Panel.View</c>.</summary>
    public PanelWindow Panel { get; private set; }

    /// <summary>The latest picture, as the panel shows it.</summary>
    public PanelModel Current => _current();

    /// <summary>settings.json as last read or saved (the same file and the same fields as the Windows app).</summary>
    public AppSettings Settings => Modules.Settings;

    /// <summary>Raised on the screen's thread after settings.json changed through <see cref="ChangeSettings"/>.</summary>
    public event Action? SettingsChanged;

    /// <summary>
    /// The only way a module writes settings.json: the file is read again, <paramref name="change"/> is applied to it,
    /// and it is saved whole without losing unknown JSON keys (so two modules or a newer Windows version never overwrite
    /// each other's fields). False: it could not be saved and nothing changed. With sample data the change stays in
    /// memory. Any thread.
    /// </summary>
    public bool ChangeSettings(Action<AppSettings> change) => ChangeSettings(change, null);

    /// <summary>Same as <see cref="ChangeSettings(Action{AppSettings})"/>, also letting a module update extra JSON keys in settings.json.</summary>
    public bool ChangeSettings(Action<AppSettings> change, Action<JsonObject>? extra)
    {
        lock (Modules.SettingsGate)
        {
            var settings = Sample || HostSystem.ReadOnly ? Modules.Settings : Modules.LoadSettings();
            // What was read: only what this change touched is written over what another program may save meanwhile.
            var before = Modules.Known(settings);
            change(settings);
            if (!Sample && !HostSystem.ReadOnly)
            {
                if (!Modules.SaveSettings(settings, extra, null, before)) return false;
                settings = Modules.SavedSettings(settings);
            }
            Modules.UseSettings(settings);
            if (extra is not null)
            {
                var clone = Modules.ExtraSettings.DeepClone().AsObject();
                extra(clone);
                Modules.UseExtraSettings(clone);
            }
        }
        Post(() =>
        {
            SettingsChanged?.Invoke();
            _redress();
        });
        return true;
    }

    /// <summary>Reads an extra JSON key from settings.json (a key that is not a property on AppSettings), or null.</summary>
    public JsonNode? ExtraSetting(string key)
    {
        lock (Modules.SettingsGate)
            return Modules.ExtraSettings.TryGetPropertyValue(key, out var node) ? node?.DeepClone() : null;
    }

    /// <summary>Adjusts the slow refresh clock of the board (visible vs hidden panel).</summary>
    public void SetRefreshInterval(TimeSpan visible, TimeSpan hidden) => Post(() => _setIntervals?.Invoke(visible, hidden));

    /// <summary>Runs on the screen's thread; an exception goes to error.log, not to the app.</summary>
    public void Post(Action action) => Dispatcher.UIThread.Post(() =>
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Módulo: tarefa de tela", ex); }
    });

    /// <summary>
    /// Shows a window of the module, one per <paramref name="key"/>: asked again while it is open, the open one comes
    /// to the front. The app closes them when it leaves. Screen's thread.
    /// </summary>
    public void ShowWindow(string key, Func<Window> create)
    {
        if (_windows.TryGetValue(key, out var open)) { if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal; open.Activate(); return; }
        var window = create();
        _windows[key] = window;
        window.Closed += (_, _) => _windows.Remove(key);
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// Tells the user something outside the panel. Goes to whoever registered as the notifier (the "avisos" module);
    /// with nobody there, or when it says it could not, a small window of the app. Nothing with sample data. Any thread.
    /// </summary>
    public void Notify(string title, string text)
    {
        if (Sample) return;
        try { if (Modules.Notifier is { } notifier && notifier(title, text)) return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Aviso", ex); }
        Post(() => Kit.Notice(title, text));
    }

    /// <summary>
    /// Takes over one of the app's own commands ("connect": the "Conectar o Claude Code…" entry and the click on the
    /// empty Claude card). The last module to ask keeps it.
    /// </summary>
    public void Handle(string command, Action handler) => Modules.Handlers[command] = handler;

    /// <summary>Runs one of the app's commands: "open", "toggle", "refresh", "collect", "connect", "connection-changed", "autostart", "quit".</summary>
    public void Command(string what) => Post(() => _command(what));

    /// <summary>A card of a module has something new to draw, or became (un)available: the panel is laid out and painted again.</summary>
    public void CardsChanged() => Post(_redress);

    internal void UsePanel(PanelWindow panel) => Panel = panel;

    internal void CloseWindows()
    {
        foreach (var window in _windows.Values.ToArray())
            try { window.Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Encerramento: janela de módulo", ex); }
        _windows.Clear();
    }
}

/// <summary>The modules of this build and what they registered. Found by type: adding a folder is enough.</summary>
internal static class Modules
{
    private static List<Module>? _all;
    internal static readonly object SettingsGate = new();
    internal static readonly Dictionary<string, Action> Handlers = new(StringComparer.Ordinal);

    /// <summary>Every module compiled in, in order.</summary>
    public static IReadOnlyList<Module> All => _all ??= Discover();

    /// <summary>The ones that take part in the running app.</summary>
    public static IEnumerable<Module> Active => All.Where(m => Guard(m, "InApp", () => m.InApp, false));

    public static Module? Find(string id) => All.FirstOrDefault(m => m.Id == id);

    public static ModuleHost? Host { get; private set; }

    /// <summary>settings.json; the defaults until <see cref="UseSettings"/> (the modes without a window never write it).</summary>
    public static AppSettings Settings { get; private set; } = new();

    /// <summary>Extra JSON keys seen in settings.json (preserved on save; also readable by modules).</summary>
    public static JsonObject ExtraSettings { get; private set; } = [];

    /// <summary>Set by the module that animates the panel; null = the panel is still.</summary>
    public static IPanelAnimator? Animator { get; set; }

    /// <summary>Set by the module that places the panel; null = the app's own place.</summary>
    public static IPanelPlacer? Placer { get; set; }

    /// <summary>Set by the module that shows notices (title, text); returns false when it could not show this one.</summary>
    public static Func<string, string, bool>? Notifier { get; set; }

    private static volatile string[] _started = [];

    /// <summary>The ids of the modules whose Start ended well, in order; empty before the app starts and after it stops. Any thread.</summary>
    public static IReadOnlyList<string> StartedIds => Array.AsReadOnly(_started);

    /// <summary>Whether a card is working now, as the panel sees it: a module card that fails here has no halo.</summary>
    internal static Color? HaloOf(ModuleCard card) => EvalGuarded("Cartão de módulo: selo", () => card.Halo, null);

    private static List<Module> Discover()
    {
        var found = new List<Module>();
        foreach (var type in typeof(Modules).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(Module).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) is null) continue;
            try
            {
                if (Activator.CreateInstance(type) is Module module)
                {
                    // Touch Id and Order inside the guard so a broken property cannot break discovery or sorting.
                    _ = module.Id;
                    _ = module.Order;
                    found.Add(module);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"Módulo {type.Name}: não pôde ser criado", ex); }
        }
        return [.. found.OrderBy(m => Guard(m, "Order", () => m.Order, 100)).ThenBy(m => Guard(m, "Id", () => m.Id, ""), StringComparer.Ordinal)];
    }

    internal static void RunGuarded(string where, Action call)
    {
        try { call(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(where, ex); }
    }

    internal static T EvalGuarded<T>(string where, Func<T> call, T otherwise)
    {
        try { return call(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(where, ex); return otherwise; }
    }

    private static T Guard<T>(Module module, string what, Func<T> call, T otherwise)
    {
        try { return call(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string id;
            try { id = module.Id; } catch (Exception) { id = module.GetType().Name; }
            ErrorLog.Write($"Módulo {id}: {what}", ex);
            return otherwise;
        }
    }

    // ---------------------------------------------------------------- settings.json

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static JsonObject ReadRawObject(string path)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                if (JsonNode.Parse(File.ReadAllText(candidate)) is JsonObject obj) return obj;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return [];
    }

    /// <summary>
    /// Reads settings.json. In the read-only modes (sample data, previews, self-test) a broken file is only ignored:
    /// AppSettings.Load would keep a copy of it aside, and those modes write nothing.
    /// </summary>
    public static AppSettings LoadSettings(string? customPath = null)
    {
        var path = customPath ?? Path.Combine(HostSystem.DataDirectory, "settings.json");
        ExtraSettings = ReadRawObject(path);
        if (!HostSystem.ReadOnly) return AppSettings.Load(customPath);
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AppSettings();
    }

    internal static JsonObject Known(AppSettings settings) => JsonSerializer.SerializeToNode(settings, IndentedJson) as JsonObject ?? [];

    /// <summary>The settings as the last save left them on disk (they may have what another program wrote).</summary>
    internal static AppSettings SavedSettings(AppSettings settings)
    {
        try
        {
            if (ExtraSettings.Deserialize<AppSettings>() is not { } saved) return settings;
            saved.CustomPath = settings.CustomPath;
            return saved;
        }
        catch (JsonException) { return settings; }
    }

    /// <summary>
    /// Saves settings.json (through <see cref="SettingsFile"/>: same mode, link followed, .bak of the last good file) while
    /// preserving every unknown JSON key already in the file. With <paramref name="before"/> (what had been read), only
    /// the keys that this change touched are written, over whatever the file has now; a file that changes during the save
    /// is read again, a few times.
    /// </summary>
    public static bool SaveSettings(AppSettings settings, Action<JsonObject>? extra = null, string? customPath = null, JsonObject? before = null)
    {
        if (AppSettings.SaveOverrideForTests is { } hook && !hook(settings)) return false;
        try
        {
            var path = customPath ?? settings.CustomPath ?? Path.Combine(HostSystem.DataDirectory, "settings.json");
            if (Path.GetDirectoryName(path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            var known = Known(settings);
            for (var attempt = 1; ; attempt++)
            {
                JsonObject root = [];
                var sound = false;
                var done = SettingsFile.Commit(path, text =>
                {
                    sound = Parse(text) is not null;
                    root = Parse(text) ?? ReadRawObject(path + ".bak");
                    foreach (var pair in known)
                        if (before is null || !root.ContainsKey(pair.Key) || !before.TryGetPropertyValue(pair.Key, out var was) || !JsonNode.DeepEquals(was, pair.Value))
                            root[pair.Key] = pair.Value?.DeepClone();
                    extra?.Invoke(root);
                    return SettingsFile.Edit.To(root.ToJsonString(IndentedJson));
                }, (bytes, mode) =>
                {
                    // A broken file never takes the place of the last good copy.
                    if (sound) SettingsFile.Replace(path + ".bak", bytes, mode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite));
                    return null;
                });
                if (done.State == SettingsFile.State.Changed && attempt < 4) continue;
                if (done.State != SettingsFile.State.Done && done.State != SettingsFile.State.ChangedAfter) return false;
                ExtraSettings = root;
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or JsonException)
        {
            return false;
        }

        static JsonObject? Parse(string? text)
        {
            try { return text is null ? null : JsonNode.Parse(text) as JsonObject; }
            catch (JsonException) { return null; }
        }
    }

    public static void UseSettings(AppSettings settings) => Settings = settings;

    internal static void UseExtraSettings(JsonObject extra) => ExtraSettings = extra;

    // ---------------------------------------------------------------- the running app

    internal static void Start(ModuleHost host, IEnumerable<Module>? modules = null)
    {
        Host = host;
        _started = [];
        foreach (var module in (modules ?? Active).ToArray())
            Guard(module, "início", () =>
            {
                module.Start(host);
                _started = [.. _started, module.Id];
                return 0;
            }, 0);
    }

    private static int _gathering;

    /// <summary>Hands the new picture to every module; a gathering that arrives while the last one is still being looked at is skipped.</summary>
    internal static void OnModel(PanelModel model)
    {
        if (Host is null || Interlocked.Exchange(ref _gathering, 1) != 0) return;
        try { foreach (var module in Active.ToArray()) Guard(module, "leitura", () => { module.OnModel(model); return 0; }, 0); }
        finally { Volatile.Write(ref _gathering, 0); }
    }

    internal static void Stop(IEnumerable<Module>? modules = null)
    {
        _started = [];
        foreach (var module in (modules ?? Active).ToArray()) Guard(module, "encerramento", () => { module.Stop(); return 0; }, 0);
        Host?.CloseWindows();
        Host = null;
        Animator = null;
        Placer = null;
        Notifier = null;
        Handlers.Clear();
    }

    /// <summary>True when a module took the command over and ran it.</summary>
    internal static bool TryHandle(string command)
    {
        if (!Handlers.TryGetValue(command, out var handler)) return false;
        try { handler(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"Módulo: comando {command}", ex); }
        return true;
    }

    public static IReadOnlyList<ModuleMenuItem> MenuItems() =>
        [.. Active.SelectMany(m => Guard(m, "menu", () => m.MenuItems().ToArray(), []))];

    public static IReadOnlyList<ModuleCard> Cards(IEnumerable<Module>? modules = null) =>
        [.. (modules ?? Active).SelectMany(m => Guard(m, "cartões", () => m.Cards().ToArray(), []))];

    /// <summary>The picture with the cards on screen worked out: the modules' cards added, the user's order and hidden list applied.</summary>
    public static PanelModel Dress(PanelModel model, IReadOnlyList<ModuleCard>? extras = null) =>
        model with { Cards = PanelLayout.Arrange(model.Agents, extras ?? Cards(), Settings.CardOrder, Settings.HiddenCards) };

    /// <summary>A file of a module's "recursos" folder (embedded as "modulo.&lt;id&gt;.&lt;arquivo&gt;"), or null.</summary>
    public static Stream? Resource(string id, string file) => Images.Resource($"modulo.{id}.{file}");

    public static string? ResourceText(string id, string file) => Images.Text($"modulo.{id}.{file}");
}

/// <summary>
/// Which cards are on screen and in which order, by the same rule as the Windows app (CardCatalog): the saved order
/// first, then what it does not mention; hidden cards out; and never an empty screen (with everything hidden,
/// everything shows). A card of a module that the catalog does not know goes after the others and cannot be hidden.
/// </summary>
internal static class PanelLayout
{
    public static IReadOnlyList<PanelCard> Arrange(IReadOnlyList<AgentStatus> agents, IReadOnlyList<ModuleCard> extras,
        IEnumerable<string>? order, IEnumerable<string>? hidden)
    {
        var cards = new Dictionary<string, PanelCard>(StringComparer.Ordinal);
        foreach (var agent in agents) cards.TryAdd(agent.Id, new PanelCard(agent.Id, agent, null));
        foreach (var extra in extras)
        {
            string? id;
            bool available;
            try { id = extra.Id; available = extra.Available; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write($"Cartão {extra.GetType().Name}", ex); continue; }
            if (available && !string.IsNullOrWhiteSpace(id)) cards.TryAdd(id, new PanelCard(id, null, extra));
        }
        var known = CardCatalog.Normalize(order).Where(cards.ContainsKey).ToList();
        var shown = CardCatalog.EffectiveVisibleIds(known, hidden);
        var result = shown.Select(id => cards[id]).ToList();
        result.AddRange(cards.Values.Where(c => !CardCatalog.All.Contains(c.Id)));
        // A tool the catalog does not know yet and nothing else: the panel still shows what was read.
        return result.Count > 0 ? result : [.. cards.Values];
    }
}

/// <summary>What a module is given to build the window of its preview.</summary>
/// <param name="Model">The picture of the sample folder (or of the user's files, read without changing anything).</param>
/// <param name="Scale">Pixels per unit of the PNG.</param>
/// <param name="Variant">"--variante nome": which of the module's states to show (null = the main one).</param>
/// <param name="Home">The folder of "--home", when given.</param>
internal sealed record ModulePreview(PanelModel Model, double Scale, string? Variant, string? Home);

/// <summary>What a module is given to check itself in "--selftest".</summary>
internal sealed class ModuleChecks
{
    private readonly string _id;
    private readonly Action<string, bool, string?> _check;

    internal ModuleChecks(string id, Action<string, bool, string?> check, string work, PanelModel? sample)
    {
        _id = id;
        _check = check;
        Work = work;
        Sample = sample;
    }

    /// <summary>An empty folder made for this run and removed after it: the only place a check may write.</summary>
    public string Work { get; }

    /// <summary>The picture of the sample folder given to "--selftest --home", or null without it.</summary>
    public PanelModel? Sample { get; }

    /// <summary>One line of the report: "OK módulo: nome" or "FAIL módulo: nome — detalhe".</summary>
    public void Check(string name, bool ok, string? detail = null) => _check($"{_id}: {name}", ok, detail);

    /// <summary>A window rendered in memory (no screen), at <paramref name="scale"/> pixels per unit. The window is closed.</summary>
    public Bitmap Picture(Window window, double scale = 1) => Offscreen.Capture(window, scale).Picture;

    /// <summary>
    /// Opens the window in memory on a screen with this usable height and checks the rule of <see cref="KitWindow"/>:
    /// inside the usable area, footer in view, and the end of the body reachable by scrolling.
    /// </summary>
    public void FitsShortScreen(string name, Func<KitWindow> create, double usableHeight)
    {
        Offscreen.Start();
        var before = KitWindow.UsableHeightOverride;
        KitWindow? window = null;
        try
        {
            KitWindow.UsableHeightOverride = usableHeight;
            window = create();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var limit = KitWindow.ComputeMaxHeight(usableHeight);
            var height = window.ClientSize.Height;
            var scroll = window.BodyScroll;
            var foot = window.Footer.TranslatePoint(new Point(0, window.Footer.Bounds.Height), window);
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            var end = window.Body.TranslatePoint(new Point(0, window.Body.Bounds.Height), window);
            var bottom = scroll.TranslatePoint(new Point(0, scroll.Bounds.Height), window);
            Check(string.Create(CultureInfo.InvariantCulture, $"{name}: em tela com {usableHeight} px úteis cabe, rola até o fim e mantém o rodapé visível"),
                height <= limit + 0.5 && scroll.Extent.Height > scroll.Viewport.Height + 1 &&
                window.Footer.Bounds.Height > 0 && foot is { } f && f.Y <= height + 0.5 &&
                end is { } e && bottom is { } b && e.Y <= b.Y + 0.5 && b.Y < f.Y,
                $"altura={height} limite={limit} corpo={scroll.Extent.Height}/{scroll.Viewport.Height} rodapé={foot} fim={end} base={bottom}");
        }
        finally
        {
            KitWindow.UsableHeightOverride = before;
            window?.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>The panel painted with this picture and these cards of a module.</summary>
    public Bitmap Panel(PanelModel model, IReadOnlyList<ModuleCard> extras, double scale = 1) =>
        Offscreen.Paint(Modules.Dress(model, extras), new PanelState(), scale);

    /// <summary>How many different colours a picture has (a blank or failed drawing has one or two).</summary>
    public int Colours(Bitmap picture) => Offscreen.Colours(picture);
}

/// <summary>
/// "--preview-modulo &lt;id&gt; arquivo.png [--home pasta] [--scale 1|1.5|2] [--variante nome] [--agora data]": what one
/// module shows, rendered to a PNG without a window on the desktop. "--modulos" lists the modules of the build.
/// </summary>
internal static class ModulePreviewMode
{
    public static int List()
    {
        foreach (var module in Modules.All)
            Console.WriteLine($"{module.Id}\t{module.Name}\t{(module.InApp ? "no app" : "fora do app (só prévia e autoteste)")}");
        if (Modules.All.Count == 0) Console.WriteLine("(nenhum módulo nesta compilação)");
        return 0;
    }

    public static int Run(string id, string png, string? home, double scale, DateTimeOffset? clock, string? variant)
    {
        if (Modules.Find(id) is not { } module)
        {
            Console.Error.WriteLine($"Não há módulo \"{id}\" nesta compilação. Há: {(Modules.All.Count == 0 ? "nenhum" : string.Join(", ", Modules.All.Select(m => m.Id)))}");
            return 2;
        }
        // Read before Avalonia takes this thread, and off it; from here on nothing of the user is written.
        var folder = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var model = Task.Run(() => Board.SampleAsync(folder, clock)).GetAwaiter().GetResult();
        Offscreen.Start();
        Modules.UseSettings(Modules.LoadSettings());

        var what = "janela do módulo";
        var window = module.PreviewWindow(new ModulePreview(model, scale, variant, home));
        if (window is null)
        {
            var cards = Modules.Cards([module]);
            if (cards.Count == 0)
            {
                Console.Error.WriteLine($"O módulo \"{id}\" não tem prévia" + (variant is null ? "" : $" para a variante \"{variant}\"") + ": nem janela (PreviewWindow) nem cartão.");
                return 2;
            }
            what = "painel com o cartão do módulo";
            var dressed = Modules.Dress(model, cards);
            window = new Window
            {
                Content = new PanelView { Model = dressed }, SizeToContent = SizeToContent.WidthAndHeight,
                WindowDecorations = WindowDecorations.None, Background = Look.Brush(Look.Bg)
            };
        }

        var (captured, how) = Offscreen.Capture(window, scale);
        using var picture = captured;
        var path = Path.GetFullPath(png);
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        picture.Save(path, PngBitmapEncoderOptions.Default);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"previa-modulo: {path} · {picture.PixelSize.Width}x{picture.PixelSize.Height} · escala {scale} · {id}{(variant is null ? "" : " (" + variant + ")")} · {what} · {how} · {Offscreen.Colours(picture)} cores"));
        return 0;
    }
}
