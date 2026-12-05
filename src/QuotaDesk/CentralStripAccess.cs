using System.Drawing.Drawing2D;

namespace AIUsageMonitor;

/// <summary>
/// The tab row is painted, so without help a screen reader saw one blank control and the keyboard could not reach its
/// buttons. Each tab and button is now a part with a name, a role and a state (current tab, switch on),
/// read from the same text as its tooltip; F6 or Tab puts the focus on the row, the arrows move between the parts,
/// Enter or Space presses the one with the ring, and Tab goes on to the page.
/// </summary>
internal sealed partial class CentralStrip
{
    private int _focus = -1;

    internal readonly record struct Part(string Id, string Name, RectangleF Rect, AccessibleRole Role);

    /// <summary>The row's parts in reading order: tabs, "+", the browser's buttons, then sound, characters and the gear.</summary>
    internal List<Part> Parts()
    {
        var list = new List<Part>();
        for (var i = 0; i < _form.Tabs.Count; i++)
        {
            // Uses the exact same TabRect/CloseRect geometry as painting and mouse hit-testing.
            var r = TabRect(i);
            if (r.IsEmpty) continue;
            var tab = _form.Tabs[i];
            list.Add(new("tab" + i, "Aba " + tab.Title + (_busy.Contains(tab.Id) ? ", trabalhando" : "") + (tab.IsHabblaud ? _form.HabblaudSpoken : ""), r, AccessibleRole.PageTab));
            var closeRect = CloseRect(i);
            if (!closeRect.IsEmpty) list.Add(new("close" + i, "Fechar a aba " + tab.Title, closeRect, AccessibleRole.PushButton));
        }
        if (!MoreRect.IsEmpty) list.Add(new("more", "Todas as abas", MoreRect, AccessibleRole.ButtonMenu));
        list.Add(new("plus", "Abrir uma aba", PlusRect, AccessibleRole.ButtonMenu));
        if (Browsing)
        {
            list.Add(new("back", "Voltar", NavRect(0), AccessibleRole.PushButton));
            list.Add(new("forward", "Avançar", NavRect(1), AccessibleRole.PushButton));
            list.Add(new("reload", _form.Current.Loading ? "Parar de carregar" : "Recarregar", NavRect(2), AccessibleRole.PushButton));
            if (!AiRect.IsEmpty) list.Add(new("ai", "A IA pode controlar este site", AiRect, AccessibleRole.CheckButton));
            list.Add(new("fav", _form.CurrentTabBookmarked ? "Remover dos favoritos" : "Salvar nos favoritos", FavRect, AccessibleRole.CheckButton));
            list.Add(new("bookmarks", "Favoritos", BookmarksRect, AccessibleRole.ButtonMenu));
            list.Add(new("history", "Histórico recente", HistoryRect, AccessibleRole.ButtonMenu));
            list.Add(new("out", "Abrir no seu navegador padrão", OutRect, AccessibleRole.PushButton));
        }
        if (_form.HasScene)
        {
            list.Add(new("sound", CentralForm.HasCharacters ? "Música e efeitos" : "Música", SoundRect, AccessibleRole.ButtonMenu));
            list.Add(new("scene", !CentralForm.HasCharacters ? (_form.Footer == FooterMode.Hidden ? "Cartões do rodapé: escondidos" : "Cartões do rodapé: à mostra") : _form.Footer switch
            {
                FooterMode.Full => "Personagens: ligados",
                FooterMode.Cards => "Personagens: só os cartões",
                _ => "Personagens: rodapé escondido"
            }, SceneRect, AccessibleRole.PushButton));
        }
        if (!RefreshRect.IsEmpty) list.Insert(list.FindIndex(p => p.Id == "sound") is >= 0 and var at ? at : list.Count, new("refresh", "Atualizar as cotas", RefreshRect, AccessibleRole.PushButton));
        list.Add(new("gear", "Ajustes rápidos da Central", GearRect, AccessibleRole.ButtonMenu));
        return list;
    }

