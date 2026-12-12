using AIUsageMonitor;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace QuotaDesk.Desktop.Modulos.Historico;

/// <summary>
/// Secondary window ("Histórico e custos"): AI quota chart over time (7d/30d/90d/this month/last month), closed
/// renewal cycles and monthly subscription costs with editable Brazilian R$ prices. All history file reading and
/// aggregation runs off the UI thread so large 90-day datasets never stall the window.
/// </summary>
internal sealed class HistoryWindow : KitWindow
{
    private const double WindowWidth = 880;
    /// <summary>Service, price, unused share, waste. Heading and rows use the same one; the service needs room for its one-line note.</summary>
    private const string CostColumns = "*,138,118,136";

    private readonly Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<UsageHistory.Point>>? _loader;
    private readonly Func<IReadOnlyList<AgentStatus>> _getAgents;
    private readonly Func<string, double?, bool> _savePrice;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, double> _prices;

    private readonly Dictionary<string, Button> _periodButtons = new(StringComparer.Ordinal);
    private readonly TextBlock _rangeLabel;
    private readonly TextBlock _loadingBadge;
    private readonly UsageChartControl _chart;
    private readonly WrapPanel _legendPanel;
    private readonly StackPanel _renewalsPanel;
    private readonly TextBlock _monthlyValue;
    private readonly TextBlock _wasteValue;
    private readonly TextBlock _wasteShare;
    private readonly TextBlock _priceFeedback;
    private readonly Dictionary<string, CostRowControls> _costRows = new(StringComparer.Ordinal);

    private string _periodId;
    private HistorySnapshot? _snapshot;
    private int _loadGeneration;
    private CancellationTokenSource? _loadCts;
    private bool _closed;
    private bool _suppressPriceEvents;

    /// <summary>Self-test observability: the in-flight background load task.</summary>
    internal Task CurrentLoadTask { get; private set; } = Task.CompletedTask;

    /// <summary>Self-test observability: managed thread id that executed the last background load.</summary>
    internal int LastLoadThreadId { get; private set; }

    /// <summary>Self-test observability: currently applied snapshot.</summary>
    internal HistorySnapshot? CurrentSnapshot => _snapshot;

    /// <summary>Self-test observability: current monthly total text shown in the KPI card.</summary>
    internal string MonthlyTotalText => _monthlyValue.Text ?? "";

    /// <summary>Self-test observability: current waste total text shown in the KPI card.</summary>
    internal string WasteTotalText => _wasteValue.Text ?? "";

    /// <summary>Self-test observability: current price TextBox for an AI id.</summary>
    internal TextBox? PriceBox(string aiId) => _costRows.TryGetValue(aiId, out var row) ? row.Input : null;

    /// <summary>Self-test observability: a cost row's name and note on screen, and the width its note may use.</summary>
    internal (string Name, string Note, double Room, double NoteHeight) CostRowText(string aiId)
    {
        var row = _costRows[aiId];
        return (row.Name.Text ?? "", row.Note.Text ?? "", ((Control)row.Note.Parent!).Bounds.Width, row.Note.Bounds.Height);
    }

    /// <summary>Live constructor: loads history asynchronously off the UI thread.</summary>
    public HistoryWindow(
        Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<UsageHistory.Point>> loader,
        Func<IReadOnlyList<AgentStatus>> getAgents,
        IReadOnlyDictionary<string, double> initialPrices,
        Func<string, double?, bool> savePrice,
        Func<DateTimeOffset>? clock = null,
        string initialPeriod = "7")
        : this(null, loader, getAgents, initialPrices, savePrice, clock ?? (() => DateTimeOffset.Now), initialPeriod)
    {
        RequestPeriod(initialPeriod);
    }

    /// <summary>Preloaded constructor (for previews and in-memory rendering): touches no disk.</summary>
    public HistoryWindow(
        HistorySnapshot preloaded,
        IReadOnlyList<AgentStatus> agents,
        IReadOnlyDictionary<string, double> initialPrices,
        Func<string, double?, bool>? savePrice = null,
        DateTimeOffset? fixedNow = null)
        : this(preloaded, null, () => agents, initialPrices, savePrice ?? ((_, _) => true), () => fixedNow ?? preloaded.To, preloaded.PeriodId)
    {
        ApplySnapshot(preloaded);
    }

