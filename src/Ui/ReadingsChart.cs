using System.Drawing.Drawing2D;
using System.Globalization;

namespace PcLogbook.Ui;

/// <summary>
/// The readings before a problem, drawn as a few small line charts one above the other, each
/// with its own scale: what it is, its last value, and its lowest and highest. Words carry the
/// numbers; the lines only show the shape.
/// </summary>
sealed class ReadingsChart : Control
{
    const int MostStrips = 4;
    IReadOnlyList<Reading> readings = [];

    public ReadingsChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = SystemColors.Window;
    }

    public void SetData(IReadOnlyList<Reading>? shown)
    {
        readings = shown ?? [];
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (readings.Count < 2) return;

        // Up to four readings that have something to draw, most telling first.
        var fields = ReadingsView.Charted.Select(ReadingField.Index)
            .Where(i => readings.Count(r => r[i] is not null) >= 2).Take(MostStrips).ToList();
        if (fields.Count == 0) return;

        var pad = this.Px(8);
        var lineHeight = Font.Height;
        using var gray = new SolidBrush(SystemColors.GrayText);
        using var ink = new SolidBrush(SystemColors.WindowText);
        using var line = new Pen(SystemColors.Highlight, this.Px(2)) { LineJoin = LineJoin.Round };
        using var rule = new Pen(SystemColors.ControlLight);
        var far = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
        var near = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };

        var left = pad;
        var right = Width - pad;
        var top = pad;
        g.DrawString("Recorded by gamestats, before this", Font, gray, new RectangleF(left, top, right - left, lineHeight), near);
        top += lineHeight + this.Px(4);
        var bottom = Height - pad - lineHeight;
        // As many strips as fit at a readable height; the most telling come first.
        var fit = Math.Max(1, (bottom - top) / (lineHeight * 2 + this.Px(10)));
        if (fields.Count > fit) fields = fields.Take(fit).ToList();
        var stripHeight = (bottom - top) / fields.Count;
        if (stripHeight < lineHeight + this.Px(12) || right - left < this.Px(120)) return;

        var start = readings[0].TimeUtc;
        var span = Math.Max(1, (readings[^1].TimeUtc - start).TotalSeconds);
        foreach (var (index, strip) in fields.Select((f, n) => (f, n)))
        {
            var field = ReadingField.All[index];
            var values = readings.Where(r => r[index] is not null).Select(r => (r.TimeUtc, Value: r[index]!.Value)).ToList();
            double low = values.Min(v => v.Value), high = values.Max(v => v.Value), last = values[^1].Value;
            var y = top + strip * stripHeight;

            var numbers = $"{ReadingsView.Number(last)} {field.Unit}  ({ReadingsView.Number(low)} to {ReadingsView.Number(high)})";
            var numbersWidth = g.MeasureString(numbers, Font).Width + this.Px(4);
            g.DrawString(numbers, Font, ink, new RectangleF(left, y, right - left, lineHeight), far);
            g.DrawString(field.Label, Font, gray, new RectangleF(left, y, Math.Max(0, right - left - numbersWidth), lineHeight), near);

            var plotTop = y + lineHeight + this.Px(2);
            var plotBottom = y + stripHeight - this.Px(6);
            g.DrawLine(rule, left, plotBottom, right, plotBottom);
            if (plotBottom - plotTop < this.Px(6)) continue;
            var points = values.Select(v => new PointF(
                (float)(left + (v.TimeUtc - start).TotalSeconds / span * (right - left)),
                // A reading that never moved is drawn through the middle, not along the floor.
                high > low ? (float)(plotBottom - (v.Value - low) / (high - low) * (plotBottom - plotTop)) : (plotTop + plotBottom) / 2f)).ToArray();
            if (points.Length >= 2) g.DrawLines(line, points);
        }

        static string Clock(DateTime utc) => utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        g.DrawString(Clock(start), Font, gray, new RectangleF(left, bottom, right - left, lineHeight), near);
        g.DrawString(Clock(readings[^1].TimeUtc) + ", the last reading", Font, gray, new RectangleF(left, bottom, right - left, lineHeight), far);
    }
}
