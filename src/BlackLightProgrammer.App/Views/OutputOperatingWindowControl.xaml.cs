using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;

namespace BlackLightProgrammer.App.Views;

public partial class OutputOperatingWindowControl : UserControl
{
    private const double PadLeft = 48;
    private const double PadRight = 18;
    private const double PadTop = 22;
    private const double PadBottom = 36;

    private static readonly Brush FallbackHorizontalGridBrush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE7));
    private static readonly Brush FallbackVerticalGridBrush = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
    private static readonly Brush FallbackAxisStroke = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
    private static readonly Brush FallbackAxisLabelBrush = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));
    private static readonly Brush FallbackAreaBorderBrush = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));
    private static readonly Brush FallbackPowerLimitBrush = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B));
    private static readonly Brush FallbackGuideLineBrush = new SolidColorBrush(Color.FromRgb(0x71, 0x71, 0x7A));
    private static readonly Brush FallbackValidPointFillBrush = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1B));
    private static readonly Brush FallbackValidHaloBrush = new SolidColorBrush(Color.FromArgb(0x22, 0x18, 0x18, 0x1B));
    private static readonly Brush FallbackInvalidPointFillBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly Brush FallbackInvalidHaloBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xDC, 0x26, 0x26));
    private static readonly Brush FallbackPointBorderBrush = Brushes.White;
    private static readonly Brush FallbackPowerTagBackgroundBrush = new SolidColorBrush(Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF));
    private static readonly FontFamily MonoFont = new("Consolas");

    private OutputOperatingWindowViewModel? _boundVm;
    private bool _eventsHooked;

    static OutputOperatingWindowControl()
    {
        FallbackHorizontalGridBrush.Freeze();
        FallbackVerticalGridBrush.Freeze();
        FallbackAxisStroke.Freeze();
        FallbackAxisLabelBrush.Freeze();
        FallbackAreaBorderBrush.Freeze();
        FallbackPowerLimitBrush.Freeze();
        FallbackGuideLineBrush.Freeze();
        FallbackValidPointFillBrush.Freeze();
        FallbackValidHaloBrush.Freeze();
        FallbackInvalidPointFillBrush.Freeze();
        FallbackInvalidHaloBrush.Freeze();
        FallbackPointBorderBrush.Freeze();
        FallbackPowerTagBackgroundBrush.Freeze();
    }

    private Brush ResolveBrush(string resourceKey, Brush fallback) =>
        TryFindResource(resourceKey) as Brush ?? fallback;

    private LinearGradientBrush ResolveAreaGradientBrush()
    {
        var top = TryFindResource("Color_ChartAreaTop") is Color cTop
            ? cTop
            : Color.FromArgb(0x24, 0x18, 0x18, 0x1B);
        var bottom = TryFindResource("Color_ChartAreaBottom") is Color cBottom
            ? cBottom
            : Color.FromArgb(0x07, 0x18, 0x18, 0x1B);
        return new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
    }

    private Brush HorizontalGridBrush => ResolveBrush("Brush_ChartGrid", FallbackHorizontalGridBrush);
    private Brush VerticalGridBrush => ResolveBrush("Brush_ChartVerticalGrid", FallbackVerticalGridBrush);
    private Brush AxisStroke => ResolveBrush("Brush_ChartAxis", FallbackAxisStroke);
    private Brush AxisLabelBrush => ResolveBrush("Brush_TextMuted", FallbackAxisLabelBrush);
    private Brush AreaBorderBrush => ResolveBrush("Brush_TextMuted", FallbackAreaBorderBrush);
    private Brush PowerLimitBrush => ResolveBrush("Brush_ChartCurve", FallbackPowerLimitBrush);
    private Brush GuideLineBrush => ResolveBrush("Brush_TextMuted", FallbackGuideLineBrush);
    private Brush ValidPointFillBrush => ResolveBrush("Brush_ChartCurve", FallbackValidPointFillBrush);
    private Brush ValidHaloBrush => ResolveBrush("Brush_ChartHalo", FallbackValidHaloBrush);
    private Brush InvalidPointFillBrush => ResolveBrush("Brush_Error", FallbackInvalidPointFillBrush);
    private Brush InvalidHaloBrush => ResolveBrush("Brush_ChartInvalidHalo", FallbackInvalidHaloBrush);
    private Brush PointBorderBrush => ResolveBrush("Brush_PrimaryForeground", FallbackPointBorderBrush);
    private Brush PowerTagBackgroundBrush => ResolveBrush("Brush_ChartTagBg", FallbackPowerTagBackgroundBrush);

    public OutputOperatingWindowControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_eventsHooked)
        {
            LocalizationService.LanguageChanged += OnVisualSettingsChanged;
            ThemeService.ThemeChanged += OnVisualSettingsChanged;
            _eventsHooked = true;
        }

        if (_boundVm is null && DataContext is OutputOperatingWindowViewModel vm)
        {
            _boundVm = vm;
            _boundVm.WindowChanged += OnWindowChanged;
        }

        Redraw();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_eventsHooked)
        {
            LocalizationService.LanguageChanged -= OnVisualSettingsChanged;
            ThemeService.ThemeChanged -= OnVisualSettingsChanged;
            _eventsHooked = false;
        }

        DetachViewModel();
    }

    private void OnVisualSettingsChanged(object? sender, EventArgs e)
    {
        Redraw();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        if (e.NewValue is OutputOperatingWindowViewModel vm)
        {
            _boundVm = vm;
            _boundVm.WindowChanged += OnWindowChanged;
        }

        Redraw();
    }

    private void DetachViewModel()
    {
        if (_boundVm is not null)
        {
            _boundVm.WindowChanged -= OnWindowChanged;
            _boundVm = null;
        }
    }

    private void OnWindowChanged(object? sender, EventArgs e)
    {
        Redraw();
    }

    private void OnPlotCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Redraw();
    }

    private void Redraw()
    {
        PlotCanvas.Children.Clear();

        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width < PadLeft + PadRight + 40 || height < PadTop + PadBottom + 40)
        {
            return;
        }

        if (_boundVm is null ||
            !double.IsFinite(_boundVm.MinCurrentMa) ||
            !double.IsFinite(_boundVm.MaxCurrentMa) ||
            !double.IsFinite(_boundVm.MinVoltageV) ||
            !double.IsFinite(_boundVm.MaxVoltageV))
        {
            return;
        }

        var plotWidth = width - PadLeft - PadRight;
        var plotHeight = height - PadTop - PadBottom;

        var xAxis = ComputeNiceAxis(_boundVm.MinCurrentMa, _boundVm.MaxCurrentMa, targetIntervals: 6, anchorZero: true);
        var yAxis = ComputeNiceAxis(_boundVm.MinVoltageV, _boundVm.MaxVoltageV, targetIntervals: 6, anchorZero: false);

        double ToScreenX(double currentMa) =>
            PadLeft + ((currentMa - xAxis.Min) / (xAxis.Max - xAxis.Min)) * plotWidth;

        double ToScreenY(double voltageV) =>
            PadTop + (1.0 - (voltageV - yAxis.Min) / (yAxis.Max - yAxis.Min)) * plotHeight;

        var activeTags = PrepareActiveCrosshair(_boundVm, plotWidth, plotHeight, ToScreenX, ToScreenY);
        DrawGridAndAxes(plotWidth, plotHeight, xAxis, yAxis, ToScreenX, ToScreenY, activeTags?.XSpan, activeTags?.YSpan);
        DrawOperatingWindowPolygon(_boundVm, ToScreenX, ToScreenY);
        DrawActivePoint(_boundVm, plotWidth, plotHeight, activeTags);
    }

    private void DrawGridAndAxes(
        double plotWidth,
        double plotHeight,
        NiceAxis xAxis,
        NiceAxis yAxis,
        Func<double, double> toScreenX,
        Func<double, double> toScreenY,
        (double Left, double Right)? activeXSpan,
        (double Top, double Bottom)? activeYSpan)
    {
        for (var i = 0; i < yAxis.Ticks.Count; i++)
        {
            var yVal = yAxis.Ticks[i];
            var y = Snap(toScreenY(yVal));
            var isOriginAxis = i == 0;

            var hLine = new Line
            {
                X1 = Snap(PadLeft),
                Y1 = y,
                X2 = Snap(PadLeft + plotWidth),
                Y2 = y,
                Stroke = isOriginAxis ? AxisStroke : HorizontalGridBrush,
                StrokeThickness = 1
            };
            if (!isOriginAxis)
            {
                hLine.StrokeDashArray = [2, 3];
            }

            PlotCanvas.Children.Add(hLine);

            if (activeYSpan.HasValue && (y - 7) < activeYSpan.Value.Bottom + 2 && (y + 7) > activeYSpan.Value.Top - 2)
            {
                continue;
            }

            var yLabel = new TextBlock
            {
                Text = FormatTick(yVal),
                Width = PadLeft - 8,
                TextAlignment = TextAlignment.Right,
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = AxisLabelBrush
            };
            Canvas.SetLeft(yLabel, 0);
            Canvas.SetTop(yLabel, y - 7);
            PlotCanvas.Children.Add(yLabel);
        }

        for (var i = 0; i < xAxis.Ticks.Count; i++)
        {
            var xVal = xAxis.Ticks[i];
            var x = Snap(toScreenX(xVal));
            var isOriginAxis = i == 0;

            PlotCanvas.Children.Add(new Line
            {
                X1 = x,
                Y1 = Snap(PadTop),
                X2 = x,
                Y2 = Snap(PadTop + plotHeight),
                Stroke = isOriginAxis ? AxisStroke : VerticalGridBrush,
                StrokeThickness = 1
            });

            var xLabel = new TextBlock
            {
                Text = FormatTick(xVal),
                FontFamily = MonoFont,
                FontSize = 10,
                Foreground = AxisLabelBrush
            };
            xLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelW = xLabel.DesiredSize.Width;
            var left = Math.Clamp(x - labelW / 2.0, PadLeft - 10, PadLeft + plotWidth + 12 - labelW);
            if (activeXSpan.HasValue && left < activeXSpan.Value.Right + 3 && left + labelW > activeXSpan.Value.Left - 3)
            {
                continue;
            }

            Canvas.SetLeft(xLabel, left);
            Canvas.SetTop(xLabel, PadTop + plotHeight + 4);
            PlotCanvas.Children.Add(xLabel);
        }

        var xAxisTitle = new TextBlock
        {
            Text = AppStrings.Get("Str_OutputWindowAxisCurrent"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = AxisLabelBrush
        };
        xAxisTitle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(xAxisTitle, PadLeft + Math.Max(0, (plotWidth - xAxisTitle.DesiredSize.Width) / 2.0));
        Canvas.SetTop(xAxisTitle, PadTop + plotHeight + 19);
        PlotCanvas.Children.Add(xAxisTitle);

        var yAxisTitle = new TextBlock
        {
            Text = AppStrings.Get("Str_OutputWindowAxisVoltage"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = AxisLabelBrush
        };
        Canvas.SetLeft(yAxisTitle, PadLeft + 2);
        Canvas.SetTop(yAxisTitle, 3);
        PlotCanvas.Children.Add(yAxisTitle);
    }

    private void DrawOperatingWindowPolygon(
        OutputOperatingWindowViewModel vm,
        Func<double, double> toScreenX,
        Func<double, double> toScreenY)
    {
        var iMin = vm.MinCurrentMa;
        var iMax = vm.MaxCurrentMa;
        var vMin = vm.MinVoltageV;
        var vMax = vm.MaxVoltageV;
        var kneeI = Math.Clamp(vm.KneeCurrentMa, iMin, iMax);

        var polygon = new Polygon
        {
            Fill = ResolveAreaGradientBrush(),
            Stroke = AreaBorderBrush,
            StrokeThickness = 1.25,
            StrokeLineJoin = PenLineJoin.Round
        };

        polygon.Points.Add(new Point(toScreenX(iMin), toScreenY(vMin)));
        polygon.Points.Add(new Point(toScreenX(iMin), toScreenY(vMax)));

        if (kneeI > iMin + 1e-3)
        {
            polygon.Points.Add(new Point(toScreenX(kneeI), toScreenY(vMax)));
        }

        var hyperbolaLine = new Polyline
        {
            Stroke = PowerLimitBrush,
            StrokeThickness = 2.25,
            StrokeLineJoin = PenLineJoin.Round
        };

        if (vm.RatedPowerW > 0 && iMax > kneeI + 1e-3)
        {
            const int samples = 48;
            for (var s = 0; s <= samples; s++)
            {
                var t = s / (double)samples;
                var currentMa = kneeI + t * (iMax - kneeI);
                var voltageAtP = currentMa > 1e-6
                    ? Math.Clamp(vm.RatedPowerW / (currentMa / 1000.0), vMin, vMax)
                    : vMax;
                var pt = new Point(toScreenX(currentMa), toScreenY(voltageAtP));
                if (s > 0)
                {
                    polygon.Points.Add(pt);
                }

                hyperbolaLine.Points.Add(pt);
            }
        }
        else
        {
            polygon.Points.Add(new Point(toScreenX(iMax), toScreenY(vMax)));
        }

        polygon.Points.Add(new Point(toScreenX(iMax), toScreenY(vMin)));

        PlotCanvas.Children.Add(polygon);

        if (hyperbolaLine.Points.Count >= 2)
        {
            PlotCanvas.Children.Add(hyperbolaLine);

            if (!string.IsNullOrWhiteSpace(vm.RatedPowerLabelText))
            {
                var midIdx = hyperbolaLine.Points.Count / 2;
                var midPt = hyperbolaLine.Points[midIdx];
                var powerTag = new Border
                {
                    Background = PowerTagBackgroundBrush,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 1, 4, 1),
                    Child = new TextBlock
                    {
                        Text = vm.RatedPowerLabelText,
                        FontFamily = MonoFont,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = PowerLimitBrush
                    }
                };
                powerTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(powerTag, midPt.X + 8);
                Canvas.SetTop(powerTag, Math.Max(PadTop + 2, midPt.Y - powerTag.DesiredSize.Height - 4));
                PlotCanvas.Children.Add(powerTag);
            }
        }
    }

    private sealed record ActiveCrosshairData(
        double Px,
        double Py,
        Border XTag,
        double XTagLeft,
        double XTagTop,
        Border YTag,
        double YTagLeft,
        double YTagTop,
        (double Left, double Right) XSpan,
        (double Top, double Bottom) YSpan);

    private ActiveCrosshairData? PrepareActiveCrosshair(
        OutputOperatingWindowViewModel vm,
        double plotWidth,
        double plotHeight,
        Func<double, double> toScreenX,
        Func<double, double> toScreenY)
    {
        if (!double.IsFinite(vm.CurrentMa) || !double.IsFinite(vm.ActivePointVoltageV))
        {
            return null;
        }

        var px = Math.Clamp(toScreenX(vm.CurrentMa), PadLeft, PadLeft + plotWidth);
        var py = Math.Clamp(toScreenY(vm.ActivePointVoltageV), PadTop, PadTop + plotHeight);
        var tagBrush = vm.IsWithinWindow ? PowerLimitBrush : InvalidPointFillBrush;
        var tagForeground = vm.IsWithinWindow ? PointBorderBrush : Brushes.White;

        var xTag = CreateCrosshairTag(vm.CurrentMa.ToString("0.##", CultureInfo.InvariantCulture), tagBrush, tagForeground);
        var xTagLeft = Math.Clamp(px - xTag.DesiredSize.Width / 2.0, PadLeft, PadLeft + plotWidth - xTag.DesiredSize.Width);
        var xTagTop = PadTop + plotHeight + 2;

        var yTag = CreateCrosshairTag(vm.ActivePointVoltageV.ToString("0.#", CultureInfo.InvariantCulture), tagBrush, tagForeground);
        var yTagLeft = Math.Max(2, PadLeft - yTag.DesiredSize.Width - 3);
        var yTagTop = Math.Clamp(py - yTag.DesiredSize.Height / 2.0, PadTop, PadTop + plotHeight - yTag.DesiredSize.Height);

        return new ActiveCrosshairData(
            px,
            py,
            xTag,
            xTagLeft,
            xTagTop,
            yTag,
            yTagLeft,
            yTagTop,
            (xTagLeft, xTagLeft + xTag.DesiredSize.Width),
            (yTagTop, yTagTop + yTag.DesiredSize.Height));
    }

    private static Border CreateCrosshairTag(string text, Brush background, Brush foreground)
    {
        var tag = new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 1, 5, 1),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = MonoFont,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground
            }
        };
        tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return tag;
    }

    private void DrawActivePoint(
        OutputOperatingWindowViewModel vm,
        double plotWidth,
        double plotHeight,
        ActiveCrosshairData? crosshair)
    {
        if (crosshair is null)
        {
            return;
        }

        var px = crosshair.Px;
        var py = crosshair.Py;
        var snappedPx = Snap(px);
        var snappedPy = Snap(py);

        PlotCanvas.Children.Add(new Line
        {
            X1 = snappedPx,
            Y1 = snappedPy,
            X2 = snappedPx,
            Y2 = Snap(PadTop + plotHeight),
            Stroke = GuideLineBrush,
            StrokeThickness = 1,
            StrokeDashArray = [3, 3]
        });

        PlotCanvas.Children.Add(new Line
        {
            X1 = Snap(PadLeft),
            Y1 = snappedPy,
            X2 = snappedPx,
            Y2 = snappedPy,
            Stroke = GuideLineBrush,
            StrokeThickness = 1,
            StrokeDashArray = [3, 3]
        });

        const double haloDiameter = 18;
        var halo = new Ellipse
        {
            Width = haloDiameter,
            Height = haloDiameter,
            Fill = vm.IsWithinWindow ? ValidHaloBrush : InvalidHaloBrush
        };
        Canvas.SetLeft(halo, px - haloDiameter / 2.0);
        Canvas.SetTop(halo, py - haloDiameter / 2.0);
        PlotCanvas.Children.Add(halo);

        const double coreDiameter = 9;
        var marker = new Ellipse
        {
            Width = coreDiameter,
            Height = coreDiameter,
            Fill = vm.IsWithinWindow ? ValidPointFillBrush : InvalidPointFillBrush,
            Stroke = PointBorderBrush,
            StrokeThickness = 2
        };
        Canvas.SetLeft(marker, px - coreDiameter / 2.0);
        Canvas.SetTop(marker, py - coreDiameter / 2.0);
        PlotCanvas.Children.Add(marker);

        Canvas.SetLeft(crosshair.XTag, crosshair.XTagLeft);
        Canvas.SetTop(crosshair.XTag, crosshair.XTagTop);
        PlotCanvas.Children.Add(crosshair.XTag);

        Canvas.SetLeft(crosshair.YTag, crosshair.YTagLeft);
        Canvas.SetTop(crosshair.YTag, crosshair.YTagTop);
        PlotCanvas.Children.Add(crosshair.YTag);
    }

    private sealed record NiceAxis(double Min, double Max, double Step, IReadOnlyList<double> Ticks);

    private static NiceAxis ComputeNiceAxis(double dataMin, double dataMax, int targetIntervals, bool anchorZero)
    {
        if (dataMax < dataMin)
        {
            (dataMin, dataMax) = (dataMax, dataMin);
        }

        if (Math.Abs(dataMax - dataMin) < 1e-6)
        {
            var pad = Math.Max(1.0, Math.Abs(dataMax) * 0.1);
            dataMin = Math.Max(0, dataMin - pad);
            dataMax += pad;
        }

        var span = dataMax - dataMin;
        var low = anchorZero && dataMin >= 0
            ? 0.0
            : Math.Max(0.0, dataMin - span * 0.12);
        var high = anchorZero && dataMin >= 0
            ? dataMax * 1.08
            : dataMax + span * 0.10;

        var rawStep = (high - low) / Math.Max(2, targetIntervals);
        var exponent = Math.Floor(Math.Log10(rawStep));
        double[] multipliers = [1.0, 2.0, 2.5, 5.0, 10.0];

        double chosenStep = rawStep;
        double niceMin = low;
        double niceMax = high;

        for (var expOffset = 0; expOffset <= 2; expOffset++)
        {
            var scale = Math.Pow(10.0, exponent + expOffset);
            var found = false;
            foreach (var mult in multipliers)
            {
                var candidate = mult * scale;
                var minTick = Math.Floor(low / candidate) * candidate;
                var maxTick = Math.Ceiling(high / candidate) * candidate;
                var intervals = (int)Math.Round((maxTick - minTick) / candidate);
                if (intervals >= 2 && intervals <= targetIntervals)
                {
                    chosenStep = candidate;
                    niceMin = minTick;
                    niceMax = maxTick;
                    found = true;
                    break;
                }
            }

            if (found)
            {
                break;
            }
        }

        var ticks = new List<double>();
        var count = Math.Clamp((int)Math.Round((niceMax - niceMin) / chosenStep), 1, 10);
        for (var i = 0; i <= count; i++)
        {
            ticks.Add(niceMin + i * chosenStep);
        }

        return new NiceAxis(niceMin, ticks[^1], chosenStep, ticks);
    }

    private static double Snap(double coord) => Math.Floor(coord) + 0.5;

    private static string FormatTick(double value)
    {
        if (Math.Abs(value) < 1e-6)
        {
            return "0";
        }

        if (Math.Abs(value) >= 100 || Math.Abs(value - Math.Round(value)) < 0.05)
        {
            return Math.Round(value).ToString("0", CultureInfo.InvariantCulture);
        }

        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
