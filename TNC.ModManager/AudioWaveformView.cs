using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace TNC.ModManager;

public sealed class AudioWaveformView : FrameworkElement
{
    private AudioEditorDocument? document;
    private AudioSelection? selection;
    private double viewStart, viewEnd, playhead;
    private int dragMarker = -1;
    private StreamGeometry? peakGeometry, energyGeometry;
    private Size geometrySize;

    internal event Action<AudioSelection>? SelectionChanged;
    internal event Action<double>? SeekRequested;

    internal void SetDocument(AudioEditorDocument? value)
    {
        document = value;
        viewStart = 0;
        viewEnd = value?.Duration ?? 1;
        playhead = 0;
        peakGeometry = null;
        energyGeometry = null;
        InvalidateVisual();
    }

    internal void SetSelection(AudioSelection value)
    {
        if (selection?.Gain != value.Gain) { peakGeometry = null; energyGeometry = null; }
        selection = value;
        InvalidateVisual();
    }

    internal void SetViewport(double start, double end)
    {
        viewStart = start;
        viewEnd = end;
        peakGeometry = null;
        energyGeometry = null;
        InvalidateVisual();
    }

    internal void SetPlayhead(double value)
    {
        playhead = value;
        InvalidateVisual();
    }

    private double PlotWidth => Math.Max(1, ActualWidth - 24);
    private double X(double time) => 12 + (time - viewStart) / Math.Max(0.00001, viewEnd - viewStart) * PlotWidth;
    private double Time(double x) => Math.Clamp(viewStart + (x - 12) / PlotWidth * (viewEnd - viewStart), 0, document?.Duration ?? 0);

    private Brush Theme(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Theme("ControlBg", Brushes.DimGray), null, bounds);
        if (document == null || selection == null || ActualHeight < 50) return;

        double top = 32, bottom = ActualHeight - 32;
        double mid = (top + bottom) / 2;
        double amplitude = Math.Max(1, (bottom - top) / 2 - 4);
        var accent = Theme("AccentText", Brushes.MediumPurple);
        var cut = Theme("StatusOk", Brushes.LightGreen);
        var divider = Theme("Divider", Brushes.Gray);
        var text = Theme("TextMuted", Brushes.LightGray);
        dc.PushClip(new RectangleGeometry(new Rect(12, 0, PlotWidth, ActualHeight)));

        // The visible portion of the cut is highlighted, with a separate band for the loop.
        double left = Math.Clamp(X(selection.TrimStart), 12, 12 + PlotWidth);
        double right = Math.Clamp(X(selection.TrimEnd), 12, 12 + PlotWidth);
        dc.DrawRectangle(Theme("PanelBg", Brushes.Black), null, new Rect(left, top, Math.Max(0, right - left), bottom - top));
        dc.DrawLine(new Pen(divider, 1), new Point(12, mid), new Point(12 + PlotWidth, mid));

