using System.Runtime.InteropServices;
using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>How the panel lives on this desktop.</summary>
internal enum PanelMode
{
    /// <summary>macOS: no title bar, opened under the menu bar, gone when the user clicks elsewhere.</summary>
    Popup,
    /// <summary>Linux with a tray: an ordinary window; closing it leaves the app in the tray.</summary>
    WindowWithTray,
    /// <summary>No tray (plain GNOME): an ordinary window; closing it quits the app.</summary>
    WindowOnly
}

/// <summary>
/// The window around <see cref="PanelView"/>. It is exactly as big as the panel and cannot be resized. On Linux the
/// window manager decides where it goes (Wayland does not let an app place its windows, so nothing here depends on
/// that); only the macOS pop-up is positioned, at the top of the screen under the menu bar.
/// </summary>
internal sealed class PanelWindow : Window
{
    private PanelMode _mode;
    private readonly ContextMenu _menu = new();
    private bool _menuOpen, _quitting;
    private MenuItem? _start;

    internal MenuItem? AutostartItemForTests { get { RebuildMenu(); return _start; } }

    public PanelView View { get; } = new();

    /// <summary>"refresh", "connect", "collect", "autostart" or "quit".</summary>
    public event Action<string>? Command;

    public PanelWindow(PanelMode mode)
    {
        _mode = mode;
        Title = "QuotaDesk";
        Content = View;
        Background = Look.Brush(Look.Bg);
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        Icon = new WindowIcon(Mark.Render(64, Mark.Logo));
        if (mode == PanelMode.Popup)
        {
            WindowDecorations = WindowDecorations.None;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = true;
            View.State.ShowClose = true;
            Deactivated += (_, _) => { if (!_menuOpen && Modules.Settings.CloseOnClickOutside) Hide(); };
        }

        _menu.Opened += (_, _) => _menuOpen = true;
        _menu.Closed += (_, _) => _menuOpen = false;
        RebuildMenu();

        View.Command += what =>
        {
            switch (what)
            {
                case "menu":
                    RebuildMenu();
                    _menu.Open(View);
                    break;
                case "close":
                    Hide();
                    break;
                default:
                    Command?.Invoke(what);
                    break;
            }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape && _mode == PanelMode.Popup) Hide(); };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == WindowStateProperty) View.SyncAnimation();
        };
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();
        var refresh = new MenuItem { Header = "Atualizar agora" };
        refresh.Click += (_, _) => Command?.Invoke("refresh");
        var connect = new MenuItem { Header = "Conectar o Claude Code…" };
        connect.Click += (_, _) => Command?.Invoke("connect");
        var central = new MenuItem { Header = "Abrir Central" };
        central.Click += (_, _) => Command?.Invoke("central");
        _menu.Items.Add(central);
        _menu.Items.Add(refresh);
        _menu.Items.Add(connect);

        var extras = Modules.MenuItems();
        if (extras.Count > 0)
        {
            _menu.Items.Add(new Separator());
            foreach (var extra in extras)
            {
                var item = new MenuItem { Header = extra.Header };
                if (extra.Checked is { } isChecked)
                {
                    item.ToggleType = MenuItemToggleType.CheckBox;
                    item.IsChecked = Modules.EvalGuarded($"Menu {extra.Header}: estado", isChecked, false);
                }
                if (extra.Enabled is { } isEnabled)
                    item.IsEnabled = Modules.EvalGuarded($"Menu {extra.Header}: ativo", isEnabled, true);
                var click = extra.Click;
                item.Click += (_, _) => Modules.RunGuarded($"Menu {extra.Header}: clique", click);
                _menu.Items.Add(item);
            }
        }

        _menu.Items.Add(new Separator());
        var start = new MenuItem
        {
            Header = "Iniciar com o sistema",
            ToggleType = MenuItemToggleType.CheckBox,
            IsEnabled = Autostart.Available,
            IsChecked = Autostart.Known
        };
        _start = start;
        Autostart.Look(on => start.IsChecked = on);
        start.Click += (_, _) => Command?.Invoke("autostart");
        var quit = new MenuItem { Header = "Sair" };
        quit.Click += (_, _) => Command?.Invoke("quit");
        _menu.Items.Add(start);
        _menu.Items.Add(new Separator());
        _menu.Items.Add(quit);
    }

    /// <summary>
    /// 01/12/2026: the tray appeared after the app had started without one (a start at login, before the desktop's
    /// panel): from now on closing this window puts it away, as if the app had started with the tray. The two modes
    /// differ in nothing else, so the window itself stays the same.
    /// </summary>
    public void UseTray()
    {
        if (_mode == PanelMode.WindowOnly) _mode = PanelMode.WindowWithTray;
    }

    /// <summary>Lets the window really close (the app is leaving).</summary>
    public void Quit()
    {
        if (_quitting) return;   // already closed by the user, or closing
        _quitting = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // The app or the session is ending: nothing to hold.
        if (_quitting || e.CloseReason != WindowCloseReason.WindowClosing) return;
        if (_mode == PanelMode.WindowOnly)
        {
            // Nothing else of the app is on screen: closing the window is leaving.
            // The app leaves right after this window is gone, not from inside its closing.
            _quitting = true;
            Dispatcher.UIThread.Post(() => Command?.Invoke("quit"));
            return;
        }
        // With a tray the app stays: the window is only put away.
        e.Cancel = true;
        Hide();
    }

    /// <summary>Shows the panel in front of the other windows (and, as a pop-up or with a placer, at its anchor).</summary>
    public void Present()
    {
        PlacePanel();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (_mode == PanelMode.Popup || Modules.Placer is not null)
            Dispatcher.UIThread.Post(PlacePanel, DispatcherPriority.Background);
    }

    public void Toggle()
    {
        if (IsVisible && WindowState != WindowState.Minimized && (IsActive || _mode != PanelMode.Popup)) Hide();
        else Present();
    }

    private void PlacePanel()
    {
        if (Modules.Placer is { } placer)
        {
            var size = PanelPainter.SizeFor(View.Model.Cards.Count);
            var placed = Modules.EvalGuarded("Painel: posicionador", () => placer.Place(this, size, _mode == PanelMode.Popup), null);
            if (placed is { } at) { Position = at; return; }
        }
        if (_mode == PanelMode.Popup) PlaceUnderMenuBar();
    }

    // ---------------------------------------------------------------- macOS: where the pop-up goes

    /// <summary>
    /// At the top of the main screen, under the menu bar, centred on the pointer when it is up there (the user has
    /// just clicked the icon or its menu) and otherwise at the right, where the menu-bar icons are.
    /// </summary>
    private void PlaceUnderMenuBar()
    {
        try
        {
            if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not { } screen) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
            var size = PanelPainter.SizeFor(View.Model.Cards.Count);
            var width = (int)Math.Ceiling(size.Width * scale);
            var gap = (int)Math.Round(8 * scale);
            var x = area.Right - width - gap;
            if (PointerAcrossMainScreen() is { } across) x = (int)Math.Round(area.X + across * area.Width - width / 2.0);
            x = Math.Clamp(x, area.X + gap, Math.Max(area.X + gap, area.Right - width - gap));
            Position = new PixelPoint(x, area.Y + (int)Math.Round(6 * scale));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Painel: posição", ex); }
    }

    /// <summary>
    /// How far across the main screen the pointer is (0 = left edge, 1 = right edge), or null when it is on another
    /// screen or cannot be read. A fraction, so it does not matter in which unit each side counts its pixels.
    /// </summary>
    private static double? PointerAcrossMainScreen()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            var e = CGEventCreate(IntPtr.Zero);
            if (e == IntPtr.Zero) return null;
            CGPoint at;
            try { at = CGEventGetLocation(e); }
            finally { CFRelease(e); }
            var main = CGDisplayBounds(CGMainDisplayID());
            if (main.Width <= 0 || at.X < main.X || at.X > main.X + main.Width || at.Y < main.Y || at.Y > main.Y + main.Height) return null;
            return (at.X - main.X) / main.Width;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGPoint { public double X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect { public double X, Y, Width, Height; }

    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CoreGraphics)] private static extern IntPtr CGEventCreate(IntPtr source);
    [DllImport(CoreGraphics)] private static extern CGPoint CGEventGetLocation(IntPtr e);
    [DllImport(CoreGraphics)] private static extern uint CGMainDisplayID();
    [DllImport(CoreGraphics)] private static extern CGRect CGDisplayBounds(uint display);
    [DllImport(CoreFoundation)] private static extern void CFRelease(IntPtr cf);
}
