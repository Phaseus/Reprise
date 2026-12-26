using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Reprise.Desktop;

/// <summary>Original procedural cover for audio without artwork.</summary>
public sealed class CoverArt : Control
{
    public override void Render(DrawingContext c)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 1 || h < 1) return;
        using var clip = c.PushClip(new RoundedRect(new Rect(Bounds.Size), w * .12));
        var sky = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.2, 1, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse("#231B57"), 0), new(Color.Parse("#7B4BE8"), .35),
                new(Color.Parse("#EA87BA"), .63), new(Color.Parse("#332768"), 1)]
        };
        c.FillRectangle(sky, new Rect(Bounds.Size));
        var random = new Random(8);
        for (int i = 0; i < 68; i++)
        {
            double r = random.NextDouble() * .008 * w;
            c.DrawEllipse(Brushes.White, null, new(w * random.NextDouble(), h * random.NextDouble() * .58), r, r);
        }
        var sun = new Point(w * .61, h * .42);
        for (int i = 10; i > 0; i--)
            c.DrawEllipse(Brush.Parse("#09FFBFA4"), null, sun, (.2 + .018 * i) * w, (.2 + .018 * i) * w);
        c.DrawEllipse(Brush.Parse("#FFDBBC"), null, sun, w * .195, w * .195);
        string[] colors = ["#644BA9", "#472E86", "#302068", "#191635", "#0E1025"];
        for (int layer = 0; layer < colors.Length; layer++)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(new Point(0, h), true);
                for (int i = 0; i <= 70; i++)
                {
                    double f = i / 70d;
                    double y = .52 + layer * .086 + Math.Sin(f * 7 + layer * 2) * .085 +
                        Math.Sin(f * 17 + layer) * .026 + random.NextDouble() * .025;
                    g.LineTo(new Point(w * f, y * h));
                }
                g.LineTo(new Point(w, h));
                g.EndFigure(true);
            }
            c.DrawGeometry(Brush.Parse(colors[layer]), null, geometry);
        }
    }
}