        double span = viewEnd - viewStart;
        double ideal = Math.Max(0.001, span / Math.Max(2, PlotWidth / 100));
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(ideal)));
        double step = new[] { 1d, 2, 5, 10 }.First(n => n * magnitude >= ideal) * magnitude;
        for (double tick = Math.Ceiling(viewStart / step) * step; tick <= viewEnd + 0.00001; tick += step)
        {
            double x = X(tick);
            dc.DrawLine(new Pen(divider, 1), new Point(x, top), new Point(x, bottom));
            var label = new FormattedText(FormatTime(tick, step < 1), CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, text,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new Point(x + 3, 2));
        }

        if (peakGeometry == null || geometrySize.Width != ActualWidth || geometrySize.Height != ActualHeight)
        {
            peakGeometry = new StreamGeometry();
            int width = Math.Max(1, (int)PlotWidth);
            var envelope = document.ReadEnvelope(viewStart, viewEnd, width);
            if (selection.Gain != 1)
                for (int i = 0; i < envelope.Length; i++)
                    envelope[i] = new WaveformRange(
                        Math.Clamp((float)(envelope[i].Min * selection.Gain), -1, 1),
                        Math.Clamp((float)(envelope[i].Max * selection.Gain), -1, 1),
                        Math.Clamp((float)(envelope[i].Rms * selection.Gain), 0, 1));
            using (var context = peakGeometry.Open())
            {
                // A connected upper and lower envelope shows both polarities of the
                // actual signal, including asymmetric transients.
                context.BeginFigure(new Point(12.5, mid - envelope[0].Max * amplitude), true, true);
                for (int column = 1; column < width; column++)
                    context.LineTo(new Point(12 + column + 0.5, mid - envelope[column].Max * amplitude), true, false);
                for (int column = width - 1; column >= 0; column--)
                    context.LineTo(new Point(12 + column + 0.5, mid - envelope[column].Min * amplitude), true, false);
            }
            peakGeometry.Freeze();
            energyGeometry = null;
            if (span / width >= 0.001)
            {
                energyGeometry = new StreamGeometry();
                using (var context = energyGeometry.Open())
                {
                    context.BeginFigure(new Point(12.5, mid - envelope[0].Rms * amplitude), true, true);
                    for (int column = 1; column < width; column++)
                        context.LineTo(new Point(12 + column + 0.5, mid - envelope[column].Rms * amplitude), true, false);
                    for (int column = width - 1; column >= 0; column--)
                        context.LineTo(new Point(12 + column + 0.5, mid + envelope[column].Rms * amplitude), true, false);
                }
                energyGeometry.Freeze();
            }
            geometrySize = new Size(ActualWidth, ActualHeight);
        }
        if (energyGeometry != null)
        {
            var envelopeBrush = accent.Clone();
            envelopeBrush.Opacity = 0.55;
            dc.DrawGeometry(envelopeBrush, null, peakGeometry);
            dc.DrawGeometry(accent, null, energyGeometry);
        }
        else dc.DrawGeometry(accent, new Pen(accent, 0.7), peakGeometry);
        var shade = Theme("ControlBg", Brushes.DimGray).Clone();
        shade.Opacity = 0.65;
        dc.DrawRectangle(shade, null, new Rect(12, top, Math.Max(0, left - 12), bottom - top));
        dc.DrawRectangle(shade, null, new Rect(right, top, Math.Max(0, 12 + PlotWidth - right), bottom - top));

        if (selection.Bpm > 0)
        {
            double beat = 60 / selection.Bpm;
            double pixelsPerBeat = beat / span * PlotWidth;
            double stride = Math.Max(1, Math.Ceiling(8 / pixelsPerBeat));
            var beatBrush = cut.Clone();
            beatBrush.Opacity = 0.5;
            long index = (long)Math.Ceiling((viewStart - selection.BeatOffset) / (beat * stride));
            double tick = selection.BeatOffset + index * beat * stride;
            for (; tick <= viewEnd; tick += beat * stride)
                dc.DrawLine(new Pen(beatBrush, 1), new Point(X(tick), top), new Point(X(tick), bottom));
        }

        if (selection.LoopEnabled)
        {
            double loopLeft = Math.Clamp(X(selection.LoopStart), 12, 12 + PlotWidth);
            double loopRight = Math.Clamp(X(selection.LoopEnd), 12, 12 + PlotWidth);
            dc.DrawRectangle(Theme("AccentCardBg", Brushes.MediumPurple), null,
                new Rect(loopLeft, bottom + 2, Math.Max(0, loopRight - loopLeft), 25));
            DrawMarker(dc, selection.LoopStart, accent, bottom + 2, bottom + 27, top, bottom);
            DrawMarker(dc, selection.LoopEnd, accent, bottom + 2, bottom + 27, top, bottom);
        }
        DrawMarker(dc, selection.TrimStart, cut, 17, top - 2, top, bottom);
        DrawMarker(dc, selection.TrimEnd, cut, 17, top - 2, top, bottom);

        if (playhead >= viewStart && playhead <= viewEnd)
            dc.DrawLine(new Pen(Theme("TextPrimary", Brushes.White), 1.5),
                new Point(X(playhead), top), new Point(X(playhead), bottom));
        dc.Pop();
    }

    private void DrawMarker(DrawingContext dc, double time, Brush brush, double laneTop, double laneBottom, double top, double bottom)
    {
        if (time < viewStart || time > viewEnd) return;
        double x = X(time);
        dc.DrawLine(new Pen(brush, 1.4), new Point(x, top), new Point(x, bottom));
        dc.DrawRoundedRectangle(brush, null, new Rect(x - 5, laneTop, 10, laneBottom - laneTop), 2, 2);
    }

    internal static string FormatTime(double seconds, bool fractional = true)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return fractional ? time.ToString(@"m\:ss\.fff") : time.ToString(@"m\:ss");
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (selection == null || document == null) return;
        var point = e.GetPosition(this);
        if (point.Y <= 32)
            dragMarker = Math.Abs(point.X - X(selection.TrimStart)) <= Math.Abs(point.X - X(selection.TrimEnd)) ? 0 : 1;
        else if (point.Y >= ActualHeight - 32 && selection.LoopEnabled)
            dragMarker = Math.Abs(point.X - X(selection.LoopStart)) <= Math.Abs(point.X - X(selection.LoopEnd)) ? 2 : 3;
        else
        {
            dragMarker = 4;
            SeekRequested?.Invoke(Time(point.X));
        }
        CaptureMouse();
        MoveMarker(Time(point.X));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragMarker >= 0 && e.LeftButton == MouseButtonState.Pressed)
            MoveMarker(Time(e.GetPosition(this).X));
        Cursor = e.GetPosition(this).Y <= 32 || e.GetPosition(this).Y >= ActualHeight - 32
            ? Cursors.SizeWE : Cursors.Cross;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        dragMarker = -1;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        dragMarker = -1;
        base.OnLostMouseCapture(e);
    }

    private void MoveMarker(double time)
    {
        if (selection == null || document == null) return;
        var s = selection;
        if (dragMarker == 4) { SeekRequested?.Invoke(time); return; }
        if (dragMarker is 2 or 3 && s.SnapBeats && s.Bpm > 0)
        {
            double beat = 60 / s.Bpm;
            double low = dragMarker == 2 ? s.TrimStart : s.LoopStart + 0.01;
            double high = dragMarker == 2 ? s.LoopEnd - 0.01 : s.TrimEnd;
            // Keep the exact trim boundaries reachable, even when no beat falls there.
            double edgeTolerance = Math.Max(0.001, (viewEnd - viewStart) * 8 / PlotWidth);
            bool atTrimStart = dragMarker == 2 && time <= s.TrimStart + edgeTolerance;
            bool atTrimEnd = dragMarker == 3 && time >= s.TrimEnd - edgeTolerance;
            if (atTrimStart) time = s.TrimStart;
            else if (atTrimEnd) time = s.TrimEnd;
            else
            {
                double first = Math.Ceiling((low - s.BeatOffset) / beat);
                double last = Math.Floor((high - s.BeatOffset) / beat);
                if (first <= last)
                    time = s.BeatOffset + Math.Clamp(Math.Round((time - s.BeatOffset) / beat), first, last) * beat;
            }
        }
        const double gap = 0.01;
        if (s.TrimEnd - s.TrimStart < gap || document.Duration < gap) return;
        switch (dragMarker)
        {
            case 0: s = s with { TrimStart = Math.Clamp(time, 0, s.TrimEnd - gap) }; break;
            case 1: s = s with { TrimEnd = Math.Clamp(time, s.TrimStart + gap, document.Duration) }; break;
            case 2: s = s with { LoopStart = Math.Clamp(time, s.TrimStart, s.LoopEnd - gap) }; break;
            case 3: s = s with { LoopEnd = Math.Clamp(time, s.LoopStart + gap, s.TrimEnd) }; break;
        }
        s = s with {
            LoopStart = Math.Clamp(s.LoopStart, s.TrimStart, Math.Max(s.TrimStart, s.TrimEnd - gap)),
            LoopEnd = Math.Clamp(s.LoopEnd, Math.Min(s.LoopStart + gap, s.TrimEnd), s.TrimEnd)
        };
        selection = s;
        SelectionChanged?.Invoke(s);
        InvalidateVisual();
    }
}



