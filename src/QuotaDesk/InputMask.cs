using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AIUsageMonitor;

/// <summary>What a masked field holds.</summary>
internal enum MaskKind { None, Date, Time, DateTime, Money, Integer, Percent }

[Flags]
internal enum MaskOptions
{
    None = 0,
    /// <summary>A text with letters or signs ("amanhã", "9h15", "10k", "-200") is left exactly as typed.</summary>
    Soft = 1,
    /// <summary>"25/11" without a year is a whole date (the routine fills the year in).</summary>
    YearOptional = 2,
    /// <summary>Integer with an optional comma and up to two decimals ("12,50"), so saved decimal values survive.</summary>
    Decimals = 4,
}

/// <summary>
/// One mask for
/// any TextBox. It never changes how the box looks (font, colours, border, placeholder); it only shapes the text while
/// typing, pasting and deleting, and its output is always a text the field's own parser already accepted before.
/// <para>Date "dd/mm/aaaa", time "hh:mm", date and time
/// "dd/mm/aaaa hh:mm", money pt-BR typed from the right (1 → 0,01; 100000 → 1.000,00), integers with thousands
/// (3000 → 3.000) and percent. Backspace and Delete jump over the separators; the caret keeps its place among the
/// digits; Ctrl+Z undoes the last change; an empty field stays empty (the placeholder comes back).</para>
/// <para>Separators appear only in front of a digit ("29" stays "29", "291" is "29/1"), so Backspace never sticks on
/// one. Dots in numbers are thousands (the mask puts them there); decimals go after a comma.</para>
/// </summary>
internal static class InputMask
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly ConditionalWeakTable<TextBox, Binding> Bound = new();
    /// <summary>Self-tests: boxes count as focused (undo steps are kept only while the person is in the field).</summary>
    internal static bool TestFocus;

    public static int MaxDigits(MaskKind kind) => kind switch
    {
        MaskKind.Date => 8, MaskKind.Time => 4, MaskKind.DateTime => 12, MaskKind.Percent => 4, MaskKind.Integer => 14, MaskKind.Money => 13,
        _ => int.MaxValue
    };

    private static string Separators(MaskKind kind) => kind switch
    {
        MaskKind.Date => "/", MaskKind.Time => ":", MaskKind.DateTime => "/: ", MaskKind.Money => ".,", MaskKind.Integer => ".", _ => ""
    };

    private static string Digits(string text)
    {
        var b = new StringBuilder(text.Length);
        foreach (var c in text) if (char.IsAsciiDigit(c)) b.Append(c);
        return b.ToString();
    }

    /// <summary>Soft fields keep any text with a letter or a sign as typed: their parser reads words and suffixes.</summary>
    public static bool IsFree(MaskKind kind, string text, MaskOptions options) =>
        kind == MaskKind.None || (options.HasFlag(MaskOptions.Soft) && text.Any(c => char.IsLetter(c) || "-+=$%*#".Contains(c)));

    // ------------------------------------------------------------------ the pure part (self-tested)

    /// <summary>The masked text and where the caret goes, for a raw text and the caret's place in it.</summary>
    public static (string Text, int Caret) Format(MaskKind kind, string raw, int caret, MaskOptions options = MaskOptions.None, double? max = null, bool typing = false)
    {
        raw ??= "";
        caret = Math.Clamp(caret, 0, raw.Length);
        if (IsFree(kind, raw, options)) return (raw, caret);
        // Typing: a day or month being retyped where the caret is ("29/1|/2026") keeps its single
        // digit, so the next one goes in it instead of a zero making it 01; leaving the field completes it.
        var hold = typing ? caret : -1;
        var text = Shape(kind, raw, options, max, hold);
        // Numbers grow from the right: the caret keeps the digits that were on its right.
        if (kind is MaskKind.Money or MaskKind.Integer or MaskKind.Percent)
            return (text, FromRight(text, Digits(raw[caret..]).Length));
        var prefix = Shape(kind, raw[..caret], options, max, hold);
        var at = text.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : AfterDigits(text, Digits(prefix).Length);
        // The caret was right after a separator ("29/|"): it stays after it.
        if (caret > 0 && !char.IsAsciiDigit(raw[caret - 1]) && at < text.Length && text[at] == raw[caret - 1]) at++;
        return (text, at);
    }

    /// <summary>What leaving the field completes: a two-digit year becomes 20yy, a time with only the hour gets ":00".</summary>
    public static string Finish(MaskKind kind, string text, MaskOptions options = MaskOptions.None, double? max = null)
    {
        text ??= "";
        if (IsFree(kind, text, options)) return text;
        var shaped = Shape(kind, text, options, max).TrimEnd();
        switch (kind)
        {
            case MaskKind.Date:
            {
                var d = Digits(shaped);
                return d.Length == 6 ? Layout(d[..4] + "20" + d[4..]) : shaped;
            }
            case MaskKind.Time:
            {
                var t = Digits(shaped);
                return t.Length == 3 ? ThreeDigitTime(t) : shaped;
            }
            case MaskKind.DateTime:
            {
                var space = shaped.IndexOf(' ');
                var date = Digits(space < 0 ? shaped : shaped[..space]);
                var time = space < 0 ? "" : Digits(shaped[(space + 1)..]);
                if (date.Length == 6) date = date[..4] + "20" + date[4..];
                // An incomplete date keeps its time as typed ("29/12/202 05:13"): the reader refuses it, nothing is dropped.
                if (date.Length != 8) return space < 0 ? Layout(date) : shaped;
                if (time.Length is 1 or 2) time = time.PadLeft(2, '0') + "00";
                if (date.Length == 8 && time.Length == 3) return Layout(date) + " " + ThreeDigitTime(time);
                return Layout(date) + (date.Length == 8 && time.Length > 0 ? " " + ShapeTime(time) : "");
            }
            default: return shaped;
        }
    }

    /// <summary>
    /// Three digits of a time on leaving: "130" is 01:30, as "830" is 08:30. When that cannot be
    /// a time ("160") the digits stay bare, so the field's own reader refuses them instead of guessing 16:00 or 16:03.
    /// </summary>
    private static string ThreeDigitTime(string t) => t[1] <= '5' ? ShapeTime("0" + t) : t;

    private static string Shape(MaskKind kind, string raw, MaskOptions options, double? max, int hold = -1) => kind switch
    {
        MaskKind.Date => ShapeDate(raw, hold),
        MaskKind.Time => ShapeTime(Digits(raw)),
        MaskKind.DateTime => ShapeDateTime(raw, hold),
        MaskKind.Money => ShapeMoney(Digits(raw), max ?? 999_999_999.99),
        MaskKind.Integer => ShapeNumber(raw, options.HasFlag(MaskOptions.Decimals) ? 2 : 0, 12, true),
        MaskKind.Percent => ShapeNumber(raw, 1, 3, false),
        _ => raw
    };

    /// <summary>"2026-12-29" or "2026-12-29T05:13" (ISO, as sites and files write it) → "05:13".</summary>
    private static string Iso(string raw)
    {
        var m = Regex.Match(raw, @"^\s*(\d{4})-(\d{1,2})-(\d{1,2})(?:[T\s]+(.*?))?\s*$");
        if (!m.Success) return raw;
        var date = m.Groups[3].Value.PadLeft(2, '0') + "/" + m.Groups[2].Value.PadLeft(2, '0') + "/" + m.Groups[1].Value;
        return m.Groups[4].Success && m.Groups[4].Value.Length > 0 ? date + " " + m.Groups[4].Value : date;
    }

    /// <summary>
    /// The closed day or month group (0 or 1) that holds one digit with the caret in it, or -1: it shows without the
    /// zero a closed group gets, while it is being retyped.
    /// </summary>
    private static int HeldGroup(string raw, int hold)
    {
        if (hold < 0) return -1;
        var parts = raw.Split('/');
        var pos = 0;
        for (var i = 0; i < parts.Length - 1 && i < 2; i++)
        {
            var group = Digits(parts[i]);
            if (group.Length is 0 or > 2) return -1;
            var end = pos + parts[i].Length;
            if (group.Length == 1 && hold >= pos && hold <= end) return i;
            pos = end + 1;
        }
        return -1;
    }

    private static string Unpad(string text, int held) =>
        held >= 0 && held * 3 < text.Length && text[held * 3] == '0' ? text.Remove(held * 3, 1) : text;

    private static string ShapeDate(string raw, int hold)
    {
        var iso = Iso(raw);
        if (iso != raw) (raw, hold) = (iso, -1);
        return Unpad(Layout(DateDigits(raw)), HeldGroup(raw, hold));
    }

    /// <summary>
    /// The date's digits. Groups already closed by a "/" are kept as written; digits still being typed get the zero a day or month cannot do without.
    /// </summary>
    private static string DateDigits(string raw)
    {
        var parts = raw.Split('/');
        var b = new StringBuilder();
        var closed = 0;
        for (var i = 0; i < parts.Length - 1 && i < 2; i++)
        {
            var group = Digits(parts[i]);
            if (group.Length is 0 or > 2) break;
            b.Append(group.PadLeft(2, '0'));
            closed = i + 1;
        }
        if (closed == 0) return PadDate(Digits(raw), 0);
        return PadDate(b + string.Concat(parts.Skip(closed).Select(Digits)), closed * 2);
    }

    /// <summary>A day or month that cannot start with the digit typed gets its zero: 4 → 04, 35 → 03 5; month 2 → 02, 13 → 01 3.</summary>
    private static string PadDate(string d, int fixedLength)
    {
        if (fixedLength < 2)
        {
            if (d.Length >= 1 && d[0] > '3') d = "0" + d;
            else if (d.Length >= 2 && d[0] == '3' && d[1] > '1') d = "0" + d;
        }
        if (fixedLength < 4)
        {
            if (d.Length >= 3 && d[2] > '1') d = d.Insert(2, "0");
            else if (d.Length >= 4 && d[2] == '1' && d[3] > '2') d = d.Insert(2, "0");
        }
        return d;
    }

    private static string Layout(string d)
    {
        if (d.Length > 8) d = d[..8];
        return d.Length <= 2 ? d : d.Length <= 4 ? d[..2] + "/" + d[2..] : d[..2] + "/" + d[2..4] + "/" + d[4..];
    }

    private static string ShapeTime(string d)
    {
        // "8" alone stays "8" (the routine reads it as 08:00); with more digits an hour that cannot start with that digit
        // gets its zero: 830 → 08:30. Revisão "24" to "29" no longer becomes 02:4x; it stays as typed, so
        // typing refuses the digit and a pasted "24:00" is refused by the field's reader.
        if (d.Length >= 2 && d[0] > '2') d = "0" + d;
        if (d.Length > 4) d = d[..4];
        return d.Length <= 2 ? d : d[..2] + ":" + d[2..];
    }

    private static string ShapeDateTime(string raw, int hold = -1)
    {
        var iso = Iso(raw);
        if (iso != raw) (raw, hold) = (iso, -1);
        // Pasted or typed with a space ("29122026 0513", "291226 0513", "29/12/26 "): the space splits date and time
        // before the other characters go, and a two-digit year before it becomes 20yy.
        var trimmed = raw.TrimStart();
        var holdT = hold < 0 ? -1 : hold - (raw.Length - trimmed.Length);
        var space = -1;
        for (var i = 0; i < trimmed.Length; i++)
            if (char.IsWhiteSpace(trimmed[i]) && Digits(trimmed[..i]).Length > 0) { space = i; break; }
        var datePart = space < 0 ? trimmed : trimmed[..space];
        var date = DateDigits(datePart);
        var time = space < 0 ? "" : Digits(trimmed[(space + 1)..]);
        var held = HeldGroup(datePart, holdT);
        // Revisão once a time follows the space, date and time stay apart even while the date is being
        // retyped ("29/12/202 05:13" must not pull the time's digits into the year).
        var split = space >= 0;
        if (!split)
        {
            if (date.Length > 8) (date, time) = (date[..8], date[8..]);
            // "2912260513": a year that cannot be 19xx or 20xx had two digits, and the time began after it.
            if (date.Length + time.Length >= 7 && date[4..6] is not ("19" or "20"))
            {
                var all = date + time;
                (date, time) = (all[..4] + "20" + all[4..6], all[6..]);
            }
        }
        // A two-digit year before the space becomes 20yy, unless the caret is still in the date (retyping 2026 → 2027).
        else if (date.Length == 6 && (holdT < 0 || holdT > space)) date = date[..4] + "20" + date[4..];
        if (time.Length > 4) time = time[..4];
        var dateText = Unpad(Layout(date), held);
        if (date.Length < 8 && !(split && time.Length > 0)) return dateText;
        return dateText + (time.Length > 0 ? " " + ShapeTime(time) : split ? " " : "");
    }
    private static string ShapeMoney(string d, double max)
    {
        d = d.TrimStart('0');
        // Past the ceiling the last digit typed does not go in (99.999,99 at most in the costs tab, for example).
        while (d.Length > 0 && (d.Length > 15 || double.Parse(d, CultureInfo.InvariantCulture) / 100 > max)) d = d[..^1];
        if (d.Length == 0) return "";
        d = d.PadLeft(3, '0');
        return Group(d[..^2]) + "," + d[^2..];
    }

    private static string ShapeNumber(string raw, int decimals, int maxWhole, bool thousands)
    {
        var comma = decimals > 0 ? raw.IndexOf(',') : -1;
        var whole = Digits(comma < 0 ? raw : raw[..comma]).TrimStart('0');
        if (whole.Length > maxWhole) whole = whole[..maxWhole];
        if (comma < 0) return whole.Length == 0 ? "" : thousands ? Group(whole) : whole;
        var part = Digits(raw[(comma + 1)..]);
        if (part.Length > decimals) part = part[..decimals];
        if (whole.Length == 0) whole = "0";
        return (thousands ? Group(whole) : whole) + "," + part;
    }

    private static string Group(string whole)
    {
        var b = new StringBuilder();
        for (var i = 0; i < whole.Length; i++)
        {
            if (i > 0 && (whole.Length - i) % 3 == 0) b.Append('.');
            b.Append(whole[i]);
        }
        return b.ToString();
    }

    /// <summary>The place right after the n-th digit (0: the start).</summary>
    private static int AfterDigits(string text, int n)
    {
        if (n <= 0) return 0;
        for (var i = 0; i < text.Length; i++)
            if (char.IsAsciiDigit(text[i]) && --n == 0) return i + 1;
        return text.Length;
    }

    /// <summary>The place with n digits to its right, right after a digit (numbers grow from the right).</summary>
    private static int FromRight(string text, int n)
    {
        if (n <= 0) return text.Length;
        var count = 0;
        for (var i = text.Length; i > 0; i--)
        {
            if (count == n && char.IsAsciiDigit(text[i - 1])) return i;
            if (char.IsAsciiDigit(text[i - 1])) count++;
        }
        return 0;
    }

    /// <summary>
    /// Clipboard text as it goes in: a single line; money without a comma ("1234", "1.234", "R$ 50") is whole reais.
    /// Revisão money with a comma keeps exactly two decimals ("1,5" → 1,50; "12,345" → 12,35), and a number
    /// written the American way ("3,000", "3000.50", "3,000.50", as English sites show it) is read as such.
    /// </summary>
    public static string PasteText(MaskKind kind, string clip, MaskOptions options = MaskOptions.None)
    {
        clip = (clip ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (kind == MaskKind.Integer)
        {
            if (!Regex.IsMatch(clip, @"^\d{1,3}(,\d{3})+(\.\d{1,2})?$") && !Regex.IsMatch(clip, @"^\d+\.\d{1,2}$")) return clip;
            var us = clip.Replace(",", "");
            return options.HasFlag(MaskOptions.Decimals) ? us.Replace('.', ',')
                : Math.Round(decimal.Parse(us, CultureInfo.InvariantCulture), 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }
        if (kind != MaskKind.Money) return clip;
        var bare = clip.Replace("R$", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (clip.Contains(','))
        {
            if (Regex.Match(bare, @"^([\d.]*),(\d+)$") is not { Success: true } br) return clip;
            var whole = br.Groups[1].Value.Replace(".", "");
            var cents = Math.Round(decimal.Parse((whole.Length == 0 ? "0" : whole) + "." + br.Groups[2].Value, CultureInfo.InvariantCulture), 2, MidpointRounding.AwayFromZero);
            return cents.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');
        }
        // "12.5" or "12.50" (a dot with one or two decimals) is a decimal point; otherwise dots are thousands.
        if (Regex.Match(bare, @"^(\d+)\.(\d{1,2})$") is { Success: true } m)
            return m.Groups[1].Value + "," + m.Groups[2].Value.PadRight(2, '0');
        var d = Digits(bare);
        return d.Length == 0 ? clip : d + "00";
    }
    /// <summary>
    /// "dd/mm/aaaa hh:mm" and everything the mask produces or receives typed ("291226", "29122026 0513", "29/12/26"):
    /// a date alone has no time (HasTime false; the caller decides which time it means). 31/02 and the like are refused.
    /// </summary>
    public static bool TryParseDateTime(string text, out DateTime value, out bool hasTime)
    {
        value = default;
        hasTime = false;
        var t = Finish(MaskKind.DateTime, (text ?? "").Trim());
        if (t.Length == 0) return false;
        if (DateTime.TryParseExact(t, "dd/MM/yyyy HH:mm", Pt, DateTimeStyles.None, out value)) { hasTime = true; return true; }
        return DateTime.TryParseExact(t, "dd/MM/yyyy", Pt, DateTimeStyles.None, out value);
    }

    // ------------------------------------------------------------------ the TextBox part

    /// <summary>
    /// Masks a TextBox. Attach before the box's own TextChanged handlers: they then see only masked text. The text in
    /// it now (a saved value) is shaped once; values the field wrote before keep their meaning ("12,50", "25/11", "8").
    /// </summary>
    public static void Attach(TextBox box, MaskKind kind, MaskOptions options = MaskOptions.None, double? max = null)
    {
        if (kind == MaskKind.None || Bound.TryGetValue(box, out _)) return;
        var binding = new Binding(box, kind, options, max);
        Bound.Add(box, binding);
        binding.Edit(box.Text, box.TextLength, false);
    }

    /// <summary>Completes the box now (read it after this on Enter, which can come before leaving the field).</summary>
    public static void Complete(TextBox box)
    {
        if (Bound.TryGetValue(box, out var binding)) binding.Complete();
    }

    public static bool IsMasked(TextBox box) => Bound.TryGetValue(box, out _);

    private sealed class Binding
    {
        private readonly TextBox _box;
        private readonly MaskKind _kind;
        private readonly MaskOptions _options;
        private readonly double? _max;
        private readonly List<(string Text, int Caret)> _undo = [];
        private string _last = "";
        private int _lastCaret;
        private bool _busy;

        public Binding(TextBox box, MaskKind kind, MaskOptions options, double? max)
        {
            (_box, _kind, _options, _max) = (box, kind, options, max);
            box.TextChanged += (_, _) => { if (!_busy) Edit(_box.Text, _box.SelectionStart, true); };
            box.KeyDown += (_, e) => Key(e);
            box.Leave += (_, _) => Complete();
        }

        private bool Focused => _box.Focused || TestFocus;

        public void Complete()
        {
            var done = Finish(_kind, _box.Text, _options, _max);
            if (done != _box.Text) Set(done, done.Length, true);
        }

        /// <summary>The box holds <paramref name="raw"/> with the caret at <paramref name="caret"/>: shape it.</summary>
        public void Edit(string raw, int caret, bool typed)
        {
            // A digit typed beyond the field's room is refused: the text before it stays.
            if (typed && raw.Length > _last.Length && !IsFree(_kind, raw, _options) && _kind is MaskKind.Date or MaskKind.Time or MaskKind.DateTime &&
                Digits(raw).Length > MaxDigits(_kind) && Digits(_last).Length <= MaxDigits(_kind))
            {
                Set(_last, Math.Min(_lastCaret, _last.Length), false);
                return;
            }
            var (text, at) = Format(_kind, raw, caret, _options, _max, typed);
            // Revisão a digit that makes the hour 24+ or the minutes 60+ is refused while typing ("2|5", "13:|7").
            if (typed && raw.Length > _last.Length && _kind is MaskKind.Time or MaskKind.DateTime && !IsFree(_kind, raw, _options) &&
                BadTime(_kind, text) && !BadTime(_kind, _last))
            {
                Set(_last, Math.Min(_lastCaret, _last.Length), false);
                return;
            }
            Set(text, at, typed);
        }

        private static bool BadTime(MaskKind kind, string text)
        {
            var space = text.IndexOf(' ');
            var t = Digits(kind == MaskKind.Time ? text : space < 0 ? "" : text[(space + 1)..]);
            return (t.Length >= 2 && (t[0] - '0') * 10 + (t[1] - '0') > 23) || (t.Length >= 3 && t[2] > '5');
        }

        private void Set(string text, int caret, bool remember)
        {
            if (remember && Focused && text != _last)
            {
                _undo.Add((_last, _lastCaret));
                if (_undo.Count > 60) _undo.RemoveAt(0);
            }
            if (_box.Text != text)
            {
                _busy = true;
                try { _box.Text = text; }
                finally { _busy = false; }
                // The box's own undo would bring back an unmasked text: Ctrl+Z is answered here instead.
                _box.ClearUndo();
            }
            _box.Select(Math.Clamp(caret, 0, text.Length), 0);
            (_last, _lastCaret) = (text, _box.SelectionStart);
        }

        /// <summary>The raw text a key leaves (as the box itself would), then shaped; tests type through here too.</summary>
        public void Raw(string raw, int caret)
        {
            _busy = true;
            try { _box.Text = raw; _box.Select(Math.Clamp(caret, 0, raw.Length), 0); }
            finally { _busy = false; }
            Edit(raw, caret, true);
        }

        public void Key(KeyEventArgs e)
        {
            if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.A) { _box.SelectAll(); e.SuppressKeyPress = true; return; }
            if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.Z)
            {
                e.SuppressKeyPress = true;
                if (_undo.Count == 0) return;
                var (text, caret) = _undo[^1];
                _undo.RemoveAt(_undo.Count - 1);
                _busy = true;
                try { _box.Text = text; }
                finally { _busy = false; }
                _box.ClearUndo();
                _box.Select(Math.Min(caret, text.Length), 0);
                (_last, _lastCaret) = (text, _box.SelectionStart);
                return;
            }
            if ((e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.V) || (e.Shift && !e.Control && e.KeyCode == Keys.Insert))
            {
                e.SuppressKeyPress = true;
                string clip;
                try { clip = Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
                catch (System.Runtime.InteropServices.ExternalException) { return; }
                Paste(clip);
                return;
            }
            if (e.Control || e.Alt || _box.SelectionLength > 0 || IsFree(_kind, _box.Text, _options)) return;
            var step = e.KeyCode == Keys.Back ? Backspace(_box.Text, _box.SelectionStart) : e.KeyCode == Keys.Delete ? Delete(_box.Text, _box.SelectionStart) : null;
            if (step is not { } s) return;
            e.SuppressKeyPress = true;
            Raw(s.Text, s.Caret);
        }

        /// <summary>Puts clipboard text in place of the selection, then shapes it.</summary>
        public void Paste(string clip)
        {
            var insert = PasteText(_kind, clip, _options);
            var (text, at, length) = (_box.Text, _box.SelectionStart, _box.SelectionLength);
            // Money pasted over the whole box replaces it; elsewhere the text goes in where the caret is.
            var whole = _kind == MaskKind.Money && length == text.Length;
            var raw = whole ? insert : text[..at] + insert + text[(at + length)..];
            var caret = whole ? insert.Length : at + insert.Length;
            if (IsFree(_kind, raw, _options)) { Raw(raw, caret); return; }
            // Revisão a negative amount, or one past the field's ceiling, is not cut into another value: the
            // box keeps what it had.
            if (_kind is MaskKind.Money or MaskKind.Integer or MaskKind.Percent && clip.Contains('-')) return;
            if (_kind == MaskKind.Money && Digits(raw).TrimStart('0') is { Length: > 0 } cents &&
                (cents.Length > 15 || double.Parse(cents, CultureInfo.InvariantCulture) / 100 > (_max ?? 999_999_999.99))) return;
            var (shaped, place) = Format(_kind, raw, caret, _options, _max);
            // A whole short date pasted (291226, 29/12/26) is completed at once: .
            if (_kind is MaskKind.Date or MaskKind.DateTime && Digits(raw).Length == 6 && Digits(insert).Length == 6)
                (shaped, place) = (Finish(_kind, shaped, _options, _max), int.MaxValue);
            Set(shaped, place, true);
        }

        private (string Text, int Caret)? Backspace(string text, int caret)
        {
            if (caret <= 0 || caret > text.Length || !Separators(_kind).Contains(text[caret - 1])) return null;
            // The space of a date waiting for its time, at the end, goes as a character.
            if (text[caret - 1] == ' ' && text[caret..].All(c => !char.IsAsciiDigit(c))) return null;
            var j = caret - 1;
            while (j >= 0 && !char.IsAsciiDigit(text[j])) j--;
            return j < 0 ? null : (text.Remove(j, 1), j);
        }

        private (string Text, int Caret)? Delete(string text, int caret)
        {
            if (caret >= text.Length || !Separators(_kind).Contains(text[caret])) return null;
            var k = caret;
            while (k < text.Length && !char.IsAsciiDigit(text[k])) k++;
            return k >= text.Length ? null : (text.Remove(k, 1), _kind is MaskKind.Money or MaskKind.Integer ? k : caret);
        }

        /// <summary>Self-tests: one key as typed (a character, Back or Delete), without a message loop.</summary>
        public void Press(Keys key, char? character)
        {
            var e = new KeyEventArgs(key);
            if (character is null) Key(e);
            if (e.SuppressKeyPress) return;
            var (text, at, length) = (_box.Text, _box.SelectionStart, _box.SelectionLength);
            if (character is { } c) Raw(text[..at] + c + text[(at + length)..], at + 1);
            else if (key == Keys.Back && (length > 0 || at > 0)) Raw(length > 0 ? text.Remove(at, length) : text.Remove(at - 1, 1), length > 0 ? at : at - 1);
            else if (key == Keys.Delete && (length > 0 || at < text.Length)) Raw(text.Remove(at, Math.Max(1, length)), at);
        }
    }

    /// <summary>Self-tests: types characters at the caret, one key at a time.</summary>
    internal static void TypeForTests(TextBox box, string keys)
    {
        if (!Bound.TryGetValue(box, out var binding)) return;
        foreach (var c in keys) binding.Press(Keys.None, c);
    }

    /// <summary>Self-tests: Back, Delete, Ctrl+A, Ctrl+Z as the box would get them.</summary>
    internal static void PressForTests(TextBox box, Keys key)
    {
        if (Bound.TryGetValue(box, out var binding)) binding.Press(key, null);
    }

    internal static void PasteForTests(TextBox box, string clip)
    {
        if (Bound.TryGetValue(box, out var binding)) binding.Paste(clip);
    }
}
