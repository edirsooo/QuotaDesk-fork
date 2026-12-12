using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace QuotaDesk.Desktop.Modulos.Avisos;

/// <summary>
/// Lightweight fallback notification card modeled after NoticePopup.cs (modern theme) for systems without a working
/// native notification service. Never steals focus, pauses auto-dismiss on hover, and opens the panel on click.
/// </summary>
internal sealed class NoticeToastWindow : Window
{
    public const double ToastWidth = 380;
    public const double EdgeGap = 14;
    private const double IconBoxSize = 44;
    private const int LifeMs = 8_000;
    private const int HoverGraceMs = 2_500;
    private const int TickMs = 250;

    private static readonly Color CardBg = Look.Raised;
    private static readonly Color CardHoverBg = Look.Mix(Look.Raised, Look.White, 0.06f);
    private static readonly Color CardBorder = Look.Rgb(77, 82, 90);
    private static readonly Color BodyInk = Look.Rgb(190, 194, 201);
    private static readonly Color CloseInk = Look.Rgb(150, 154, 162);

    private readonly Border _frame;
    private readonly Border _closeButton;
    private readonly Avalonia.Controls.Shapes.Path _closeCross;
    private readonly Action? _onOpen;
    private readonly Bitmap? _ownedLogo;
    private readonly DispatcherTimer? _life;
    private int _remainingMs = LifeMs;
    private bool _hover;
    private bool _dismissed;

    public NoticeToastWindow(NoticeMessage message, Action? onOpen = null, bool autoClose = true)
    {
        _onOpen = onOpen;

        Title = message.Title;
        Width = ToastWidth;
        MinHeight = 76;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None];
        Background = Brushes.Transparent;
        FontFamily = Look.Regular.FontFamily;
        Foreground = Look.Brush(Look.Ink);

        var (iconControl, owned) = BuildIcon(message);
        _ownedLogo = owned;

        var titleBlock = new TextBlock
        {
            Text = NativeNotifier.SanitizeTitle(message.Title),
            FontFamily = Look.Regular.FontFamily,
            FontSize = 14.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Look.Brush(Look.Ink),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 20
        };

        var bodyText = NativeNotifier.SanitizeBody(message.Text);
        var textColumn = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        textColumn.Children.Add(titleBlock);
        if (bodyText.Length > 0)
        {
            textColumn.Children.Add(new TextBlock
            {
                Text = bodyText,
                FontFamily = Look.Regular.FontFamily,
                FontSize = 13,
                FontWeight = FontWeight.Normal,
                Foreground = Look.Brush(BodyInk),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 19
            });
        }

