using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace QuotaDesk.Desktop;

/// <summary>
/// The frame of every secondary window of the app: the system's own title bar, the app's dark background, a heading with
/// one line under it, the content (<see cref="Body"/>, always inside a scroll viewer so tall windows stay usable on
/// smaller screens) and, at the foot, the buttons (<see cref="Footer"/>, always visible when non-empty). Esc closes it.
/// Never taller than the usable area of the screen it is on: past that the body scrolls (01/12/2026).
/// </summary>
internal class KitWindow : Window
{
    /// <summary>Room left for the system's title bar and for air around the window, inside the usable area of the screen.</summary>
    public const double ScreenMarginHeight = 64;

    /// <summary>"--altura-util": the usable height of the screen, in DIP, in place of the real one (previews and checks).</summary>
    internal static double? UsableHeightOverride { get; set; }

    private readonly double? _requestedHeight;

    /// <summary>The content, one thing under the other, 12 units apart.</summary>
    public StackPanel Body { get; } = new() { Spacing = 12 };

    /// <summary>The scroll container around <see cref="Body"/> (keeps header and footer pinned when height is capped).</summary>
    public ScrollViewer BodyScroll { get; }

    /// <summary>The buttons, at the right of the foot, in the order they are added (the main one last).</summary>
    public StackPanel Footer { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };

    /// <param name="height">Given: fixed height (clamped to screen working area). Not given: sizes to content up to screen limit.</param>
    public KitWindow(string title, string? subtitle, double width, double? height = null)
    {
        _requestedHeight = height;
        Title = title + " · QuotaDesk";
        Width = width;
        CanResize = false;
        Background = Look.Brush(Look.Bg);
        FontFamily = Look.Regular.FontFamily;
        Foreground = Look.Brush(Look.Ink);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = new WindowIcon(Mark.Render(64, Mark.Logo));

        var heading = new StackPanel { Spacing = 3 };
        heading.Children.Add(Kit.Text(title, 21, Look.Ink, true));
        if (subtitle is not null) heading.Children.Add(Kit.Text(subtitle, 13, Look.Dim));
        var head = new StackPanel { Margin = new Thickness(24, 20, 24, 14), Spacing = 14 };
        head.Children.Add(heading);
        head.Children.Add(Kit.Rule());

        Body.Margin = new Thickness(24, 0, 24, 20);
        Footer.Margin = new Thickness(24, 12, 24, 18);
        var foot = new StackPanel { IsVisible = false };
        foot.Children.Add(Kit.Rule());
        foot.Children.Add(Footer);
        Footer.Children.CollectionChanged += (_, _) => foot.IsVisible = Footer.Children.Count > 0;

        BodyScroll = new ScrollViewer
        {
            Content = Body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false
        };

        var all = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        all.Children.Add(head);
        all.Children.Add(foot);
        all.Children.Add(BodyScroll);

        if (height is { } tall) Height = tall;
        else SizeToContent = SizeToContent.Height;
        // Before it is shown, by the main screen, so it never appears too tall; the screen it really opens on decides after.
        LimitToScreen(Screens.Primary ?? Screens.All.FirstOrDefault());

        Content = all;
        Opened += (_, _) => OnOpenedLimit();
        // Content that grows with the window open (an answer under a button) must not push the footer off the screen.
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Background);
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) Close(); };
    }

    /// <summary>Where the top of a window goes so that its bottom stays inside the usable area (all in pixels); never above it.</summary>
    internal static int TopInside(int top, int height, int areaTop, int areaHeight, int air) =>
        Math.Max(areaTop, Math.Min(top, areaTop + areaHeight - height - air));

    private void KeepOnScreen()
    {
        if (!IsVisible || UsableHeightOverride is not null) return;
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen || screen.WorkingArea.Height <= 0) return;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var height = PixelSize.FromSize(FrameSize ?? ClientSize, scale).Height;
        var top = TopInside(Position.Y, height, screen.WorkingArea.Y, screen.WorkingArea.Height, (int)Math.Round(16 * scale));
        if (top < Position.Y) Position = new PixelPoint(Position.X, top);
    }

    /// <summary>The tallest the content may be on a screen with this usable height (screen minus menu bar, Dock, panels), in DIP.</summary>
    public static double ComputeMaxHeight(double usableHeight) => Math.Max(200, Math.Floor(usableHeight - ScreenMarginHeight));

    /// <summary>Keeps the window inside a usable height: the body scrolls, the heading and the footer stay in view.</summary>
    public void LimitTo(double usableHeight)
    {
        var cap = ComputeMaxHeight(usableHeight);
        MaxHeight = cap;
        if (_requestedHeight is { } tall) Height = Math.Min(tall, cap);
    }

    private void LimitToScreen(Screen? screen)
    {
        if (UsableHeightOverride is { } forced) { LimitTo(forced); return; }
        if (screen is null || screen.WorkingArea.Height <= 0) return;
        var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        LimitTo(screen.WorkingArea.Height / scale);
        MaxWidth = Math.Max(320, Math.Floor(screen.WorkingArea.Width / scale - 24));
    }

    private void OnOpenedLimit()
    {
        var before = MaxHeight;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary ?? Screens.All.FirstOrDefault();
        LimitToScreen(screen);
        if (screen is null || MaxHeight >= before) return;
        // Opened on a screen shorter than the main one: it shrank after being centred, so it is centred again.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            var scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var size = PixelSize.FromSize(FrameSize ?? ClientSize, scale);
            var area = screen.WorkingArea;
            Position = new PixelPoint(area.X + Math.Max(0, (area.Width - size.Width) / 2), area.Y + Math.Max(0, (area.Height - size.Height) / 2));
        }, DispatcherPriority.Background);
    }
}

