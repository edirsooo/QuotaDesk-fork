using System.Text.Json.Nodes;
using AIUsageMonitor;
using Avalonia.Media;

namespace QuotaDesk.Desktop.Modulos.Configuracoes;

internal sealed record CardEntry(string Id, string DisplayName, Color Accent);

/// <summary>
/// Connects <see cref="ConfiguracoesWindow"/> to either the live <see cref="ModuleHost"/>, an in-memory preview,
/// or a controlled test harness (never touching user files or system autostart in tests and previews).
/// </summary>
internal interface ISettingsBackend
{
    AppSettings Settings { get; }
    bool IsReadOnly { get; }
    bool IsPopupMode { get; }
    bool HasPcModule { get; }
    bool AutostartSupported { get; }
    bool AutostartEnabled { get; }
    string? AutostartHint { get; }
    IReadOnlyList<CardEntry> AvailableCards();
    (int VisibleSeconds, int HiddenSeconds) Intervals();
    bool ChangeSettings(Action<AppSettings> change, Action<JsonObject>? extra = null);
    /// <summary>
    /// Does a saving and says how it went, on the screen's thread. The live one does it off that thread, in the order of
    /// the clicks; the in-memory ones (previews, checks) answer at once.
    /// </summary>
    void Run<T>(Func<T> work, T failed, Action<T> done);
    void ApplyIntervals(int visibleSeconds, int hiddenSeconds);
    bool SetAutostart(bool on, out string? problem);
    void Warn(string title, string message);
    event Action? ExternalChanged;
    void Detach();
}

/// <summary>Live backend wired to <see cref="ModuleHost"/> and <see cref="Autostart"/>.</summary>
internal sealed class LiveSettingsBackend : ISettingsBackend
{
    private static readonly Color PcAccent = Look.Rgb(0, 208, 226);
    private readonly ModuleHost _host;
    private readonly Action _onHostSettingsChanged;

    public event Action? ExternalChanged;

    /// <param name="atStart">The intervals read when the app started, for when the settings are being saved right now.</param>
    public LiveSettingsBackend(ModuleHost host, (int Visible, int Hidden)? atStart = null)
    {
        _host = host;
        _onHostSettingsChanged = () => ExternalChanged?.Invoke();
        _host.SettingsChanged += _onHostSettingsChanged;
        _intervals = new Pace(atStart?.Visible ?? SettingsRules.DefaultVisibleSeconds, atStart?.Hidden ?? SettingsRules.DefaultHiddenSeconds);
        // The start with the system is a file: looked at off the screen's thread, the box follows when the answer comes.
        if (AutostartSupported) Autostart.Look(_ => ExternalChanged?.Invoke());
    }

    public AppSettings Settings => _host.Settings;
    public bool IsReadOnly => _host.Sample || HostSystem.ReadOnly;
    public bool IsPopupMode => _host.Panel.View.State.ShowClose;
    public bool HasPcModule => FindPcCard() is not null;
    public bool AutostartSupported => !IsReadOnly && Autostart.Available;
    public bool AutostartEnabled => !IsReadOnly && Autostart.Known;

    public string? AutostartHint => ResolveAutostartHint(IsReadOnly, Autostart.Supported);

    internal static string ResolveAutostartHint(bool readOnly, bool supported) =>
        readOnly ? "Desativado no modo de exemplo (--home) para não alterar o sistema." :
        !supported ? "Neste sistema o início automático não é configurado por esta janela." :
        "Abre o QuotaDesk ao entrar na sessão, sem mostrar o painel.";

    public IReadOnlyList<CardEntry> AvailableCards()
    {
        var found = new Dictionary<string, CardEntry>(StringComparer.Ordinal);
        var agents = _host.Current.Agents;
        if (agents.Count > 0)
        {
            foreach (var agent in agents)
                if (CardCatalog.All.Contains(agent.Id))
                    found.TryAdd(agent.Id, new CardEntry(agent.Id, SettingsRules.CardDisplayName(agent.Id, Settings.PcName), Look.Accent(agent.Id)));
        }
        else
        {
            foreach (var id in new[] { "codex", "claude", "antigravity" })
                found.TryAdd(id, new CardEntry(id, SettingsRules.CardDisplayName(id, Settings.PcName), Look.Accent(id)));
        }

        foreach (var extra in Modules.Cards())
        {
            var id = Modules.EvalGuarded("Configurações: id do cartão", () => extra.Id, "");
            if (!CardCatalog.All.Contains(id)) continue;
            var available = Modules.EvalGuarded($"Configurações: disponibilidade de {id}", () => extra.Available, false);
            if (!available) continue;
            var name = Modules.EvalGuarded($"Configurações: nome de {id}", () => extra.Name, "");
            var accent = Modules.EvalGuarded($"Configurações: cor de {id}", () => extra.Accent, id == "pc" ? PcAccent : Look.Accent(id));
            found.TryAdd(id, new CardEntry(id, SettingsRules.CardDisplayName(id, Settings.PcName, name), accent));
        }

        return [.. found.Values];
    }

    private sealed record Pace(int Visible, int Hidden);
    private volatile Pace _intervals;

    private Pace ReadPace()
    {
        var (visible, hidden) = SettingsRules.ReadIntervals(_host.ExtraSetting);
        return _intervals = new Pace(visible, hidden);
    }