        _closeCross = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 9,9 M 9,0 L 0,9"),
            Stroke = Look.Brush(CloseInk),
            StrokeThickness = 1.6,
            StrokeLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _closeButton = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, -2, -2, 0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = _closeCross
        };
        _closeButton.PointerEntered += (_, _) =>
        {
            _closeButton.Background = Look.Brush(Look.Alpha(32, Look.White));
            _closeCross.Stroke = Look.Brush(Look.White);
        };
        _closeButton.PointerExited += (_, _) =>
        {
            _closeButton.Background = Brushes.Transparent;
            _closeCross.Stroke = Look.Brush(CloseInk);
        };
        _closeButton.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                Press(onClose: true);
            }
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto")
        };
        Grid.SetColumn(iconControl, 0);
        Grid.SetColumn(textColumn, 1);
        Grid.SetColumn(_closeButton, 2);
        grid.Children.Add(iconControl);
        grid.Children.Add(textColumn);
        grid.Children.Add(_closeButton);

        _frame = new Border
        {
            Background = Look.Brush(CardBg),
            BorderBrush = Look.Brush(CardBorder),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid
        };
        _frame.PointerEntered += (_, _) =>
        {
            _hover = true;
            _frame.Background = Look.Brush(CardHoverBg);
        };
        _frame.PointerExited += (_, _) =>
        {
            _hover = false;
            _remainingMs = Math.Max(_remainingMs, HoverGraceMs);
            _frame.Background = Look.Brush(CardBg);
        };
        _frame.PointerPressed += (_, e) =>
        {
            if (!e.Handled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                Press(onClose: false);
            }
        };

        Content = _frame;

        if (autoClose)
        {
            _life = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TickMs) };
            _life.Tick += (_, _) =>
            {
                if (_hover) return;
                _remainingMs -= TickMs;
                if (_remainingMs <= 0) Close();
            };
            Opened += (_, _) => _life.Start();
        }

        Closed += (_, _) =>
        {
            _life?.Stop();
            _ownedLogo?.Dispose();
        };
    }

    internal void Press(bool onClose)
    {
        if (_dismissed) return;
        _dismissed = true;
        Close();
        if (!onClose) _onOpen?.Invoke();
    }

    private static (Control Icon, Bitmap? Owned) BuildIcon(NoticeMessage message)
    {
        var toolId = message.ToolId ?? AvisosEngine.InferToolId(message.Title);
        var accent = message.Kind == NoticeKind.PlanChange
            ? Look.Amber
            : toolId is not null ? Look.Accent(toolId) : Look.Blue;

        if (toolId is not null && Images.Logo(toolId) is { } logo)
        {
            var image = new Image
            {
                Source = logo,
                Width = IconBoxSize - 8,
                Height = IconBoxSize - 8,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            var tile = new Border
            {
                Width = IconBoxSize,
                Height = IconBoxSize,
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Background = Look.Brush(Look.Rgb(248, 248, 248)),
                BorderBrush = message.Kind == NoticeKind.PlanChange ? Look.Brush(Look.Amber) : Look.Brush(Look.Alpha(140, accent)),
                BorderThickness = new Thickness(message.Kind == NoticeKind.PlanChange ? 2 : 1),
                VerticalAlignment = VerticalAlignment.Top,
                Child = image
            };
            return (tile, null);
        }

        // Render at 2x so the mark stays crisp on 150% and 200% displays.
        var mark = Mark.Render(88, Mark.Logo);
        var markImage = new Image
        {
            Source = mark,
            Width = message.Kind == NoticeKind.PlanChange ? 36 : IconBoxSize,
            Height = message.Kind == NoticeKind.PlanChange ? 36 : IconBoxSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapInterpolationMode(markImage, BitmapInterpolationMode.HighQuality);

        if (message.Kind == NoticeKind.PlanChange)
        {
            var ring = new Border
            {
                Width = IconBoxSize,
                Height = IconBoxSize,
                CornerRadius = new CornerRadius(10),
                Background = Look.Brush(Look.Card),
                BorderBrush = Look.Brush(Look.Alpha(185, Look.Amber)),
                BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Top,
                Child = markImage
            };
            return (ring, mark);
        }

        markImage.VerticalAlignment = VerticalAlignment.Top;
        return (markImage, mark);
    }
}

/// <summary>
/// Stacks up to three fallback toast windows in the bottom-right corner of the primary screen's working area.
/// Screen's thread only.
/// </summary>
internal sealed class NoticeToastManager
{
    private const int MaxOpen = 3;
    private const double StackGap = 10;
    private readonly List<NoticeToastWindow> _open = [];

    public int OpenCount => _open.Count;

    public NoticeToastWindow Show(NoticeMessage message, Action? onOpen)
    {
        while (_open.Count >= MaxOpen)
        {
            var oldest = _open[0];
            _open.RemoveAt(0);
            try { oldest.Close(); } catch (Exception) { }
        }

        var toast = new NoticeToastWindow(message, onOpen, autoClose: true);
        toast.Closed += (_, _) =>
        {
            if (_open.Remove(toast)) Arrange();
        };
        toast.LayoutUpdated += (_, _) => Arrange();
        _open.Add(toast);
        toast.Show();
        Arrange();
        return toast;
    }

    public void CloseAll()
    {
        foreach (var toast in _open.ToArray())
        {
            try { toast.Close(); } catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write("Aviso: fechamento", ex); }
        }
        _open.Clear();
    }

    private void Arrange()
    {
        if (_open.Count == 0) return;
        try
        {
            var screen = _open[0].Screens.Primary ?? _open[0].Screens.All.FirstOrDefault();
            if (screen is null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
            var gap = (int)Math.Round(NoticeToastWindow.EdgeGap * scale);
            var stepGap = (int)Math.Round(StackGap * scale);
            var bottom = area.Bottom - gap;

            for (var i = _open.Count - 1; i >= 0; i--)
            {
                var toast = _open[i];
                var widthDip = toast.Bounds.Width > 0 ? toast.Bounds.Width : NoticeToastWindow.ToastWidth;
                var heightDip = toast.Bounds.Height > 0 ? toast.Bounds.Height : 88;
                var widthPx = (int)Math.Ceiling(widthDip * scale);
                var heightPx = (int)Math.Ceiling(heightDip * scale);
                var x = Math.Max(area.X + gap, area.Right - widthPx - gap);
                var y = Math.Max(area.Y + gap, bottom - heightPx);
                toast.Position = new PixelPoint(x, y);
                bottom = y - stepGap;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write("Aviso: posição", ex);
        }
    }
}
