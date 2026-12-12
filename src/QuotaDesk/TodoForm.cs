using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>
/// The routine window: today's list, the coming days, the repeating routine, the goals and the focus timer. Check,
/// edit, move a day back or forward, delete (with undo), a reminder time per task, and goals that fill up little by
/// little. One grid for everything, in logical pixels: 24 of margin, rows 46 tall (64 for a measured goal), the editor
/// fixed at the bottom. The list is painted by hand; only the editor uses real controls.
/// </summary>
internal sealed class TodoForm : DarkForm
{
    private const int W = 600, MaxH = 724, MinH = 520, Margin24 = 24, RowHeight = 46, GoalRowHeight = 64, HeaderHeight = 30, EditorHeight = 158;
    /// <summary>
    /// The window's height in logical px: 724 when the screen has room, shorter on a small work area
    /// (a 1080p notebook at 150% has 672) so the editor, the hint and "Desfazer" never fall under the taskbar.
    /// Only the list gets shorter; the editor stays the same at the bottom.
    /// </summary>
    private int H = MaxH;
    private const int GoalsTab = 3, FocusTab = 4;
    private static readonly string[] Tabs = ["Hoje", "Próximos", "Rotina", "Metas", "Foco"];
    private static readonly string[] RepeatKeys = ["none", "daily", "weekdays", "weekly"];
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");

    private readonly TodoStore _store;
    private readonly TextBox _text = new(), _date = new(), _time = new(), _target = new();
    private readonly DarkComboBox _when = new(), _repeat = new();
    private readonly Button _add = new(), _cancel = new();
    private readonly System.Windows.Forms.Timer _undoTimer = new() { Interval = 7000 };
    private readonly System.Windows.Forms.Timer _confettiTimer = new() { Interval = 33 };
    private readonly ToolTip _tips = new() { InitialDelay = 300, ReshowDelay = 100, AutoPopDelay = 8000 };
    private readonly System.Windows.Forms.Timer _dayTimer = new() { Interval = 30_000 };
    private float _s = 1;
    private int _tab, _scroll, _hoverRow = -1;
    private string? _hoverAction, _editing, _progressFor, _hoverFocus, _hoverStrip, _lastTip;
    private TodoItem? _removed;
    private List<Row> _rows = [];
    /// <summary>
    /// A click on a task's text checks it only after the double-click time: a double click there edits that
    /// same task and checks nothing. Before, the first click checked it, the list reordered (done ones go last) and the
    /// second click checked and opened the task that had moved under the pointer.
    /// </summary>
    private readonly System.Windows.Forms.Timer _clickTimer = new();
    private (string Id, DateOnly Day)? _pendingToggle;
    /// <summary>The task under the pointer when the button went down; the click acts only if it is still the same one.</summary>
    private string? _downId;
    /// <summary>The button-up that follows a double click is part of it, not a new click.</summary>
    private bool _skipUp;
    /// <summary>The day the "Hoje" tab shows; null = today, following the turn of the day.</summary>
    private DateOnly? _viewDay;
    private DateOnly _shownToday;

    /// <summary>A task was just checked or a goal reached (the character celebrates).</summary>
    public event Action? Checked;

    private sealed record Row(string? Header, TodoItem? Item, bool Warn = false);

    public TodoForm(TodoStore store) : base("Rotina")
    {
        _store = store;
        StartPosition = FormStartPosition.CenterScreen;
        AllowMinimize();
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);

