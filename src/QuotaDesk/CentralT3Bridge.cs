using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace AIUsageMonitor;

/// <summary>
/// What the T3 page of the Central and the T3 desktop app tell each other. Conversations, projects and the
/// server's settings already meet in T3's own server; what each window keeps for itself is what is carried here: T3's
/// preferences (client-settings.json, the app's own file) and the theme, which the app keeps in its window and tells
/// through sincronia-app.json (written by the block that "apply-theme.bat" puts in the app). Nothing here reads a
/// session, a code, a cookie or a draft. Pure rules: no browser, no file.
/// </summary>
internal static class CentralT3Sync
{
    internal const string SettingsKey = "t3code:client-settings:v1";
    internal const int MaxValue = 600_000;

    /// <summary>Only what T3 itself reads again when another window changes it (its own "storage" listeners).</summary>
    internal static readonly string[] Keys =
    [
        "t3code:theme", "t3code:theme-appearance-mode", "t3code:theme-follow-system", "t3code:theme-halves:v1", "t3code:themes:v1",
        "t3code:sidebar:working-expanded", "t3code:sidebar:snoozed-expanded", "t3code:sidebar:settled-expanded",
        "t3code:typography-advanced"
    ];

    /// <summary>
    /// Preferences that belong to one window: microphones have other ids in each, browser profiles and screen captures only
    /// exist in the app, and the Central may not show Windows notices (its "off" must not silence the app).
    /// </summary>
    internal const string ApartPattern = "^(voiceMicrophone|snapShot|browserProfile|browserDefaultProfile|notificationMode|inAppNotifications|onboardingCompleted)";
    internal static bool Apart(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, ApartPattern);

    internal readonly record struct Entry(string? Value, long Time);