    private int CurrentTabPart(List<Part> parts) =>
        Math.Max(0, parts.FindIndex(p => p.Id == "tab" + _form.Tabs.ToList().IndexOf(_form.Current)));

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Enter or Keys.Space || base.IsInputKey(keyData);

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        var parts = Parts();
        if (_focus < 0 || _focus >= parts.Count) _focus = CurrentTabPart(parts);
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.Focus, _focus);
    }

    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Control || e.Alt) return;
        var parts = Parts();
        if (parts.Count == 0) return;
        _focus = Math.Clamp(_focus, 0, parts.Count - 1);
        switch (e.KeyCode)
        {
            case Keys.Left: _focus = (_focus - 1 + parts.Count) % parts.Count; break;
            case Keys.Right: _focus = (_focus + 1) % parts.Count; break;
            case Keys.Home: _focus = 0; break;
            case Keys.End: _focus = parts.Count - 1; break;
            case Keys.Enter or Keys.Space: Press(parts[_focus].Id); e.Handled = true; return;
            case Keys.Apps:
            case Keys.F10 when e.Shift:
                var pid = parts[_focus].Id;
                if ((pid.StartsWith("tab", StringComparison.Ordinal) || pid.StartsWith("close", StringComparison.Ordinal)) &&
                    int.TryParse(pid.AsSpan(pid.StartsWith("tab", StringComparison.Ordinal) ? 3 : 5), out var tid))
                    ShowTabMenu(tid, new Point((int)(parts[_focus].Rect.Left * S), (int)(parts[_focus].Rect.Bottom * S)));
                e.Handled = true;
                return;
            default: return;
        }
        e.Handled = true;
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.Focus, _focus);
    }

    /// <summary>A part pressed without the mouse: the menus open under it, the rest acts as a click.</summary>
    internal void Press(string id)
    {
        Act(id);
        _lastTip = null;
        Invalidate();
    }

    /// <summary>The keyboard's ring: drawn only while the row has the focus (the mouse never shows it).</summary>
    private void PaintFocus(Graphics g)
    {
        if (!Focused || !_form.AccessibilityOn) return;
        var parts = Parts();
        if (_focus < 0 || _focus >= parts.Count) return;
        var r = RectangleF.Inflate(parts[_focus].Rect, 2, 2);
        using var path = Theme.Rounded(r, 7);
        using var pen = new Pen(Color.White, 2f) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new RowAccessible(this);

    private sealed class RowAccessible(CentralStrip row) : ControlAccessibleObject(row)
    {
        public override AccessibleRole Role => AccessibleRole.ToolBar;
        public override int GetChildCount() => row.Parts().Count;
        public override AccessibleObject? GetChild(int index)
        {
            var parts = row.Parts();
            return index >= 0 && index < parts.Count ? new PartAccessible(row, this, parts[index], index) : null;
        }
        public override AccessibleObject? GetFocused() => row.Focused && row._focus >= 0 ? GetChild(row._focus) : base.GetFocused();
    }

    private sealed class PartAccessible(CentralStrip row, AccessibleObject parent, Part part, int index) : AccessibleObject
    {
        public override string Name => part.Name;
        public override string Description => row.TipFor(part.Id) ?? "";
        public override AccessibleRole Role => part.Role;
        public override AccessibleObject Parent => parent;
        public override string DefaultAction => part.Role == AccessibleRole.PageTab ? "Selecionar" : part.Role == AccessibleRole.CheckButton ? "Alternar" : "Pressionar";
        public override Rectangle Bounds => row.RectangleToScreen(Rectangle.Round(new RectangleF(part.Rect.X * row.S, part.Rect.Y * row.S, part.Rect.Width * row.S, part.Rect.Height * row.S)));

        public override AccessibleStates State
        {
            get
            {
                var state = AccessibleStates.Focusable;
                if (row.Focused && row._focus == index) state |= AccessibleStates.Focused;
                if (part.Role == AccessibleRole.PageTab && int.TryParse(part.Id.AsSpan(3), out var t) && t < row._form.Tabs.Count && ReferenceEquals(row._form.Tabs[t], row._form.Current))
                    state |= AccessibleStates.Selected;
                if (part.Id == "ai" && row._form.CurrentSiteAllowed) state |= AccessibleStates.Checked;
                if (part.Id == "fav" && row._form.CurrentTabBookmarked) state |= AccessibleStates.Checked;
                if (part.Id == "fav" && !CentralForm.AllowedUrl(row._form.Current.Address)) state |= AccessibleStates.Unavailable;
                if (part.Id == "back" && !row._form.Current.CanBack || part.Id == "forward" && !row._form.Current.CanForward) state |= AccessibleStates.Unavailable;
                return state;
            }
        }

        public override void DoDefaultAction() => row.Press(part.Id);

        public override void Select(AccessibleSelection flags)
        {
            if ((flags & AccessibleSelection.TakeFocus) == 0) return;
            row._focus = index;
            row.Focus();
            row.Invalidate();
        }
    }
}