        foreach (var box in new[] { _text, _date, _time, _target })
        {
            box.BorderStyle = BorderStyle.FixedSingle;
            box.BackColor = Theme.Skin(Color.FromArgb(20, 24, 38));
            box.ForeColor = Theme.Text;
            box.HandleCreated += (_, _) => FieldMargin(box);
        }
        _text.PlaceholderText = "Nova tarefa…";
        _text.MaxLength = 140;
        _date.PlaceholderText = "25/11";
        _time.PlaceholderText = "14:30";
        _target.PlaceholderText = "10k";
        // masks that step aside for words and suffixes ("amanhã", "sexta", "9h15", "10k", "-200"); the task's
        // own text (also the amount in "Somar na meta") has none.
        InputMask.Attach(_date, MaskKind.Date, MaskOptions.Soft | MaskOptions.YearOptional);
        InputMask.Attach(_time, MaskKind.Time, MaskOptions.Soft);
        InputMask.Attach(_target, MaskKind.Integer, MaskOptions.Soft | MaskOptions.Decimals);
        foreach (var combo in new[] { _when, _repeat })
        {
            combo.DropDownStyle = ComboBoxStyle.DropDownList;
            combo.FlatStyle = FlatStyle.Flat;
            combo.BackColor = Theme.Skin(Color.FromArgb(20, 24, 38));
            combo.ForeColor = Theme.Text;
            combo.DrawMode = DrawMode.OwnerDrawFixed;
            combo.DrawItem += (sender, e) =>
            {
                if (e.Index < 0) return;
                var box = (ComboBox)sender!;
                using var back = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Color.FromArgb(90, 70, 20) : Theme.Skin(Color.FromArgb(20, 24, 38)));
                e.Graphics.FillRectangle(back, e.Bounds);
                TextRenderer.DrawText(e.Graphics, box.Items[e.Index]!.ToString(), box.Font, new Rectangle(e.Bounds.X + 6, e.Bounds.Y, e.Bounds.Width - 6, e.Bounds.Height),
                    Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            };
        }
        _when.Items.AddRange(["Hoje", "Amanhã", "Outro dia", "Sem data (meta)"]);
        _repeat.Items.AddRange(["Não repete", "Todo dia", "Dias úteis", "Toda semana"]);
        _when.SelectedIndex = 0;
        _repeat.SelectedIndex = 0;
        _when.SelectedIndexChanged += (_, _) => SyncEditor();
        foreach (var button in new[] { _add, _cancel })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.ForeColor = Theme.Text;
            button.Cursor = Cursors.Hand;
        }
        _add.Text = "Adicionar";
        _add.BackColor = Color.FromArgb(120, 86, 12);
        _add.ForeColor = Color.White;
        _add.FlatAppearance.BorderColor = OrgPaint.Accent;
        _cancel.Text = "Cancelar";
        _cancel.BackColor = Theme.Skin(Color.FromArgb(22, 25, 40));
        _cancel.FlatAppearance.BorderColor = Theme.Skin(Color.FromArgb(70, 80, 108));
        _cancel.Visible = false;
        _add.Click += (_, _) => Commit();
        _cancel.Click += (_, _) => StopEditing();
        Controls.AddRange([_text, _when, _date, _time, _target, _repeat, _add, _cancel]);
        Bar.SendToBack();

        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { Commit(); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { if (_editing is not null || _progressFor is not null) StopEditing(); else Close(); e.SuppressKeyPress = true; }
        };
        _undoTimer.Tick += (_, _) => { _undoTimer.Stop(); _removed = null; Invalidate(); };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            if (_pendingToggle is { } pending) { _pendingToggle = null; ApplyToggle(pending.Id, pending.Day); }
        };
        _confettiTimer.Tick += (_, _) => StepConfetti();
        // The window may stay open across the turn of the day: today's list then becomes the new day's.
        _shownToday = Today;
        _dayTimer.Tick += (_, _) =>
        {
            if (Today == _shownToday) return;
            _shownToday = Today;
            if (_viewDay == _shownToday) _viewDay = null;
            if (_editing is null && _progressFor is null && _text.TextLength == 0) EditorDefaults();
            Reload();
        };
        _dayTimer.Start();
        _text.TextChanged += (_, _) => { if (_text.Focused) OrgVoxelOffice.NoteTyping(); };   // he takes the note with you
        _store.Changed += OnStoreChanged;
        FocusTimer.Changed += OnFocusChanged;
        FormClosed += (_, _) =>
        {
            // A click still waiting for a possible double click is not lost when the window closes right after it.
            if (_pendingToggle is { } pending && _store.All.FirstOrDefault(i => i.Id == pending.Id) is { } waiting)
                _store.Toggle(pending.Id, pending.Day, !waiting.IsDone(pending.Day));
            _pendingToggle = null;
            _clickTimer.Stop();
            _store.Changed -= OnStoreChanged;
            FocusTimer.Changed -= OnFocusChanged;
            _undoTimer.Dispose();
            _clickTimer.Dispose();
            _confettiTimer.Dispose();
            _dayTimer.Dispose();
            _tips.Dispose();
        };
        Arrange(DeviceDpi / 96f);
        Reload();
        SyncEditor();
    }

    private void OnStoreChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(Reload); } catch (InvalidOperationException) { }
    }

    /// <summary>The focus timer ticks every half second: only its tab and the tab strip (which shows the time) repaint.</summary>
    private void OnFocusChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        Invalidate(ToDevice(TabsRect));
        if (_tab == FocusTab) Invalidate(ToDevice(ListRect));
    }

    /// <summary>Previews: open on a given tab.</summary>
    internal void ShowTab(int tab, int hoverRow = -1, DateOnly? day = null)
    {
        _tab = Math.Clamp(tab, 0, Tabs.Length - 1);
        _viewDay = day == Today ? null : day;
        _scroll = 0;
        StopEditing();
        Reload();
        _hoverRow = hoverRow < _rows.Count ? hoverRow : -1;
    }

    // ---------------------------------------------------------------- layout

    private int Px(float v) => (int)Math.Round(v * _s);
    private Rectangle ToDevice(RectangleF r) => Rectangle.Round(new RectangleF(r.X * _s - 2, r.Y * _s - 2, r.Width * _s + 4, r.Height * _s + 4));
    private float BarLogical => TitleBar.LogicalHeight;
    private RectangleF TabsRect => new(Margin24, BarLogical + 74, W - 2 * Margin24, 36);
    private RectangleF ListRect => new(Margin24, TabsRect.Bottom + 12, W - 2 * Margin24, H - EditorHeight - (TabsRect.Bottom + 12) - 12);
    // The "Hoje" tab opens with the week strip (one chip per day, arrows for the weeks around); the rows go below it.
    private const int StripHeight = 50, StripGap = 10, ArrowWidth = 28, ChipGap = 6;
    private RectangleF StripRect => new(ListRect.X, ListRect.Y, ListRect.Width, StripHeight);
    private RectangleF RowsRect => _tab == 0 ? new(ListRect.X, ListRect.Y + StripHeight + StripGap, ListRect.Width, ListRect.Height - StripHeight - StripGap) : ListRect;
    private RectangleF ArrowRect(int side) => side < 0 ? new(StripRect.X, StripRect.Y + 11, ArrowWidth, 28) : new(StripRect.Right - ArrowWidth, StripRect.Y + 11, ArrowWidth, 28);
    private RectangleF ChipRect(int index)
    {
        var x0 = StripRect.X + ArrowWidth + ChipGap;
        var width = (StripRect.Width - 2 * (ArrowWidth + ChipGap) - 6 * ChipGap) / 7;
        return new RectangleF(x0 + index * (width + ChipGap), StripRect.Y, width, StripHeight);
    }
    private RectangleF EditorRect => new(0, H - EditorHeight, W, EditorHeight);

    internal override void RefreshChrome()
    {
        base.RefreshChrome();
        foreach (Control control in new Control[] { _text, _date, _time, _target, _when, _repeat })
        {
            control.ForeColor = Theme.Text;
            control.BackColor = Theme.Skin(Color.FromArgb(20, 24, 38));
        }
        _cancel.BackColor = Theme.Skin(Color.FromArgb(22, 25, 40));
        _cancel.ForeColor = Theme.Text;
        _cancel.FlatAppearance.BorderColor = Theme.Skin(Color.FromArgb(70, 80, 108));
        Arrange(_s);
    }

    private void Arrange(float scale)
    {
        _s = scale;
        Bar.Height = Px(TitleBar.LogicalHeight);
        var family = Theme.InterfaceFace;
        Font = new Font(family, 10f);
        _text.Font = new Font(family, 11f);
        _date.Font = _time.Font = _target.Font = _when.Font = _repeat.Font = new Font(family, 10f);
        _add.Font = _cancel.Font = new Font(family, 10f, FontStyle.Bold);
        _when.ItemHeight = _repeat.ItemHeight = Px(24);

        H = FitHeight(scale);
        ClientSize = new Size(Px(W), Px(H));
        ArrangeEditor();
        foreach (var box in new[] { _text, _date, _time, _target }) FieldMargin(box);   // a new font puts it back to zero
        Invalidate();
    }

    /// <summary>Air between the field's edge and its text.</summary>
    private void FieldMargin(TextBox box) { if (box.IsHandleCreated) SendMessage(box.Handle, 0xD3, 1, Px(6)); }   // EM_SETMARGINS, EC_LEFTMARGIN
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, nint wParam, nint lParam);

    // Editor grid (logical px from the editor's top): text 18–48, captions 62, fields 80–110, hint 124.
    private const int FieldsTop = 80, FieldHeight = 30, FieldGap = 10, ButtonWidth = 104;
    private readonly List<(string Caption, float X)> _captions = [];

    /// <summary>
    /// The options flow left to right (the date field only exists for "Outro dia", the target only for a goal);
    /// buttons end at the right margin. While an amount is being added to a goal, only the text box and the buttons show.
    /// </summary>
    private void ArrangeEditor()
    {
        var top = H - EditorHeight;
        var busy = _editing is not null || _progressFor is not null;
        var textWidth = W - 2 * Margin24 - (busy ? ButtonWidth + FieldGap : 0);
        _text.SetBounds(Px(Margin24), Px(top + 18), Px(textWidth), Px(FieldHeight));
        _cancel.SetBounds(Px(W - Margin24 - ButtonWidth), Px(top + 17), Px(ButtonWidth), Px(FieldHeight + 2));
        _cancel.Top = _text.Top + (_text.Height - _cancel.Height) / 2;
        _text.BringToFront();
        _captions.Clear();
        var x = (float)Margin24;
        // Windows decides the height of text boxes and combos: each one is centred on the combo's own line.
        int Centred(Control control) => Px(top + FieldsTop) + (_when.Height - control.Height) / 2;
        void Field(Control control, string caption, int width, bool visible = true)
        {
            visible &= _progressFor is null;
            control.Visible = visible;
            if (!visible) return;
            control.SetBounds(Px(x), Px(top + FieldsTop), Px(width), Px(FieldHeight));
            control.Top = Centred(control);
            _captions.Add((caption, x));
            x += width + FieldGap;
        }
        var goal = _when.SelectedIndex == 3;
        // With the day field showing, the others narrow so "Repetir" does not run into the button.
        var withDay = _when.SelectedIndex == 2;
        Field(_when, "QUANDO", withDay ? 128 : 164);   // "Sem data (meta)" whole, beside the arrow
        // Revisão the mask completes "29/12/26" to "" on leaving; the day box fits the whole date
        // (it showed "/12/2026", cut), and the reminder gives up the 6 px it does not need for "08:30".
        Field(_date, "DIA", 96, withDay);
        Field(_time, "LEMBRETE", withDay ? 64 : 76, !goal);
        Field(_repeat, "REPETIR", withDay ? 120 : 128, !goal);
        Field(_target, "ALVO (OPCIONAL)", 150, goal);
        _add.SetBounds(Px(W - Margin24 - ButtonWidth), Px(top + FieldsTop - 2), Px(ButtonWidth), Px(FieldHeight + 4));
        _add.Top = Centred(_add);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); FollowMonitor(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); FollowMonitor(); ArrangeEditor(); KeepOnScreen(); _text.Focus(); }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // This window sizes itself: Windows' suggested rectangle (which assumes a caption) would add a strip at the bottom.
        e.Cancel = true;
        base.OnDpiChanged(e);
        Arrange(e.DeviceDpiNew / 96f);
        KeepOnScreen();
    }
    protected override void OnLocationChanged(EventArgs e) { base.OnLocationChanged(e); FollowMonitor(); }

    /// <summary>The window may be born on, or dragged to, a monitor with another scale (or another height) than the primary one.</summary>
    private void FollowMonitor()
    {
        if (!IsHandleCreated) return;
        var dpi = GetDpiForWindow(Handle);
        if (dpi == 0) return;
        if (Math.Abs(dpi / 96f - _s) > 0.01f || FitHeight(dpi / 96f) != H) Arrange(dpi / 96f);
    }

    /// <summary>The monitor's work area (without the taskbar) the window is on, or the one under the pointer before it exists.</summary>
    private Rectangle WorkArea => (IsHandleCreated ? Screen.FromHandle(Handle) : Screen.FromPoint(Cursor.Position)).WorkingArea;

    /// <summary>724 logical px when it fits; otherwise the work area minus a little air, never below 520.</summary>
    private int FitHeight(float scale)
    {
        var room = (int)Math.Floor(WorkArea.Height / Math.Max(0.5f, scale)) - 8;
        return Math.Clamp(room, MinH, MaxH);
    }

    /// <summary>Inside the work area of its monitor (like HistoryForm.KeepOnScreen): nothing under the taskbar.</summary>
    private void KeepOnScreen()
    {
        var area = WorkArea;
        if (!area.IntersectsWith(Bounds)) return;   // previews draw it off screen
        var x = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
        var y = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        if (x != Left || y != Top) Location = new Point(x, y);
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);

    /// <summary>
    /// The window has one size per screen scale and nothing else may change it: when it moves between monitors,
    /// Windows proposes a rectangle that counts a caption this window does not have, which left an empty strip below.
    /// </summary>
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified) =>
        base.SetBoundsCore(x, y, Px(W), Px(H), specified | BoundsSpecified.Size);

    // ---------------------------------------------------------------- data

    private static DateOnly Today => TodoDay.Today;
    /// <summary>"25/11" fits the day field; the year only when "25/11" would be read as another one (a past day, or a year ahead).</summary>
    private static string DateField(DateOnly day) => day >= Today && day < Today.AddDays(360)
        ? day.ToString("dd/MM", CultureInfo.InvariantCulture) : day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private DateOnly ViewDay => _viewDay ?? Today;
    /// <summary>First of the seven days on the strip: today in the middle (3 before, 3 after) while the day shown is among them; otherwise the day shown in the middle.</summary>
    private DateOnly StripStart => Math.Abs(ViewDay.DayNumber - Today.DayNumber) <= 3 ? Today.AddDays(-3) : ViewDay.AddDays(-3);

    /// <summary>The day the "Hoje" tab shows. A coming day also becomes the editor's default day.</summary>
    private void SelectDay(DateOnly day)
    {
        var today = Today;
        _viewDay = day == today ? null : day;
        _scroll = 0;
        (_hoverRow, _hoverAction) = (-1, null);
        if (_editing is null && _progressFor is null && _text.TextLength == 0) EditorDefaults();   // a task being written keeps its day
        Reload();
    }

    /// <summary>What "Quando" starts with: the open tab's kind of task; on a coming day of the "Hoje" tab, that day.</summary>
    private void EditorDefaults()
    {
        var today = Today;
        _date.Clear();
        if (_tab == 0 && ViewDay > today)
        {
            if (ViewDay == today.AddDays(1)) _when.SelectedIndex = 1;
            else { _when.SelectedIndex = 2; _date.Text = DateField(ViewDay); }
        }
        else _when.SelectedIndex = _tab switch { 1 => 1, GoalsTab => 3, _ => 0 };
    }

    private void Reload()
    {
        var today = Today;
        var rows = new List<Row>();
        switch (_tab)
        {
            case 0:
            {
                var day = ViewDay;
                var list = _store.On(day, today);
                var late = day == today ? list.Where(i => i.Late(today)).ToList() : [];
                // Late tasks get a section of their own on top, so they are not mistaken for today's.
                if (late.Count > 0)
                {
                    rows.Add(new Row($"Atrasadas · {late.Count}", null, Warn: true));
                    foreach (var item in late) rows.Add(new Row(null, item));
                    if (late.Count < list.Count) rows.Add(new Row("De hoje", null));
                }
                foreach (var item in list.Where(i => !late.Contains(i))) rows.Add(new Row(null, item));
                break;
            }
            case 1:
                DateOnly? last = null;
                foreach (var item in _store.Upcoming(today))
                {
                    if (item.Day != last) { last = item.Day; rows.Add(new Row(TodoText.Day(item.Day!.Value, today), null)); }
                    rows.Add(new Row(null, item));
                }
                break;
            case 2:
                foreach (var item in _store.Routine()) rows.Add(new Row(null, item));
                break;
            case GoalsTab:
                foreach (var item in _store.Goals()) rows.Add(new Row(null, item));
                break;
        }
        _rows = rows;
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        Invalidate();
    }

    private float HeightOf(Row row) => row.Header is not null ? HeaderHeight : _tab == GoalsTab && row.Item!.Measured ? GoalRowHeight : RowHeight;
    private float ContentHeight => _rows.Sum(HeightOf);
    private int MaxScroll => (int)Math.Max(0, ContentHeight - RowsRect.Height);

    private int[] Counts()
    {
        var today = Today;
        return [_store.Today(today).Count(i => !i.IsDone(today)), _store.Upcoming(today).Count, _store.Routine().Count, _store.Goals().Count(i => i.DoneOn is null), 0];
    }

    // ---------------------------------------------------------------- editor

    private void SyncEditor()
    {
        ArrangeEditor();
        // A goal has no day, so neither a reminder nor a repetition.
        if (_when.SelectedIndex == 3) _repeat.SelectedIndex = 0;
        Invalidate();
    }

    private void Commit()
    {
        // Enter comes before the field is left: "29/12/26" becomes first.
        foreach (var box in new[] { _date, _time, _target }) InputMask.Complete(box);
        var today = Today;
        if (_progressFor is { } goalId)
        {
            // "500" adds, "-200" takes back, "=3000" sets the total.
            var raw = _text.Text.Trim();
            var absolute = raw.StartsWith('=');
            if (TodoText.ParseAmount(absolute ? raw[1..] : raw) is not { } amount) { Flag(_text); return; }
            var reached = _store.AddProgress(goalId, amount, today, absolute);
            StopEditing();
            Reload();
            if (reached) Celebrate();
            return;
        }
        var text = _text.Text.Trim();
        if (text.Length == 0) { _text.Focus(); return; }
        DateOnly? day = _when.SelectedIndex switch { 0 => today, 1 => today.AddDays(1), 2 => TodoText.ParseDay(_date.Text, today), _ => null };
        if (_when.SelectedIndex == 2 && day is null) { Flag(_date); return; }
        var time = day is null ? null : TodoText.ParseTime(_time.Text);
        if (day is not null && _time.Text.Trim().Length > 0 && time is null) { Flag(_time); return; }
        var target = day is null ? TodoText.ParseAmount(_target.Text) : null;
        if (day is null && _target.Text.Trim().Length > 0 && target is not > 0) { Flag(_target); return; }
        var repeat = day is null ? "none" : RepeatKeys[Math.Max(0, _repeat.SelectedIndex)];
        // "Hoje, 9h" written past midnight is the coming morning (see TodoDay.Normalize).
        if (_when.SelectedIndex == 0 && _editing is null) day = TodoDay.Normalize(day, time, DateTime.Now);
        if (_editing is { } id) _store.Update(id, text, day, time, repeat, target);
        else _store.Add(text, day, time, repeat, target);
        var stay = _tab == 0 && day is { } chosen && repeat == "none" && chosen >= today;
        StopEditing();
        // Show the list the task went to: on the "Hoje" tab, the day it was written for.
        if (stay) SelectDay(day!.Value);
        else _tab = day is null ? GoalsTab : repeat != "none" && day > today ? 2 : day > today ? 1 : 0;
        Reload();
        _text.Focus();
    }

    /// <summary>A field that could not be read turns red for a moment and takes the focus.</summary>
    private static void Flag(TextBox box)
    {
        var old = box.BackColor;
        box.BackColor = Color.FromArgb(90, 24, 34);
        box.Focus();
        box.SelectAll();
        var timer = new System.Windows.Forms.Timer { Interval = 900 };
        timer.Tick += (_, _) => { timer.Stop(); timer.Dispose(); if (!box.IsDisposed) box.BackColor = old; };
        timer.Start();
    }

    private void StartEditing(TodoItem item)
    {
        var today = Today;
        _progressFor = null;
        _editing = item.Id;
        _text.PlaceholderText = "Nova tarefa…";
        _text.Text = item.Text;
        _time.Text = item.Time ?? "";
        _target.Text = item.Target is { } target ? TodoText.Amount(target) : "";
        _repeat.SelectedIndex = Math.Max(0, Array.IndexOf(RepeatKeys, item.Repeat));
        if (item.Day is not { } day) _when.SelectedIndex = 3;
        else if (day == today) _when.SelectedIndex = 0;
        else if (day == today.AddDays(1)) _when.SelectedIndex = 1;
        else { _when.SelectedIndex = 2; _date.Text = DateField(day); }
        _add.Text = "Salvar";
        _cancel.Visible = true;
        SyncEditor();
        _text.Focus();
        _text.SelectionStart = _text.TextLength;
        Invalidate();
    }

    /// <summary>The "+" of a measured goal: the text box asks how much to add.</summary>
    private void StartProgress(TodoItem item)
    {
        _editing = null;
        _progressFor = item.Id;
        _text.Clear();
        _text.PlaceholderText = "Quanto somar? Ex.: 500 · 1,5k · -200 · =3000";
        _add.Text = "Somar";
        _cancel.Visible = true;
        SyncEditor();
        _text.Focus();
        Invalidate();
    }

    private void StopEditing()
    {
        _editing = null;
        _progressFor = null;
        _text.PlaceholderText = "Nova tarefa…";
        _text.Clear();
        _time.Clear();
        _date.Clear();
        _target.Clear();
        _repeat.SelectedIndex = 0;
        EditorDefaults();
        _add.Text = "Adicionar";
        _cancel.Visible = false;
        SyncEditor();
        Invalidate();
    }

    // ---------------------------------------------------------------- celebration

    private sealed class Confetto
    {
        public float X, Y, Vx, Vy, Spin, Angle, Size;
        public Color Color;
    }

    private readonly List<Confetto> _confetti = [];
    private static readonly Color[] ConfettiColors =
        [Color.FromArgb(255, 196, 64), Color.FromArgb(0, 200, 220), Color.FromArgb(255, 110, 150), Color.FromArgb(96, 220, 140), Color.FromArgb(170, 130, 255), Color.FromArgb(255, 140, 60)];

    /// <summary>A goal was reached: confetti over the window, the character cheers, the jingle plays.</summary>
    private void Celebrate()
    {
        var random = Random.Shared;
        _confetti.Clear();
        for (var i = 0; i < 130; i++)
        {
            // Two bursts, from the lower corners toward the middle, and a rain from the top.
            var side = i % 3;
            _confetti.Add(new Confetto
            {
                X = side == 0 ? 20 : side == 1 ? W - 20 : random.Next(W),
                Y = side == 2 ? -random.Next(120) : H - 180,
                Vx = side == 0 ? 2 + random.NextSingle() * 7 : side == 1 ? -2 - random.NextSingle() * 7 : random.NextSingle() * 2 - 1,
                Vy = side == 2 ? 2 + random.NextSingle() * 3 : -9 - random.NextSingle() * 9,
                Spin = random.NextSingle() * 24 - 12, Angle = random.Next(360), Size = 5 + random.NextSingle() * 5,
                Color = ConfettiColors[random.Next(ConfettiColors.Length)],
            });
        }
        _confettiTimer.Start();
        Checked?.Invoke();
        PanelSound.Celebrate();
    }

    private void StepConfetti()
    {
        foreach (var c in _confetti)
        {
            c.X += c.Vx; c.Y += c.Vy;
            c.Vy += 0.42f;       // gravity
            c.Vx *= 0.985f;      // air
            c.Angle += c.Spin;
        }
        _confetti.RemoveAll(c => c.Y > H + 20);
        if (_confetti.Count == 0) _confettiTimer.Stop();
        Invalidate();
    }

    // ---------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.ScaleTransform(_s, _s);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        var today = Today;

        // Header: the day shown on the "Hoje" tab (today on the others), and how much of it is done.
        var top = BarLogical + 20;
        var shown = _tab == 0 ? ViewDay : today;
        var weekday = shown.ToString("dddd", Pt);
        var title = char.ToUpper(weekday[0], Pt) + weekday[1..] + shown.ToString(", d 'de' MMMM", Pt);
        PcPaint.Text(g, title, Theme.Font("mono", 19f, FontStyle.Bold), shown == today ? Theme.Text : OrgPaint.Accent, Margin24 - 2, top);
        var (done, total, missed) = _store.Summary(shown, today);
        var relative = (shown.DayNumber - today.DayNumber) switch { 0 => "", -1 => "ontem · ", 1 => "amanhã · ", < 0 => "dia passado · ", _ => "" };
        var summary = relative + (total == 0 ? shown == today ? "nenhuma tarefa hoje" : "nenhuma tarefa"
            : shown > today ? total == 1 ? "1 tarefa" : $"{total} tarefas"
            : done == total && missed == 0 ? shown == today ? "tudo feito hoje" : "tudo feito"
            : $"{done} de {total} feitas");
        var summaryColor = total > 0 && done == total && missed == 0 && shown <= today ? Theme.Green : missed > 0 ? Theme.Amber : Theme.Label;
        PcPaint.RightText(g, summary, Theme.Font("mono", 12.5f, FontStyle.Bold), summaryColor, W - Margin24, top + 6);
        PcPaint.Bar(g, new RectangleF(Margin24, top + 34, W - 2 * Margin24, 6), total == 0 ? 0 : done * 100.0 / total, done == total && total > 0 ? Theme.Green : OrgPaint.Accent);

        // Tabs.
        var tabs = TabsRect;
        var counts = Counts();
        var tabWidth = tabs.Width / Tabs.Length;
        using (var track = Theme.Rounded(tabs, 9))
        using (var trackFill = new SolidBrush(Theme.Skin(Color.FromArgb(18, 21, 34)))) g.FillPath(trackFill, track);
        for (var i = 0; i < Tabs.Length; i++)
        {
            var r = new RectangleF(tabs.X + i * tabWidth + 3, tabs.Y + 3, tabWidth - 6, tabs.Height - 6);
            var active = i == _tab;
            if (active)
                using (var pill = Theme.Rounded(r, 7))
                using (var fill = new SolidBrush(Color.FromArgb(64, 50, 16))) g.FillPath(fill, pill);
            // The focus tab shows the time left while the timer runs, whatever tab is open.
            var label = i == FocusTab ? FocusTimer.Active ? FocusTimer.Clock : Tabs[i] : Tabs[i] + (counts[i] > 0 ? $"  {counts[i]}" : "");
            var font = Theme.Font("mono", 12.5f, active ? FontStyle.Bold : FontStyle.Regular);
            var size = g.MeasureString(label, font);
            var color = active ? OrgPaint.Accent : i == FocusTab && FocusTimer.Active ? FocusTimer.Current == FocusTimer.Phase.Break ? Theme.Green : OrgPaint.Accent : Theme.TextDim;
            PcPaint.Text(g, label, font, color, r.X + (r.Width - size.Width) / 2, r.Y + (r.Height - size.Height) / 2 + 1);
        }

        // List (on the "Hoje" tab, under the week strip).
        if (_tab == 0) PaintStrip(g, today);
        var list = _tab == FocusTab ? ListRect : RowsRect;
        var state = g.Save();
        g.SetClip(list, CombineMode.Intersect);
        if (_tab == FocusTab) PaintFocus(g, list, today);
        else
        {
            var y = list.Y - _scroll;
            if (_rows.Count == 0)
            {
                var empty = _tab switch { 0 when ViewDay < today => "Nenhuma tarefa neste dia.", 0 when ViewDay > today => "Nada marcado para este dia. Escreva abaixo para marcar.",
                    0 => "Nada para hoje. Escreva a primeira tarefa abaixo.", 1 => "Nenhuma tarefa marcada para os próximos dias.",
                    2 => "Nenhuma tarefa que se repete. Escolha \"Todo dia\" ao criar.",
                    _ => "Nenhuma meta. Escolha \"Sem data (meta)\" abaixo; com um alvo (ex.: 10k) ela vira uma barra que você vai enchendo." };
                PcPaint.Text(g, empty, Theme.Font("mono", 12.5f), Theme.TextDim, list.X, list.Y + 14, list.Width);
            }
            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var height = HeightOf(row);
                if (y + height >= list.Y && y <= list.Bottom)
                {
                    if (row.Header is { } header) PcPaint.Text(g, header.ToUpperInvariant(), Theme.Font("mono", 11f, FontStyle.Bold), row.Warn ? Theme.Red : OrgPaint.Accent, list.X, y + 10);
                    else PaintRow(g, row.Item!, new RectangleF(list.X, y, list.Width, height), i == _hoverRow, today);
                }
                y += height;
            }
        }
        g.Restore(state);
        if (_tab != FocusTab && MaxScroll > 0)
        {
            // A thin thumb shows there is more.
            var track = new RectangleF(list.Right + 6, list.Y, 3, list.Height);
            var thumbHeight = Math.Max(24, track.Height * list.Height / ContentHeight);
            using var thumb = new SolidBrush(Theme.Skin(Color.FromArgb(70, 80, 108)));
            g.FillRectangle(thumb, track.X, track.Y + (track.Height - thumbHeight) * _scroll / MaxScroll, track.Width, thumbHeight);
        }

        // Editor.
        var editor = EditorRect;
        using (var back = new SolidBrush(Theme.Skin(Color.FromArgb(9, 11, 19)))) g.FillRectangle(back, editor);
        using (var line = new Pen(Theme.Skin(Color.FromArgb(30, 36, 54)))) g.DrawLine(line, 0, editor.Y, W, editor.Y);
        foreach (var (caption, x) in _captions)
            PcPaint.Text(g, caption, Theme.Font("mono", 10.5f, FontStyle.Bold), Theme.Label, x - 1, editor.Y + FieldsTop - 18);
        if (_progressFor is { } goalId && _store.All.FirstOrDefault(i => i.Id == goalId) is { } goal)
        {
            PcPaint.Text(g, "SOMAR NA META", Theme.Font("mono", 10.5f, FontStyle.Bold), Theme.Label, Margin24 - 1, editor.Y + FieldsTop - 18);
            PcPaint.Text(g, $"{goal.Text} · {TodoText.Amount(goal.Progress)} de {TodoText.Amount(goal.Target ?? 0)}", Theme.Font("mono", 12.5f), Theme.Text,
                Margin24 - 1, editor.Y + FieldsTop + 4, W - 2 * Margin24 - ButtonWidth - FieldGap);
        }
        var hint = _removed is not null ? "Tarefa apagada.  Desfazer"
            : _progressFor is not null ? "Enter soma. -200 desconta; =3000 define o total. Esc cancela."
            : _editing is not null ? "Editando. Esc cancela."
            : _when.SelectedIndex == 3 ? "Alvo: 10k, 2.500, 30… Depois use o + da meta para somar o que já fez."
            : "Enter adiciona. Lembrete: 8, 14:30 ou 9h15. Dia: 25/11, sexta…";
        PcPaint.Text(g, hint, Theme.Font("mono", 11f), _removed is not null ? OrgPaint.Accent : Theme.TextDim, Margin24 - 1, editor.Y + 124, W - 2 * Margin24);

        // Confetti goes over everything painted here (the editor's own controls stay above it).
        foreach (var c in _confetti)
        {
            var piece = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(c.Angle);
            using var brush = new SolidBrush(c.Color);
            g.FillRectangle(brush, -c.Size / 2, -c.Size / 4, c.Size, c.Size / 2);
            g.Restore(piece);
        }
    }

    // ---------------------------------------------------------------- week strip

    /// <summary>
    /// Seven chips around today (or around the day shown, when far from today): weekday, date and a dot for how the day went (green = all
    /// done, red = a past day left something undone, amber = still open). Arrows go a week back or ahead.
    /// </summary>
    private void PaintStrip(Graphics g, DateOnly today)
    {
        var start = StripStart;
        for (var side = -1; side <= 1; side += 2)
        {
            var a = ArrowRect(side);
            var hot = _hoverStrip == (side < 0 ? "prev" : "next");
            using (var path = Theme.Rounded(a, 7))
            using (var fill = new SolidBrush(hot ? Theme.Skin(Color.FromArgb(40, 46, 68)) : Theme.Skin(Color.FromArgb(22, 25, 40)))) g.FillPath(fill, path);
            using var pen = new Pen(hot ? OrgPaint.Accent : Color.FromArgb(150, 160, 188), 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            var cx = a.X + a.Width / 2;
            var cy = a.Y + a.Height / 2;
            g.DrawLines(pen, new[] { new PointF(cx + 2.5f * side * -1 + 0, cy - 5), new PointF(cx + 2.5f * side, cy), new PointF(cx - 2.5f * side, cy + 5) });
        }
        var dayFont = Theme.Font("mono", 10f, FontStyle.Bold);
        var numberFont = Theme.Font("mono", 13.5f, FontStyle.Bold);
        for (var i = 0; i < 7; i++)
        {
            var day = start.AddDays(i);
            var r = ChipRect(i);
            var selected = day == ViewDay;
            var isToday = day == today;
            var hot = _hoverStrip == "day:" + i;
            using (var path = Theme.Rounded(r, 8))
            {
                using var fill = new SolidBrush(selected ? Color.FromArgb(64, 50, 16) : hot ? Theme.Skin(Color.FromArgb(30, 35, 54)) : Theme.Skin(Color.FromArgb(18, 21, 34)));
                g.FillPath(fill, path);
                using var edge = new Pen(selected ? OrgPaint.Accent : isToday ? Color.FromArgb(130, 104, 40) : Theme.Skin(Color.FromArgb(34, 40, 60)), selected || isToday ? 1.6f : 1f);
                g.DrawPath(edge, path);
            }
            var name = isToday ? "HOJE" : day.ToString("ddd", Pt).Replace(".", "").ToUpperInvariant();
            var nameColor = selected || isToday ? OrgPaint.Accent : Theme.Label;
            var nameSize = g.MeasureString(name, dayFont);
            PcPaint.Text(g, name, dayFont, nameColor, r.X + (r.Width - nameSize.Width) / 2, r.Y + 4);
            var number = day.Day.ToString(CultureInfo.InvariantCulture);
            var numberSize = g.MeasureString(number, numberFont);
            PcPaint.Text(g, number, numberFont, selected ? OrgPaint.Accent : day < today ? Theme.TextDim : Theme.Text, r.X + (r.Width - numberSize.Width) / 2, r.Y + 17);
            var (done, total, missed) = _store.Summary(day, today);
            if (total == 0) continue;
            var dot = done == total && missed == 0 ? Theme.Green : missed > 0 ? Theme.Red : OrgPaint.Accent;
            using var brush = new SolidBrush(day > today && done < total ? Color.FromArgb(150, dot) : dot);
            g.FillEllipse(brush, r.X + r.Width / 2 - 3, r.Bottom - 9, 6, 6);
        }
    }

    /// <summary>What is under the pointer on the strip: "prev", "next", "day:0".."day:6", or null.</summary>
    private string? StripAt(PointF p)
    {
        if (_tab != 0 || !StripRect.Contains(p)) return null;
        if (ArrowRect(-1).Contains(p)) return "prev";
        if (ArrowRect(1).Contains(p)) return "next";
        for (var i = 0; i < 7; i++) if (ChipRect(i).Contains(p)) return "day:" + i;
        return null;
    }

    private string StripTip(string at)
    {
        if (at == "prev") return "Uma semana antes";
        if (at == "next") return "Uma semana depois";
        var today = Today;
        var day = StripStart.AddDays(at[4] - '0');
        var (done, total, missed) = _store.Summary(day, today);
        var head = TodoText.Day(day, today) + (day.DayNumber - today.DayNumber is -1 or 0 or 1 ? day.ToString(" · dd/MM", Pt) : "");
        return head + " · " + (total == 0 ? "sem tarefas" : $"{done} de {total} feitas" + (missed > 0 ? $" · {missed} ficaram para depois" : ""));
    }

    // ---------------------------------------------------------------- rows

    /// <summary>The buttons of a row, left to right: add to a measured goal, edit, a day back, a day forward, delete.</summary>
    private List<string> ActionsFor(TodoItem item, DateOnly today)
    {
        var actions = new List<string>(5);
        if (_tab == GoalsTab && item.Measured) actions.Add("add");
        actions.Add("edit");
        // A finished task has nowhere to go; a late one can be brought to today (it stops being late) or pushed on.
        if (!item.Repeats && item.Day is { } day && item.DoneOn is null)
        {
            if (day > today || item.Late(today)) actions.Add("back");
            actions.Add("forward");
        }
        actions.Add("delete");
        return actions;
    }

    private static RectangleF ActionRect(RectangleF row, int index, int count) => new(row.Right - 6 - (count - index) * 32, row.Y + (row.Height - 28) / 2, 28, 28);

    private static string ActionTip(string action, TodoItem item, DateOnly today) => action switch
    {
        "add" => "Somar ao progresso da meta",
        "edit" => "Editar",
        "back" => item.Late(today) ? "Fazer hoje (deixa de ser atrasada)" : item.Day == today.AddDays(1) ? "Trazer para hoje" : "Voltar um dia",
        "forward" => item.Day is { } day && day >= today ? "Adiar um dia" : "Passar para amanhã",
        _ => "Apagar (dá para desfazer)",
    };

    private void PaintRow(Graphics g, TodoItem item, RectangleF r, bool hovered, DateOnly today)
    {
        // On the "Hoje" tab the row belongs to the day shown: a past day tells what was (or was not) done on it.
        var day = _tab == 0 ? ViewDay : today;
        var done = item.IsDone(day);
        var late = day == today && item.Late(today);
        var missed = day < today && item.KnownOn(day) && (!done || item.DoneLate && item.Day == day);
        var measured = _tab == GoalsTab && item.Measured;
        var actions = ActionsFor(item, today);
        if (hovered)
            using (var path = Theme.Rounded(RectangleF.Inflate(r, 0, -2), 8))
            using (var fill = new SolidBrush(Theme.Skin(Color.FromArgb(20, 24, 38)))) g.FillPath(fill, path);
        if (item.Id == _editing || item.Id == _progressFor)
            using (var mark = new SolidBrush(OrgPaint.Accent)) g.FillRectangle(mark, r.X, r.Y + 8, 3, r.Height - 16);

        // Checkbox (the routine tab lists the rule, not an occurrence: no box there).
        var box = new RectangleF(r.X + 12, r.Y + (r.Height - 20) / 2, 20, 20);
        if (_tab != 2)
        {
            using var boxPath = Theme.Rounded(box, 5);
            if (done)
            {
                using var fill = new SolidBrush(Theme.Green);
                g.FillPath(fill, boxPath);
                using var tick = new Pen(Color.FromArgb(8, 24, 16), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(tick, new[] { new PointF(box.X + 5, box.Y + 10.5f), new PointF(box.X + 8.6f, box.Y + 14), new PointF(box.X + 15, box.Y + 6) });
            }
            else
            {
                using var pen = new Pen(late || missed ? Theme.Red : hovered ? OrgPaint.Accent : Color.FromArgb(96, 106, 136), 2f);
                g.DrawPath(pen, boxPath);
            }
        }
        var textX = box.Right + 12;
        var room = r.Right - textX - (hovered ? actions.Count * 32 + 12 : 8);
        if (measured)
        {
            // A goal that fills up: name, bar, and "2.500 de 10.000 · 25%".
            PcPaint.Text(g, item.Text, Theme.Font("mono", 14f), done ? Theme.TextDim : Theme.Text, textX, r.Y + 6, room);
            PcPaint.Bar(g, new RectangleF(textX + 1, r.Y + 31, Math.Max(40, room - 2), 8), item.Percent, done ? Theme.Green : OrgPaint.Accent);
            var reading = $"{TodoText.Amount(item.Progress)} de {TodoText.Amount(item.Target!.Value)} · {item.Percent:0}%" + (done ? " · meta batida" : "");
            PcPaint.Text(g, reading, Theme.Font("mono", 11f, done ? FontStyle.Bold : FontStyle.Regular), done ? Theme.Green : Theme.Label, textX, r.Y + 43, room);
        }
        else
        {
            var details = new List<string>();
            if (item.Time is { } time) details.Add("lembrete " + time);
            if (item.Repeats) details.Add(TodoText.Repeat(item.Repeat));
            if (late && item.Day is { } own) details.Add("atrasada · era " + TodoText.Day(own, today).ToLowerInvariant());
            // Finished late: today it says where it came from; on its own day, when it was finally done.
            if (done && item.DoneLate && item.DoneDay is { } doneDay && item.Day is { } from)
                details.Add(day == from ? "feita depois · " + TodoText.Day(doneDay, today).ToLowerInvariant() : "feita hoje · era " + TodoText.Day(from, today).ToLowerInvariant());
            if (day < today && !done) details.Add(!item.KnownOn(day) ? "sem registro (antes do histórico)" : item.Repeats ? "não feita" : "não feita · está em Hoje, atrasada");
            if (_tab == GoalsTab && done) details.Add("concluída");
            var hasDetails = details.Count > 0;
            var font = Theme.Font("mono", 14f, done ? FontStyle.Strikeout : FontStyle.Regular);
            PcPaint.Text(g, item.Text, font, done ? Theme.TextFaint : day < today ? Theme.TextDim : Theme.Text, textX, r.Y + (hasDetails ? 6 : 13), room);
            if (hasDetails)
                PcPaint.Text(g, string.Join(" · ", details), Theme.Font("mono", 11f), late || missed ? Theme.Amber : item.Time is not null && !done ? OrgPaint.Accent : Theme.TextFaint, textX, r.Y + 25, room);
        }
        if (!hovered) return;
        for (var i = 0; i < actions.Count; i++)
        {
            var a = ActionRect(r, i, actions.Count);
            var hot = _hoverAction == actions[i];
            var color = hot ? actions[i] == "delete" ? Theme.Red : OrgPaint.Accent : Color.FromArgb(168, 176, 200);
            using (var path = Theme.Rounded(a, 6))
            using (var fill = new SolidBrush(hot ? Theme.Skin(Color.FromArgb(40, 46, 68)) : Theme.Skin(Color.FromArgb(27, 31, 48)))) g.FillPath(fill, path);
            ActionIcon(g, actions[i], a.X + a.Width / 2, a.Y + a.Height / 2, color);
        }
    }

    /// <summary>The glyph of a row button, about 14 px, centred on (cx, cy).</summary>
    private static void ActionIcon(Graphics g, string action, float cx, float cy, Color color)
    {
        using var pen = new Pen(color, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        switch (action)
        {
            case "edit":
            {
                // A pencil leaning to the right, tip at the lower left: body, the band of the eraser and a filled tip.
                var state = g.Save();
                g.TranslateTransform(cx + 0.5f, cy - 0.5f);
                g.RotateTransform(45);
                using (var thin = new Pen(color, 1.7f) { LineJoin = LineJoin.Round })
                {
                    g.DrawPolygon(thin, new[] { new PointF(-3, -8), new PointF(3, -8), new PointF(3, 3.5f), new PointF(0, 8.5f), new PointF(-3, 3.5f) });
                    g.DrawLine(thin, -3, -5, 3, -5);
                }
                using (var tip = new SolidBrush(color))
                    g.FillPolygon(tip, new[] { new PointF(-1.6f, 5.8f), new PointF(1.6f, 5.8f), new PointF(0, 8.5f) });
                g.Restore(state);
                break;
            }
            case "back" or "forward":
            {
                var dir = action == "back" ? -1 : 1;
                g.DrawLine(pen, cx - 6 * dir, cy, cx + 6 * dir, cy);
                g.DrawLines(pen, new[] { new PointF(cx + 1.5f * dir, cy - 4.5f), new PointF(cx + 6 * dir, cy), new PointF(cx + 1.5f * dir, cy + 4.5f) });
                break;
            }
            case "add":
                g.DrawLine(pen, cx - 5.5f, cy, cx + 5.5f, cy);
                g.DrawLine(pen, cx, cy - 5.5f, cx, cy + 5.5f);
                break;
            default: // ×
                g.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                g.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                break;
        }
    }

    // ---------------------------------------------------------------- focus tab

    private static readonly int[] FocusChoices = [15, 25, 45, 60], BreakChoices = [0, 5, 10, 15];

    private static RectangleF FocusChip(RectangleF list, int row, int index) => new(list.X + 57 + 150 + index * 74, list.Y + 148 + row * 44, 66, 30);
    private static RectangleF ClockRect(RectangleF list) => new(list.X, list.Y + 24, list.Width, 76);
    private static RectangleF WheelRow(RectangleF list, int row) => new(list.X, list.Y + 142 + row * 44, list.Width, 42);
    private static RectangleF FocusButton(RectangleF list, int index)
    {
        // One button while idle; two (pause/continue and stop) while a session runs.
        if (!FocusTimer.Active) return new RectangleF(list.X + (list.Width - 220) / 2, list.Y + 246, 220, 40);
        var x = list.X + (list.Width - (190 + 12 + 120)) / 2;
        return index == 0 ? new RectangleF(x, list.Y + 246, 190, 40) : new RectangleF(x + 202, list.Y + 246, 120, 40);
    }

    /// <summary>What is under the pointer on the focus tab: "focus:25", "break:5", "main", "stop", "clock", or null.</summary>
    private string? FocusAt(PointF p)
    {
        var list = ListRect;
        if (!list.Contains(p)) return null;
        if (FocusButton(list, 0).Contains(p)) return "main";
        if (FocusTimer.Active) return FocusButton(list, 1).Contains(p) ? "stop" : null;
        for (var i = 0; i < FocusChoices.Length; i++)
        {
            if (FocusChip(list, 0, i).Contains(p)) return "focus:" + FocusChoices[i];
            if (FocusChip(list, 1, i).Contains(p)) return "break:" + BreakChoices[i];
        }
        return ClockRect(list).Contains(p) ? "clock" : null;
    }

    private void PaintFocus(Graphics g, RectangleF list, DateOnly today)
    {
        var phase = FocusTimer.Current;
        var tone = phase == FocusTimer.Phase.Break ? Theme.Green : OrgPaint.Accent;
        var caption = phase switch
        {
            FocusTimer.Phase.Focus => FocusTimer.Paused ? "FOCO EM PAUSA" : "FOCO",
            FocusTimer.Phase.Break => FocusTimer.Paused ? "DESCANSO EM PAUSA" : "DESCANSO",
            _ => "TEMPO DE FOCO",
        };
        var captionFont = Theme.Font("mono", 11f, FontStyle.Bold);
        PcPaint.Text(g, caption, captionFont, phase == FocusTimer.Phase.Idle ? Theme.Label : tone, list.X + (list.Width - g.MeasureString(caption, captionFont).Width) / 2, list.Y + 2);

        // The clock, in the panel's own lettering.
        var clock = FocusTimer.Clock;
        if (Theme.Modern)
        {
            var face = Theme.Font("display", 62, FontStyle.Bold);
            Theme.OnBaseline(g, clock, face, FocusTimer.Paused ? Theme.TextDim : phase == FocusTimer.Phase.Idle ? Theme.Text : tone,
                list.X + (list.Width - Theme.TextWidth(g, clock, face)) / 2, list.Y + 82);
        }
        else
        {
            const float scale = 8;
            var width = PixelFont.Measure(clock, scale, 6, bold: true);
            var cx = list.X + (list.Width - width) / 2;
            PixelFont.Draw(g, clock, cx + 3, list.Y + 35, scale, Color.Black, 6, bold: true);
            PixelFont.Draw(g, clock, cx, list.Y + 32, scale, phase == FocusTimer.Phase.Idle ? Color.FromArgb(246, 248, 252) : FocusTimer.Paused ? Theme.TextDim : tone, 6, bold: true);
        }
        PcPaint.Bar(g, new RectangleF(list.X + 96, list.Y + 108, list.Width - 192, 8), FocusTimer.Fraction * 100, tone);

        // Lengths: chosen while nothing runs.
        var idle = !FocusTimer.Active;
        var labelFont = Theme.Font("mono", 10.5f, FontStyle.Bold);
        var chipFont = Theme.Font("mono", 12.5f, FontStyle.Bold);
        for (var row = 0; row < 2; row++)
        {
            var choices = row == 0 ? FocusChoices : BreakChoices;
            var current = row == 0 ? FocusTimer.FocusMinutes : FocusTimer.BreakMinutes;
            PcPaint.Text(g, row == 0 ? "FOCO (MIN)" : "DESCANSO (MIN)", labelFont, Theme.Label, list.X + 57, list.Y + 156 + row * 44);
            for (var i = 0; i < choices.Length; i++)
            {
                var chip = FocusChip(list, row, i);
                var selected = choices[i] == current;
                var hot = idle && _hoverFocus == (row == 0 ? "focus:" : "break:") + choices[i];
                using (var path = Theme.Rounded(chip, 8))
                {
                    using var fill = new SolidBrush(selected ? Color.FromArgb(idle ? 64 : 40, idle ? 50 : 36, idle ? 16 : 20) : hot ? Theme.Skin(Color.FromArgb(30, 35, 54)) : Theme.Skin(Color.FromArgb(20, 24, 38)));
                    g.FillPath(fill, path);
                    using var edge = new Pen(selected ? idle ? OrgPaint.Accent : Color.FromArgb(120, 96, 40) : Theme.Skin(Color.FromArgb(44, 52, 76)), 1.5f);
                    g.DrawPath(edge, path);
                }
                var text = row == 1 && choices[i] == 0 ? "sem" : choices[i].ToString(CultureInfo.InvariantCulture);
                var size = g.MeasureString(text, chipFont);
                PcPaint.Text(g, text, chipFont, selected ? idle ? OrgPaint.Accent : Color.FromArgb(170, 140, 70) : idle ? Theme.Text : Theme.TextFaint,
                    chip.X + (chip.Width - size.Width) / 2, chip.Y + (chip.Height - size.Height) / 2 + 1);
            }
            // A length that is not one of the four (set with the wheel) is shown beside them.
            if (!choices.Contains(current))
                PcPaint.Text(g, $"{current}", chipFont, OrgPaint.Accent, FocusChip(list, row, choices.Length).X + 4, list.Y + 154 + row * 44);
        }

        // Buttons.
        void Button(RectangleF r, string text, bool primary, bool hot)
        {
            using (var path = Theme.Rounded(r, 9))
            {
                using var fill = new SolidBrush(primary ? hot ? Color.FromArgb(150, 108, 16) : Color.FromArgb(120, 86, 12) : hot ? Theme.Skin(Color.FromArgb(34, 40, 60)) : Theme.Skin(Color.FromArgb(22, 25, 40)));
                g.FillPath(fill, path);
                using var edge = new Pen(primary ? OrgPaint.Accent : Theme.Skin(Color.FromArgb(70, 80, 108)), 1.5f);
                g.DrawPath(edge, path);
            }
            var font = Theme.Font("mono", 13f, FontStyle.Bold);
            var size = g.MeasureString(text, font);
            PcPaint.Text(g, text, font, primary ? Color.White : Theme.Text, r.X + (r.Width - size.Width) / 2, r.Y + (r.Height - size.Height) / 2 + 1);
        }
        Button(FocusButton(list, 0), idle ? "Iniciar foco" : FocusTimer.Paused ? "Continuar" : "Pausar", true, _hoverFocus == "main");
        if (!idle) Button(FocusButton(list, 1), "Parar", false, _hoverFocus == "stop");

        // The day so far.
        var minutes = _store.FocusMinutes(today);
        var todayText = minutes == 0 ? "Nenhuma sessão de foco concluída hoje." : $"Hoje: {(minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min" : $"{minutes} min")} de foco concluídos.";
        var noteFont = Theme.Font("mono", 12f);
        PcPaint.Text(g, todayText, noteFont, minutes > 0 ? Theme.Text : Theme.TextDim, list.X + (list.Width - g.MeasureString(todayText, noteFont).Width) / 2, list.Y + 304);
        string[] tips = idle ? ["Role a roda do mouse no relógio ou nas linhas: 1 minuto por vez.", "Ao terminar, o aviso chega pelo Windows, mesmo com esta janela fechada."]
            : ["Pode fechar esta janela: o tempo continua contando", "e o aviso chega pelo Windows."];
        var tipFont = Theme.Font("mono", 11f);
        for (var i = 0; i < tips.Length; i++)
            PcPaint.Text(g, tips[i], tipFont, Theme.TextDim, list.X + (list.Width - g.MeasureString(tips[i], tipFont).Width) / 2, list.Y + 332 + i * 18);
    }

    // ---------------------------------------------------------------- input

    private (int Row, RectangleF Rect) RowAt(PointF p)
    {
        var list = RowsRect;
        if (_tab == FocusTab || !list.Contains(p)) return (-1, RectangleF.Empty);
        var y = list.Y - _scroll;
        for (var i = 0; i < _rows.Count; i++)
        {
            var height = HeightOf(_rows[i]);
            if (p.Y >= y && p.Y < y + height) return _rows[i].Header is null ? (i, new RectangleF(list.X, y, list.Width, height)) : (-1, RectangleF.Empty);
            y += height;
        }
        return (-1, RectangleF.Empty);
    }

    private string? ActionAt(TodoItem item, RectangleF row, PointF p)
    {
        var actions = ActionsFor(item, Today);
        for (var i = 0; i < actions.Count; i++)
            if (ActionRect(row, i, actions.Count).Contains(p)) return actions[i];
        return null;
    }

    private void ShowTip(string? tip)
    {
        if (tip == _lastTip) return;
        _lastTip = tip;
        _tips.SetToolTip(this, tip);
        if (tip is null) _tips.Hide(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = new PointF(e.X / _s, e.Y / _s);
        if (_tab == FocusTab)
        {
            var over = FocusAt(p);
            Cursor = over is not null && over != "clock" || TabsRect.Contains(p) ? Cursors.Hand : Cursors.Default;
            ShowTip(null);
            if (over == _hoverFocus) return;
            _hoverFocus = over;
            Invalidate(ToDevice(ListRect));
            return;
        }
        var strip = StripAt(p);
        var (row, rect) = RowAt(p);
        var action = row >= 0 ? ActionAt(_rows[row].Item!, rect, p) : null;
        var overUndo = _removed is not null && p.Y > EditorRect.Y + 118 && p.X < 260;
        Cursor = row >= 0 || strip is not null || TabsRect.Contains(p) || overUndo ? Cursors.Hand : Cursors.Default;
        ShowTip(strip is not null ? StripTip(strip) : action is null ? null : ActionTip(action, _rows[row].Item!, Today));
        if (row == _hoverRow && action == _hoverAction && strip == _hoverStrip) return;
        (_hoverRow, _hoverAction, _hoverStrip) = (row, action, strip);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        ShowTip(null);
        if (_hoverRow < 0 && _hoverFocus is null && _hoverStrip is null) return;
        (_hoverRow, _hoverAction, _hoverFocus, _hoverStrip) = (-1, null, null, null);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_tab == FocusTab)
        {
            // While nothing runs, the wheel fine-tunes a length one minute per notch: over the clock or the focus row, the
            // focus; over the break row, the break. The chips stay as the quick picks.
            if (FocusTimer.Active) return;
            var p = new PointF(e.X / _s, e.Y / _s);
            var list = ListRect;
            var step = Math.Sign(e.Delta);
            if (ClockRect(list).Contains(p) || WheelRow(list, 0).Contains(p))
                FocusTimer.Set(Math.Clamp(FocusTimer.FocusMinutes + step, 1, 180), FocusTimer.BreakMinutes);
            else if (WheelRow(list, 1).Contains(p))
                FocusTimer.Set(FocusTimer.FocusMinutes, Math.Clamp(FocusTimer.BreakMinutes + step, 0, 60));
            return;
        }
        // The wheel over the week strip walks one day at a time.
        if (StripAt(new PointF(e.X / _s, e.Y / _s)) is not null) { SelectDay(ViewDay.AddDays(-Math.Sign(e.Delta))); return; }
        var next = Math.Clamp(_scroll - Math.Sign(e.Delta) * RowHeight, 0, MaxScroll);
        if (next == _scroll) return;
        _scroll = next;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks == 1) _skipUp = false;
        var (row, _) = RowAt(new PointF(e.X / _s, e.Y / _s));
        _downId = row >= 0 ? _rows[row].Item?.Id : null;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_skipUp) { _skipUp = false; return; }   // the second half of a double click
        var p = new PointF(e.X / _s, e.Y / _s);
        var today = Today;
        if (TabsRect.Contains(p))
        {
            var tab = Math.Clamp((int)((p.X - TabsRect.X) / (TabsRect.Width / Tabs.Length)), 0, Tabs.Length - 1);
            // "Hoje" clicked again (or coming from another tab) always lands on today.
            if (tab == 0) _viewDay = null;
            _tab = tab;
            _scroll = 0;
            (_hoverRow, _hoverAction, _hoverFocus, _hoverStrip) = (-1, null, null, null);
            if (_progressFor is not null) StopEditing();
            else if (_editing is null) EditorDefaults();
            Reload();
            return;
        }
        switch (StripAt(p))
        {
            case "prev": SelectDay(ViewDay.AddDays(-7)); return;
            case "next": SelectDay(ViewDay.AddDays(7)); return;
            case { } chip: SelectDay(StripStart.AddDays(chip[4] - '0')); return;
        }
        if (_removed is not null && p.Y > EditorRect.Y + 118 && p.X < 260)
        {
            _store.Restore(_removed);
            _removed = null;
            _undoTimer.Stop();
            Reload();
            return;
        }
        if (_tab == FocusTab)
        {
            switch (FocusAt(p))
            {
                case "main": if (FocusTimer.Active) FocusTimer.TogglePause(); else FocusTimer.Start(); break;
                case "stop": FocusTimer.Stop(); break;
                case { } choice when choice.StartsWith("focus:", StringComparison.Ordinal): FocusTimer.Set(int.Parse(choice[6..], CultureInfo.InvariantCulture), FocusTimer.BreakMinutes); break;
                case { } choice when choice.StartsWith("break:", StringComparison.Ordinal): FocusTimer.Set(FocusTimer.FocusMinutes, int.Parse(choice[6..], CultureInfo.InvariantCulture)); break;
            }
            return;
        }
        var (row, rect) = RowAt(p);
        if (row < 0) return;
        var item = _rows[row].Item!;
        // The list changed under the pointer between pressing and releasing (another window or the phone): do nothing.
        if (item.Id != _downId) return;
        switch (ActionAt(item, rect, p))
        {
            case "edit": StartEditing(item); return;
            case "add": StartProgress(item); return;
            case "delete":
                _removed = item;
                _store.Remove(item.Id);
                if (_editing == item.Id || _progressFor == item.Id) StopEditing();
                _undoTimer.Stop();
                _undoTimer.Start();
                Reload();
                return;
            case "back":
                // Never into the past: the earliest a task goes back to is today (a late one comes straight to today).
                if (item.Late(today)) _store.MoveTo(item.Id, today);
                else if (item.Day is { } day && day > today) _store.MoveTo(item.Id, day.AddDays(-1));
                Reload();
                return;
            case "forward":
                // A late task jumps to tomorrow; the others go one day further each click.
                _store.MoveTo(item.Id, (item.Day is { } from && from > today ? from : today).AddDays(1));
                Reload();
                return;
        }
        if (_tab == 2) { StartEditing(item); return; } // the routine tab edits the rule
        // A goal that fills up: the box checks it by hand, the rest of the row asks how much to add.
        if (_tab == GoalsTab && item.Measured && p.X > rect.X + 44 && !item.IsDone(today)) { StartProgress(item); return; }
        // The mark goes to the day shown (a past day can be corrected). Ahead of today a repeating task has nothing to
        // check yet, and a one-off task checked early counts as done today.
        var markDay = _tab == 0 ? ViewDay : today;
        if (markDay > today) { if (item.Repeats) return; markDay = today; }
        if (p.X > rect.X + 44)
        {
            // On the text: wait to see whether this is the first half of a double click (which edits instead).
            _pendingToggle = (item.Id, markDay);
            _clickTimer.Stop();
            _clickTimer.Interval = Math.Max(100, SystemInformation.DoubleClickTime);
            _clickTimer.Start();
            return;
        }
        ApplyToggle(item.Id, markDay);
    }

    /// <summary>Checks or unchecks the task with this id on this day (found again by id: the list may have moved).</summary>
    private void ApplyToggle(string id, DateOnly markDay)
    {
        if (IsDisposed || _store.All.FirstOrDefault(i => i.Id == id) is not { } item) return;
        var wasDone = item.IsDone(markDay);
        _store.Toggle(item.Id, markDay, !wasDone);
        if (!wasDone) { if (_tab == GoalsTab) Celebrate(); else Checked?.Invoke(); }
        Reload();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        // The week strip (arrows, days) keeps every click: two quick clicks on "›" still go two weeks ahead.
        _skipUp = StripAt(new PointF(e.X / _s, e.Y / _s)) is null;
        // Double click on the text edits the task the first click was on (by id) and checks nothing; on the box or a
        // button the first click already did its job and the second one is ignored.
        if (_pendingToggle is { } pending)
        {
            _clickTimer.Stop();
            _pendingToggle = null;
            if (_store.All.FirstOrDefault(i => i.Id == pending.Id) is { } item) StartEditing(item);
        }
    }

    /// <summary>For --selftest-todo: the mouse on a task's text (one click, or a double click) as Windows sends it.</summary>
    internal (bool ToggledSomething, string? Editing) TestClicks(string id, bool doubleClick)
    {
        var row = _rows.FindIndex(r => r.Item?.Id == id);
        if (row < 0) return (false, null);
        var top = RowsRect.Y - _scroll + _rows.Take(row).Sum(HeightOf);
        var point = new Point(Px(RowsRect.X + 120), Px(top + HeightOf(_rows[row]) / 2));
        var before = string.Join(",", _store.All.Select(i => i.Id + ":" + i.IsDone(Today)));
        var e1 = new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0);
        OnMouseDown(e1);
        OnMouseUp(e1);
        if (doubleClick)
        {
            var e2 = new MouseEventArgs(MouseButtons.Left, 2, point.X, point.Y, 0);
            OnMouseDown(e2);
            OnMouseDoubleClick(e2);
            OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
        }
        // A single click waits for the double-click time; the test does not wait and fires it here.
        if (!doubleClick && _pendingToggle is { } pending) { _clickTimer.Stop(); _pendingToggle = null; ApplyToggle(pending.Id, pending.Day); }
        var after = string.Join(",", _store.All.Select(i => i.Id + ":" + i.IsDone(Today)));
        return (before != after, _editing);
    }
}
