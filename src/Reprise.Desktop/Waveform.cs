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
    private int dragging;
    private Workspace? Model => DataContext as Workspace;
    private double X(double fraction) => Padding + (Bounds.Width - 2 * Padding) * fraction;

    public override void Render(DrawingContext c)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 80 || h < 50) return;
        c.FillRectangle(Brush.Parse("#12131D"), new Rect(Bounds.Size), 10);
        if (Model is not { Audio: { } audio } model) return;
        var region = model.Region;
        double start = X((double)region.Start / audio.Frames);
        double end = X((double)region.End / audio.Frames);
        double center = (h + 16) / 2;
        c.FillRectangle(Brush.Parse("#167F67EF"), new Rect(start, 28, end - start, h - 40));
        int steps = Math.Max(2, (int)(w / 100));
        for (int i = 0; i <= steps * 4; i++)
        {
            double fraction = i / (steps * 4d);
            double x = X(fraction);
            c.DrawLine(Grid, new(x, 28), new(x, i % 4 == 0 ? h - 12 : 34));
            if (i % 4 != 0) continue;
            int seconds = (int)(audio.Frames * fraction / audio.Rate);
            var text = Label($"{seconds / 60}:{seconds % 60:00}", Gray, 10);
            c.DrawText(text, new(x - text.Width / 2, 7));
        }
        c.DrawLine(Grid, new(Padding, center), new(w - Padding, center));
        int columns = Math.Min(audio.Envelope.Length, (int)((w - 2 * Padding) / 3.5));
        double scale = 0.94 / Math.Max(.05f, audio.Envelope.Max());
        for (int i = 0; i < columns; i++)
        {
            int first = i * audio.Envelope.Length / columns;
            int last = (i + 1) * audio.Envelope.Length / columns;
            float peak = 0;
            for (int j = first; j < last; j++)
                peak = Math.Max(peak, audio.Envelope[j]);
            double fraction = (i + 0.5) / columns;
            double x = X(fraction);
            double amplitude = Math.Max(1, (peak + audio.Envelope[(first + last) / 2]) * .5 * scale * (h - 58) / 2);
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
        if (model.ShowPair)
        {
            double split = X((double)model.Split / audio.Frames);
            c.DrawLine(new Pen(Brush.Parse("#FFD399"), 1.6), new(split, 27), new(split, h - 10));
            c.DrawText(Label("THEME", Brush.Parse("#FFD399"), 10), new(split + 12, 30));
        }
        double head = X((double)model.Frame / audio.Frames);
        c.DrawLine(new Pen(Brushes.White, 1.5), new(head, 28), new(head, h - 11));
        c.DrawEllipse(Brushes.White, null, new(head, 28), 3.5, 3.5);
        Handle(start, true);
        Handle(end, false);
    }

    private static FormattedText Label(string text, IBrush brush, int size) => new(text,
        System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface("Segoe UI", FontStyle.Normal, FontWeight.SemiBold), size, brush);

    private int Hit(Point point)
    {
        if (Model is not { Audio: { } audio } m || point.Y < 24) return 0;
        var a = Math.Abs(X((double)m.Region.Start / audio.Frames) - point.X);
        var b = Math.Abs(X((double)m.Region.End / audio.Frames) - point.X);
        if (a <= 10 && b <= 10) return point.Y < Bounds.Height / 2 ? 1 : 2;
        return a <= 10 ? 1 : b <= 10 ? 2 : 0;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        int handle = Hit(e.GetPosition(this));
        if (handle == 0 || e.Delta.Y == 0 || Model == null) return;
        Model.ScrollPoint(handle == 1, e.Delta.Y);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (Model?.Audio == null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        e.Pointer.Capture(this);
        var point = e.GetPosition(this);
        dragging = Hit(point);
        if (dragging == 0)
        {
            dragging = 3;
            Drag(point.X);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        Cursor = new Cursor(Hit(point) == 0 ? StandardCursorType.Hand : StandardCursorType.SizeWestEast);
        if (dragging != 0) Drag(point.X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        dragging = 0;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => dragging = 0;

    private void Drag(double x)
    {
        if (Model is not { Audio: { } audio } m) return;
        int frame = (int)Math.Round(audio.Frames * Math.Clamp((x - Padding) / (Bounds.Width - 2 * Padding), 0, 1));
        if (dragging is 1 or 2)
            m.MovePoint(dragging == 1, frame);
        else
            m.Seek(frame);
    }
}
