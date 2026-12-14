using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIUsageMonitor;

// ---------------------------------------------------------------- sleeping tabs
// Suspend idle pages to reduce memory usage. Each site keeps a page
// process of 100-500 MB even out of sight. Like Edge's sleeping tabs:
//   - a site not shown for 5 minutes is suspended;
//   - not shown for 30 minutes, or the Central away (tray or minimized) for 10 minutes, its page is let go entirely
//     and the process ends; the tab stays in the row, dimmed, and a click opens it again on the page it was showing.
// Never put to sleep: the chats and the Mesa (they receive answers), Flow (its credits are read from the page), the
// AI's browser (an agent may be driving it), the Arsenal, previews and changes, a page still loading, one playing sound
// or still downloading, and, for ten minutes, a page and the new tab it opened (a sign-in may be under way; on another
// site, up to two hours). A page with something typed in it or a file chosen may be suspended, but is not let go until it
// goes to another page or the tab is closed.
internal sealed partial class CentralForm
{
    private static readonly TimeSpan SuspendAfter = TimeSpan.FromMinutes(5), AiSuspendAfter = TimeSpan.FromMinutes(3), ReleaseAfter = TimeSpan.FromMinutes(30), ReleaseAway = TimeSpan.FromMinutes(10), SignInTime = TimeSpan.FromMinutes(10), KeepFor = TimeSpan.FromHours(2);
    private System.Windows.Forms.Timer? _sleepTimer;
    private DateTime _awaySince = DateTime.MaxValue;

    private void StartSleeping()
    {
        if (_settings.Volatile) return;   // a check controls its own tabs
        _sleepTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _sleepTimer.Tick += (_, _) => SleepTick();
        _sleepTimer.Start();
        FormClosed += (_, _) => _sleepTimer.Dispose();
    }

    /// <summary>A page holds something typed or chosen and not sent: an update waits for it.</summary>
    internal bool HasDrafts => AllPages.Any(t => t.View is { IsDisposed: false } && (t.EditedAt != DateTime.MinValue || t.Unwatched || t.ChatDraft));

    private bool CanSleep(CentralTab tab) =>
        !HasTurn(tab) && !tab.IsT3 && tab.Id is not (T3MacId or ClaudeWebId or ChatGptId or OpenBotId) &&!tab.IsOrca && !tab.IsHabblaud && !tab.IsChat && !tab.IsArsenal && !tab.IsBrowser && !IsFlow(tab) && !tab.IsPopup && !tab.IsFilePreview && tab.DiffJson is null && !tab.Loading && tab.Downloads.Count == 0 && !MaySignIn(tab) && !(DateTime.Now - tab.SentAt < SignInTime);

    /// <summary>
    /// Web AI tabs (Claude, ChatGPT, T3 Mac) may be suspended (never released/closed) while out of sight
    /// to save Pc RAM/CPU; resuming wakes them in place with conversations intact.
    /// </summary>
    private bool CanSuspendAi(CentralTab tab, bool away) =>
        !HasTurn(tab) && !tab.Loading && tab.Downloads.Count == 0 && !MaySignIn(tab) && !(DateTime.Now - tab.SentAt < SignInTime)
        && (tab.Id is ClaudeWebId or ChatGptId or OpenBotId || (tab.Id == T3MacId && away));

    /// <summary>
    /// A page that opened a new tab a moment ago, and that tab: if it is a sign-in, one answers the other. With the new
    /// tab on a site other than the one it came from, the wait is long: a sign-in can take its time.
    /// </summary>
    private bool MaySignIn(CentralTab tab) =>
        _tabs.Any(t => t.OpenedBy is { } opener && t.View is not null && DateTime.Now - t.OpenedAt < (Elsewhere(t) ? KeepFor : SignInTime) && (ReferenceEquals(t, tab) || ReferenceEquals(opener, tab)));

