using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Vahter.App.Resources;
using Vahter.Core.History;

namespace Vahter.App.Charts;

/// <summary>
/// Рисует <see cref="ChartData"/>. Курсор лежит отдельным слоем: движение мыши не перерисовывает линии.
/// </summary>
public sealed class ChartView : FrameworkElement
{
    private const double FontSize = 12;
    private const double AxisGap = 8;
    private const double MarkerSize = 8;
    private const double TimeLabelWidth = 72;
    private const double DotRadius = 4;

    public static readonly DependencyProperty DataProperty = Register<ChartData?>(nameof(Data));

    public static readonly DependencyProperty MomentProperty = DependencyProperty.Register(
        nameof(Moment), typeof(DateTime?), typeof(ChartView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (view, _) => ((ChartView)view).DrawCursor()));

    public static readonly DependencyProperty ReadoutProperty =
        DependencyProperty.Register(nameof(Readout), typeof(string), typeof(ChartView), new PropertyMetadata(""));

    public static readonly DependencyProperty LineBrushProperty = Register<Brush?>(nameof(LineBrush));

    public static readonly DependencyProperty SecondBrushProperty = Register<Brush?>(nameof(SecondBrush));

    public static readonly DependencyProperty GridBrushProperty = Register<Brush?>(nameof(GridBrush));

    public static readonly DependencyProperty TextBrushProperty = Register<Brush?>(nameof(TextBrush));

    public static readonly DependencyProperty WarningBrushProperty = Register<Brush?>(nameof(WarningBrush));

    public static readonly DependencyProperty SurfaceBrushProperty = Register<Brush?>(nameof(SurfaceBrush));

    private readonly DrawingVisual _cursor = new();
    private Rect _plot = Rect.Empty;

    public ChartView()
    {
        Focusable = true;
        AddVisualChild(_cursor);
    }

    /// <summary>Просят рассмотреть это время ближе: двойной щелчок или Enter.</summary>
    public event Action<DateTime>? ZoomRequested;

