using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public partial class CurvePreviewControl : UserControl
{
    private const double PadLeft = 48;
    private const double PadRight = 16;
    private const double PadTop = 14;
    private const double PadBottom = 24;

    private static readonly Brush FallbackHorizontalGridBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE7));
    private static readonly Brush FallbackVerticalGridBrush = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
    private static readonly Brush FallbackAxisStroke = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
    private static readonly Brush FallbackAxisLabelBrush = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));
    private static readonly Brush FallbackCurveLineStroke = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B));
    private static readonly Brush FallbackPointFillBrush = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B));
    private static readonly Brush FallbackPointHaloBrush = new SolidColorBrush(Color.FromArgb(0x22, 0x18, 0x18, 0x1B));
    private static readonly Brush FallbackSelectedPointFillBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
    private static readonly Brush FallbackSelectedPointHaloBrush = new SolidColorBrush(Color.FromArgb(0x30, 0xD9, 0x77, 0x06));
    private static readonly Brush FallbackPointBorderBrush = Brushes.White;
    private static readonly FontFamily MonoFont = new("Consolas");

    private ParameterItemViewModel? _boundItem;
    private readonly List<EditableCurvePoint> _hookedPoints = new();
    private int? _draggingPointIndex;
    private double _plotMinX;
    private double _plotMaxX;
    private double _plotMinY;
    private double _plotMaxY;
    private bool _themeHooked;

    static CurvePreviewControl()
    {
        FallbackHorizontalGridBrush.Freeze();
        FallbackVerticalGridBrush.Freeze();
        FallbackAxisStroke.Freeze();
        FallbackAxisLabelBrush.Freeze();
        FallbackCurveLineStroke.Freeze();
        FallbackPointFillBrush.Freeze();
        FallbackPointHaloBrush.Freeze();
        FallbackSelectedPointFillBrush.Freeze();
        FallbackSelectedPointHaloBrush.Freeze();
        FallbackPointBorderBrush.Freeze();
    }

    private Brush ResolveBrush(string resourceKey, Brush fallback) =>
        TryFindResource(resourceKey) as Brush ?? fallback;

    private LinearGradientBrush ResolveCurveFillBrush()
    {
        var top = TryFindResource("Color_ChartAreaTop") is Color cTop
            ? cTop
            : Color.FromArgb(0x20, 0x18, 0x18, 0x1B);
        var bottom = TryFindResource("Color_ChartAreaBottom") is Color cBottom
            ? cBottom
            : Color.FromArgb(0x05, 0x18, 0x18, 0x1B);
        return new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
    }

    private Brush HorizontalGridBrush => ResolveBrush("Brush_ChartGrid", FallbackHorizontalGridBrush);
    private Brush VerticalGridBrush => ResolveBrush("Brush_ChartVerticalGrid", FallbackVerticalGridBrush);
    private Brush AxisStroke => ResolveBrush("Brush_ChartAxis", FallbackAxisStroke);
    private Brush AxisLabelBrush => ResolveBrush("Brush_TextMuted", FallbackAxisLabelBrush);
    private Brush CurveLineStroke => ResolveBrush("Brush_ChartCurve", FallbackCurveLineStroke);
    private Brush PointFillBrush => ResolveBrush("Brush_ChartCurve", FallbackPointFillBrush);
    private Brush PointHaloBrush => ResolveBrush("Brush_ChartHalo", FallbackPointHaloBrush);
    private Brush SelectedPointFillBrush => ResolveBrush("Brush_Warning", FallbackSelectedPointFillBrush);
    private Brush SelectedPointHaloBrush => ResolveBrush("Brush_ChartSelectedHalo", FallbackSelectedPointHaloBrush);
    private Brush PointBorderBrush => ResolveBrush("Brush_PrimaryForeground", FallbackPointBorderBrush);

    public CurvePreviewControl()
    {
        InitializeComponent();
        PlotCanvas.LostMouseCapture += OnPlotCanvasLostMouseCapture;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeHooked)
        {
            ThemeService.ThemeChanged += OnThemeChanged;
            _themeHooked = true;
        }

        if (_boundItem is null && DataContext is ParameterItemViewModel item)
        {
            AttachItem(item);
        }

        RedrawCurve();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_themeHooked)
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            _themeHooked = false;
        }

        DetachItem();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        RedrawCurve();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachItem();
        if (e.NewValue is ParameterItemViewModel item)
        {
            AttachItem(item);
        }

        RedrawCurve();
    }

    private void AttachItem(ParameterItemViewModel item)
    {
        _boundItem = item;
        item.PropertyChanged += OnItemPropertyChanged;
        item.CurvePoints.CollectionChanged += OnCurveCollectionChanged;
        foreach (var pt in item.CurvePoints)
        {
            pt.PropertyChanged += OnCurvePointPropertyChanged;
            _hookedPoints.Add(pt);
        }
    }

    private void DetachItem()
    {
        if (_boundItem is not null)
        {
            _boundItem.PropertyChanged -= OnItemPropertyChanged;
            _boundItem.CurvePoints.CollectionChanged -= OnCurveCollectionChanged;
            _boundItem = null;
        }

        foreach (var pt in _hookedPoints)
        {
            pt.PropertyChanged -= OnCurvePointPropertyChanged;
        }

        _hookedPoints.Clear();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ParameterItemViewModel.SelectedCurvePoint))
        {
            RedrawCurve();
        }
    }

    private void OnCurveCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_boundItem is not null)
        {
            foreach (var pt in _hookedPoints)
            {
                pt.PropertyChanged -= OnCurvePointPropertyChanged;
            }

            _hookedPoints.Clear();
            foreach (var pt in _boundItem.CurvePoints)
            {
                pt.PropertyChanged += OnCurvePointPropertyChanged;
                _hookedPoints.Add(pt);
            }
        }

        RedrawCurve();
    }

    private void OnCurvePointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        RedrawCurve();
    }

    private void OnPlotCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawCurve();
    }

    private void RedrawCurve()
    {
        PlotCanvas.Children.Clear();

        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width < PadLeft + PadRight + 20 || height < PadTop + PadBottom + 20)
        {
            return;
        }

        var plotWidth = width - PadLeft - PadRight;
        var plotHeight = height - PadTop - PadBottom;

        if (_boundItem is null || _boundItem.CurvePoints.Count == 0)
        {
            DrawEmptyMessage(width, height);
            return;
        }

        if (!_draggingPointIndex.HasValue)
        {
            ComputeBounds(_boundItem);
        }

        DrawGridAndAxes(plotWidth, plotHeight);

        var polyline = new Polyline
        {
            Stroke = CurveLineStroke,
            StrokeThickness = 2,
            StrokeLineJoin = PenLineJoin.Round
        };

        var screenPoints = new List<(int Index, Point ScreenPos, EditableCurvePoint Model)>(_boundItem.CurvePoints.Count);
        for (var i = 0; i < _boundItem.CurvePoints.Count; i++)
        {
            var pt = _boundItem.CurvePoints[i];
            var sx = DataToScreenX(pt.X, plotWidth);
            var sy = DataToScreenY(pt.Y, plotHeight);
            var pos = new Point(sx, sy);
            polyline.Points.Add(pos);
            screenPoints.Add((i, pos, pt));
        }

        if (screenPoints.Count >= 2)
        {
            var areaPolygon = new Polygon
            {
                Fill = ResolveCurveFillBrush(),
                StrokeThickness = 0
            };
            var baselineY = PadTop + plotHeight;
            areaPolygon.Points.Add(new Point(screenPoints[0].ScreenPos.X, baselineY));
            foreach (var (_, screenPos, _) in screenPoints)
            {
                areaPolygon.Points.Add(screenPos);
            }

            areaPolygon.Points.Add(new Point(screenPoints[^1].ScreenPos.X, baselineY));
            PlotCanvas.Children.Add(areaPolygon);
        }

        PlotCanvas.Children.Add(polyline);

        foreach (var (index, pos, model) in screenPoints)
        {
            var isSelected = ReferenceEquals(model, _boundItem.SelectedCurvePoint);

            const double haloDiameter = 16;
            var halo = new Ellipse
            {
                Width = haloDiameter,
                Height = haloDiameter,
                Fill = isSelected ? SelectedPointHaloBrush : PointHaloBrush,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(halo, pos.X - haloDiameter / 2.0);
            Canvas.SetTop(halo, pos.Y - haloDiameter / 2.0);
            PlotCanvas.Children.Add(halo);

            var diameter = isSelected ? 10.0 : 9.0;
            var marker = new Ellipse
            {
                Width = diameter,
                Height = diameter,
                Fill = isSelected ? SelectedPointFillBrush : PointFillBrush,
                Stroke = PointBorderBrush,
                StrokeThickness = 2,
                Cursor = _boundItem.IsReadOnly ? Cursors.Arrow : Cursors.Hand,
                Tag = index,
                ToolTip = $"({model.X.ToString("G", CultureInfo.InvariantCulture)}, {model.Y.ToString("G", CultureInfo.InvariantCulture)})"
            };

            marker.MouseLeftButtonDown += OnMarkerMouseLeftButtonDown;
            Canvas.SetLeft(marker, pos.X - diameter / 2.0);
            Canvas.SetTop(marker, pos.Y - diameter / 2.0);
            PlotCanvas.Children.Add(marker);
        }
    }

    private void ComputeBounds(ParameterItemViewModel item)
    {
        var points = item.CurvePoints;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        if (Math.Abs(maxX - minX) < 1e-6)
        {
            minX -= 1;
            maxX += 1;
        }

        var minY = item.Descriptor.Min ?? points.Min(p => p.Y);
        var maxY = item.Descriptor.Max ?? points.Max(p => p.Y);
        minY = Math.Min(minY, points.Min(p => p.Y));
        maxY = Math.Max(maxY, points.Max(p => p.Y));
        if (Math.Abs(maxY - minY) < 1e-6)
        {
            minY -= 10;
            maxY += 10;
        }

        _plotMinX = minX;
        _plotMaxX = maxX;
        _plotMinY = minY;
        _plotMaxY = maxY;
    }

    private void DrawGridAndAxes(double plotWidth, double plotHeight)
    {
        const int divisions = 4;
        for (var i = 0; i <= divisions; i++)
        {
            var frac = i / (double)divisions;
            var y = Snap(PadTop + plotHeight * (1.0 - frac));
            var hLine = new Line
            {
                X1 = Snap(PadLeft),
                Y1 = y,
                X2 = Snap(PadLeft + plotWidth),
                Y2 = y,
                Stroke = i == 0 ? AxisStroke : HorizontalGridBrush,
                StrokeThickness = 1
            };
            if (i > 0)
            {
                hLine.StrokeDashArray = [2, 3];
            }

            PlotCanvas.Children.Add(hLine);

            var yVal = _plotMinY + (_plotMaxY - _plotMinY) * frac;
            AddAxisLabel(
                yVal.ToString("0.##", CultureInfo.InvariantCulture),
                x: 0,
                y: y - 7,
                width: PadLeft - 12,
                TextAlignment.Right);

            var x = Snap(PadLeft + plotWidth * frac);
            var vLine = new Line
            {
                X1 = x,
                Y1 = Snap(PadTop),
                X2 = x,
                Y2 = Snap(PadTop + plotHeight),
                Stroke = i == 0 ? AxisStroke : VerticalGridBrush,
                StrokeThickness = 1
            };
            PlotCanvas.Children.Add(vLine);

            var xVal = _plotMinX + (_plotMaxX - _plotMinX) * frac;
            var xLabel = new TextBlock
            {
                Text = xVal.ToString("0.##", CultureInfo.InvariantCulture),
                Foreground = AxisLabelBrush,
                FontFamily = MonoFont,
                FontSize = 10
            };
            xLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelW = xLabel.DesiredSize.Width;
            var labelLeft = Math.Clamp(x - labelW / 2.0, PadLeft - 10, PadLeft + plotWidth + 12 - labelW);
            Canvas.SetLeft(xLabel, labelLeft);
            Canvas.SetTop(xLabel, PadTop + plotHeight + 4);
            PlotCanvas.Children.Add(xLabel);
        }
    }

    private static double Snap(double coord) => Math.Floor(coord) + 0.5;

    private void AddAxisLabel(string text, double x, double y, double width, TextAlignment alignment)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = AxisLabelBrush,
            FontFamily = MonoFont,
            FontSize = 10,
            Width = width,
            TextAlignment = alignment
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        PlotCanvas.Children.Add(label);
    }

    private void DrawEmptyMessage(double width, double height)
    {
        var msg = new TextBlock
        {
            Foreground = AxisLabelBrush,
            FontSize = 11.5
        };
        msg.SetResourceReference(TextBlock.TextProperty, "Str_CurveNoPoints");
        Canvas.SetLeft(msg, Math.Max(8, (width - 140) / 2.0));
        Canvas.SetTop(msg, Math.Max(8, (height - 18) / 2.0));
        PlotCanvas.Children.Add(msg);
    }

    private double DataToScreenX(double x, double plotWidth)
    {
        var norm = (x - _plotMinX) / (_plotMaxX - _plotMinX);
        return PadLeft + Math.Clamp(norm, 0, 1) * plotWidth;
    }

    private double DataToScreenY(double y, double plotHeight)
    {
        var norm = (y - _plotMinY) / (_plotMaxY - _plotMinY);
        return PadTop + (1.0 - Math.Clamp(norm, 0, 1)) * plotHeight;
    }

    private (double DataX, double DataY) ScreenToData(Point screenPoint)
    {
        var plotWidth = Math.Max(1, PlotCanvas.ActualWidth - PadLeft - PadRight);
        var plotHeight = Math.Max(1, PlotCanvas.ActualHeight - PadTop - PadBottom);

        var normX = Math.Clamp((screenPoint.X - PadLeft) / plotWidth, 0, 1);
        var normY = Math.Clamp(1.0 - ((screenPoint.Y - PadTop) / plotHeight), 0, 1);

        var dataX = _plotMinX + normX * (_plotMaxX - _plotMinX);
        var dataY = _plotMinY + normY * (_plotMaxY - _plotMinY);
        return (dataX, dataY);
    }

    private void OnMarkerMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_boundItem is null || _boundItem.IsReadOnly)
        {
            return;
        }

        if (sender is Ellipse { Tag: int index } && index >= 0 && index < _boundItem.CurvePoints.Count)
        {
            ComputeBounds(_boundItem);
            _boundItem.SelectedCurvePoint = _boundItem.CurvePoints[index];
            _draggingPointIndex = index;
            PlotCanvas.CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnPlotCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingPointIndex is not int index || _boundItem is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var (dataX, dataY) = ScreenToData(e.GetPosition(PlotCanvas));

        // Keep X between neighboring points during drag so curves stay monotonically ordered.
        if (index > 0)
        {
            dataX = Math.Max(dataX, _boundItem.CurvePoints[index - 1].X);
        }

        if (index + 1 < _boundItem.CurvePoints.Count)
        {
            dataX = Math.Min(dataX, _boundItem.CurvePoints[index + 1].X);
        }

        _boundItem.UpdateCurvePointFromGraph(index, dataX, dataY);
    }

    private void OnPlotCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_draggingPointIndex.HasValue)
        {
            _draggingPointIndex = null;
            PlotCanvas.ReleaseMouseCapture();
            RedrawCurve();
        }
    }

    private void OnPlotCanvasLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingPointIndex.HasValue)
        {
            _draggingPointIndex = null;
            RedrawCurve();
        }
    }
}