    private static bool Elsewhere(CentralTab child) =>
        Uri.TryCreate(child.Address, UriKind.Absolute, out var here) && Uri.TryCreate(child.OpenedFrom, UriKind.Absolute, out var from) &&
        !here.Authority.Equals(from.Authority, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Says only that the user typed, chose, dropped or sent something on the page: no field is read. Runs on the page and
    /// on every frame of it, each telling by its own channel (a frame of another site reaches no other); search fields do not count.
    /// </summary>
    private const string EditScript = """
        (() => {
          try {
            const last = {};
            const tell = kind => {
              try {
                const now = Date.now();
                if (now - (last[kind] || 0) < 15000) return;
                window.chrome.webview.postMessage({ quotadeskEdited: kind });
                last[kind] = now;
              } catch { }
            };
            const on = (type, act) => window.addEventListener(type, e => { try { if (e.isTrusted) act(e, e.composedPath()[0]); } catch { } }, { capture: true, passive: true });
            const field = (e, at) => { if (at && at.type === 'file') tell('file'); else if (!at || at.type !== 'search') tell('text'); };
            on('input', field);
            on('change', field);
            on('submit', () => tell('file'));
            on('drop', e => { if ([...(e.dataTransfer?.types || [])].includes('Files')) tell('file'); });
            on('paste', e => { if ([...(e.clipboardData?.types || [])].includes('Files')) tell('file'); });
          } catch { }
        })();
        """;

    /// <summary>True when the first document is sure to be watched: only then may the page be let go by itself.</summary>
    private static async Task<bool> WatchEditsAsync(CentralTab tab, WebView2 view, CoreWebView2 core)
    {
        void Heard(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object || !doc.RootElement.TryGetProperty("quotadeskEdited", out var kind)) return;
                tab.EditedAt = DateTime.Now;
                if (kind.ValueEquals("file")) tab.SentAt = DateTime.Now;   // it may be on its way: not even suspended for a while
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { }
        }
        core.WebMessageReceived += (_, e) =>
        {
            try { if (ReferenceEquals(tab.View, view) && OriginOf(e.Source) is { } origin && origin == OriginOf(core.Source)) Heard(e.WebMessageAsJson); }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException) { }
        };
        // An embedded form (another site's, or a frame inside a frame) answers for its tab; all it can do is keep it open.
        void Listen(CoreWebView2Frame frame)
        {
            try
            {
                frame.WebMessageReceived += (_, e) =>
                {
                    try { if (ReferenceEquals(tab.View, view)) Heard(e.WebMessageAsJson); }
                    catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException) { }
                };
                frame.FrameCreated += (_, e) => Listen(e.Frame);
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or NotImplementedException) { }   // an older WebView2
        }
        core.FrameCreated += (_, e) => Listen(e.Frame);
        // Another page (not a change of address within the same one): nothing of the old one is left to lose.
        core.ContentLoading += (_, _) => { if (ReferenceEquals(tab.View, view)) tab.EditedAt = tab.SentAt = DateTime.MinValue; };
        try
        {
            // WebView2 promises the script on the next document only once this ends: the address is opened after it.
            var ready = core.AddScriptToExecuteOnDocumentCreatedAsync(EditScript);
            if (await Task.WhenAny(ready, Task.Delay(5000)) != ready) return false;
            await ready;
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { return false; }
    }

    /// <summary>The page's core, or null: with its browser process gone the control throws instead of answering.</summary>
    private static CoreWebView2? CoreOf(CentralTab? tab)
    {
        try { return tab?.View?.CoreWebView2; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    /// <summary>
    /// The page's browser process ended and its notice (ProcessFailed) is late or lost. The core may still be
    /// there, so the process itself is looked at.
    /// </summary>
    private static bool Dead(CentralTab tab)
    {
        if (tab.View is not { IsDisposed: false } || tab.Opening is not { IsCompletedSuccessfully: true }) return false;
        if (CoreOf(tab) is not { } core) return true;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)core.BrowserProcessId);
            return process.HasExited;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Every page whose process ended unheard, treated like one whose notice came (the same limits).</summary>
    private void BuryDead()
    {
        var pages = _arsenal is { } arsenal ? AllPages.Append(arsenal) : AllPages;
        foreach (var tab in pages.ToArray())
        {
            if (!Dead(tab) || tab.View is not { } view) continue;
            if (tab.IsChat) ChatFallen(tab, view, tab.Host); else Fallen(tab, view, tab.Host);
        }
    }

    private static bool PlaysAudio(CoreWebView2 core)
    {
        try { return core.IsDocumentPlayingAudio; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException or NotImplementedException) { return false; }
    }

    /// <summary>Flow by its id or by the page it shows (a tab opened with "+" on Flow is read the same way).</summary>
    private static bool IsFlow(CentralTab tab) =>
        tab.Id == "flow" || (Uri.TryCreate(tab.Address, UriKind.Absolute, out var page) && page.Host is "flow.google.com" or "labs.google");

    /// <summary>Marks the tab asleep only if the page really suspended and is still the same one.</summary>
    private async Task SuspendAsync(CentralTab tab, CoreWebView2 core)
    {
        try
        {
            var done = await core.TrySuspendAsync();
            var away = !Visible || WindowState == FormWindowState.Minimized;
            if (done && !IsDisposed && ReferenceEquals(CoreOf(tab), core) && (away || !ReferenceEquals(_current, tab)))
            {
                tab.Sleeping = true;
                _strip.Invalidate();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }

    private void SleepTick()
    {
        if (IsDisposed) return;
        BuryDead();
        var now = DateTime.Now;
        var away = !Visible || WindowState == FormWindowState.Minimized;
        var awayFor = away && _awaySince != DateTime.MaxValue ? now - _awaySince : TimeSpan.Zero;
        var changed = false;
        // A sign-in pop-up still open keeps the page it came from (and the one that opened that one): it must be there to
        // receive the answer. The other sites rest as usual.
        var waiting = new HashSet<CentralTab>();
        foreach (var popup in _tabs.Where(t => t.IsPopup && t.View is not null))
            for (var up = popup.OpenedBy; up is not null && waiting.Add(up); up = up.OpenedBy) { }
        foreach (var tab in _tabs.Concat(_hiddenPages.Values).ToArray())
        {
            var isHidden = _hiddenPages.ContainsKey(tab.Id);
            if (!away && !isHidden && ReferenceEquals(tab, _current)) { tab.LastSeen = now; continue; }
            if (tab.Opening is { IsCompleted: false } || CoreOf(tab) is not { } core) continue;
            // Music playing or a file arriving: the page is in use, and both waits begin when that ends.
            if (Watching(tab.Id) || tab.Downloads.Count > 0 || PlaysAudio(core)) { tab.LastSeen = now; continue; }
            var unseen = now - tab.LastSeen;
            var signingIn = waiting.Contains(tab);
            if (CanSleep(tab))
            {
                if (!signingIn && !tab.Unwatched && tab.EditedAt == DateTime.MinValue && (unseen >= ReleaseAfter || awayFor >= ReleaseAway && unseen >= ReleaseAway)) { Release(tab); changed = true; continue; }
                if (unseen < SuspendAfter || tab.Sleeping || signingIn) continue;
                try
                {
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    _ = SuspendAsync(tab, core);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
            }
            else if (CanSuspendAi(tab, away))
            {
                var limit = tab.Id == T3MacId ? SuspendAfter : AiSuspendAfter;
                if (unseen < limit || tab.Sleeping || signingIn) continue;
                try
                {
                    core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    _ = SuspendAsync(tab, core);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
            }
        }
        if (!Watching(T3Id) && _t3Host is { HasPage: true } t3Host)
        {
            if (!away && _t3Host.Visible) t3Host.LastSeen = now;
            else if (!t3Host.IsSuspended && now - t3Host.LastSeen >= AiSuspendAfter) t3Host.Rest(suspend: true);
        }
        SleepHabblaud(now, away, awayFor);
        if (changed) _strip.Invalidate();
    }

    internal int CountSuspendableBackgroundPages()
    {
        var away = !Visible || WindowState == FormWindowState.Minimized;
        var count = 0;
        foreach (var tab in AllPages.Concat(_hiddenPages.Values).ToArray())
        {
            if (!away && ReferenceEquals(tab, _current) && !_hiddenPages.ContainsKey(tab.Id)) continue;
            if (Watching(tab.Id) || CoreOf(tab) is not { } core || tab.Loading || tab.Downloads.Count > 0 || HasTurn(tab) || PlaysAudio(core)) continue;
            if (!tab.Sleeping && (CanSleep(tab) || tab.Id is ClaudeWebId or ChatGptId or OpenBotId or T3MacId)) count++;
        }
        if (!Watching(T3Id) && _t3Host is { HasPage: true, IsSuspended: false } && (away || !_t3Host.Visible)) count++;
        return count;
    }

    internal int SuspendBackgroundPages()
    {
        if (IsDisposed) return 0;
        var away = !Visible || WindowState == FormWindowState.Minimized;
        var count = 0;
        foreach (var tab in AllPages.Concat(_hiddenPages.Values).ToArray())
        {
            if (!away && ReferenceEquals(tab, _current) && !_hiddenPages.ContainsKey(tab.Id)) continue;
            if (Watching(tab.Id) || CoreOf(tab) is not { } core || tab.Loading || tab.Downloads.Count > 0 || HasTurn(tab) || PlaysAudio(core)) continue;
            if (!(CanSleep(tab) || tab.Id is ClaudeWebId or ChatGptId or OpenBotId or T3MacId) || tab.Sleeping) continue;
            try
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                _ = SuspendAsync(tab, core);
                count++;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
        }
        if (!Watching(T3Id) && _t3Host is { HasPage: true, IsSuspended: false } && (away || !_t3Host.Visible) && _t3Host.Rest(suspend: true)) count++;
        return count;
    }

    /// <summary>The page is closed and its process ends; the tab keeps its place and the address it was on.</summary>
    private void Release(CentralTab tab)
    {
        if (tab.View is not { } view) return;
        if (Web(tab.Address)) tab.ResumeAddress = tab.Address;
        tab.View = null;
        tab.Opening = null;
        tab.PageReady = false;
        tab.Loading = false;
        tab.Downloads.Clear();
        tab.EditedAt = tab.SentAt = DateTime.MinValue;
        tab.CanBack = tab.CanForward = false;
        tab.Sleeping = true;
        _host.Controls.Remove(view);
        try { view.Dispose(); } catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { }
    }
}
