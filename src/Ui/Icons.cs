using System.Drawing.Drawing2D;

namespace PcLogbook.Ui;

/// <summary>
/// The small pictures that go with the words Problem, Change, Note, Game and On/off. They are drawn
/// here, not loaded from files, and differ in shape as well as colour.
/// </summary>
static class Icons
{
    public const int Problem = 0, Change = 1, Note = 2, Session = 3, Power = 4;

    public static ImageList Create(int size)
    {
        var list = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        list.Images.Add(Draw(size, DrawProblem));
        list.Images.Add(Draw(size, DrawChange));
        list.Images.Add(Draw(size, DrawNote));
        list.Images.Add(Draw(size, DrawSession));
        list.Images.Add(Draw(size, DrawPower));
        return list;
    }

    public static int For(Row row) => row.IsSession ? Session : row.IsPower ? Power : row.IsNote ? Note : row.Kind == EntryKind.Problem ? Problem : Change;

    static Bitmap Draw(int size, Action<Graphics, float> paint)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        paint(g, size);
        return bitmap;
    }

    /// <summary>A triangle with an exclamation mark.</summary>
    static void DrawProblem(Graphics g, float s)
    {
        using var fill = new SolidBrush(Color.FromArgb(200, 80, 20));
        g.FillPolygon(fill, [new PointF(s / 2, s * 0.06f), new PointF(s * 0.97f, s * 0.92f), new PointF(s * 0.03f, s * 0.92f)]);
        using var mark = new SolidBrush(Color.White);
        g.FillRectangle(mark, s * 0.44f, s * 0.36f, s * 0.12f, s * 0.30f);
        g.FillRectangle(mark, s * 0.44f, s * 0.72f, s * 0.12f, s * 0.11f);
    }

    /// <summary>A round dot.</summary>
    static void DrawChange(Graphics g, float s)
    {
        using var fill = new SolidBrush(Color.FromArgb(30, 100, 190));
        g.FillEllipse(fill, s * 0.19f, s * 0.19f, s * 0.62f, s * 0.62f);
    }

    /// <summary>A sheet of paper with lines.</summary>
    static void DrawNote(Graphics g, float s)
    {
        using var fill = new SolidBrush(Color.FromArgb(40, 130, 70));
        g.FillRectangle(fill, s * 0.16f, s * 0.08f, s * 0.68f, s * 0.84f);
        using var line = new Pen(Color.White, Math.Max(1f, s / 12f));
        foreach (var y in new[] { 0.32f, 0.52f, 0.72f })
            g.DrawLine(line, s * 0.28f, s * y, s * 0.72f, s * y);
    }

    /// <summary>A ring open at the top with a bar through the gap, as on a power button.</summary>
    static void DrawPower(Graphics g, float s)
    {
        using var pen = new Pen(Color.FromArgb(95, 100, 110), Math.Max(1.5f, s / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, s * 0.18f, s * 0.22f, s * 0.64f, s * 0.64f, -55, 290);
        g.DrawLine(pen, s / 2, s * 0.10f, s / 2, s * 0.48f);
    }

    /// <summary>A triangle pointing right, as on a play button.</summary>
    static void DrawSession(Graphics g, float s)
    {
        using var fill = new SolidBrush(Color.FromArgb(120, 70, 170));
        g.FillPolygon(fill, [new PointF(s * 0.22f, s * 0.12f), new PointF(s * 0.90f, s * 0.50f), new PointF(s * 0.22f, s * 0.88f)]);
    }
}