    private HistoryWindow(
        HistorySnapshot? preloaded,
        Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<UsageHistory.Point>>? loader,
        Func<IReadOnlyList<AgentStatus>> getAgents,
        IReadOnlyDictionary<string, double> initialPrices,
        Func<string, double?, bool> savePrice,
        Func<DateTimeOffset> clock,
        string initialPeriod)
        : base("Histórico e custos", "Uso das cotas ao longo do tempo, ciclos renovados e aproveitamento mensal", WindowWidth)
    {
        _loader = loader;
        _getAgents = getAgents;
        _savePrice = savePrice;
        _clock = clock;
        _prices = new Dictionary<string, double>(initialPrices, StringComparer.Ordinal);
        _periodId = initialPeriod;
        _snapshot = preloaded;

        Body.Spacing = 10;

        // 1. Period selector strip + date range summary.
        var periodStrip = new DockPanel { LastChildFill = false };
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var opt in HistoryPeriod.Options)
        {
            var id = opt.Id;
            var btn = MakePeriodButton(opt.Label, id == _periodId, () => RequestPeriod(id));
            _periodButtons[id] = btn;
            pills.Children.Add(btn);
        }
        DockPanel.SetDock(pills, Dock.Left);
        periodStrip.Children.Add(pills);

        _loadingBadge = Kit.Text("Carregando…", 12, Look.Blue, true);
        _loadingBadge.VerticalAlignment = VerticalAlignment.Center;
        _loadingBadge.Margin = new Thickness(0, 0, 10, 0);
        _loadingBadge.IsVisible = false;

        _rangeLabel = Kit.Text("", 12.5, Look.Dim);
        _rangeLabel.VerticalAlignment = VerticalAlignment.Center;

        var rightInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        rightInfo.Children.Add(_loadingBadge);
        rightInfo.Children.Add(_rangeLabel);
        DockPanel.SetDock(rightInfo, Dock.Right);
        periodStrip.Children.Add(rightInfo);
        Body.Children.Add(periodStrip);

