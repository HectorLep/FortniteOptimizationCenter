using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace FOC.App.Controls;

/// <summary>
/// Gráfica de línea ligera (una sola serie, un solo eje). Línea de 2 px, rejilla discreta, cruceta con
/// información al pasar el ratón. Las series largas se dibujan como envolvente mín./máx. por columna para no
/// perder picos. NaN = hueco (sin dato).
/// </summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(LineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(LineChart),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x39, 0x87, 0xE5)), FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(LineChart),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SecondsPerPointProperty = DependencyProperty.Register(nameof(SecondsPerPoint), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    /// <summary>Intervalo entre puntos (para el texto de la cruceta: "hace 12 s" o "min 3:20").</summary>
    public double SecondsPerPoint { get => (double)GetValue(SecondsPerPointProperty); set => SetValue(SecondsPerPointProperty, value); }

    private static readonly Brush Grid = Frozen(Color.FromRgb(0x2C, 0x2C, 0x2A));
    private static readonly Brush Baseline = Frozen(Color.FromRgb(0x38, 0x38, 0x35));
    private static readonly Brush Muted = Frozen(Color.FromRgb(0x89, 0x87, 0x81));
    private static readonly Brush Ink = Frozen(Color.FromRgb(0xF0, 0xEF, 0xEC));
    private static readonly Brush TipBg = Frozen(Color.FromRgb(0x26, 0x26, 0x24));
    private static readonly Typeface Face = new("Segoe UI");
    private double? _hoverX;
    private const double Left = 34, Bottom = 4, Top = 6;

    public LineChart()
    {
        MinHeight = 60;
        Cursor = Cursors.Cross;
    }

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    protected override void OnMouseMove(MouseEventArgs e) { _hoverX = e.GetPosition(this).X; InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hoverX = null; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h)); // zona de ratón
        double pw = Math.Max(1, w - Left - 2), ph = Math.Max(1, h - Top - Bottom);
        var values = Values;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double min = Minimum, max = Maximum;
        if (values is { Count: > 0 })
        {
            double dataMax = double.MinValue;
            foreach (var v in values) if (double.IsFinite(v) && v > dataMax) dataMax = v;
            if (double.IsNaN(max)) max = dataMax > min ? NiceCeiling(dataMax * 1.1) : min + 1;
            else if (dataMax > max) max = NiceCeiling(dataMax);
        }
        if (double.IsNaN(max) || max <= min) max = min + 1;

        double Y(double v) => Top + ph - (Math.Clamp(v, min, max) - min) / (max - min) * ph;
        var gridPen = new Pen(Grid, 1); gridPen.Freeze();
        var basePen = new Pen(Baseline, 1); basePen.Freeze();
        foreach (var gv in new[] { max, (min + max) / 2 })
        {
            double y = Math.Round(Y(gv)) + 0.5;
            dc.DrawLine(gridPen, new Point(Left, y), new Point(w, y));
            Label(dc, Fmt(gv), new Point(0, y - 7), Muted, dpi, 10);
        }
        double by = Math.Round(Y(min)) + 0.5;
        dc.DrawLine(basePen, new Point(Left, by), new Point(w, by));
        Label(dc, Fmt(min), new Point(0, by - 12), Muted, dpi, 10);

        if (values is not { Count: > 1 })
        {
            Label(dc, values is null || values.Count == 0 ? "Sin datos" : "Recogiendo datos…", new Point(Left + 8, Top + ph / 2 - 8), Muted, dpi, 12);
            return;
        }

        int n = values.Count;
        double X(int i) => Left + i * pw / (n - 1);
        var pen = new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze();
        int columns = (int)Math.Max(1, pw);

        if (n > columns * 2)
        {
            // Envolvente: cada columna de píxeles dibuja del mínimo al máximo de sus muestras.
            var thin = new Pen(Stroke, 1.2); thin.Freeze();
            for (int c = 0; c < columns; c++)
            {
                int s = (int)((long)c * n / columns), e = (int)((long)(c + 1) * n / columns);
                double lo = double.MaxValue, hi = double.MinValue;
                for (int i = s; i < Math.Max(e, s + 1); i++) { var v = values[i]; if (!double.IsFinite(v)) continue; lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                if (hi < lo) continue;
                double x = Left + c + 0.5;
                dc.DrawLine(thin, new Point(x, Y(lo)), new Point(x, Math.Min(Y(hi), Y(lo) - 1)));
            }
        }
        else
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                bool open = false;
                for (int i = 0; i < n; i++)
                {
                    var v = values[i];
                    if (!double.IsFinite(v)) { open = false; continue; }
                    var p = new Point(X(i), Y(v));
                    if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, false);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        // Último valor marcado.
        for (int i = n - 1; i >= 0; i--)
            if (double.IsFinite(values[i])) { dc.DrawEllipse(Stroke, null, new Point(X(i), Y(values[i])), 3, 3); break; }

        // Cruceta + información.
        if (_hoverX is { } hx && hx >= Left)
        {
            int i = (int)Math.Round((hx - Left) / pw * (n - 1));
            i = Math.Clamp(i, 0, n - 1);
            var v = values[i];
            double x = X(i);
            dc.DrawLine(basePen, new Point(x, Top), new Point(x, Top + ph));
            string when = SecondsPerPoint >= 1 && n * SecondsPerPoint > 300
                ? TimeSpan.FromSeconds(i * SecondsPerPoint).ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                : $"hace {(n - 1 - i) * SecondsPerPoint:0} s";
            string text = (double.IsFinite(v) ? $"{Fmt(v)} {Unit}".Trim() : "sin dato") + " · " + when;
            if (double.IsFinite(v)) dc.DrawEllipse(Stroke, new Pen(TipBg, 2), new Point(x, Y(v)), 4, 4);
            var ft = Text(text, Ink, dpi, 11);
            double tx = Math.Min(Math.Max(Left, x + 8), w - ft.Width - 10);
            dc.DrawRoundedRectangle(TipBg, null, new Rect(tx - 4, Top, ft.Width + 8, ft.Height + 4), 4, 4);
            dc.DrawText(ft, new Point(tx, Top + 2));
        }
    }

    private static string Fmt(double v) => Math.Abs(v) >= 100 ? v.ToString("0", CultureInfo.GetCultureInfo("es-ES")) : v.ToString("0.#", CultureInfo.GetCultureInfo("es-ES"));

    private static double NiceCeiling(double v)
    {
        if (v <= 0) return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1.0, 2, 2.5, 5, 10 }) if (m * mag >= v) return m * mag;
        return 10 * mag;
    }

    private static FormattedText Text(string s, Brush b, double dpi, double size) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, b, dpi);

    private static void Label(DrawingContext dc, string s, Point p, Brush b, double dpi, double size) => dc.DrawText(Text(s, b, dpi, size), p);
}