    /// <summary>
    /// The lock of the settings is held while a file is read and written: the screen asks for it only if it is free.
    /// With a saving on its way the last known numbers stay, and the saving's own notice brings the new ones.
    /// </summary>
    public (int VisibleSeconds, int HiddenSeconds) Intervals()
    {
        var known = _intervals;
        if (Monitor.TryEnter(Modules.SettingsGate))
            try { known = ReadPace(); }
            finally { Monitor.Exit(Modules.SettingsGate); }
        return (known.Visible, known.Hidden);
    }

    public void Run<T>(Func<T> work, T failed, Action<T> done)
    {
        // Sample data lives in memory only, and in the screen's thread.
        if (IsReadOnly) done(work());
        else RunLive(work, failed, done);
    }

    internal void RunLiveForTests(Func<bool> work) => RunLive(work, false, _ => { });

    private static void RunLive<T>(Func<T> work, T failed, Action<T> done)
    {
        SlowWork.Shared.Run("Configurações: gravação", work, failed, done);
    }

    public bool ChangeSettings(Action<AppSettings> change, Action<JsonObject>? extra = null)
    {
        if (!_host.ChangeSettings(change, extra)) return false;
        ReadPace();   // on the thread that saved, which may wait for the lock
        return true;
    }

    public void ApplyIntervals(int visibleSeconds, int hiddenSeconds) =>
        _host.SetRefreshInterval(TimeSpan.FromSeconds(visibleSeconds), TimeSpan.FromSeconds(hiddenSeconds));

    public bool SetAutostart(bool on, out string? problem)
    {
        if (IsReadOnly)
        {
            problem = "No modo de exemplo (--home) o início automático não é alterado.";
            return false;
        }
        if (!Autostart.Set(on, out problem)) return false;
        _host.CardsChanged();
        return true;
    }

    public void Warn(string title, string message) => _host.Post(() => Kit.Notice(title, message));

    public void Detach() => _host.SettingsChanged -= _onHostSettingsChanged;

    private static ModuleCard? FindPcCard()
    {
        foreach (var card in Modules.Cards())
            if (Modules.EvalGuarded("Configurações: cartão pc", () => card.Id == "pc", false))
                return card;
        return null;
    }
}

/// <summary>
/// Read-only in-memory backend for "--preview-modulo configuracoes". Never touches settings.json or Autostart.
/// </summary>
internal sealed class PreviewSettingsBackend : ISettingsBackend
{
    private static readonly Color PcAccent = Look.Rgb(0, 208, 226);
    private readonly List<CardEntry> _baseCards;
    private int _visibleSeconds;
    private int _hiddenSeconds;

    public AppSettings Settings { get; }
    public bool IsReadOnly => true;
    public bool IsPopupMode => true;
    public bool HasPcModule { get; }
    // The picture shows what the app shows on macOS and Linux (the same text, the box enabled); nothing is changed.
    public bool AutostartSupported => true;
    public bool AutostartEnabled => false;
    public string? AutostartHint => LiveSettingsBackend.ResolveAutostartHint(readOnly: false, supported: true);
    public event Action? ExternalChanged { add { } remove { } }

    public PreviewSettingsBackend(PanelModel? model, bool withPcCard, AppSettings? settings = null,
        int visibleSeconds = SettingsRules.DefaultVisibleSeconds, int hiddenSeconds = SettingsRules.DefaultHiddenSeconds)
    {
        Settings = settings ?? new AppSettings();
        HasPcModule = withPcCard;
        _visibleSeconds = SettingsRules.ClampVisibleSeconds(visibleSeconds);
        _hiddenSeconds = SettingsRules.ClampHiddenSeconds(hiddenSeconds);
        _baseCards = [];

        if (model is { Agents.Count: > 0 })
        {
            foreach (var agent in model.Agents)
                if (CardCatalog.All.Contains(agent.Id))
                    _baseCards.Add(new CardEntry(agent.Id, SettingsRules.CardDisplayName(agent.Id, Settings.PcName), Look.Accent(agent.Id)));
        }
        if (_baseCards.Count == 0)
        {
            foreach (var id in new[] { "codex", "claude", "antigravity" })
                _baseCards.Add(new CardEntry(id, SettingsRules.CardDisplayName(id, Settings.PcName), Look.Accent(id)));
        }
    }

    public IReadOnlyList<CardEntry> AvailableCards()
    {
        if (!HasPcModule || !Settings.PcMonitor) return _baseCards;
        var list = new List<CardEntry>(_baseCards.Count + 1);
        list.AddRange(_baseCards);
        list.Add(new CardEntry("pc", SettingsRules.CardDisplayName("pc", Settings.PcName), PcAccent));
        return list;
    }

    public (int VisibleSeconds, int HiddenSeconds) Intervals() => (_visibleSeconds, _hiddenSeconds);

    public bool ChangeSettings(Action<AppSettings> change, Action<JsonObject>? extra = null)
    {
        change(Settings);
        if (extra is not null)
        {
            var obj = new JsonObject { [SettingsRules.VisibleIntervalKey] = _visibleSeconds, [SettingsRules.HiddenIntervalKey] = _hiddenSeconds };
            extra(obj);
            (_visibleSeconds, _hiddenSeconds) = SettingsRules.ReadIntervals(k => obj.TryGetPropertyValue(k, out var n) ? n : null);
        }
        return true;
    }

    public void Run<T>(Func<T> work, T failed, Action<T> done) => done(work());

    public void ApplyIntervals(int visibleSeconds, int hiddenSeconds) { }

    public bool SetAutostart(bool on, out string? problem)
    {
        problem = "Prévia não altera o início automático.";
        return false;
    }

    public void Warn(string title, string message) { }

    public void Detach() { }
}