    public ChartData? Data
    {
        get => (ChartData?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    /// <summary>На какое время смотрят. null: ни на какое.</summary>
    public DateTime? Moment
    {
        get => (DateTime?)GetValue(MomentProperty);
        set => SetValue(MomentProperty, value);
    }

    /// <summary>Что сейчас под курсором, словами: это читает диктор.</summary>
    public string Readout
    {
        get => (string)GetValue(ReadoutProperty);
        set => SetValue(ReadoutProperty, value);
    }

    public Brush? LineBrush
    {
        get => (Brush?)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public Brush? SecondBrush
    {
        get => (Brush?)GetValue(SecondBrushProperty);
        set => SetValue(SecondBrushProperty, value);
    }

    public Brush? GridBrush
    {
        get => (Brush?)GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public Brush? WarningBrush
    {
        get => (Brush?)GetValue(WarningBrushProperty);
        set => SetValue(WarningBrushProperty, value);
    }

    /// <summary>Кольцо вокруг точки под курсором.</summary>
    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _cursor;

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    protected override void OnRender(DrawingContext drawingContext)
    {
        // Без заливки мышь ловили бы только сами линии
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        _plot = Rect.Empty;
        if (Data is { } data)
            Draw(drawingContext, data);
        DrawCursor();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetCurrentValue(MomentProperty, TimeAt(e.GetPosition(this).X));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetCurrentValue(MomentProperty, null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (e.ClickCount == 2 && TimeAt(e.GetPosition(this).X) is { } time)
            ZoomRequested?.Invoke(time);
        e.Handled = true;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (!IsMouseOver)
            SetCurrentValue(MomentProperty, null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Data is not { } data)
            return;

        var last = data.Range.ToUtc - TimeSpan.FromTicks(1);
        var step = data.Range.Duration / 100;
        switch (e.Key)
        {
            case Key.Left:
                MoveTo((Moment ?? data.Range.ToUtc) - step);
                break;
            case Key.Right:
                MoveTo((Moment ?? data.Range.FromUtc - step) + step);
                break;
            case Key.Home:
                MoveTo(data.Range.FromUtc);
                break;
            case Key.End:
                MoveTo(last);
                break;
            case Key.Enter when Moment is { } time:
                ZoomRequested?.Invoke(time);
                break;
            case Key.Escape when Moment is not null:
                SetCurrentValue(MomentProperty, null);
                break;
            default:
                return;
        }

        e.Handled = true;

        void MoveTo(DateTime time)
        {
            SetCurrentValue(MomentProperty, time < data.Range.FromUtc ? data.Range.FromUtc : time > last ? last : time);
            UIElementAutomationPeer.FromElement(this)?.RaiseNotificationEvent(
                AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, Readout, nameof(ChartView));
        }
    }

    private static DependencyProperty Register<T>(string name) => DependencyProperty.Register(
        name, typeof(T), typeof(ChartView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private void Draw(DrawingContext context, ChartData data)
    {
        var levels = new[] { data.Top, data.Top / 2, 0 }
            .Select(value => (Value: value, Label: Label(Format.Axis(value, data.Kind)))).ToList();
        var left = levels.Max(level => level.Label.Width) + AxisGap;
        var bottom = levels[0].Label.Height + (AxisGap / 2);
        if (RenderSize.Width <= left + DotRadius || RenderSize.Height <= MarkerSize + bottom)
            return;

        _plot = new Rect(left, MarkerSize, RenderSize.Width - left - DotRadius, RenderSize.Height - MarkerSize - bottom);
        var hairline = new Pen(GridBrush, 1);
        foreach (var (value, label) in levels)
        {
            var y = Snap(Y(value));
            context.DrawLine(hairline, new Point(_plot.Left, y), new Point(_plot.Right, y));
            context.DrawText(label, new Point(left - AxisGap - label.Width, Math.Max(0, y - (label.Height / 2))));
        }

        foreach (var tick in ChartScale.TimeTicks(data.Range, Math.Max(1, (int)(_plot.Width / TimeLabelWidth)), data.Zone))
        {
            var x = Snap(X(tick));
            var label = Label(Format.AxisTime(TimeZoneInfo.ConvertTimeFromUtc(tick, data.Zone)));
            context.DrawLine(hairline, new Point(x, _plot.Bottom), new Point(x, _plot.Bottom + (AxisGap / 2)));
            if (x - (label.Width / 2) >= _plot.Left && x + (label.Width / 2) <= RenderSize.Width)
                context.DrawText(label, new Point(x - (label.Width / 2), _plot.Bottom + (AxisGap / 2)));
        }

        DrawGaps(context, data);
        DrawLines(context, data);
        DrawShortages(context, data);
    }

    /// <summary>Штриховка, а не цвет: видна и в контрастной теме.</summary>
    private void DrawGaps(DrawingContext context, ChartData data)
    {
        var stripe = new GeometryDrawing(null, new Pen(TextBrush, 1), Geometry.Parse("M-2,10 L10,-2 M-2,2 L2,-2 M6,10 L10,6"));
        var hatch = new DrawingBrush(stripe)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 8, 8),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 8, 8),
            ViewboxUnits = BrushMappingMode.Absolute,
            Opacity = 0.3,
        };

        foreach (var gap in data.Gaps)
        {
            var area = new Rect(new Point(X(gap.Range.FromUtc), _plot.Top), new Point(X(gap.Range.ToUtc), _plot.Bottom));
            area.Intersect(_plot);
            if (area.IsEmpty)
                continue;

            // Самый короткий пробел тоже должен быть виден
            area.Width = Math.Max(1, area.Width);
            context.DrawRectangle(hatch, null, area);

            var label = Label(GapLabel(gap.Reason));
            if (label.Width + (2 * AxisGap) > area.Width)
                continue;
            var place = new Rect(
                area.Left + ((area.Width - label.Width) / 2) - (AxisGap / 2), area.Top + ((area.Height - label.Height) / 2),
                label.Width + AxisGap, label.Height);
            context.DrawRoundedRectangle(SurfaceBrush, null, place, 4, 4);
            context.DrawText(label, new Point(place.Left + (AxisGap / 2), place.Top));
        }
    }

    private void DrawLines(DrawingContext context, ChartData data)
    {
        // Линия у нуля и у верха шкалы не должна терять половину толщины
        context.PushClip(new RectangleGeometry(Rect.Inflate(_plot, 1, 1)));
        context.PushOpacity(0.1);
        context.DrawGeometry(LineBrush, null, Trace(data, step => step.Main, isArea: true));
        context.Pop();
        context.DrawGeometry(null, NewPen(SecondBrush, 1), Trace(data, step => step.Second, isArea: false));
        context.DrawGeometry(null, NewPen(LineBrush, 2), Trace(data, step => step.Main, isArea: false));
        context.Pop();
    }

    private void DrawShortages(DrawingContext context, ChartData data)
    {
        foreach (var shortage in data.Shortages)
        {
            if (shortage.AtUtc < data.Range.FromUtc || shortage.AtUtc >= data.Range.ToUtc)
                continue;

            var x = X(shortage.AtUtc);
            context.DrawLine(new Pen(WarningBrush, 1), new Point(Snap(x), _plot.Top), new Point(Snap(x), _plot.Bottom));
            var marker = new StreamGeometry();
            using (var pencil = marker.Open())
            {
                pencil.BeginFigure(new Point(x - (MarkerSize / 2), 0), isFilled: true, isClosed: true);
                pencil.LineTo(new Point(x + (MarkerSize / 2), 0), isStroked: false, isSmoothJoin: false);
                pencil.LineTo(new Point(x, MarkerSize), isStroked: false, isSmoothJoin: false);
            }

            context.DrawGeometry(WarningBrush, null, marker);
        }
    }

    private void DrawCursor()
    {
        using var context = _cursor.RenderOpen();
        if (Data is not { } data || Moment is not { } time || _plot.IsEmpty)
            return;

        var x = X(time);
        if (x < _plot.Left || x > _plot.Right)
            return;

        context.DrawLine(new Pen(TextBrush, 1), new Point(Snap(x), _plot.Top), new Point(Snap(x), _plot.Bottom));
        if (data.StepAt(time) is not { } step)
            return;

        var ring = new Pen(SurfaceBrush, 2);
        context.DrawEllipse(SecondBrush, ring, new Point(x, Y(step.Second)), DotRadius, DotRadius);
        context.DrawEllipse(LineBrush, ring, new Point(x, Y(step.Main)), DotRadius, DotRadius);
    }

    private StreamGeometry Trace(ChartData data, Func<ChartStep, double> value, bool isArea)
    {
        var geometry = new StreamGeometry();
        using (var pencil = geometry.Open())
        {
            foreach (var run in data.Runs)
            {
                var start = X(run[0].FromUtc);
                pencil.BeginFigure(new Point(start, isArea ? _plot.Bottom : Y(value(run[0]))), isArea, isArea);
                foreach (var step in run)
                {
                    var y = Y(value(step));
                    pencil.LineTo(new Point(X(step.FromUtc), y), !isArea, isSmoothJoin: true);
                    pencil.LineTo(new Point(X(step.ToUtc), y), !isArea, isSmoothJoin: true);
                }

                if (isArea)
                    pencil.LineTo(new Point(X(run[^1].ToUtc), _plot.Bottom), isStroked: false, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private double X(DateTime utc) => _plot.Left + ((utc - Data!.Range.FromUtc) / Data.Range.Duration * _plot.Width);

    private double Y(double value) => _plot.Bottom - (Math.Clamp(value / Data!.Top, 0, 1) * _plot.Height);

    private DateTime? TimeAt(double x) => Data is { } data && !_plot.IsEmpty && x >= _plot.Left && x < _plot.Right
        ? data.Range.FromUtc + (data.Range.Duration * ((x - _plot.Left) / _plot.Width))
        : null;

    /// <summary>Тонкая линия попадает ровно в точку экрана, иначе она размазана на две.</summary>
    private double Snap(double position)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return (Math.Floor(position * scale) + 0.5) / scale;
    }

    private FormattedText Label(string text) => new(
        text,
        CultureInfo.GetCultureInfo("ru-RU"),
        FlowDirection.LeftToRight,
        new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
        FontSize,
        TextBrush,
        VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Pen NewPen(Brush? brush, double thickness) => new(brush, thickness) { LineJoin = PenLineJoin.Round };

    private static string GapLabel(GapReason reason) => reason switch
    {
        GapReason.Away => Strings.GapAway,
        GapReason.NotRunning => Strings.GapNotRunning,
        GapReason.EventsLost => Strings.GapEventsLost,
        _ => Strings.GapWriteFailed,
    };

    /// <summary>Обычный элемент WPF диктору не виден совсем.</summary>
    private sealed class Peer(ChartView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ChartView);

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override bool IsControlElementCore() => true;

        protected override bool IsContentElementCore() => true;

        protected override string GetHelpTextCore() => owner.Readout;
    }
}