        // 2. AI Quota chart section.
        Body.Children.Add(SectionHeader("Cotas das IAs", "Uso da janela semanal · tracejado verde = 95%, cota bem aproveitada"));
        _chart = new UsageChartControl();
        _legendPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 0) };
        var chartBoxContent = new StackPanel { Spacing = 8 };
        chartBoxContent.Children.Add(_chart);
        chartBoxContent.Children.Add(new Border { Height = 1, Background = Look.Brush(Look.Alpha(120, Look.Edge)) });
        chartBoxContent.Children.Add(_legendPanel);
        var chartBox = Kit.Box(chartBoxContent);
        chartBox.Padding = new Thickness(14, 10, 14, 10);
        Body.Children.Add(chartBox);

        // 3. Closed cycles / renewals section.
        Body.Children.Add(SectionHeader("Janelas que renovaram", "Uso antes de cada renovação · verde: 95% ou mais · laranja: de 70% até 95% · cinza: menos de 70%"));
        _renewalsPanel = new StackPanel { Spacing = 6 };
        var renewalsBox = Kit.Box(_renewalsPanel);
        renewalsBox.Padding = new Thickness(16, 10, 16, 10);
        Body.Children.Add(renewalsBox);

        // 4. Monthly costs & waste section.
        Body.Children.Add(SectionHeader("Custos e aproveitamento mensal", "Digite o preço mensal em R$ (vírgula para centavos) · média das últimas renovações"));

        var kpiGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
        (_monthlyValue, var monthlyCard) = BuildKpiCard("ASSINATURAS POR MÊS", HistoryFormat.Money(0), null);
        (_wasteValue, _wasteShare, var wasteCard) = BuildKpiCardWithShare("DESPERDÍCIO PREVISTO POR MÊS", HistoryFormat.Money(0));
        Grid.SetColumn(monthlyCard, 0);
        Grid.SetColumn(wasteCard, 2);
        kpiGrid.Children.Add(monthlyCard);
        kpiGrid.Children.Add(wasteCard);
        Body.Children.Add(kpiGrid);

        var tableStack = new StackPanel { Spacing = 0 };
        tableStack.Children.Add(BuildCostsHeaderRow());
        tableStack.Children.Add(new Border { Height = 1, Background = Look.Brush(Look.Edge), Margin = new Thickness(0, 6, 0, 2) });

        for (var i = 0; i < Costs.Ais.Length; i++)
        {
            var id = Costs.Ais[i];
            if (i > 0)
                tableStack.Children.Add(new Border { Height = 1, Background = Look.Brush(Look.Alpha(105, Look.Edge)), Margin = new Thickness(0, 2, 0, 2) });
            var row = BuildCostRow(id);
            _costRows[id] = row;
            tableStack.Children.Add(row.Container);
        }

        var costsBox = Kit.Box(tableStack);
        costsBox.Padding = new Thickness(16, 10, 16, 10);
        Body.Children.Add(costsBox);

        _priceFeedback = Kit.Text("", 12, Look.Amber);
        _priceFeedback.IsVisible = false;
        Body.Children.Add(_priceFeedback);

        Footer.Children.Add(Kit.Button("Fechar", Close));

        Closed += (_, _) =>
        {
            _closed = true;
            CancelPendingLoad();
        };
    }

    /// <summary>Reloads the active period asynchronously (e.g. when the menu entry brings an open window to front).</summary>
    public void Reload() => RequestPeriod(_periodId);

    /// <summary>Switches period and starts an asynchronous background load. Never blocks the UI thread.</summary>
    public void RequestPeriod(string periodId)
    {
        _periodId = periodId;
        UpdatePeriodButtons();

        if (_loader is null)
        {
            // Preloaded/in-memory mode: rebuild immediately from the existing synthetic points.
            if (_snapshot is null) return;
            var now = _clock();
            var (from, to) = HistoryPeriod.Range(periodId, now);
            var rebuilt = HistoryData.Build(periodId, from, to, _snapshot.RawPoints, _getAgents(), _prices, now);
            ApplySnapshot(rebuilt);
            return;
        }

        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;
        var generation = ++_loadGeneration;
        var nowAtRequest = _clock();
        var (rangeFrom, rangeTo) = HistoryPeriod.Range(periodId, nowAtRequest);
        // 35-day lookback: catches weekly cycles that started before the window and gives 4 weeks for Costs.Lines.
        var loadFrom = rangeFrom.AddDays(-35);
        var loadTo = rangeTo.AddMinutes(1);
        var agentsSnapshot = _getAgents();
        var pricesCopy = new Dictionary<string, double>(_prices, StringComparer.Ordinal);
        var loader = _loader;

        _loadingBadge.IsVisible = true;
        if (_snapshot is null)
        {
            _rangeLabel.Text = HistoryPeriod.RangeSummary(HistoryPeriod.Days(rangeFrom, rangeTo));
            _chart.Update(null, loading: true);
            RenderRenewals(null, loading: true);
        }

        var task = Task.Run(() =>
        {
            LastLoadThreadId = Environment.CurrentManagedThreadId;
            if (token.IsCancellationRequested) return (HistorySnapshot?)null;
            IReadOnlyList<UsageHistory.Point> loaded;
            try { loaded = loader(loadFrom, loadTo); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ErrorLog.Write("Histórico: leitura", ex);
                loaded = [];
            }
            if (token.IsCancellationRequested) return null;
            return HistoryData.Build(periodId, rangeFrom, rangeTo, loaded, agentsSnapshot, pricesCopy, nowAtRequest);
        }, token);

        CurrentLoadTask = task.ContinueWith(done =>
        {
            if (done.IsCanceled || done.IsFaulted || done.Result is not { } snap) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (_closed || generation != _loadGeneration) return;
                _loadingBadge.IsVisible = false;
                ApplySnapshot(snap);
            });
        }, TaskScheduler.Default);
    }

    private void CancelPendingLoad()
    {
        var previous = Interlocked.Exchange(ref _loadCts, null);
        if (previous is null) return;
        try { previous.Cancel(); } catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    private void ApplySnapshot(HistorySnapshot snapshot)
    {
        _snapshot = snapshot;
        _periodId = snapshot.PeriodId;
        UpdatePeriodButtons();

        _rangeLabel.Text = HistoryPeriod.RangeSummary(snapshot.Days);
        _chart.Update(snapshot, loading: false);
        RenderLegend(snapshot.Series);
        RenderRenewals(snapshot.Renewals, loading: false);
        RenderCosts(snapshot.CostLines, snapshot.MonthlyTotal, snapshot.WasteTotal, updateInputs: true);
    }

    private void RenderLegend(IReadOnlyList<SeriesSummary> series)
    {
        _legendPanel.Children.Clear();
        foreach (var item in series)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Margin = new Thickness(0, 0, 22, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(3),
                Background = Look.Brush(UsageChartControl.SeriesColor(item.Key)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var text = Kit.Text(item.LegendText, 12.5, item.Points.Count > 0 ? Look.Ink : Look.Dim, item.Points.Count > 0);
            text.TextWrapping = TextWrapping.NoWrap;
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            _legendPanel.Children.Add(row);
        }
    }

    private void RenderRenewals(IReadOnlyList<UsageHistory.Cycle>? renewals, bool loading)
    {
        _renewalsPanel.Children.Clear();
        if (loading && renewals is null)
        {
            _renewalsPanel.Children.Add(Kit.Hint("Carregando renovações…"));
            return;
        }

        if (renewals is null || renewals.Count == 0)
        {
            _renewalsPanel.Children.Add(Kit.Hint("Nenhuma renovação registrada neste período."));
            return;
        }

        const int maxShown = 4;
        var shown = renewals.Take(maxShown).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var c = shown[i];
            if (i > 0)
                _renewalsPanel.Children.Add(new Border { Height = 1, Background = Look.Brush(Look.Alpha(90, Look.Edge)) });

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*,Auto") };

            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Look.Brush(UsageChartControl.SeriesColor(c.Key)),
                VerticalAlignment = VerticalAlignment.Center
            });
            var nameText = Kit.Text(UsageHistory.Label(c.Key), 13, Look.Ink, true);
            nameText.TextWrapping = TextWrapping.NoWrap;
            left.Children.Add(nameText);
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var whenText = Kit.Text($"renovou {HistoryFormat.CycleEnd(c.End)}", 12.5, Look.Dim);
            whenText.TextWrapping = TextWrapping.NoWrap;
            whenText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(whenText, 1);
            grid.Children.Add(whenText);

            var (statusLabel, statusColor) = HistoryText.Renewal(c.Peak);
            var rightText = Kit.Text(statusLabel, 13, statusColor, true);
            rightText.TextWrapping = TextWrapping.NoWrap;
            rightText.HorizontalAlignment = HorizontalAlignment.Right;
            rightText.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(rightText, 2);
            grid.Children.Add(rightText);

            _renewalsPanel.Children.Add(grid);
        }

        if (renewals.Count > maxShown)
        {
            var extra = renewals.Count - maxShown;
            var more = Kit.Text($"+ {extra} {(extra == 1 ? "renovação mais antiga" : "renovações mais antigas")} no período", 12, Look.Dim);
            more.Margin = new Thickness(16, 2, 0, 0);
            _renewalsPanel.Children.Add(more);
        }
    }

    private void RenderCosts(IReadOnlyList<Costs.Line> lines, double monthly, double waste, bool updateInputs)
    {
        _monthlyValue.Text = HistoryFormat.Money(monthly);
        _wasteValue.Text = HistoryFormat.Money(waste);
        var warnWaste = waste > 0.5;
        _wasteValue.Foreground = Look.Brush(warnWaste ? Look.Amber : Look.Ink);
        if (monthly > 0)
        {
            _wasteShare.Text = $"{HistoryFormat.SharePercent(waste / monthly)} do que você paga";
            _wasteShare.Foreground = Look.Brush(warnWaste ? Look.Amber : Look.Dim);
            _wasteShare.IsVisible = true;
        }
        else
        {
            _wasteShare.Text = "Informe os preços mensais abaixo";
            _wasteShare.Foreground = Look.Brush(Look.Dim);
            _wasteShare.IsVisible = true;
        }

        foreach (var line in lines)
        {
            if (!_costRows.TryGetValue(line.Id, out var row)) continue;
            row.Name.Text = HistoryText.ServiceName(line);
            row.Note.Text = HistoryText.ServiceNote(line);

            if (updateInputs)
            {
                _suppressPriceEvents = true;
                try
                {
                    var expected = line.Price is { } p ? HistoryFormat.PriceInput(p) : "";
                    if (!row.Input.IsFocused && row.Input.Text != expected)
                        row.Input.Text = expected;
                }
                finally { _suppressPriceEvents = false; }
            }

            if (line.Unused is { } unused)
            {
                row.Unused.Text = $"{HistoryFormat.SharePercent(unused)} da cota";
                row.Unused.Foreground = Look.Brush(unused > 0.05 ? Look.Amber : Look.Green);
            }
            else
            {
                row.Unused.Text = "—";
                row.Unused.Foreground = Look.Brush(Look.Dim);
            }

            if (line.Waste is { } w)
            {
                row.WasteAmount.Text = HistoryFormat.Money(w);
                row.WasteAmount.Foreground = Look.Brush(w > 0.5 ? Look.Amber : Look.Ink);
                if (line.WasteShare is { } ws)
                {
                    row.WastePercent.Text = HistoryFormat.SharePercent(ws);
                    row.WastePercent.Foreground = Look.Brush(w > 0.5 ? Look.Amber : Look.Dim);
                    row.WastePercent.IsVisible = true;
                }
                else row.WastePercent.IsVisible = false;
            }
            else
            {
                row.WasteAmount.Text = "—";
                row.WasteAmount.Foreground = Look.Brush(Look.Dim);
                row.WastePercent.IsVisible = false;
            }
        }
    }

    private void OnPriceEdited(string aiId, CostRowControls row)
    {
        if (_suppressPriceEvents) return;
        var text = row.Input.Text;
        if (!HistoryFormat.TryParsePrice(text, out var parsed))
        {
            row.InputFrame.BorderBrush = Look.Brush(Look.Red);
            _priceFeedback.Text = "Use vírgula para centavos, no formato brasileiro (ex.: 110,50).";
            _priceFeedback.Foreground = Look.Brush(Look.Amber);
            _priceFeedback.IsVisible = true;
            return;
        }

        row.InputFrame.BorderBrush = Look.Brush(row.Input.IsFocused ? Look.Blue : Look.Edge);
        if (parsed is { } val) _prices[aiId] = val;
        else _prices.Remove(aiId);

        if (!_savePrice(aiId, parsed))
        {
            _priceFeedback.Text = "Não foi possível salvar os preços em settings.json.";
            _priceFeedback.Foreground = Look.Brush(Look.Amber);
            _priceFeedback.IsVisible = true;
        }
        else
        {
            _priceFeedback.IsVisible = false;
        }

        var points = _snapshot?.RawPoints ?? [];
        var (lines, monthly, waste) = HistoryData.BuildCosts(_getAgents(), points, _prices, _clock());
        if (_snapshot is not null)
            _snapshot = _snapshot with { CostLines = lines, MonthlyTotal = monthly, WasteTotal = waste };
        RenderCosts(lines, monthly, waste, updateInputs: false);
    }

    private void UpdatePeriodButtons()
    {
        foreach (var (id, btn) in _periodButtons)
            StylePeriodButton(btn, id == _periodId);
    }

    private static Button MakePeriodButton(string label, bool active, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            MinWidth = 0,
            MinHeight = 30,
            Padding = new Thickness(12, 4),
            CornerRadius = new CornerRadius(8),
            FontFamily = Look.Regular.FontFamily,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            BorderThickness = new Thickness(1),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        StylePeriodButton(btn, active);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static void StylePeriodButton(Button btn, bool active)
    {
        var (fill, over, pressed, edge, fg) = active
            ? (Look.Rgb(24, 58, 96), Look.Rgb(28, 70, 114), Look.Rgb(20, 48, 80), Look.Blue, Look.White)
            : (Look.Card, Look.Raised, Look.Rgb(33, 36, 40), Look.Edge, Look.Dim);

        Put(btn, fill, "ButtonBackground");
        Put(btn, over, "ButtonBackgroundPointerOver");
        Put(btn, pressed, "ButtonBackgroundPressed");
        Put(btn, edge, "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed");
        Put(btn, fg, "ButtonForeground");
        Put(btn, active ? Look.White : Look.Ink, "ButtonForegroundPointerOver", "ButtonForegroundPressed");
    }

    private static Control SectionHeader(string title, string subtitle)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        var head = Kit.Text(title, 14.5, Look.Ink, true);
        head.TextWrapping = TextWrapping.NoWrap;
        head.VerticalAlignment = VerticalAlignment.Bottom;
        var hint = Kit.Text(subtitle, 12, Look.Dim);
        hint.VerticalAlignment = VerticalAlignment.Bottom;
        panel.Children.Add(head);
        panel.Children.Add(hint);
        return panel;
    }

    private static (TextBlock Value, Border Card) BuildKpiCard(string caption, string initialValue, string? sub)
    {
        var stack = new StackPanel { Spacing = 2 };
        var cap = Kit.Text(caption, 11, Look.Dim, true);
        cap.TextWrapping = TextWrapping.NoWrap;
        var val = Kit.Text(initialValue, 22, Look.Ink, true);
        val.TextWrapping = TextWrapping.NoWrap;
        val.LineHeight = 28;
        stack.Children.Add(cap);
        stack.Children.Add(val);
        if (sub is not null) stack.Children.Add(Kit.Text(sub, 12, Look.Dim));
        var box = Kit.Box(stack);
        box.Padding = new Thickness(16, 10, 16, 10);
        return (val, box);
    }

    private static (TextBlock Value, TextBlock Share, Border Card) BuildKpiCardWithShare(string caption, string initialValue)
    {
        var stack = new StackPanel { Spacing = 2 };
        var cap = Kit.Text(caption, 11, Look.Dim, true);
        cap.TextWrapping = TextWrapping.NoWrap;

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
        var val = Kit.Text(initialValue, 22, Look.Ink, true);
        val.TextWrapping = TextWrapping.NoWrap;
        val.LineHeight = 28;
        var share = Kit.Text("", 12.5, Look.Dim);
        share.TextWrapping = TextWrapping.NoWrap;
        share.VerticalAlignment = VerticalAlignment.Bottom;
        share.Margin = new Thickness(0, 0, 0, 2);
        line.Children.Add(val);
        line.Children.Add(share);

        stack.Children.Add(cap);
        stack.Children.Add(line);
        var box = Kit.Box(stack);
        box.Padding = new Thickness(16, 10, 16, 10);
        return (val, share, box);
    }

    private static Grid BuildCostsHeaderRow()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(CostColumns) };
        AddHead(grid, "SERVIÇO", 0, HorizontalAlignment.Left);
        AddHead(grid, "PREÇO / MÊS", 1, HorizontalAlignment.Left);
        AddHead(grid, "SOBRA PREVISTA", 2, HorizontalAlignment.Left);
        AddHead(grid, "DESPERDÍCIO", 3, HorizontalAlignment.Right);
        return grid;

        static void AddHead(Grid g, string text, int col, HorizontalAlignment align)
        {
            var tb = Kit.Text(text, 11, Look.Dim, true);
            tb.TextWrapping = TextWrapping.NoWrap;
            tb.HorizontalAlignment = align;
            Grid.SetColumn(tb, col);
            g.Children.Add(tb);
        }
    }

    private CostRowControls BuildCostRow(string aiId)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(CostColumns),
            Margin = new Thickness(0, 6, 0, 6)
        };

        // Col 0: Accent bar + AI name + note (Grid so column 1 receives the exact constrained width).
        var servicePanel = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(0, 0, 16, 0)
        };
        var accentBar = new Border
        {
            Width = 3.5,
            Height = 32,
            CornerRadius = new CornerRadius(2),
            Background = Look.Brush(Look.Accent(aiId)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        Grid.SetColumn(accentBar, 0);
        servicePanel.Children.Add(accentBar);

        var nameStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var name = Kit.Text(Costs.AiName(aiId), 13.5, Look.Ink, true);
        name.TextWrapping = TextWrapping.NoWrap;
        var note = Kit.Text("uso aparece após a 1ª renovação", 12, Look.Dim);
        note.TextWrapping = TextWrapping.NoWrap;
        note.TextTrimming = TextTrimming.CharacterEllipsis;
        nameStack.Children.Add(name);
        nameStack.Children.Add(note);
        Grid.SetColumn(nameStack, 1);
        servicePanel.Children.Add(nameStack);
        Grid.SetColumn(servicePanel, 0);
        grid.Children.Add(servicePanel);

        // Col 1: R$ + editable TextBox.
        var inputBox = new TextBox
        {
            FontFamily = Look.Regular.FontFamily,
            FontSize = 13.5,
            Foreground = Look.Brush(Look.Ink),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 4, 6, 4),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            PlaceholderText = "0,00",
            MaxLength = 12,
        };
        PutTransparent(inputBox, "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        PutTransparent(inputBox, "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused");
        Put(inputBox, Look.Ink, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused");
        Put(inputBox, Look.Alpha(140, Look.Dim), "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused");

        var prefix = Kit.Text("R$", 12.5, Look.Dim, true);
        prefix.TextWrapping = TextWrapping.NoWrap;
        prefix.VerticalAlignment = VerticalAlignment.Center;
        prefix.Margin = new Thickness(9, 0, 2, 0);

        var inputGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(prefix, 0);
        Grid.SetColumn(inputBox, 1);
        inputGrid.Children.Add(prefix);
        inputGrid.Children.Add(inputBox);

        var frame = new Border
        {
            Width = 122,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Look.Brush(Look.Raised),
            BorderBrush = Look.Brush(Look.Edge),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Child = inputGrid
        };
        Grid.SetColumn(frame, 1);
        grid.Children.Add(frame);

        // Col 2: Unused quota share.
        var unused = Kit.Text("—", 13, Look.Dim);
        unused.TextWrapping = TextWrapping.NoWrap;
        unused.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(unused, 2);
        grid.Children.Add(unused);

        // Col 3: Waste in R$ + share %.
        var wastePanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        var wasteAmount = Kit.Text("—", 13.5, Look.Dim, true);
        wasteAmount.TextWrapping = TextWrapping.NoWrap;
        wasteAmount.VerticalAlignment = VerticalAlignment.Center;
        var wastePercent = Kit.Text("", 11.5, Look.Dim);
        wastePercent.TextWrapping = TextWrapping.NoWrap;
        wastePercent.VerticalAlignment = VerticalAlignment.Center;
        wastePercent.IsVisible = false;
        wastePanel.Children.Add(wasteAmount);
        wastePanel.Children.Add(wastePercent);
        Grid.SetColumn(wastePanel, 3);
        grid.Children.Add(wastePanel);

        var controls = new CostRowControls(grid, name, note, frame, inputBox, unused, wasteAmount, wastePercent);
        inputBox.GotFocus += (_, _) =>
        {
            if (HistoryFormat.TryParsePrice(inputBox.Text, out _))
                frame.BorderBrush = Look.Brush(Look.Blue);
        };
        inputBox.LostFocus += (_, _) =>
        {
            if (HistoryFormat.TryParsePrice(inputBox.Text, out var v))
            {
                frame.BorderBrush = Look.Brush(Look.Edge);
                _suppressPriceEvents = true;
                try { inputBox.Text = v is { } num ? HistoryFormat.PriceInput(num) : ""; }
                finally { _suppressPriceEvents = false; }
            }
        };
        inputBox.TextChanged += (_, _) => OnPriceEdited(aiId, controls);
        return controls;
    }

    private static void Put(Control control, Color color, params string[] keys)
    {
        var brush = Look.Brush(color);
        foreach (var key in keys) control.Resources[key] = brush;
    }

    private static void PutTransparent(Control control, params string[] keys)
    {
        foreach (var key in keys) control.Resources[key] = Brushes.Transparent;
    }

    private sealed record CostRowControls(
        Grid Container,
        TextBlock Name,
        TextBlock Note,
        Border InputFrame,
        TextBox Input,
        TextBlock Unused,
        TextBlock WasteAmount,
        TextBlock WastePercent);
}
