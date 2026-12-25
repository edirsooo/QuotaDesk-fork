using System.Diagnostics;

namespace AIUsageMonitor;

/// <summary>What the settings page needs from the additions (history, phone, Telegram, updates).</summary>
internal sealed class ExtrasHost
{
    public Action OpenHistory { get; init; } = () => { };
    public Action PhoneChanged { get; init; } = () => { };
    public Func<IReadOnlyList<string>> PhoneLinks { get; init; } = () => [];
    public Func<string?> PhoneError { get; init; } = () => null;
    public Func<IWin32Window, Task> TelegramConnect { get; init; } = _ => Task.CompletedTask;
    public Action TelegramTest { get; init; } = () => { };
    public Func<string> TelegramStatus { get; init; } = () => "";
    public Func<Task<string>> UpdateCheck { get; init; } = () => Task.FromResult("");
    public Func<string> UpdateStatus { get; init; } = () => "";
}

internal sealed partial class MonitorContext
{
    private readonly CreditAlerts _creditAlerts = new();
    private readonly UsageHistory _history = new();
    private readonly object _extrasSync = new();
    private readonly List<(IReadOnlyList<AgentStatus> Agents, IReadOnlyList<UsageHistory.Point> Points, DateTimeOffset Now, bool NotifyCredits, int ExpiryDays, IReadOnlyDictionary<string, ReadHealth.State> Health)> _extrasQueue = [];
    private Task _extrasTask = Task.CompletedTask;
    private bool _extrasRunning;
    private bool _extrasStopping;
    private HistoryForm? _historyForm;
    private PhoneServer? _phone;
    private TelegramBot? _telegram;
    private AutoUpdater? _updater;
    private IReadOnlyList<AgentStatus> _lastAgents = [];

    private void StartExtras()
    {
        _telegram = new TelegramBot(_settings, () => PhoneServer.Addresses(_settings.PhonePort, _settings.PhoneKey ?? "").FirstOrDefault() is { } l && _settings.PhoneEnabled ? l : null);
        _telegram.Start();
        ApplyPhone();
        NoticeSound.Enabled = _settings.NoticeSounds;
        NoticeSound.Volume = _settings.NoticeVolume;
        _updater = new AutoUpdater(_settings, CanRestartForUpdate, (t, x) => Announce(t, x, false, NoticeSound.Kind.Updated), start =>
        {
            try
            {
                // The last word is here, on the window's own thread: nothing can be typed between this answer and the exit.
                return _form.Invoke(() =>
                {
                    if (!CanRestartForUpdate()) return false;
                    start();
                    _form.BeginInvoke(Exit);
                    return true;
                });
            }
            catch (InvalidOperationException) { return false; }
        });
        _updater.Start();
        // settings that came back other than they were left say why, once.
        if (_settings.LoadProblem is { } mine) Announce("Ajustes", mine, true);
#if WITH_CENTRAL
        if (CentralPreferences.LoadProblem is { } hers) Announce("Ajustes da Central", hers, true);
#endif
    }

