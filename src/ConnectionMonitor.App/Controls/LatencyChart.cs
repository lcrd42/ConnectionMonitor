using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using ConnectionMonitor.App.Localization;
using ConnectionMonitor.App.ViewModels;

namespace ConnectionMonitor.App.Controls;

/// <summary>
/// Un punto della serie (un campione o un bucket di campioni). <see cref="Value"/> è null quando non c'è un
/// valore (es. latenza con tutte le sonde fallite): la linea si interrompe. <see cref="HasFailures"/> segnala
/// che è fallita almeno una sonda (tacca rossa sotto l'asse).
/// </summary>
public readonly record struct ChartPoint(DateTimeOffset Time, double? Value, bool HasFailures);

public sealed record ChartSeries(string Name, IBrush Brush, IReadOnlyList<ChartPoint> Points);

/// <summary>
/// Grafico a linee nel tempo (latenza, jitter o perdita: il valore è in <see cref="ChartPoint.Value"/>
/// e l'unità in <see cref="Unit"/>), disegnato direttamente (nessuna libreria esterna).
/// Le linee si interrompono dove le sonde sono fallite o mancano dati; i fallimenti sono segnati con una
/// tacca rossa sotto l'asse. Per ridisegnare dopo aver modificato i punti, incrementare <see cref="Revision"/>.
/// </summary>
public sealed class LatencyChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartSeries>?> SeriesProperty =
        AvaloniaProperty.Register<LatencyChart, IReadOnlyList<ChartSeries>?>(nameof(Series));

    public static readonly StyledProperty<TimeSpan> WindowProperty =
        AvaloniaProperty.Register<LatencyChart, TimeSpan>(nameof(Window), TimeSpan.FromMinutes(30));

    public static readonly StyledProperty<TimeSpan> GapThresholdProperty =
        AvaloniaProperty.Register<LatencyChart, TimeSpan>(nameof(GapThreshold), TimeSpan.FromSeconds(15));

    public static readonly StyledProperty<string> UnitProperty =
        AvaloniaProperty.Register<LatencyChart, string>(nameof(Unit), "ms");

    public static readonly StyledProperty<double> MinimumScaleProperty =
        AvaloniaProperty.Register<LatencyChart, double>(nameof(MinimumScale), 10);

    public static readonly StyledProperty<double> MaximumScaleProperty =
        AvaloniaProperty.Register<LatencyChart, double>(nameof(MaximumScale), double.PositiveInfinity);

    public static readonly StyledProperty<IBrush?> TooltipBackgroundProperty =
        AvaloniaProperty.Register<LatencyChart, IBrush?>(nameof(TooltipBackground));

    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<LatencyChart, int>(nameof(Revision));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<LatencyChart>();

    public static readonly StyledProperty<IBrush?> CursorBrushProperty =
        AvaloniaProperty.Register<LatencyChart, IBrush?>(nameof(CursorBrush));

    private static readonly IBrush FailureBrush = Palette.Offline;
    /// <summary>Valori e ore in carattere a spaziatura fissa, come le altre letture dell'app.</summary>
    private static readonly FontFamily NumberFont = new("Cascadia Mono, Consolas");
    private static readonly int[] TickStepsMinutes = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440];
    private const double MarginLeft = 52, MarginRight = 8, MarginTop = 8, MarginBottom = 26;
    private const double MinLabelSpacing = 90;

    static LatencyChart()
    {
        AffectsRender<LatencyChart>(
            SeriesProperty, WindowProperty, GapThresholdProperty, UnitProperty, MinimumScaleProperty,
            MaximumScaleProperty, TooltipBackgroundProperty, RevisionProperty, ForegroundProperty, CursorBrushProperty);
    }

    /// <summary>Colore della linea verticale sotto il mouse (grigio neutro, per non confondersi con le serie).</summary>
    public IBrush? CursorBrush
    {
        get => GetValue(CursorBrushProperty);
        set => SetValue(CursorBrushProperty, value);
    }

    /// <summary>Posizione del mouse sul grafico, null quando è fuori.</summary>
    private Point? _pointer;

    /// <summary>Sfondo del riquadro con i valori sotto il mouse (opaco, dal tema).</summary>
    public IBrush? TooltipBackground
    {
        get => GetValue(TooltipBackgroundProperty);
        set => SetValue(TooltipBackgroundProperty, value);
    }

    /// <summary>Unità mostrata nelle etichette dell'asse verticale ("ms", "%").</summary>
    public string Unit
    {
        get => GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>L'asse verticale arriva almeno fin qui, così piccole variazioni non sembrano enormi.</summary>
    public double MinimumScale
    {
        get => GetValue(MinimumScaleProperty);
        set => SetValue(MinimumScaleProperty, value);
    }

    /// <summary>L'asse verticale non va oltre (es. 100 per le percentuali).</summary>
    public double MaximumScale
    {
        get => GetValue(MaximumScaleProperty);
        set => SetValue(MaximumScaleProperty, value);
    }

    public IReadOnlyList<ChartSeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public TimeSpan Window
    {
        get => GetValue(WindowProperty);
        set => SetValue(WindowProperty, value);
    }

    /// <summary>Due punti più distanti di così non vengono uniti (es. servizio fermo o PC in standby).</summary>
    public TimeSpan GapThreshold
    {
        get => GetValue(GapThresholdProperty);
        set => SetValue(GapThresholdProperty, value);
    }

    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var plot = new Rect(
            MarginLeft,
            MarginTop,
            Math.Max(0, Bounds.Width - MarginLeft - MarginRight),
            Math.Max(0, Bounds.Height - MarginTop - MarginBottom));
        if (plot.Width < 20 || plot.Height < 20 || Window <= TimeSpan.Zero)
        {
            return;
        }

        var foreground = Foreground ?? Brushes.Gray;
        var baseColor = (foreground as ISolidColorBrush)?.Color ?? Colors.Gray;
        var gridPen = new Pen(new SolidColorBrush(baseColor, 0.12), 1);
        var labelBrush = new SolidColorBrush(baseColor, 0.65);

        // Sfondo trasparente ma "colpibile", così il controllo occupa davvero il suo spazio.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var now = DateTimeOffset.UtcNow;
        var start = now - Window;
        var series = Series ?? [];

        var maxValue = series
            .SelectMany(s => s.Points)
            .Where(p => p.Time >= start && p.Value is not null)
            .Select(p => p.Value!.Value)
            .DefaultIfEmpty(0)
            .Max();
        var (yMax, yStep) = NiceScale(Math.Max(maxValue * 1.1, MinimumScale));
        yMax = Math.Min(yMax, MaximumScale);

        double X(DateTimeOffset t) => plot.Left + ((t - start) / Window * plot.Width);
        double Y(double ms) => plot.Bottom - (Math.Min(ms, yMax) / yMax * plot.Height);

        // Griglia orizzontale ed etichette ms
        for (var v = 0.0; v <= yMax + 0.001; v += yStep)
        {
            var y = Y(v);
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(context, $"{v.ToString("0.#", Loc.Culture)} {Unit}", labelBrush,
                new Point(plot.Left - 6, y), alignRight: true);
        }

        DrawTimeAxis(context, plot, start, now, X, gridPen, labelBrush);

        using (context.PushClip(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + MarginBottom)))
        {
            foreach (var s in series)
            {
                DrawSeries(context, s, start, X, Y, plot);
            }
        }

        if (_pointer is { } pointer && plot.Contains(pointer))
        {
            DrawHover(context, plot, series, start + ((pointer.X - plot.Left) / plot.Width * Window), X, Y, baseColor);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    /// <summary>
    /// Linea verticale sul punto più vicino al mouse, un pallino su ogni curva e un riquadro con ora e valori.
    /// </summary>
    private void DrawHover(
        DrawingContext context,
        Rect plot,
        IReadOnlyList<ChartSeries> series,
        DateTimeOffset hoverTime,
        Func<DateTimeOffset, double> x,
        Func<double, double> y,
        Color baseColor)
    {
        // Per ogni curva il punto più vicino all'istante sotto il mouse, purché non troppo lontano
        // (dove mancano dati non si inventano valori).
        var hits = series
            .Select(s => (Series: s, Point: Nearest(s.Points, hoverTime)))
            .Where(h => h.Point is { } p && (p.Time - hoverTime).Duration() <= GapThreshold)
            .Select(h => (h.Series, Point: h.Point!.Value))
            .ToList();
        if (hits.Count == 0)
        {
            return;
        }

        // La linea si aggancia al punto più vicino, così ora e valori corrispondono a un campione vero.
        var snapTime = hits.MinBy(h => (h.Point.Time - hoverTime).Duration()).Point.Time;
        var lineX = x(snapTime);
        context.DrawLine(new Pen(CursorBrush ?? new SolidColorBrush(baseColor, 0.35), 1),
            new Point(lineX, plot.Top), new Point(lineX, plot.Bottom));

        var background = TooltipBackground ?? Brushes.White;
        foreach (var (s, p) in hits)
        {
            if (p.Value is { } v)
            {
                context.DrawEllipse(s.Brush, new Pen(background, 1.5), new Point(x(p.Time), y(v)), 3.5, 3.5);
            }
        }

        // Riquadro: ora in alto, poi una riga per curva ordinata dal valore più alto.
        var textBrush = new SolidColorBrush(baseColor);
        var timeFormat = Window > TimeSpan.FromDays(1) ? "ddd dd/MM HH:mm"
            : Window > TimeSpan.FromHours(3) ? "HH:mm"
            : "HH:mm:ss";
        var header = Format(snapTime.ToLocalTime().ToString(timeFormat, Loc.Culture), textBrush, bold: true, mono: true);
        var rows = hits
            .OrderByDescending(h => h.Point.Value ?? double.MinValue)
            .Select(h => (h.Series.Brush,
                Name: Format(h.Series.Name, textBrush),
                Value: Format(FormatValue(h.Point), textBrush, mono: true)))
            .ToList();

        const double pad = 8, swatch = 8, gap = 6, columnGap = 16, rowHeight = 18;
        var nameWidth = rows.Max(r => r.Name.Width);
        var valueWidth = rows.Max(r => r.Value.Width);
        var width = Math.Max(header.Width, swatch + gap + nameWidth + columnGap + valueWidth) + (2 * pad);
        var height = header.Height + 4 + (rows.Count * rowHeight) + (2 * pad);

        // A destra del mouse, o a sinistra se non c'è spazio; sempre dentro l'area del grafico.
        var pointerX = _pointer!.Value.X;
        var left = pointerX + 14 + width <= plot.Right ? pointerX + 14 : pointerX - 14 - width;
        left = Math.Max(plot.Left, left);
        var top = Math.Clamp(_pointer.Value.Y - (height / 2), plot.Top, Math.Max(plot.Top, plot.Bottom - height));
        var box = new Rect(left, top, width, height);

        context.DrawRectangle(background, new Pen(new SolidColorBrush(baseColor, 0.2), 1), box, 2, 2);
        context.DrawText(header, new Point(box.Left + pad, box.Top + pad));

        var rowTop = box.Top + pad + header.Height + 4;
        foreach (var (brush, name, value) in rows)
        {
            var centerY = rowTop + (rowHeight / 2);
            context.DrawRectangle(brush, null, new Rect(box.Left + pad, centerY - (swatch / 2), swatch, swatch));
            context.DrawText(name, new Point(box.Left + pad + swatch + gap, centerY - (name.Height / 2)));
            context.DrawText(value, new Point(box.Right - pad - value.Width, centerY - (value.Height / 2)));
            rowTop += rowHeight;
        }
    }

    private string FormatValue(ChartPoint p) => p.Value is { } v
        ? $"{v.ToString(Unit == "%" ? "0.#" : "0.0", Loc.Culture)} {Unit}"
        : p.HasFailures ? Loc.T("Chart_Failed") : "—";

    private static FormattedText Format(string text, IBrush brush, bool bold = false, bool mono = false) => new(
        text,
        Loc.Culture,
        FlowDirection.LeftToRight,
        new Typeface(mono ? NumberFont : FontFamily.Default, weight: bold ? FontWeight.SemiBold : FontWeight.Normal),
        12,
        brush);

    /// <summary>Punto più vicino nel tempo (i punti sono in ordine cronologico: ricerca binaria).</summary>
    private static ChartPoint? Nearest(IReadOnlyList<ChartPoint> points, DateTimeOffset time)
    {
        if (points.Count == 0)
        {
            return null;
        }

        int lo = 0, hi = points.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (points[mid].Time < time)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        // lo è il primo punto non precedente a time: il più vicino è lui o quello prima.
        return lo > 0 && (time - points[lo - 1].Time) < (points[lo].Time - time).Duration() ? points[lo - 1] : points[lo];
    }

    /// <summary>Etichette orarie (ora locale) a passi "rotondi" scelti in base alla finestra e alla larghezza.</summary>
    private void DrawTimeAxis(
        DrawingContext context,
        Rect plot,
        DateTimeOffset start,
        DateTimeOffset now,
        Func<DateTimeOffset, double> x,
        Pen gridPen,
        IBrush labelBrush)
    {
        var maxLabels = Math.Max(2, plot.Width / MinLabelSpacing);
        var stepMinutes = TickStepsMinutes.FirstOrDefault(m => Window.TotalMinutes / m <= maxLabels, 1440);
        var format = Window > TimeSpan.FromDays(1) ? "ddd HH:mm" : "HH:mm";

        // Allineamento sulla mezzanotte locale: con passi di ore le etichette cadono su 00:00, 03:00, …
        var localStart = start.ToLocalTime();
        var midnight = new DateTimeOffset(localStart.Date, localStart.Offset);
        var firstOffset = Math.Ceiling((localStart - midnight).TotalMinutes / stepMinutes) * stepMinutes;

        for (var tick = midnight.AddMinutes(firstOffset); tick <= now; tick = tick.AddMinutes(stepMinutes))
        {
            var tx = x(tick);
            context.DrawLine(gridPen, new Point(tx, plot.Top), new Point(tx, plot.Bottom));
            DrawText(context, tick.ToLocalTime().ToString(format, Loc.Culture), labelBrush,
                new Point(tx, plot.Bottom + 12), centered: true);
        }
    }

    private void DrawSeries(
        DrawingContext context,
        ChartSeries s,
        DateTimeOffset start,
        Func<DateTimeOffset, double> x,
        Func<double, double> y,
        Rect plot)
    {
        // Una geometria per le linee e una per le tacche: molto più veloce di migliaia di DrawLine.
        var lines = new StreamGeometry();
        var failures = new StreamGeometry();
        var hasFailures = false;

        using (var lineContext = lines.Open())
        using (var failureContext = failures.Open())
        {
            ChartPoint? previous = null;
            var figureOpen = false;
            Point? isolated = null;

            foreach (var p in s.Points)
            {
                if (p.Time < start)
                {
                    continue;
                }

                if (p.HasFailures)
                {
                    var fx = x(p.Time);
                    failureContext.BeginFigure(new Point(fx, plot.Bottom + 1), isFilled: false);
                    failureContext.LineTo(new Point(fx, plot.Bottom + 6));
                    failureContext.EndFigure(isClosed: false);
                    hasFailures = true;
                }

                var connected = previous is { Value: not null } prev && p.Time - prev.Time <= GapThreshold;
                if (p.Value is not { } ms)
                {
                    CloseFigure();
                }
                else
                {
                    var point = new Point(x(p.Time), y(ms));
                    if (connected && figureOpen)
                    {
                        lineContext.LineTo(point);
                    }
                    else if (connected && isolated is { } from)
                    {
                        lineContext.BeginFigure(from, isFilled: false);
                        lineContext.LineTo(point);
                        figureOpen = true;
                        isolated = null;
                    }
                    else
                    {
                        CloseFigure();
                        isolated = point;
                    }
                }

                previous = p;
            }

            CloseFigure();

            void CloseFigure()
            {
                if (figureOpen)
                {
                    lineContext.EndFigure(isClosed: false);
                    figureOpen = false;
                }
                else if (isolated is { } dot)
                {
                    // Un punto senza vicini resterebbe invisibile come linea: lo disegna come pallino.
                    context.DrawEllipse(s.Brush, null, dot, 1.5, 1.5);
                }

                isolated = null;
            }
        }

        context.DrawGeometry(null, new Pen(s.Brush, 1.6, lineJoin: PenLineJoin.Round), lines);
        if (hasFailures)
        {
            context.DrawGeometry(null, new Pen(FailureBrush, 2), failures);
        }
    }

    private static void DrawText(
        DrawingContext context, string text, IBrush brush, Point anchor, bool alignRight = false, bool centered = false)
    {
        var formatted = new FormattedText(
            text, Loc.Culture, FlowDirection.LeftToRight, new Typeface(NumberFont), 11, brush);
        var x = alignRight ? anchor.X - formatted.Width : centered ? anchor.X - (formatted.Width / 2) : anchor.X;
        context.DrawText(formatted, new Point(x, anchor.Y - (formatted.Height / 2)));
    }

    /// <summary>Massimo dell'asse e passo "rotondi" (10, 20, 25, 50, 100…) con circa 4 righe.</summary>
    private static (double Max, double Step) NiceScale(double value)
    {
        value = Math.Max(value, 1);
        var raw = value / 4;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(f => f * magnitude).First(s => s >= raw);
        return (Math.Ceiling(value / step) * step, step);
    }
}