/// <summary>The pieces of the secondary windows, in the app's colours. The controls are the toolkit's own (keyboard, focus and screen readers work).</summary>
internal static class Kit
{
    public static TextBlock Text(string text, double size, Color color, bool strong = false) => new()
    {
        Text = text,
        FontFamily = Look.Regular.FontFamily,
        FontSize = size,
        FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = Look.Brush(color),
        TextWrapping = TextWrapping.Wrap,
        LineHeight = Math.Round(size * 1.45)
    };

    /// <summary>A line of the body in the normal ink.</summary>
    public static TextBlock Line(string text) => Text(text, 13.5, Look.Ink);

    /// <summary>An explanation, in the quiet ink.</summary>
    public static TextBlock Hint(string text) => Text(text, 13, Look.Dim);

    /// <summary>The heading of a group inside a window.</summary>
    public static TextBlock Section(string text)
    {
        var block = Text(text, 15, Look.Ink, true);
        block.Margin = new Thickness(0, 6, 0, 0);
        return block;
    }

    public static Border Rule() => new() { Height = 1, Background = Look.Brush(Look.Edge) };

    /// <summary>A raised box (the panel's card surface) around something.</summary>
    public static Border Box(Control content) => new()
    {
        Background = Look.Brush(Look.Card), BorderBrush = Look.Brush(Look.Edge), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12), Child = content
    };

    /// <summary>A button. <paramref name="primary"/>: the window's main action, in blue; one per window.</summary>
    public static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button
        {
            Content = text, MinWidth = 100, MinHeight = 34, Padding = new Thickness(16, 6), CornerRadius = new CornerRadius(8),
            FontFamily = Look.Regular.FontFamily, FontSize = 13.5, FontWeight = FontWeight.Medium, BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        var (fill, over, pressed) = primary
            ? (Look.Rgb(22, 108, 196), Look.Rgb(28, 124, 222), Look.Rgb(18, 92, 168))
            : (Look.Raised, Look.Rgb(48, 52, 57), Look.Rgb(33, 36, 40));
        var edge = primary ? fill : Look.Edge;
        Put(button, fill, "ButtonBackground");
        Put(button, over, "ButtonBackgroundPointerOver");
        Put(button, pressed, "ButtonBackgroundPressed");
        Put(button, Look.Card, "ButtonBackgroundDisabled");
        Put(button, edge, "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed");
        Put(button, Look.Edge, "ButtonBorderBrushDisabled");
        Put(button, primary ? Look.White : Look.Ink, "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        Put(button, Look.Rgb(112, 116, 124), "ButtonForegroundDisabled");
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A check box. <paramref name="changed"/> runs only for the user's own clicks (and keys), with the new value; false puts the old one back (not saved).</summary>
    public static CheckBox Check(string text, bool value, Func<bool, bool> changed)
    {
        var box = new CheckBox
        {
            Content = Text(text, 13.5, Look.Ink), IsChecked = value, FontFamily = Look.Regular.FontFamily, FontSize = 13.5,
            MinHeight = 28, Padding = new Thickness(8, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Center
        };
        Put(box, Look.Blue, "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked");
        Put(box, Look.Mix(Look.Blue, Look.White, 0.15f), "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver");
        Put(box, Look.Mix(Look.Blue, Look.Rgb(0, 0, 0), 0.15f), "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed");
        Put(box, Look.Raised, "CheckBoxCheckBackgroundFillUnchecked", "CheckBoxCheckBackgroundFillUncheckedPointerOver");
        Put(box, Look.Rgb(112, 118, 128), "CheckBoxCheckBackgroundStrokeUnchecked");
        Put(box, Look.Dim, "CheckBoxCheckBackgroundStrokeUncheckedPointerOver");
        Put(box, Look.White, "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed");
        box.Click += (_, _) =>
        {
            var wanted = box.IsChecked == true;
            if (!changed(wanted)) box.IsChecked = !wanted;
        };
        return box;
    }

    /// <summary>A check box with an explanation under it, aligned with its text.</summary>
    public static Control CheckRow(string text, string hint, bool value, Func<bool, bool> changed)
    {
        var row = new StackPanel { Spacing = 0 };
        row.Children.Add(Check(text, value, changed));
        var line = Hint(hint);
        line.Margin = new Thickness(28, 0, 0, 0);
        row.Children.Add(line);
        return row;
    }

    private static void Put(Control control, Color color, params string[] keys)
    {
        foreach (var key in keys) control.Resources[key] = Look.Brush(color);
    }

    /// <summary>A small window with one message and a button. Screen's thread.</summary>
    public static void Notice(string title, string text)
    {
        var window = new KitWindow(title, null, 440);
        window.Body.Children.Add(Line(text));
        window.Footer.Children.Add(Button("OK", window.Close, primary: true));
        window.Show();
        window.Activate();
    }
}