    internal static Dictionary<string, Entry> Read(string? text)
    {
        var entries = new Dictionary<string, Entry>();
        if (string.IsNullOrEmpty(text)) return entries;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root) return entries;
            foreach (var key in Keys)
            {
                if (root[key] is not JsonObject o || o["t"] is not JsonValue t || !t.TryGetValue<long>(out var time) || time <= 0) continue;
                if (o["v"] is null) { entries[key] = new(null, time); continue; }
                if (o["v"] is JsonValue v && v.TryGetValue<string>(out var value) && value.Length <= MaxValue) entries[key] = new(value, time);
            }
        }
        catch (JsonException) { }
        return entries;
    }

    internal static string Write(Dictionary<string, Entry> entries)
    {
        var root = new JsonObject();
        foreach (var (key, e) in entries) root[key] = new JsonObject { ["v"] = e.Value, ["t"] = e.Time };
        return root.ToJsonString();
    }

    /// <summary>What the other side changed after what this side knows.</summary>
    internal static IEnumerable<(string Key, Entry Entry)> Newer(Dictionary<string, Entry> mine, Dictionary<string, Entry> other) =>
        other.Where(o => !mine.TryGetValue(o.Key, out var m) || o.Value.Time > m.Time).Select(o => (o.Key, o.Value));

    /// <summary>The preferences object of T3's file (older versions wrap it in "settings").</summary>
    private static JsonObject? Settings(JsonObject? root) => root?["settings"] is JsonObject inner ? inner : root;

    private static JsonObject? Parse(string? text)
    {
        try { return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The app's file with only what the person changed in the Central (before → after of the page): whatever the app
    /// changed meanwhile stays. Null when there is nothing to write or the file is not readable.
    /// </summary>
    internal static string? Merge(string? file, string? before, string? after)
    {
        if (after is null || string.IsNullOrWhiteSpace(before) || after.Length > MaxValue || Parse(after) is not { } now || Parse(file) is not { } root || Settings(root) is not { } target) return null;
        var old = Parse(before) ?? [];
        var changed = false;
        foreach (var name in now.Select(p => p.Key).Concat(old.Select(p => p.Key)).Distinct().ToArray())
        {
            if (Apart(name) || JsonNode.DeepEquals(now[name], old[name]) && now.ContainsKey(name) == old.ContainsKey(name)) continue;
            if (!now.ContainsKey(name)) { changed |= target.Remove(name); continue; }
            if (target.ContainsKey(name) && JsonNode.DeepEquals(target[name], now[name])) continue;
            target[name] = now[name]?.DeepClone();
            changed = true;
        }
        return changed ? root.ToJsonString(Relaxed) : null;
    }

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The shared preferences of the file, for the page; null when it is being written or is not T3's.</summary>
    internal static string? ForPage(string? file)
    {
        if (Settings(Parse(file)) is not { } settings) return null;
        var shared = new JsonObject();
        foreach (var (name, value) in settings) if (!Apart(name)) shared[name] = value?.DeepClone();
        return shared.ToJsonString();
    }

    /// <summary>Where the folder window opens, from what is typed in T3's field.</summary>
    internal static string StartFolder(string? typed)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = (typed ?? "").Trim().Replace('/', '\\');
        if (text.StartsWith('~')) text = home + "\\" + text[1..].TrimStart('\\');
        // Only a drive of this PC: a network path would be contacted just by looking at it.
        if (text.Length < 3 || text.Length > 400 || !char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\' || text.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return home;
        for (var at = text; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at.TrimEnd('\\')) ?? "")
            if (Directory.Exists(at)) return at;
        return home;
    }

    /// <summary>The page's side: T3's button that only the app draws, and what the page keeps being told to the Central.</summary>
    internal static string Script(Uri origin) => PageScript
        .Replace("@ORIGEM@", JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)))
        .Replace("@CHAVES@", JsonSerializer.Serialize(Keys))
        .Replace("@CFG@", JsonSerializer.Serialize(SettingsKey))
        .Replace("@APARTE@", JsonSerializer.Serialize(ApartPattern));

    private const string PageScript = """
        (()=>{try{
        if(window.top!==window||location.origin!==@ORIGEM@)return;
        const K=Symbol.for('quotadesk.ponte');if(window[K])return;
        const web=window.chrome&&window.chrome.webview;if(!web)return;
        const post=web.postMessage.bind(web),say=m=>{try{post(JSON.stringify(m))}catch{}};
        const KEYS=new Set(@CHAVES@),CFG=@CFG@,APART=new RegExp(@APARTE@);
        const P=Storage.prototype,put=P.setItem,drop=P.removeItem,get=P.getItem,L=window.localStorage;let on=false;
        const ours=(s,k)=>on&&s===L&&(KEYS.has(k)||k===CFG);
        P.setItem=function(k,v){const w=arguments.length>1&&ours(this,String(k)),o=w?get.call(L,k):null;put.apply(this,arguments);
          if(w&&o!==String(v))say({t:'guardou',k:String(k),o,v:String(v)})};
        P.removeItem=function(k){const w=arguments.length>0&&ours(this,String(k)),o=w?get.call(L,k):null;drop.apply(this,arguments);
          if(w&&o!==null&&KEYS.has(String(k)))say({t:'guardou',k:String(k),o,v:null})};
        const apply=(k,v)=>{const o=get.call(L,k);if(o===v)return;v===null?drop.call(L,k):put.call(L,k,v);
          window.dispatchEvent(new StorageEvent('storage',{key:k,oldValue:o,newValue:v,storageArea:L,url:location.href}))};
        let re=false;
        const echo=()=>{const v=get.call(L,CFG);if(v!==null)window.dispatchEvent(new StorageEvent('storage',{key:CFG,oldValue:null,newValue:v,storageArea:L,url:location.href}))};
        const conf=f=>{let p={};try{p=JSON.parse(get.call(L,CFG))||{}}catch{}
          const n={...p};let m=false;for(const k of Object.keys(f))if(!APART.test(k)&&JSON.stringify(p[k])!==JSON.stringify(f[k])){n[k]=f[k];m=true}
          if(m){apply(CFG,JSON.stringify(n));if(document.readyState!=='complete'&&!re){re=true;window.addEventListener('load',()=>setTimeout(echo,50),{once:true})}}};

        // "Abrir no Explorador de Arquivos": T3 only draws it in its app. Same place, and the folder goes into T3's own field.
        const PATH=/^(~|\.{1,2})([\\/]|$)|^[A-Za-z]:([\\/]|$)/,ADD=/^(Adicionar|Add)$/;
        const field=()=>{const f=document.querySelector('[data-slot=command-footer]');if(!f)return null;
          const box=f.closest('[role=dialog],[data-slot=command-dialog-popup]')||f.parentElement;
          const i=box&&box.querySelector('input[data-slot=autocomplete-input]');return i?{f,i}:null};
        const submit=i=>{const id=i.getAttribute('aria-describedby');const b=id&&document.getElementById(id.split(' ')[0]);return b&&b.tagName==='BUTTON'?b:null};
        const label=b=>{const s=b.querySelector('span');return ((s||b).textContent||'').trim()};
        let n=0,wait=null,due=false;
        const draw=()=>{due=false;const x=field(),old=document.querySelector('[data-quotadesk-pasta]');
          const want=x&&PATH.test(x.i.value.trim())&&submit(x.i);
          if(!want){if(old)old.remove();return}
          if(old&&old.parentElement===x.f)return;if(old)old.remove();
          const b=document.createElement('button');b.type='button';b.setAttribute('data-quotadesk-pasta','');
          b.textContent=(document.documentElement.lang||'pt').toLowerCase().startsWith('pt')?'Abrir no Explorador de Arquivos':'Open in File Explorer';
          b.style.cssText='margin-inline-start:auto;flex:none;height:28px;padding:0 10px;border:0;border-radius:8px;cursor:pointer;font:inherit;font-size:12px;font-weight:600;color:inherit;background:color-mix(in srgb,currentColor 14%,transparent)';
          b.addEventListener('mousedown',e=>e.preventDefault());
          b.addEventListener('click',e=>{if(!e.isTrusted||wait)return;e.stopPropagation();const y=field();if(!y)return;
            const s=submit(y.i);wait={id:++n,i:y.i,add:!!s&&ADD.test(label(s))};b.style.opacity='.5';say({t:'pasta',id:n,v:y.i.value})});
          x.f.appendChild(b)};
        const soon=()=>{if(due)return;due=true;requestAnimationFrame(draw)};
        const pasta=(id,v)=>{const w=wait;if(!w||w.id!==id)return;wait=null;
          const b=document.querySelector('[data-quotadesk-pasta]');if(b)b.style.opacity='';
          if(!v||!w.i.isConnected)return;
          Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(w.i,v);
          w.i.dispatchEvent(new Event('input',{bubbles:true}));w.i.focus();
          if(!w.add)return;   // cloning or creating: the person confirms
          // Only once T3 has looked at the folder and still says "Adicionar" (a folder it does not see says "Criar e adicionar").
          let ok=0,left=40;const t=setInterval(()=>{const s=w.i.isConnected&&w.i.value===v?submit(w.i):null;
            if(!s||--left<0){clearInterval(t);return}
            ok=ADD.test(label(s))&&!s.disabled?ok+1:0;if(ok>=8){clearInterval(t);s.click()}},100)};
        Object.defineProperty(window,K,{value:Object.freeze({apply:(k,v)=>{if(KEYS.has(k))apply(k,v)},conf,pasta,liga:()=>{on=true}})});
        const start=()=>{new MutationObserver(soon).observe(document.documentElement,{childList:true,subtree:true});
          document.addEventListener('input',soon,true);soon();
          // Again while the Central has not answered: on the pairing screen nobody listens yet.
          let left=200;const hi=()=>{if(on||--left<0)return;say({t:'pronta'});setTimeout(hi,3000)};
          window.addEventListener('popstate',()=>{if(!on)say({t:'pronta'})});
          document.addEventListener('visibilitychange',()=>{if(!on&&document.visibilityState==='visible')say({t:'pronta'})});
          hi()};
        document.readyState==='loading'?document.addEventListener('DOMContentLoaded',start,{once:true}):start();
        }catch{}})()
        """;
}

