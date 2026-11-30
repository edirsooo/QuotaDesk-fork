using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AIUsageMonitor;

/// <summary>
/// The sound of the open panel, in two channels:
/// - music: a playlist (the two lo-fi tracks and the eight game tracks), shuffled once per round, with
///   "next track" and a choice of collection;
/// - effects: small sounds for what the characters do (a burst of typing, a yawn, the alarm clock, the pen, a meow,
///   the jingle of a finished task). Only where there are characters: never in the Moderno style nor with only the
///   cards, and they can be switched off on their own.
/// It plays while the panel or any other QuotaDesk window (settings, routine, cleanup…) is on screen and the speaker
/// button is on; with nothing of QuotaDesk open it fades out.
/// Playback is Windows' own MCI player reading mp3 files copied next to the app's data (each file only when first
/// played): no audio library, nothing decoded into memory. Everything here runs on the UI thread.
/// </summary>
internal static class PanelSound
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern int mciSendString(string command, StringBuilder? result, int size, IntPtr window);

    /// <summary>Loudness of each sound at the default volume, on MCI's 0–1000 scale. The music stays well under the effects' peaks.</summary>
    private static readonly Dictionary<string, int> Levels = new(StringComparer.Ordinal)
    {
        ["music"] = 230, ["keys"] = 120, ["pen"] = 130, ["yawn"] = 150, ["alarm"] = 210, ["meow"] = 150, ["done"] = 230,
    };

    /// <summary>A piece of music: file name (without .mp3), title shown, and its collection ("lofi" or "game").</summary>
    internal readonly record struct Track(string File, string Title, string Set);

    /// <summary>All the music. The game tracks came from the game set, re-encoded at 112 kbps with the lo-fi loudness.</summary>
    internal static readonly Track[] Catalog =
    [
        new("lofi-a", "Lo-fi 1", "lofi"),
        new("lofi-b", "Lo-fi 2", "lofi"),
        new("arcade-rush", "Arcade Rush", "game"),
        new("boss-battle-groove", "Boss Battle Groove", "game"),
        new("bossa-em-16-bit", "Bossa em 16-bit", "game"),
        new("forest-village-loop", "Forest Village", "game"),
        new("game-loop", "Game Loop", "game"),
        new("open-field-at-sunrise", "Open Field at Sunrise", "game"),
        new("save-point-inn", "Save Point Inn", "game"),
        new("save-room-loop", "Save Room", "game"),
    ];

    /// <summary>The collections the user picks from: id and label.</summary>
    internal static readonly (string Id, string Label)[] Sets = [("all", "Todas as músicas"), ("lofi", "Só lo-fi"), ("game", "Só trilhas de jogo")];

    private static readonly string[] EffectFiles = ["keys-1", "keys-2", "keys-3", "yawn-1", "yawn-2", "alarm", "pen-1", "pen-2", "meow-1", "meow-2", "meow-3", "done"];

    private static readonly HashSet<string> Open = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> LastPose = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, long> NextAt = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (bool Moving, int Count)> Cats = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Ready = new(StringComparer.Ordinal);   // files already in the data folder
    private static System.Windows.Forms.Timer? _timer;
    private static string? _folder;
    private static bool _enabled = true, _effects = true, _visible, _configured, _failed, _musicOpen, _musicPlaying;
    private static readonly HashSet<Form> Windows = [];
    private static int _master = 50, _effectsVolume = 50;
    private static bool _music = true, _repeat, _heldMusic, _heldEffects;
    private static (bool Enabled, bool Music, bool Effects)? _before;   // what was saved before something was switched on in the Central
    private static string _set = "all";
    private static readonly List<int> Queue = [];
    private static int _current = -1;
    private static float _fade;        // 0..1, what the music is at right now
    private static long _lastEffect, _lastPoll;
    private static bool _wake;         // the user just asked to hear: a mixer line at zero comes back once
    private static AppVolume.State _mixer;

    /// <summary>The music plays, but Windows' volume mixer has QuotaDesk at zero.</summary>
    public static bool MixerSilent => Playing && _mixer == AppVolume.State.Silent;

    /// <summary>
    /// An explicit request to hear something (a switch, a level, a track): a failure from before is tried again and the
    /// mixer's line, if it is at zero, comes back. The music starting by itself never changes the mixer.
    /// </summary>
    private static void Ask()
    {
        if (!_configured) { _failed = false; return; }
        (_failed, _wake) = (false, true);
        if (_misses >= 3) (_misses, _lastEffect) = (0, 0);
    }

    /// <summary>The mixer's line back, asked for in the notice.</summary>
    public static void Unsilence() { Ask(); Apply(); Changed?.Invoke(); }

    /// <summary>Raised on any change worth repainting: a preference, the Central's wait, the track playing.</summary>
    public static event Action? Changed;

    /// <summary>Something shown by the mixer changed outside this class (Habblaud's sound): repaint, save nothing.</summary>
    internal static void Repaint() => Changed?.Invoke();

    /// <summary>Raised only when a preference changed (on/off, volume, effects, collection): the moment to save.</summary>
    public static event Action? Persist;

    private static void Preference() { Changed?.Invoke(); Persist?.Invoke(); }

    /// <summary>The speaker button: everything at once. The music and the effects also have their own switches.</summary>
    public static bool Enabled
    {
        get => _enabled;
        set { if (_enabled == value) return; _enabled = value; Apply(); Preference(); }
    }

    /// <summary>The music, switched apart from the effects.</summary>
    public static bool Music
    {
        get => _music;
        set { if (_music == value) return; _music = value; Apply(); Preference(); }
    }

    /// <summary>The characters' effects, switched apart from the music (on by default).</summary>
    public static bool Effects
    {
        get => _effects;
        set { if (_effects == value) return; _effects = value; if (!value) StopEffects(); Preference(); }
    }

    /// <summary>
    /// True when there are characters on screen to make the effects: the Escritório style with its rooms. The app sets
    /// it when the style or "only the cards" changes; false stops any effect already playing.
    /// </summary>
    public static bool Rooms
    {
        get => _rooms;
        set { if (_rooms == value) return; _rooms = value; if (!value) StopEffects(); Changed?.Invoke(); }
    }
    private static bool _rooms = true;

    /// <summary>Effects can play now: switched on and there are characters.</summary>
    public static bool EffectsOn => _effects && _rooms;

    /// <summary>The collection playing: "all", "lofi" or "game".</summary>
    public static string Set
    {
        get => _set;
        set
        {
            var id = Sets.Any(s => s.Id == value) ? value : "all";
            if (_set == id) return;
            _set = id;
            Queue.Clear();
            // A track outside the new collection gives way to one inside it at once.
            if (_current >= 0 && !InSet(Catalog[_current]) && _musicOpen) Next(); else Changed?.Invoke();
            Persist?.Invoke();
        }
    }

    private static bool InSet(Track t) => _set == "all" || t.Set == _set;

    /// <summary>The track that just played starts again when it ends, instead of the next one.</summary>
    public static bool Repeat
    {
        get => _repeat;
        set { if (_repeat == value) return; _repeat = value; Preference(); }
    }

    /// <summary>Index in <see cref="Catalog"/> of the track playing (or about to), -1 before the first.</summary>
    public static int Current => _current;

    /// <summary>Title of the track playing (or about to), null before the first.</summary>
    public static string? NowPlaying => _current >= 0 ? Catalog[_current].Title : null;

    /// <summary>The label of a collection.</summary>
    public static string SetLabel(string id) => Sets.FirstOrDefault(s => s.Id == id).Label ?? Sets[0].Label;

    /// <summary>
    /// The Central is open: the sound waits. Nothing is saved (the speaker setting stays as the user left it), and
    /// the wait ends when the Central closes or when the user asks for the sound there or on the panel's speaker.
    /// </summary>
    public static bool Held
    {
        get => _heldMusic && _heldEffects;
        set
        {
            _before = null;
            if (_heldMusic == value && _heldEffects == value) return;
            (_heldMusic, _heldEffects) = (value, value);
            Apply();
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The music's switch in the mixer. On: it plays now, whatever was holding it (the speaker off, the Central open),
    /// and only it: effects that were silent stay silent. Off with <paramref name="hold"/> (the Central) only waits, and
    /// what had been off before it was switched on there goes back to off.
    /// </summary>
    public static void SwitchMusic(bool on, bool hold)
    {
        if (on)
        {
            Ask();
            Remember(hold);
            if (!_enabled) { if (hold) _heldEffects = true; else if (_rooms) _effects = false; }
            _heldMusic = false;
            (_music, _enabled) = (true, true);
        }
        else if (hold) { _heldMusic = true; if (_before is { } b) _music = b.Music; GiveBack(); }
        else (_music, _heldMusic, _before) = (false, false, null);
        Apply();
        Preference();
    }

    /// <summary>The effects' switch in the mixer, by the same rules.</summary>
    public static void SwitchEffects(bool on, bool hold)
    {
        if (on)
        {
            Ask();
            Remember(hold);
            if (!_enabled) { if (hold) _heldMusic = true; else _music = false; }
            _heldEffects = false;
            (_effects, _enabled) = (true, true);
        }
        else if (hold) { _heldEffects = true; if (_before is { } b) _effects = b.Effects; GiveBack(); }
        else { (_effects, _heldEffects, _before) = (false, false, null); StopEffects(); }
        Apply();
        Preference();
        if (on) SampleEffect();
    }

    private static void Remember(bool hold) { if (hold) _before ??= (_enabled, _music, _effects); else _before = null; }

    /// <summary>All silent again in the Central: the settings are the ones from before it was asked to play there.</summary>
    private static void GiveBack()
    {
        if (Audible || _before is not { } b) return;
        (_enabled, _music, _effects) = b;
        (_heldMusic, _heldEffects, _before) = (true, true, null);
    }

    /// <summary>The speaker pressed on the panel: silence for everything, or everything back.</summary>
    public static void ToggleAll()
    {
        _before = null;
        if (Audible) { Enabled = false; return; }
        Ask();
        (_heldMusic, _heldEffects) = (false, false);
        if (!_music && !EffectsOn) _music = true;
        _enabled = true;
        Apply();
        Preference();
    }

    /// <summary>0–100; 50 is the level the sounds were balanced for.</summary>
    public static int Volume
    {
        get => _master;
        set
        {
            var clamped = Math.Clamp(value, 5, 100);
            if (_master == clamped) return;
            _master = clamped;
            if (_musicOpen) SetVolume("qd_music", Levels["music"] * _fade, _master);
            if (MixerSilent) { Ask(); Apply(); }
            Preference();
        }
    }

    /// <summary>The effects' own level, 5–100, so they can be balanced against the music.</summary>
    public static int EffectsVolume
    {
        get => _effectsVolume;
        set
        {
            var clamped = Math.Clamp(value, 5, 100);
            if (_effectsVolume == clamped) return;
            _effectsVolume = clamped;
            foreach (var alias in Open) SetVolume(alias, Levels[KindOf(alias)], clamped);
            Preference();
        }
    }

    private static string KindOf(string alias) => alias.Split('_')[1];

    /// <summary>Settings at startup: no event, nothing played.</summary>
    /// <param name="effectsVolume">Null for settings saved before the two levels: the effects keep the one there was.</param>
    public static void Configure(bool enabled, int volume, bool effects = true, string? set = null, bool music = true, int? effectsVolume = null, bool repeat = false)
    {
        (_enabled, _master, _effects, _configured) = (enabled, Math.Clamp(volume, 5, 100), effects, true);
        (_music, _effectsVolume, _repeat) = (music, Math.Clamp(effectsVolume ?? volume, 5, 100), repeat);
        _set = Sets.Any(s => s.Id == set) ? set! : "all";
    }

    /// <summary>
    /// A secondary window of QuotaDesk was shown, hidden or closed. While one is open the music goes on, even with the
    /// panel itself hidden (the routine opened from the side bar, settings from the tray).
    /// </summary>
    public static void Window(Form window, bool open)
    {
        var before = Windows.Count > 0;
        if (open) Windows.Add(window); else Windows.Remove(window);
        if (before != Windows.Count > 0) Apply();
    }

    /// <summary>True while something of QuotaDesk is on screen (the hidden panel must not close the players then).</summary>
    public static bool Wanted => _visible || Windows.Count > 0;

    /// <summary>A goal was reached in the routine window: the jingle, where the effects are on.</summary>
    public static void Celebrate()
    {
        if (EffectsRunning && Prepare()) Effect("done", "done", force: true);
    }

    /// <summary>The panel came on screen or left it.</summary>
    public static void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        Apply();
    }

    // Only the real app plays: the preview and test modes never call Configure, so their windows stay silent.
    private static bool Running => _configured && Playing && Wanted;
    private static bool EffectsRunning => _configured && EffectsLive && Wanted;

    /// <summary>True when the music is actually on (not paused, not waiting for the Central, not failed).</summary>
    public static bool Playing => _enabled && _music && !_heldMusic && !_failed;

    /// <summary>True when the characters may be heard: on, with characters, not waiting for the Central.</summary>
    public static bool EffectsLive => _enabled && EffectsOn && !_heldEffects;

    /// <summary>Something can be heard: what the speaker's icon shows.</summary>
    public static bool Audible => Playing || EffectsLive;

    private static void Apply()
    {
        if (_failed) { _timer?.Stop(); return; }
        if (Running && !Prepare()) { _failed = true; return; }
        if (_timer is null)
        {
            if (!Running) return;
            _timer = new System.Windows.Forms.Timer { Interval = 80 };
            _timer.Tick += (_, _) => Tick();
        }
        _timer.Interval = 80;
        _timer.Start();
    }

    /// <summary>Fades the music toward where it should be, starts the next track when one ends, and rests when silent.</summary>
    private static void Tick()
    {
        var target = Running ? 1f : 0f;
        if (Running && !_musicPlaying) StartTrack();
        if (_wake && (_musicPlaying || EffectsLive) && AppVolume.Restore() is var woken and not AppVolume.State.Unknown) { _wake = false; Mixer(woken); }
        if (Math.Abs(_fade - target) > 0.001f)
        {
            // About 1.6 s in, 0.9 s out.
            _fade = target > _fade ? Math.Min(target, _fade + 0.05f) : Math.Max(target, _fade - 0.09f);
            if (_musicOpen) SetVolume("qd_music", Levels["music"] * _fade, _master);
            return;
        }
        if (!Running)
        {
            if (_musicPlaying) { Send("pause qd_music"); _musicPlaying = false; }
            _timer?.Stop();
            return;
        }
        _timer!.Interval = 1000;
        if (Environment.TickCount64 - _lastPoll < 2500) return;
        _lastPoll = Environment.TickCount64;
        Mixer(AppVolume.Read());
        if (Status("qd_music") == "stopped") { _musicPlaying = false; CloseMusic(); if (_repeat && _current >= 0) Queue.Insert(0, _current); StartTrack(); }
    }

    private static void Mixer(AppVolume.State now)
    {
        if (_mixer == now) return;
        _mixer = now;
        Changed?.Invoke();
    }

    /// <summary>The next track of the round; a new round is shuffled without repeating the last one at the turn.</summary>
    private static int Pick()
    {
        if (Queue.Count == 0)
        {
            var pool = Enumerable.Range(0, Catalog.Length).Where(i => InSet(Catalog[i])).ToList();
            for (var i = pool.Count - 1; i > 0; i--) { var j = Random.Shared.Next(i + 1); (pool[i], pool[j]) = (pool[j], pool[i]); }
            if (pool.Count > 1 && pool[0] == _current) (pool[0], pool[^1]) = (pool[^1], pool[0]);
            Queue.AddRange(pool);
        }
        var next = Queue[0];
        Queue.RemoveAt(0);
        return next;
    }

    private static void StartTrack()
    {
        if (_musicOpen)
        {
            // The same track, paused when the panel was hidden: carry on from where it stopped.
            _musicPlaying = Send("resume qd_music") == 0 || Send("play qd_music") == 0;
            if (!_musicPlaying) GiveUp();
            return;
        }
        // A file that will not open is skipped; only when none of the collection opens does the music give up.
        var tries = Catalog.Count(InSet);
        for (var attempt = 0; attempt < tries; attempt++)
        {
            _current = Pick();
            var file = Catalog[_current].File;
            if (!Ensure(file, music: true)) continue;
            if (Send($"open \"{Path.Combine(_folder!, file + ".mp3")}\" type mpegvideo alias qd_music") != 0) continue;
            _musicOpen = true;
            SetVolume("qd_music", Levels["music"] * _fade, _master);
            _musicPlaying = Send("play qd_music") == 0;
            if (!_musicPlaying) { GiveUp(); return; }
            Changed?.Invoke();
            return;
        }
        GiveUp();
    }

    /// <summary>Skips to the next track now (the track ends with a short fade-in of the next).</summary>
    public static void Next()
    {
        Ask();
        CloseMusic();
        _musicPlaying = false;
        if (Running) { _fade = Math.Min(_fade, 0.3f); StartTrack(); Apply(); }
        else { var next = Pick(); Queue.Insert(0, next); _current = next; }   // played first when the sound comes back
        Changed?.Invoke();
    }

    /// <summary>One track chosen by hand: it plays now; the collection goes on after it (all of them, if it is from another).</summary>
    public static void Play(int track)
    {
        if (track < 0 || track >= Catalog.Length) return;
        if (!InSet(Catalog[track])) { _set = "all"; Queue.Clear(); Persist?.Invoke(); }
        if (Queue.Count == 0) Queue.Add(Pick());
        Queue.RemoveAll(i => i == track);
        Queue.Insert(0, track);
        Next();
    }

    /// <summary>
    /// Windows could not play (no sound device, a codec missing): the music stays off until the user asks for it again,
    /// instead of asking Windows again on every tick and every frame.
    /// </summary>
    private static void GiveUp()
    {
        _failed = true;
        CloseMusic();
        _musicPlaying = false;
        _timer?.Stop();
        Changed?.Invoke();
    }

    /// <summary>False when Windows refused to play on this computer (the speaker button then shows it as off).</summary>
    public static bool Available => !_failed;

    private static void CloseMusic()
    {
        if (!_musicOpen) return;
        Send("close qd_music");
        _musicOpen = false;
    }

    // ---------------------------------------------------------------- what the characters do

    /// <summary>
    /// Called by the scenes with the pose each character is in. A sound goes with entering a pose (a sip, the yawn of
    /// the stretch, the alarm clock, the cheer) or, for typing and writing, with a short burst every now and then.
    /// </summary>
    public static void Pose(string who, string pose)
    {
        if (!_rooms) return;   // no characters on screen: nothing is kept or played
        var last = LastPose.GetValueOrDefault(who, "");
        LastPose[who] = pose;
        if (!EffectsRunning) return;
        var now = Environment.TickCount64;
        var entered = pose != last;
        switch (pose)
        {
            // The coffee sip had a sound; it was tiring to hear every few seconds and came out.
            case "stretch" when entered: Effect("yawn", Random.Shared.Next(2) == 0 ? "yawn-1" : "yawn-2"); break;
            case "cheer" when entered && last != "cheer-b": Effect("done", "done", force: true); break;
            case "alarm":
                if (entered || Due(who + "/alarm", now)) { Effect("alarm", "alarm", force: true); NextAt[who + "/alarm"] = now + 4200; }
                break;
            case "type" or "type-a" or "type-b" or "type-c":
                if (Due(who + "/keys", now) && Effect("keys", "keys-" + Random.Shared.Next(1, 4))) NextAt[who + "/keys"] = now + Random.Shared.Next(9_000, 19_000);
                break;
            case "write" or "write-b" or "draw-a" or "draw-b":
                if (Due(who + "/pen", now) && Effect("pen", Random.Shared.Next(2) == 0 ? "pen-1" : "pen-2")) NextAt[who + "/pen"] = now + Random.Shared.Next(8_000, 16_000);
                break;
        }
    }

    /// <summary>A cat started its little movement: one time in three it also makes a sound.</summary>
    public static void Cat(string id, bool moving)
    {
        if (!_rooms) return;
        var (was, count) = Cats.GetValueOrDefault(id);
        if (moving == was) return;
        if (moving) count++;
        Cats[id] = (moving, count);
        if (!moving || !EffectsRunning || count % 3 != 1) return;
        var file = id switch { "org" => "meow-1", "claude" => "meow-2", "creative" => "meow-3", _ => null };
        if (file is not null) Effect("meow", file);
    }

    private static bool Due(string key, long now)
    {
        if (!NextAt.TryGetValue(key, out var at)) { NextAt[key] = now + Random.Shared.Next(1_500, 6_000); return false; }   // not all at once when the panel opens
        return now >= at;
    }

    /// <summary>Plays one effect, unless another one has just started (the room stays calm). False = skipped.</summary>
    private static bool Effect(string kind, string file, bool force = false)
    {
        if (!EffectsOn) return false;
        var now = Environment.TickCount64;
        if (now - _lastEffect < (force ? 0 : 900)) return false;   // also holds everything back after a failed attempt
        var alias = "qd_" + file.Replace('-', '_');
        if (!Open.Contains(alias))
        {
            if (!Ensure(file, music: false)) return Missed();
            if (Send($"open \"{Path.Combine(_folder!, file + ".mp3")}\" type mpegvideo alias {alias}") != 0) return Missed();
            Open.Add(alias);
        }
        SetVolume(alias, Levels[kind], _effectsVolume);
        if (Send($"play {alias} from 0") != 0) return Missed();
        _misses = 0;
        _lastEffect = now;
        return true;
    }

    /// <summary>A short typing burst at the level just chosen (the mixer's knob let go).</summary>
    public static void SampleEffect()
    {
        if (EffectsRunning && Prepare()) Effect("keys", "keys-1", force: true);
    }

    /// <summary>
    /// An effect that Windows would not play: a pause before the next attempt, and after a few in a row the effects
    /// stop for this session (the music goes on: it has its own check).
    /// </summary>
    private static bool Missed()
    {
        _lastEffect = Environment.TickCount64 + 20_000;   // nothing else is tried for 20 s
        if (++_misses >= 3) { _lastEffect = long.MaxValue / 2; StopEffects(); }
        return false;
    }

    private static int _misses;

    /// <summary>Stops and closes every effect player (the style changed, the effects were switched off).</summary>
    private static void StopEffects()
    {
        foreach (var alias in Open) Send("close " + alias);
        Open.Clear();
        LastPose.Clear();
        NextAt.Clear();
    }

    // ---------------------------------------------------------------- files and MCI

    /// <summary>The data folder for the sound files (MCI plays files, not streams). True when it exists.</summary>
    private static bool Prepare()
    {
        if (_folder is not null) return true;
        try
        {
            var folder = Path.Combine(ClaudeIntegration.DataDirectory, "sounds");
            Directory.CreateDirectory(folder);
            _folder = folder;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Copies one embedded mp3 to the data folder the first time it is needed. True when it is there.</summary>
    private static bool Ensure(string file, bool music)
    {
        if (Ready.Contains(file)) return true;
        if (!Prepare()) return false;
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resource = ResourceFor(assembly.GetManifestResourceNames(), file);
            if (resource is null) return false;
            using var stream = assembly.GetManifestResourceStream(resource)!;
            var path = Path.Combine(_folder!, file + ".mp3");
            if (!File.Exists(path) || new FileInfo(path).Length != stream.Length)
            {
                using var target = File.Create(path);
                stream.CopyTo(target);
            }
            Ready.Add(file);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? ResourceFor(string[] names, string file) =>
        names.FirstOrDefault(n => n.Equals("music." + file + ".mp3", StringComparison.OrdinalIgnoreCase))
        ?? names.FirstOrDefault(n => n.EndsWith(".sounds." + file + ".mp3", StringComparison.OrdinalIgnoreCase))
        ?? names.FirstOrDefault(n => n.EndsWith("." + file + ".mp3", StringComparison.OrdinalIgnoreCase));

    private static int Send(string command) => mciSendString(command, null, 0, IntPtr.Zero);

    private static void SetVolume(string alias, float level, int volume) =>
        Send($"setaudio {alias} volume to {(int)Math.Clamp(level * volume / 50f, 0, 1000)}");

    private static string Status(string alias)
    {
        var text = new StringBuilder(64);
        return mciSendString($"status {alias} mode", text, text.Capacity, IntPtr.Zero) == 0 ? text.ToString() : "";
    }

    /// <summary>Closes every player (panel hidden for a while, or the app is exiting). The next show opens them again.</summary>
    public static void Close()
    {
        _timer?.Stop();
        if (_repeat && _musicOpen && _current >= 0) Queue.Insert(0, _current);   // closed in the middle: the same one when it opens again
        CloseMusic();
        _musicPlaying = false;
        _fade = 0;
        foreach (var alias in Open) Send("close " + alias);
        Open.Clear();
    }

    /// <summary>
    /// The real thing for a few seconds, low: music through a window, the mixer's zero, the request that brings it back,
    /// a low level kept, a failure and the next try. Run in its own process (--music-check).
    /// </summary>
    internal static int LiveCheck(string file)
    {
        var log = new List<string>();
        void Check(string name, bool ok, string detail = "") => log.Add((ok ? "ok   " : "FAIL ") + name + (detail.Length > 0 ? " — " + detail : ""));
        using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        async Task<bool> Until(Func<bool> ok, int ms = 9000) { for (var left = ms; left > 0; left -= 100) { if (ok()) return true; await Task.Delay(100); } return ok(); }
        form.Shown += async (_, _) =>
        {
            Configure(true, 10, true, "lofi", true, 10);
            Rooms = true;
            Window(form, true);
            Check("a música toca sozinha", await Until(() => Status("qd_music") == "playing"), Status("qd_music"));
            Check("o Windows mostra a sessão deste processo", await Until(() => AppVolume.Read() != AppVolume.State.Unknown));
            AppVolume.SetForTests(1f);
            AppVolume.SetForTests(0f);
            Check("zero no mixer: o app percebe", await Until(() => MixerSilent));
            await Task.Delay(3500);
            Check("sem pedido da pessoa, o mixer fica como está", AppVolume.Read() == AppVolume.State.Silent);
            SwitchMusic(true, hold: true);
            Check("pedir para tocar devolve o som", await Until(() => AppVolume.Read() == AppVolume.State.Heard && !MixerSilent));
            AppVolume.SetForTests(0f); await Until(() => MixerSilent);
            Volume = 15;
            Check("mexer no volume também devolve", await Until(() => AppVolume.Read() == AppVolume.State.Heard));
            AppVolume.SetForTests(0f); await Until(() => MixerSilent);
            Unsilence();
            Check("clicar no aviso devolve", await Until(() => AppVolume.Read() == AppVolume.State.Heard));
            Check("efeito toca junto com a música", Effect("keys", "keys-1", force: true) && await Until(() => Status("qd_keys_1") == "playing", 1500) && Status("qd_music") == "playing");
            GiveUp();
            Check("falha da música: efeito ainda toca", !Playing && EffectsLive && Effect("pen", "pen-1", force: true));
            SwitchMusic(true, hold: true);
            Check("depois da falha, tocar de novo funciona", await Until(() => Status("qd_music") == "playing"));
            var before = _current; Next();
            Check("próxima música", await Until(() => _current != before && Status("qd_music") == "playing"));
            SwitchMusic(false, hold: true);
            Check("pausar", await Until(() => Status("qd_music") == "paused"));
            Held = false;
            Check("fechar a Central: volta a tocar", await Until(() => Status("qd_music") == "playing"));
            Held = true;
            Check("abrir a Central: espera", await Until(() => Status("qd_music") == "paused"));
            AppVolume.SetForTests(1f);
            Close();
            File.WriteAllLines(file, log);
            form.Close();
        };
        Application.Run(form);
        return log.Any(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ? 1 : 0;
    }

    /// <summary>
    /// Offline check: every sound is embedded, the playlist logic holds, and (when <paramref name="play"/>) Windows
    /// opens and plays each file, with the volume at 1 of 1000 so the check itself is not heard.
    /// </summary>
    internal static string SelfTest(bool play)
    {
        var report = new List<string>();
        void Check(string label, bool ok, string detail = "") => report.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? " — " + detail : "")}");
        var names = Assembly.GetExecutingAssembly().GetManifestResourceNames();
        var all = Catalog.Select(t => t.File).Where(f => ResourceFor(names, f) is not null).Concat(EffectFiles.Where(f => ResourceFor(names, f) is not null)).ToArray(); // músicas e efeitos são opcionais
        foreach (var file in all) Check($"som {file} embutido", ResourceFor(names, file) is not null);
        Check("todo som tem um nível definido", new[] { "music", "keys", "pen", "yawn", "alarm", "meow", "done" }.All(Levels.ContainsKey));
        Check("dez músicas no catálogo (2 lo-fi + 8 de jogo)", Catalog.Length == 10 && Catalog.Count(t => t.Set == "lofi") == 2 && Catalog.Count(t => t.Set == "game") == 8);

        // Playlist: a round of each collection plays every track of it once, and never one of another collection.
        var (setBefore, currentBefore) = (_set, _current);
        foreach (var (id, _) in Sets)
        {
            _set = id; Queue.Clear(); _current = -1;
            var expected = Catalog.Count(InSet);
            var round = Enumerable.Range(0, expected).Select(_ => _current = Pick()).ToList();
            Check($"coleção {id}: uma volta toca cada faixa uma vez", round.Distinct().Count() == expected && round.All(i => InSet(Catalog[i])), string.Join(",", round));
            var last = _current;
            var turn = Pick();
            Check($"coleção {id}: a virada não repete a última faixa", expected < 2 || turn != last);
        }
        (_set, _current) = (setBefore, currentBefore);
        Queue.Clear();

        // Effects: never with no characters on screen.
        var (roomsBefore, effectsBefore) = (_rooms, _effects);
        _rooms = false; _effects = true;
        Check("sem salas (Moderno ou só cartões) os efeitos ficam desligados", !EffectsOn && !Effect("done", "done", force: true));
        _rooms = true; _effects = false;
        Check("efeitos desligados pelo usuário não tocam", !EffectsOn);

        // Two levels and two switches: nothing here plays, the app was never configured.
        var keep = (_enabled, _music, _heldMusic, _heldEffects, _master, _effectsVolume, _repeat);
        (_rooms, _effects, _enabled, _music, _heldMusic, _heldEffects) = (true, true, true, true, false, false);
        Volume = 80; EffectsVolume = 20;
        Check("volumes separados: mexer em um não mexe no outro", Volume == 80 && EffectsVolume == 20);
        EffectsVolume = 900;
        Check("volume dos efeitos fica entre 5 e 100", EffectsVolume == 100);
        SwitchMusic(false, hold: false);
        Check("música desligada: os efeitos continuam", !Playing && EffectsLive && Audible && Enabled);
        SwitchEffects(false, hold: false);
        Check("os dois desligados: o alto-falante mostra mudo", !Audible);
        ToggleAll();
        Check("alto-falante com os dois desligados: a música volta", Playing && Enabled);
        ToggleAll();
        Check("alto-falante ligado: silencia tudo", !Enabled && !Audible);
        _effects = true;
        SwitchMusic(true, hold: false);
        Check("ligar só a música com tudo mudo não traz os efeitos", Playing && !EffectsLive);
        SwitchEffects(true, hold: false);
        Check("ligar os efeitos não mexe na música", Playing && EffectsLive);
        Held = true;
        Check("Central aberta: os dois esperam", !Playing && !EffectsLive && Held && Music && Effects);
        SwitchEffects(true, hold: true);
        Check("Central: dá para ouvir só os efeitos", !Playing && EffectsLive && !Held);
        SwitchMusic(true, hold: true);
        SwitchMusic(false, hold: true);
        Check("Central: pausar ali não muda a preferência", !Playing && Music && Enabled);
        Held = false;
        Check("Central fechada: volta tudo como estava", Playing && EffectsLive);
        Enabled = false;
        SwitchMusic(true, hold: false);
        Held = true; Held = false;
        Check("só a música: os efeitos não voltam sozinhos ao fechar a Central", Playing && !Effects && !EffectsLive);
        (_effects, _enabled) = (true, false);
        Held = true;
        SwitchMusic(true, hold: true);
        Check("painel mudo: dá para tocar na Central", Playing && !EffectsLive);
        SwitchMusic(false, hold: true);
        Held = false;
        Check("tocar e pausar na Central devolve o painel mudo", !Enabled && Music && Effects && !Audible);
        (_enabled, _effects) = (true, false);
        Held = true;
        SwitchEffects(true, hold: true); SwitchEffects(false, hold: true);
        Held = false;
        Check("efeitos ligados e desligados na Central voltam a desligados", !Effects && Playing);
        _effects = true;
        Configure(true, 70);
        Check("ajuste antigo, sem volume de efeitos: herda o volume que havia", EffectsVolume == 70 && Music && !Repeat);
        Configure(true, 70, true, null, music: false, effectsVolume: 30, repeat: true);
        Check("ajuste novo é lido inteiro", !Music && EffectsVolume == 30 && Repeat && Volume == 70);
        _configured = false;
        var ids = string.Join(",", SoundChannel.All(hold: false).Select(c => c.Id));
        Check("mesa com personagens e sem Habblaud", ids == "music,effects", ids);
        Rooms = false;
        ids = string.Join(",", SoundChannel.All(hold: true).Select(c => c.Id));
        Check("mesa sem personagens: só a música", ids == "music", ids);
        string? sent = null;
        HabblaudSound.Send = s => sent = s;
        HabblaudSound.Set(true, 40, sample: true);
        Check("Habblaud fechado: nada é enviado", sent is null);
        HabblaudSound.Report("\"0|60\"");
        Check("Habblaud aberto: entra na mesa com o que a página diz", SoundChannel.All(true).Any(c => c.Id == "habblaud") && !HabblaudSound.On && HabblaudSound.Level == 60);
        HabblaudSound.Set(true, 35, sample: false);
        Check("Habblaud: o ajuste vai para a página", sent == "(()=>{try{quotadeskSound.set(true,35,false)}catch{}})()", sent ?? "");
        HabblaudSound.Report("\"0|60\"");
        Check("Habblaud: leitura atrasada não desfaz o ajuste", HabblaudSound.On && HabblaudSound.Level == 35);
        foreach (var bad in new[] { null, "null", "\"\"", "\"2|10\"", "\"1|101\"", "\"1|-5\"", "\"1|1e2\"", "{}", "\"1;60\"" })
            Check("Habblaud: resposta estranha é recusada: " + (bad ?? "(nada)"), HabblaudSound.Parse(bad) is null);
        HabblaudSound.Forget();
        HabblaudSound.Send = null;
        Check("Habblaud dormindo: sai da mesa", SoundChannel.All(true).All(c => c.Id != "habblaud"));
        (_set, _current) = ("lofi", -1); Queue.Clear();
        var jogo = Array.FindIndex(Catalog, t => t.File == "boss-battle-groove");
        Play(jogo);
        Check("escolher uma faixa de outra coleção passa a tocar todas", _current == jogo && Set == "all" && Queue[0] == jogo);
        Queue.RemoveAt(0);
        Check("a faixa escolhida não volta na mesma rodada", !Queue.Contains(jogo));
        (_set, _current) = (setBefore, currentBefore);
        Queue.Clear();
        (_enabled, _music, _heldMusic, _heldEffects, _master, _effectsVolume, _repeat) = keep;
        (_rooms, _effects) = (roomsBefore, effectsBefore);

        // A failure is not for the whole session, and the mixer's zero is seen.
        (_rooms, _effects, _enabled, _music, _heldMusic, _heldEffects) = (true, true, true, true, false, false);
        GiveUp();
        Check("música falhou: os efeitos continuam", !Playing && !Available && EffectsLive);
        using (var menu = AppMenu.Create(1f))
        {
            HabblaudSound.Report("\"1|60\"");
            SoundMenu.Fill(menu, menu.Items, hold: true, () => { });
            var texts = menu.Items.Cast<ToolStripItem>().Select(i => i.Text ?? "").ToList();
            Check("música falhou: o menu tenta de novo e mantém efeitos e Habblaud", texts.Contains("A música não tocou: tentar de novo") && texts.Contains("Efeitos dos personagens") && texts.Contains("Sons do Habblaud") && !texts.Any(t => t.StartsWith("Volume da música", StringComparison.Ordinal)), string.Join("|", texts));
            HabblaudSound.Forget();
        }
        SwitchMusic(true, hold: false);
        Check("pedir para tocar de novo tenta outra vez", Playing && Available);
        GiveUp(); ToggleAll(); ToggleAll();
        Check("alto-falante também tenta de novo", Available);
        _mixer = AppVolume.State.Silent;
        Check("mixer do Windows em zero aparece na mesa", MixerSilent);
        _mixer = AppVolume.State.Heard;
        Check("mixer com volume: sem aviso", !MixerSilent);
        _mixer = AppVolume.State.Unknown;
        Check("mixer: zero e mudo contam; volume baixo é respeitado", AppVolume.IsSilent(0, false) && AppVolume.IsSilent(1, true) && !AppVolume.IsSilent(0.01f, false) && !AppVolume.IsSilent(1, false));
        (_enabled, _music, _heldMusic, _heldEffects, _master, _effectsVolume, _repeat) = keep;
        (_rooms, _effects, _failed, _wake) = (roomsBefore, effectsBefore, false, false);

        if (!play) return string.Join(Environment.NewLine, report);
        Check("pasta de dados para os sons", Prepare(), _folder ?? "");
        if (_folder is null) return string.Join(Environment.NewLine, report);
        foreach (var file in all)
        {
            var alias = "qd_test";
            var copied = Ensure(file, Catalog.Any(t => t.File == file));
            var opened = copied ? Send($"open \"{Path.Combine(_folder, file + ".mp3")}\" type mpegvideo alias {alias}") : -1;
            var volume = opened == 0 ? Send($"setaudio {alias} volume to 1") : -1;
            var played = opened == 0 ? Send($"play {alias} from 0") : -1;
            Thread.Sleep(250);
            var mode = opened == 0 ? Status(alias) : "";
            var length = new StringBuilder(32);
            if (opened == 0) mciSendString($"status {alias} length", length, length.Capacity, IntPtr.Zero);
            if (opened == 0) Send("close " + alias);
            Check($"Windows toca {file}", opened == 0 && volume == 0 && played == 0 && mode == "playing", $"open {opened}, volume {volume}, play {played}, estado {mode}, {length} ms");
        }
        return string.Join(Environment.NewLine, report);
    }
}
