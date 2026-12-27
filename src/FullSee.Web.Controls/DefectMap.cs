using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FullSee.Web.Controls;

/// <summary>Inspector 하나가 맡은 폭과 지금까지 검사한 길이.</summary>
public sealed record MapLane(int InspectorId, double OffsetMm, double WidthMm, double LengthMm);

/// <summary>화면에 그릴 불량 맵. 그리는 구간은 [StartMm, EndMm] 이다.</summary>
public sealed record MapScene(IReadOnlyList<MapDefect> Defects, IReadOnlyList<MapMissed> Missed, IReadOnlyList<MapLane> Lanes,
    double WebWidthMm, double StartMm, double EndMm);

/// <summary>
/// 롤 불량 맵. 가로는 폭, 세로는 길이이고 위가 시작이다. 불량이 많아도 느려지지 않도록 도형 대신 비트맵 하나에 직접 칠한다.
/// 검사한 곳, 검사하지 못한 곳(주황), 불량(빨강)을 구분하고, 아직 검사하지 않은 곳은 어둡게 둔다.
/// </summary>
public sealed class DefectMap : FrameworkElement
{
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(MapScene), typeof(DefectMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(nameof(Selected), typeof(MapDefect), typeof(DefectMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private const double AxisWidth = 62, AxisHeight = 24, PickDistance = 10;
    private const int MinimumMark = 4;
    private WriteableBitmap? _bitmap;
    private int[] _pixels = [];

    public MapScene? Scene { get => (MapScene?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public MapDefect? Selected { get => (MapDefect?)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    private Rect Area => new(AxisWidth, AxisHeight, Math.Max(0, ActualWidth - AxisWidth - 1), Math.Max(0, ActualHeight - AxisHeight - 1));

    protected override void OnRender(DrawingContext drawing)
    {
        // 빈 곳도 마우스를 받도록 전체를 칠한다.
        drawing.DrawRectangle(BrushOf("BackgroundBrush"), null, new(RenderSize));
        Rect area = Area;
        if (Scene is not { } scene || area.Width < 1 || area.Height < 1 || !(scene.EndMm > scene.StartMm)) return;

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Paint(scene, (int)Math.Ceiling(area.Width * scale), (int)Math.Ceiling(area.Height * scale));
        drawing.DrawImage(_bitmap, area);
        DrawAxes(drawing, scene, area);

        if (Selected is { } selected && PositionOf(selected, scene, area) is var point && area.Contains(point))
            drawing.DrawEllipse(null, new Pen(BrushOf("TextBrush"), 2), point, 9, 9);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Scene is not { } scene) return;
        (Point mouse, Rect area) = (e.GetPosition(this), Area);
        MapDefect? nearest = null;
        double best = PickDistance * PickDistance;
        foreach (MapDefect defect in scene.Defects)
        {
            double distance = (PositionOf(defect, scene, area) - mouse).LengthSquared;
            if (distance < best) (nearest, best) = (defect, distance);
        }
        if (nearest is not null) Selected = nearest;
    }

    private static Point PositionOf(MapDefect defect, MapScene scene, Rect area) => new(
        area.X + defect.Defect.XMm / scene.WebWidthMm * area.Width,
        area.Y + (defect.Defect.YMm - scene.StartMm) / (scene.EndMm - scene.StartMm) * area.Height);

    private void Paint(MapScene scene, int width, int height)
    {
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
            _pixels = new int[width * height];
        }
        double perMmX = width / scene.WebWidthMm, perMmY = height / (scene.EndMm - scene.StartMm);
        int ColumnOf(double mm) => (int)Math.Clamp(mm * perMmX, 0, width);
        int RowOf(double mm) => (int)Math.Clamp((mm - scene.StartMm) * perMmY, 0, height);

        Array.Fill(_pixels, ColorOf("ImageBackBrush"));
        int inspected = ColorOf("PanelBrush"), missedColor = ColorOf("WarningBrush"), defectColor = ColorOf("NgBrush"), line = ColorOf("LineBrush");
        foreach (MapLane lane in scene.Lanes) Fill(ColumnOf(lane.OffsetMm), 0, ColumnOf(lane.OffsetMm + lane.WidthMm), RowOf(lane.LengthMm), inspected);
        foreach (MapMissed missed in scene.Missed)
        {
            if (missed.Range.EndMm <= scene.StartMm || missed.Range.StartMm >= scene.EndMm) continue;
            if (scene.Lanes.FirstOrDefault(l => l.InspectorId == missed.InspectorId) is not { } lane) continue;
            int top = RowOf(missed.Range.StartMm);
            // 짧은 구간도 보이게 2줄은 칠한다.
            Fill(ColumnOf(lane.OffsetMm), top, ColumnOf(lane.OffsetMm + lane.WidthMm), Math.Max(top + 2, RowOf(missed.Range.EndMm)), missedColor);
        }
        foreach (MapLane lane in scene.Lanes) Fill(ColumnOf(lane.OffsetMm), 0, ColumnOf(lane.OffsetMm) + 1, height, line);
        foreach (MapDefect item in scene.Defects)
        {
            Defect defect = item.Defect;
            if (defect.YMm + defect.LengthMm / 2 < scene.StartMm || defect.YMm - defect.LengthMm / 2 > scene.EndMm) continue;
            int markWidth = Math.Max(MinimumMark, (int)(defect.WidthMm * perMmX)), markHeight = Math.Max(MinimumMark, (int)(defect.LengthMm * perMmY));
            int left = (int)(defect.XMm * perMmX) - markWidth / 2, top = (int)((defect.YMm - scene.StartMm) * perMmY) - markHeight / 2;
            Fill(left, top, left + markWidth, top + markHeight, defectColor);
        }
        _bitmap.WritePixels(new(0, 0, width, height), _pixels, width * sizeof(int), 0);

        void Fill(int left, int top, int right, int bottom, int color)
        {
            (left, right) = (Math.Max(0, left), Math.Min(width, right));
            if (right <= left) return;
            for (int y = Math.Max(0, top); y < Math.Min(height, bottom); y++) _pixels.AsSpan(y * width + left, right - left).Fill(color);
        }
    }

    private void DrawAxes(DrawingContext drawing, MapScene scene, Rect area)
    {
        var pen = new Pen(BrushOf("LineBrush"), 1);
        double step = StepOf((scene.EndMm - scene.StartMm) / Math.Max(2, area.Height / 60));
        for (double y = Math.Ceiling(scene.StartMm / step) * step; y <= scene.EndMm; y += step)
        {
            double at = area.Y + (y - scene.StartMm) / (scene.EndMm - scene.StartMm) * area.Height;
            drawing.DrawLine(pen, new(area.X - 5, at), new(area.X, at));
            FormattedText text = TextOf(step < 1000 ? $"{y / 1000:0.0##} m" : $"{y / 1000:N0} m");
            drawing.DrawText(text, new(area.X - 8 - text.Width, Math.Clamp(at - text.Height / 2, area.Y, area.Bottom - text.Height)));
        }
        step = StepOf(scene.WebWidthMm / Math.Max(2, area.Width / 90));
        for (double x = 0; x <= scene.WebWidthMm; x += step)
        {
            double at = area.X + x / scene.WebWidthMm * area.Width;
            drawing.DrawLine(pen, new(at, area.Y - 5), new(at, area.Y));
            FormattedText text = TextOf($"{x:N0} mm");
            drawing.DrawText(text, new(Math.Clamp(at - text.Width / 2, area.X, area.Right - text.Width), area.Y - 7 - text.Height));
        }
        drawing.DrawRectangle(null, pen, area);
    }

    /// <summary>눈금 간격을 1, 2, 5 의 10 배수로 맞춘다.</summary>
    private static double StepOf(double minimum)
    {
        double unit = Math.Pow(10, Math.Floor(Math.Log10(minimum)));
        return minimum <= unit ? unit : minimum <= 2 * unit ? 2 * unit : minimum <= 5 * unit ? 5 * unit : 10 * unit;
    }

    private FormattedText TextOf(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11,
        BrushOf("SubTextBrush"), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private Brush BrushOf(string key) => (Brush)FindResource(key);

    private int ColorOf(string key)
    {
        Color color = ((SolidColorBrush)FindResource(key)).Color;
        return color.R << 16 | color.G << 8 | color.B;
    }
}