/// <summary>The Central's side of the bridge: the folder window, and the two files watched while the page is open.</summary>
internal sealed partial class CentralT3Host
{
    /// <summary>Where the two sides meet; null = off (every check and the proof window, so none of them touches the person's T3).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal string? SyncFolder { get; init; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal string SettingsFile { get; init; } = Path.Combine(CentralT3Discovery.Home, "userdata", "client-settings.json");
    /// <summary>Asks for a folder (null = cancel); a check answers without a window.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)] internal Func<IWin32Window?, string, string?> AskFolder { get; init; } = AskFolderDialog;

    private const string Bridge = "window[Symbol.for('quotadesk.ponte')]";
    private string AppSide => Path.Combine(SyncFolder!, "sincronia-app.json");
    private string CentralSide => Path.Combine(SyncFolder!, "sincronia-central.json");

    private readonly List<FileSystemWatcher> _syncWatchers = [];
    private System.Windows.Forms.Timer? _syncSoon;
    private Dictionary<string, CentralT3Sync.Entry> _mine = [];
    private string? _settingsSeen;
    private int _syncPage = -1;   // the page that already took what the files say
    private int _settingsRetries;
    private bool _picking;

    private static string? AskFolderDialog(IWin32Window? owner, string start)
    {
        using var dialog = new FolderBrowserDialog { Description = "Escolha a pasta do projeto", UseDescriptionForTitle = true, ShowNewFolderButton = true, InitialDirectory = start, AutoUpgradeEnabled = true };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    /// <summary>Only the main document of T3's own page is heard; a preview or embedded app is a frame and has no voice here.</summary>
    private void Listen(CoreWebView2 core, Uri origin, int generation)
    {
        core.Settings.IsWebMessageEnabled = true;
        core.WebMessageReceived += (_, e) =>
        {
            if (Gone || generation != _generation || !CentralT3Policy.IsAppPage(origin, e.Source)) return;
            string text;
            try { text = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (text.Length > CentralT3Sync.MaxValue * 3) return;
            try
            {
                using var message = JsonDocument.Parse(text);
                Heard(core, message.RootElement, generation);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        };
    }

    private void Heard(CoreWebView2 core, JsonElement m, int generation)
    {
        switch (m.GetProperty("t").GetString())
        {
            case "pronta":
                if (SyncFolder is null) return;
                StartSync();
                TakeAll(core, generation);
                break;
            case "guardou":
                if (SyncFolder is null || _syncPage != generation) return;
                Keep(m.GetProperty("k").GetString() ?? "", m.GetProperty("o").GetString(), m.GetProperty("v").GetString());
                break;
            case "pasta":
                var id = m.GetProperty("id").GetInt32();
                var typed = m.GetProperty("v").GetString();
                // Out of the browser's callback: a window opened inside it would hold the page.
                BeginInvoke(() => PickFolder(core, id, typed, generation));
                break;
        }
    }

    private void PickFolder(CoreWebView2 core, int id, string? typed, int generation)
    {
        if (Gone || generation != _generation) return;
        string? chosen = null;
        if (!_picking && MayAsk)
        {
            _picking = true;
            try { chosen = AskFolder(FindForm(), CentralT3Sync.StartFolder(typed)); }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException) { }
            finally { _picking = false; }
        }
        if (Gone || generation != _generation) return;   // the page may have been made anew while the window was open
        if (chosen is not null && !chosen.EndsWith('\\')) chosen += "\\";
        Tell2(core, $"{Bridge}?.pasta({id},{JsonSerializer.Serialize(chosen)})");
    }

    private static void Tell2(CoreWebView2 core, string script)
    {
        try { _ = core.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    // ---------------------------------------------------------------- the two files

    /// <summary>A file the other side may be replacing at this very moment: a few quick tries, then the next change.</summary>
    private static string? ReadText(string file)
    {
        for (var left = 3; left > 0; left--)
            try
            {
                if (new FileInfo(file) is not { Exists: true, Length: < 4_000_000 }) return null;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }
        return null;
    }

    /// <summary>Whole or nothing: the other side never reads half a file.</summary>
    private static bool WriteText(string file, string text)
    {
        var temp = file + "." + Environment.ProcessId + ".qd.tmp";
        for (var left = 4; left > 0; left--)
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                File.Move(temp, file, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(25); }
        return false;
    }

    private void StartSync()
    {
        if (_syncSoon is not null || SyncFolder is null) return;
        _syncSoon = new System.Windows.Forms.Timer { Interval = 150 };
        _syncSoon.Tick += (_, _) => { _syncSoon?.Stop(); if (!Gone && _view?.CoreWebView2 is { } core) Follow(core); };
        try
        {
            Directory.CreateDirectory(SyncFolder);
            _mine = CentralT3Sync.Read(ReadText(CentralSide));
            foreach (var file in new[] { AppSide, SettingsFile })
            {
                if (!Directory.Exists(Path.GetDirectoryName(file))) continue;
                // T3 replaces the file (temp + rename): creation and renaming count as much as writing.
                var watcher = new FileSystemWatcher(Path.GetDirectoryName(file)!, Path.GetFileName(file)) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, SynchronizingObject = this };
                void Soon() { if (Gone || _syncSoon is null) return; _syncSoon.Stop(); _syncSoon.Start(); }
                watcher.Changed += (_, _) => Soon();
                watcher.Created += (_, _) => Soon();
                watcher.Renamed += (_, _) => Soon();
                watcher.EnableRaisingEvents = true;
                _syncWatchers.Add(watcher);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private void StopSync()
    {
        foreach (var watcher in _syncWatchers) watcher.Dispose();
        _syncWatchers.Clear();
        _syncSoon?.Dispose();
        _syncSoon = null;
        _syncPage = -1;
    }

    /// <summary>A page that just opened takes everything the app says; only then what it changes starts to count.</summary>
    private void TakeAll(CoreWebView2 core, int generation)
    {
        _settingsSeen = null;
        _settingsRetries = 0;
        var app = CentralT3Sync.Read(ReadText(AppSide));
        // Also what was already known: this page may have been closed when it changed.
        foreach (var (key, entry) in app)
            if (!_mine.TryGetValue(key, out var mine) || entry.Time >= mine.Time) Put(core, key, entry);
        TakeSettings(core);
        Tell2(core, $"{Bridge}?.liga()");
        _syncPage = generation;
    }

    private void Follow(CoreWebView2 core)
    {
        if (SyncFolder is null || _syncPage != _generation) return;
        var newer = CentralT3Sync.Newer(_mine, CentralT3Sync.Read(ReadText(AppSide))).ToArray();
        foreach (var (key, entry) in newer) Put(core, key, entry);
        TakeSettings(core);
    }

    private void Put(CoreWebView2 core, string key, CentralT3Sync.Entry entry)
    {
        _mine[key] = entry;
        Tell2(core, $"{Bridge}?.apply({JsonSerializer.Serialize(key)},{JsonSerializer.Serialize(entry.Value)})");
    }

    private void TakeSettings(CoreWebView2 core)
    {
        var file = ReadText(SettingsFile);
        if (file is null)
        {
            if (File.Exists(SettingsFile) && _settingsRetries < 3 && _syncSoon is not null && !Gone)
            {
                _settingsRetries++;
                _syncSoon.Stop();
                _syncSoon.Interval = 300;
                _syncSoon.Start();
            }
            return;
        }
        _settingsRetries = 0;
        if (_syncSoon is not null) _syncSoon.Interval = 150;
        if (file == _settingsSeen || CentralT3Sync.ForPage(file) is not { } shared) return;
        _settingsSeen = file;
        Tell2(core, $"{Bridge}?.conf({shared})");
    }

    private void Keep(string key, string? before, string? after)
    {
        if (key == CentralT3Sync.SettingsKey)
        {
            if (CentralT3Sync.Merge(ReadText(SettingsFile), before, after) is { } text && WriteText(SettingsFile, text)) _settingsSeen = text;
            return;
        }
        if (!CentralT3Sync.Keys.Contains(key) || after is { Length: > CentralT3Sync.MaxValue }) return;
        var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_mine.TryGetValue(key, out var known)) time = Math.Max(time, known.Time + 1);
        _mine[key] = new(after, time);
        WriteText(CentralSide, CentralT3Sync.Write(_mine));
    }
}
