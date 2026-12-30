using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Reprise.Desktop;

public sealed class Waveform : Control
{
    private const double Padding = 18;
    private static readonly IBrush Purple = Brush.Parse("#B9A1FF");
    private static readonly IBrush Cyan = Brush.Parse("#64E7DC");
    private static readonly IBrush Gray = Brush.Parse("#9396AC");
    private static readonly IPen Grid = new Pen(Brush.Parse("#292B3B"));
    private enum DragMode { None, A, B, Seek, Pan }
    private DragMode dragging;
    private double panOrigin;
    private int panStart;
    private float[]? lastEnvelope;
    private WaveformView lastView;
    private float[] bars = [];
    private double scale;
    private Workspace? Model => DataContext as Workspace;
    private double X(double fraction) => Padding + (Bounds.Width - 2 * Padding) * fraction;
    private double Fraction(double x) => (x - Padding) / Math.Max(1, Bounds.Width - 2 * Padding);

    public override void Render(DrawingContext c)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 80 || h < 50) return;
        c.FillRectangle(Brush.Parse("#12131D"), new Rect(Bounds.Size), 10);
        if (Model is not { Audio: { } audio } model) { lastEnvelope = null; return; }
        var view = model.View;
        var region = model.Region;
        double start = X(Math.Clamp(view.Fraction(region.Start), 0, 1));
        double end = X(Math.Clamp(view.Fraction(region.End), 0, 1));
        double center = (h + 16) / 2;
        c.FillRectangle(Brush.Parse("#167F67EF"), new Rect(start, 28, end - start, h - 40));
        int steps = Math.Max(2, (int)(w / 100));
        for (int i = 0; i <= steps * 4; i++)
        {
            double fraction = i / (steps * 4d);
            double x = X(fraction);
            c.DrawLine(Grid, new(x, 28), new(x, i % 4 == 0 ? h - 12 : 34));
            if (i % 4 != 0) continue;
            int ms = (int)Math.Round(view.Frame(fraction) * 1000d / audio.Rate);
            var time = $"{ms / 60000}:{ms / 1000 % 60:00}";
            if (view.Length < steps * 10L * audio.Rate) time += $".{ms % 1000:000}";
            var text = Label(time, Gray, 10);
            c.DrawText(text, new(Math.Clamp(x - text.Width / 2, 3, w - text.Width - 3), 7));
        }
        c.DrawLine(Grid, new(Padding, center), new(w - Padding, center));
        int columns = Math.Min(view.Length, (int)((w - 2 * Padding) / 3.5));
        if (lastEnvelope != audio.Envelope || view != lastView || bars.Length != columns)
        {
            if (lastEnvelope != audio.Envelope) scale = 0.94 / Math.Max(.05f, audio.Envelope.Max());
            lastEnvelope = audio.Envelope;
            lastView = view;
            bars = view.Bars(audio, columns);
        }
        for (int i = 0; i < columns; i++)
        {
            double fraction = (i + 0.5) / columns;
            double x = X(fraction);
            double amplitude = Math.Max(1, Math.Min(1, bars[i] * scale) * (h - 58) / 2);
            var color = x < start || x > end ? Color.Parse("#474A61") :
                Color.FromRgb((byte)(178 - 80 * fraction), (byte)(132 + 84 * fraction), (byte)(255 - 10 * fraction));
            c.FillRectangle(new SolidColorBrush(color), new Rect(x - 1.1, center - amplitude, 2.2, amplitude * 2), 1);
        }
        void Handle(double x, bool first)
        {
            var brush = first ? Purple : Cyan;
            double y = first ? 28 : h - 34;
            c.DrawLine(new Pen(brush, 2), new(x, 28), new(x, h - 12));
            c.FillRectangle(brush, new Rect(x - 8, y, 16, 22), 4);
            var letter = Label(first ? "A" : "B", Brush.Parse("#14141F"), 11);
            c.DrawText(letter, new(x - letter.Width / 2, y + 4));
        }
        if (model.ShowPair && view.Contains(model.Split))
        {
            double split = X(view.Fraction(model.Split));
            c.DrawLine(new Pen(Brush.Parse("#FFD399"), 1.6), new(split, 27), new(split, h - 10));
            var theme = Label("THEME", Brush.Parse("#FFD399"), 10);
            c.DrawText(theme, new(split + theme.Width + 12 < w ? split + 12 : split - theme.Width - 12, 30));
        }
        var preview = model.AuditionRegion;
        int blend = preview.CrossfadeFrames(audio.Rate);
        if (blend > 0)
        {
            double left = X(Math.Clamp(view.Fraction(preview.End - blend), 0, 1));
            double right = X(Math.Clamp(view.Fraction(preview.End), 0, 1));
            if (right > left)
                c.FillRectangle(Brush.Parse("#36FFD399"), new Rect(left, 28, right - left, h - 40));
        }
        if (model.HasSuggestion)
        {
            void Guide(int current, int proposed)
            {
                if (current == proposed || !view.Contains(proposed)) return;
                double x = X(view.Fraction(proposed));
                c.DrawLine(new Pen(Brush.Parse("#FFD399"), 2, DashStyle.Dash), new(x, 28), new(x, h - 12));
            }
            Guide(region.Start, preview.Start);
            Guide(region.End, preview.End);
        }
        int frame = model.Frame;
        if (view.Contains(frame))
        {
            double head = X(view.Fraction(frame));
            c.DrawLine(new Pen(Brushes.White, 1.5), new(head, 28), new(head, h - 11));
            c.DrawEllipse(Brushes.White, null, new(head, 28), 3.5, 3.5);
        }
        if (view.Contains(region.Start)) Handle(start, true);
        if (view.Contains(region.End)) Handle(end, false);
    }

    private static FormattedText Label(string text, IBrush brush, int size) => new(text,
        System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI", FontStyle.Normal, FontWeight.SemiBold), size, brush);

    private DragMode Hit(Point point)
    {
        if (Model is not { HasAudio: true } m || point.Y < 24) return DragMode.None;
        bool Near(int frame) => m.View.Contains(frame) && Math.Abs(X(m.View.Fraction(frame)) - point.X) <= 10;
        bool a = Near(m.Region.Start), b = Near(m.Region.End);
        if (a && b) return point.Y < Bounds.Height / 2 ? DragMode.A : DragMode.B;
        return a ? DragMode.A : b ? DragMode.B : DragMode.None;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Model is not { HasAudio: true } m) return;
        switch (e.Key)
        {
            case Key.Add or Key.OemPlus when e.KeyModifiers.HasFlag(KeyModifiers.Control): m.Zoom(1); break;
            case Key.Subtract or Key.OemMinus when e.KeyModifiers.HasFlag(KeyModifiers.Control): m.Zoom(-1); break;
            case Key.Home: m.FitWaveform(); break;
            case Key.PageUp: m.PanTo(m.View.Start - m.View.Length / 2); break;
            case Key.PageDown: m.PanTo(m.View.Start + m.View.Length / 2); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (Model is not { HasAudio: true } m || dragging != DragMode.None) return;
        var point = e.GetPosition(this);
        var handle = Hit(point);
        bool horizontal = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);
        if (horizontal || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            double delta = Math.Clamp(horizontal ? e.Delta.X : e.Delta.Y, -10, 10);
            m.PanTo(m.View.Start - (int)Math.Round(delta * m.View.Length / 8));
        }
        else if (handle != DragMode.None && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            m.ScrollPoint(handle == DragMode.A, e.Delta.Y);
        else
            m.Zoom(e.Delta.Y, Fraction(point.X));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var buttons = e.GetCurrentPoint(this).Properties;
        if (Model is not { HasAudio: true } m || !buttons.IsLeftButtonPressed && !buttons.IsMiddleButtonPressed) return;
        Focus();
        e.Pointer.Capture(this);
        var point = e.GetPosition(this);
        dragging = Hit(point);
        if (buttons.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            dragging = DragMode.Pan;
            panOrigin = Fraction(point.X);
            panStart = m.View.Start;
        }
        else if (dragging is DragMode.A or DragMode.B) m.SetHandleDrag(true);
        else if (dragging == DragMode.None)
        {
            dragging = DragMode.Seek;
            Drag(point.X);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        Cursor = new Cursor(dragging == DragMode.Pan || e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? StandardCursorType.SizeAll : Hit(point) == DragMode.None ? StandardCursorType.Hand : StandardCursorType.SizeWestEast);
        if (dragging != DragMode.None) Drag(point.X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        EndDrag();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => EndDrag();

    private void EndDrag()
    {
        if (dragging is DragMode.A or DragMode.B) Model?.SetHandleDrag(false);
        dragging = DragMode.None;
    }

    private void Drag(double x)
    {
        if (Model is not { HasAudio: true } m) return;
        double fraction = Fraction(x);
        if (dragging == DragMode.Pan)
            m.PanTo(panStart + (int)Math.Round(Math.Clamp(panOrigin - fraction, -1, 1) * m.View.Length));
        else if (dragging is DragMode.A or DragMode.B)
            m.MovePoint(dragging == DragMode.A, m.View.Frame(fraction));
        else
            m.Seek(m.View.Frame(fraction));
    }
}