    private bool CanRestartForUpdate()
    {
        if (_todo is { Unsaved: true }) return false;   // the routine still has something to save
        var busy = false;
        try
        {
            _form.Invoke(() =>
            {
#if WITH_CENTRAL
                // The Central hidden in the tray still holds its tabs, so it counts as open.
                busy = _central is { IsDisposed: false };
#endif
                busy |= FocusTimer.Active || AutoUpdater.InputWindow(Application.OpenForms.Cast<Form>().ToArray()) is not null;
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return false; }
        // A render reported by another program is never cut by a restart either.
        if (RenderStatus.Scan(DateTimeOffset.Now).Active is not null) return false;
        // Nor a cleanup that is scanning or sending files to the Recycle Bin.
        if (DiskCleanup.Busy) return false;
        return !busy;
    }

    private void StopExtras()
    {
        _phone?.Dispose();
        _telegram?.Dispose();
        _updater?.Dispose();
        // Wait briefly for the serial background writer to flush the queued history/alert work on exit.
        Task pending;
        lock (_extrasSync) { _extrasStopping = true; pending = _extrasTask; }
        try { pending.Wait(1500); } catch (AggregateException) { }
        if (_historyForm is { IsDisposed: false }) _historyForm.Dispose();
    }

    private AgentStatus AnnotateCredits(AgentStatus a, DateTimeOffset now, IReadOnlyDictionary<string, ReadHealth.State> health) =>
        _settings.NotifyCreditAlerts
            ? CreditAlerts.Annotate(a, now, _settings.CreditExpiryDays, id => health.TryGetValue(id, out var st) && st is { FirstFail: not null, Visits: >= 2 })
            : a;

    /// <summary>After each update of the panel: dispatches board publish, history write and credit alerts to the serial worker.</summary>
    private void AfterDisplay(IReadOnlyList<AgentStatus> agents, DateTimeOffset now, IReadOnlyDictionary<string, ReadHealth.State> health)
    {
        _lastAgents = agents;
        var points = UsageHistory.PointsOf(agents, now).ToList();
        var notifyCredits = _settings.NotifyCreditAlerts;
        var expiryDays = _settings.CreditExpiryDays;
        lock (_extrasSync)
        {
            if (_extrasStopping) return;
            _extrasQueue.Add((agents, points, now, notifyCredits, expiryDays, health));
            // Bound worker queue backlog while keeping latest sample and any renewal/reset boundary intact.
            if (_extrasQueue.Count > 32) CompactExtrasQueueLocked();
            if (!_extrasRunning)
            {
                _extrasRunning = true;
                _extrasTask = Task.Run(DrainExtrasQueue);
            }
        }
    }

    private void CompactExtrasQueueLocked()
    {
        for (var i = 1; i < _extrasQueue.Count - 1 && _extrasQueue.Count > 32;)
        {
            var prev = _extrasQueue[i - 1].Points;
            var cur = _extrasQueue[i].Points;
            var hasShift = cur.Count != prev.Count || cur.Any(p => prev.FirstOrDefault(q => q.Key == p.Key && q.Group == p.Group) is not { } old ||
                old.ResetsAt != p.ResetsAt || old.Used - p.Used >= 15 || (p.Credits > old.Credits && old.ResetsAt <= p.At));
            if (hasShift) i++;
            else _extrasQueue.RemoveAt(i);
        }
    }

    private void DrainExtrasQueue()
    {
        while (true)
        {
            List<(IReadOnlyList<AgentStatus> Agents, IReadOnlyList<UsageHistory.Point> Points, DateTimeOffset Now, bool NotifyCredits, int ExpiryDays, IReadOnlyDictionary<string, ReadHealth.State> Health)> batch;
            lock (_extrasSync)
            {
                if (_extrasQueue.Count == 0) { _extrasRunning = false; return; }
                batch = [.. _extrasQueue];
                _extrasQueue.Clear();
            }
            var latest = batch[^1];
            QuotaBoard.Publish(latest.Agents);
            var combinedPoints = batch.SelectMany(b => b.Points).ToList();
            if (combinedPoints.Count > 0) _history.Record(combinedPoints);
            if (latest.NotifyCredits)
            {
                var notices = _creditAlerts.Check(
                    latest.Agents.FirstOrDefault(a => a.Id == "creative"),
                    latest.Now,
                    latest.ExpiryDays,
                    id => latest.Health.TryGetValue(id, out var st) && st is { FirstFail: not null, Visits: >= 2 },
                    id => latest.Health.TryGetValue(id, out var st) ? st.FirstFail : null);
                if (notices.Count > 0 && !_exiting && !_form.IsDisposed)
                {
                    try
                    {
                        _form.BeginInvoke(() =>
                        {
                            if (_exiting || _form.IsDisposed) return;
                            foreach (var n in notices)
                                Announce(n.Title, n.Text, n.Warning, n.Key.StartsWith("broken") ? NoticeSound.Kind.ReadingBroken : NoticeSound.Kind.CreditsExpiring);
                        });
                    }
                    catch (InvalidOperationException) { }
                }
            }
        }
    }

    /// <summary>A notice in the Windows balloon and, when the user wants it, on the phone.</summary>
    private void Announce(string title, string text, bool warning, NoticeSound.Kind? sound = null)
    {
        if (sound is { } kind) NoticeSound.Play(kind);
        var icon = sound is { } s && Enum.TryParse<NoticeKind>(s.ToString(), out var k) ? k : NoticeKind.Info;
        try { ToolToast.Notice(_icon, icon, "QuotaDesk · " + title, text, warning ? ToolTipIcon.Warning : ToolTipIcon.Info, 15_000); }
        catch (ObjectDisposedException) { }
        ToPhone(title, text);
    }

    private void ToPhone(string title, string text, bool reminder = false)
    {
        if (reminder ? !_settings.TelegramReminders : !_settings.TelegramAlerts) return;
        _telegram?.Send((reminder ? "⏰ " : "🔔 ") + title + "\n" + text);
    }

    private void PublishTodo(TodoStore? todo)
    {
        if (todo is null) { QuotaBoard.PublishTodo([]); return; }
        var today = TodoDay.Today;
        QuotaBoard.PublishTodo(todo.Today(today).Where(i => !i.IsDone(today)).Take(8).Select(i => (i.Time is { Length: > 0 } t ? t + " · " : "") + i.Text).ToList());
    }

    private void ApplyPhone()
    {
        // The phone page was dropped: an old setting turns itself off.
        if (_settings.PhoneEnabled) { _settings.PhoneEnabled = false; _settings.Save(); }
        var wanted = _settings.PhoneEnabled || UpdateFeed.Available;
        if (_settings.PhoneEnabled && string.IsNullOrEmpty(_settings.PhoneKey)) { _settings.PhoneKey = PhoneServer.NewKey(); _settings.Save(); }
        _phone?.Dispose();
        _phone = null;
        if (!wanted) return;
        // Without the phone page the server still answers /update/ for the other PCs (the key stays unknown to them).
        _phone = new PhoneServer(_settings.PhonePort, _settings.PhoneEnabled ? _settings.PhoneKey! : PhoneServer.NewKey(), ScenePngAsync);
        _phone.Start();
    }

    /// <summary>The rooms with every character and card, in two rows, as PNG (made on the UI thread).</summary>
    private Task<byte[]?> ScenePngAsync()
    {
        var done = new TaskCompletionSource<byte[]?>();
        try
        {
            _form.BeginInvoke(() =>
            {
                try
                {
                    var keep = _form.FooterCard;
                    _form.FooterCard = 330;
                    try
                    {
                        using var bmp = _form.SceneStrip(1.4f, !_form.Visible);
                        done.TrySetResult(bmp is null ? null : Jpeg(bmp));
                    }
                    finally { _form.FooterCard = keep; }
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException) { done.TrySetResult(null); }
            });
        }
        catch (InvalidOperationException) { done.TrySetResult(null); }
        return done.Task;
    }

    public static byte[] Jpeg(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        var codec = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        using var p = new System.Drawing.Imaging.EncoderParameters(1);
        p.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 86L);
        bmp.Save(ms, codec, p);
        return ms.ToArray();
    }

    private void OpenHistory() => OpenHistory("Histórico");

    private void OpenHistory(string tab)
    {
        // Brought to the front from wherever it is asked; never forced above the other windows.
        if (_historyForm is not { IsDisposed: false })
        {
            _historyForm = new HistoryForm(_history, () => _lastAgents, _settings, tab);
            _historyForm.FormClosed += (_, _) => _historyForm = null;
        }
        else _historyForm.Reread();   // already open, maybe since yesterday: what was recorded meanwhile
        BringWindowToFront(_historyForm);
    }

    private ExtrasHost Extras => new()
    {
        OpenHistory = OpenHistory,
        PhoneChanged = ApplyPhone,
        PhoneLinks = () => _settings.PhoneEnabled ? PhoneServer.Addresses(_settings.PhonePort, _settings.PhoneKey ?? "") : [],
        PhoneError = () => _phone?.Error,
        TelegramConnect = ConnectTelegramAsync,
        TelegramTest = () => _telegram?.Send("🔔 Teste do QuotaDesk\nOs avisos vão chegar assim.\n\n" + QuotaBoard.Summary(DateTimeOffset.Now)),
        TelegramStatus = () => (_telegram?.Status ?? "") + (_settings.TelegramChat is null ? "" : " Chat pareado."),
        UpdateCheck = async () => _updater is null ? "" : await _updater.CheckAsync(CancellationToken.None, applyNow: true),
        UpdateStatus = () => AutoUpdater.IsPublisher
            ? _phone?.Error is { } problem ? "Não está publicando: " + problem
            : "Este PC publica as atualizações para outros PCs da rede local (a cada build). Endereço para eles: " + Environment.MachineName + ":" + _settings.PhonePort
            : _updater?.Status ?? ""
    };

    private async Task ConnectTelegramAsync(IWin32Window owner)
    {
        if (_telegram is null) return;
        var token = TextPrompt.Ask(owner, "Conectar o Telegram",
            "1. No Telegram, abra o @BotFather e mande /newbot (escolha um nome, ex.: QuotaDesk de casa).\n2. Ele responde com um token (123456:ABC...). Cole aqui:", "");
        if (string.IsNullOrWhiteSpace(token)) return;
        try
        {
            var name = await _telegram.SaveTokenAsync(token, CancellationToken.None);
            _settings.TelegramEnabled = true;
            _settings.TelegramChat = null;
            _settings.Save();
            MessageBox.Show(owner, $"Bot {name} conectado.\n\nAgora abra o {name} no Telegram e mande qualquer mensagem (ex.: oi) nos próximos 10 minutos: esse chat passa a receber os avisos.",
                "QuotaDesk · Telegram", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            MessageBox.Show(owner, "Não deu para conectar: " + ex.Message, "QuotaDesk · Telegram", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}

/// <summary>One line of text, in the dark style of the other windows.</summary>
internal sealed class TextPrompt : DarkForm
{
    private readonly TextBox _box = new();

    private TextPrompt(string title, string text, string value) : base(title)
    {
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 230);
        var label = new Label { Text = text, ForeColor = Theme.Text, Bounds = new Rectangle(20, 48, 520, 84), Font = Theme.Font("ui", 9.5f) };
        _box.Bounds = new Rectangle(20, 140, 520, 26);
        _box.Text = value;
        _box.BackColor = Theme.Skin(Color.FromArgb(22, 26, 44));
        _box.ForeColor = Theme.Text;
        _box.BorderStyle = BorderStyle.FixedSingle;
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(340, 182, 96, 30), FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, BackColor = Theme.Skin(Color.FromArgb(34, 40, 70)) };
        var cancel = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(444, 182, 96, 30), FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text, BackColor = Theme.Skin(Color.FromArgb(22, 26, 44)) };
        Controls.AddRange([label, _box, ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    public static string? Ask(IWin32Window owner, string title, string text, string value)
    {
        using var f = new TextPrompt(title, text, value) { TopMost = owner is Form { TopMost: true } };
        return f.ShowDialog(owner) == DialogResult.OK ? f._box.Text.Trim() : null;
    }
}
