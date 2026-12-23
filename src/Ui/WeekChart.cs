using System.Drawing.Drawing2D;

namespace PcLogbook.Ui;

/// <summary>
/// A simple chart: one bar a week for the problems recorded, with a mark under each week in
/// which something changed (a dot for a change the app noticed, a sheet for a note of yours).
/// Optionally a line where the change being looked at falls. Every number is written on the
/// chart, so nothing depends on reading bar heights or colours.
/// </summary>
sealed class WeekChart : Control
{
    IReadOnlyList<WeekBar> bars = [];
    int? lineBefore;          // draw the "change" line before this bar
    string lineLabel = "";
    string caption = "";

    public WeekChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = SystemColors.Window;
    }

    public void SetData(IReadOnlyList<WeekBar> newBars, string newCaption, int? changeLineBefore = null, string changeLineLabel = "")
    {
        bars = newBars;
        caption = newCaption;
        lineBefore = changeLineBefore;
        lineLabel = changeLineLabel;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var text = new SolidBrush(ForeColor);
        using var faint = new SolidBrush(SystemColors.GrayText);
        using var axis = new Pen(SystemColors.ControlDark);
        var line = Font.Height;
        var pad = this.Px(10);

        // Caption and key, top left.
        g.DrawString(caption, Font, text, pad, pad / 2);
        var keyY = pad / 2 + line + this.Px(2);
        var x = (float)pad;
        x = Key(g, x, keyY, line, faint, "a change the app noticed", DrawDot);
        Key(g, x + this.Px(14), keyY, line, faint, "a note of yours", DrawSheet);

        if (bars.Count == 0) return;

        var top = keyY + line + this.Px(8) + line;          // room for the count above the tallest bar
        var marksY = Height - pad - line - this.Px(16);     // the row of marks, above the labels
        var baseY = marksY - this.Px(4);
        var left = pad + this.Px(4);
        var width = Math.Max(1f, Width - left - pad);
        var slot = width / bars.Count;
        var barWidth = Math.Max(2f, Math.Min(slot * 0.7f, this.Px(46)));
        var max = Math.Max(1, bars.Max(b => b.Problems ?? 0));
        var room = Math.Max(4f, baseY - top);
        var mark = this.Px(9);

        g.DrawLine(axis, left, baseY, left + width, baseY);

        // Skip labels when weeks are too narrow to label each one.
        var widest = bars.Max(b => g.MeasureString(b.Label, Font).Width) + this.Px(6);
        var every = Math.Max(1, (int)Math.Ceiling(widest / slot));

        using var fill = new SolidBrush(Color.FromArgb(200, 80, 20));
        for (var i = 0; i < bars.Count; i++)
        {
            var bar = bars[i];
            var centre = left + slot * i + slot / 2;

            if (bar.Problems is null)
            {
                // Not covered by the logbook: say so, don't draw an empty week as a quiet one.
                Centre(g, "–", faint, centre, baseY - line);
            }
            else if (bar.Problems > 0)
            {
                var height = Math.Max(this.Px(3), room * bar.Problems.Value / max);
                g.FillRectangle(fill, centre - barWidth / 2, baseY - height, barWidth, height);
                Centre(g, bar.Problems.Value.ToString(), text, centre, baseY - height - line);
            }

            var marks = (bar.HasChange ? 1 : 0) + (bar.HasNote ? 1 : 0);
            var markX = centre - (marks * mark + (marks - 1) * this.Px(2)) / 2f;
            if (bar.HasChange) { DrawDot(g, markX, marksY + this.Px(3), mark); markX += mark + this.Px(2); }
            if (bar.HasNote) DrawSheet(g, markX, marksY + this.Px(3), mark);

            if (i % every == 0) Centre(g, bar.Label, faint, centre, Height - pad - line);
        }

        if (lineBefore is { } at && at >= 0 && at <= bars.Count)
        {
            var lineX = left + slot * at;
            using var pen = new Pen(ForeColor, this.Px(2)) { DashStyle = DashStyle.Dash };
            g.DrawLine(pen, lineX, top - line, lineX, baseY + this.Px(14));
            var size = g.MeasureString(lineLabel, Font);
            g.DrawString(lineLabel, Font, text, Math.Min(lineX + this.Px(4), Width - pad - size.Width), top - line);
        }
    }

    float Key(Graphics g, float x, float y, int line, Brush brush, string label, Action<Graphics, float, float, float> draw)
    {
        var mark = this.Px(9);
        draw(g, x, y + (line - mark) / 2f, mark);
        g.DrawString(label, Font, brush, x + mark + this.Px(3), y);
        return x + mark + this.Px(3) + g.MeasureString(label, Font).Width;
    }

    void Centre(Graphics g, string s, Brush brush, float centreX, float y) =>
        g.DrawString(s, Font, brush, centreX - g.MeasureString(s, Font).Width / 2, y);

    static void DrawDot(Graphics g, float x, float y, float size)
    {
        using var brush = new SolidBrush(Color.FromArgb(30, 100, 190));
        g.FillEllipse(brush, x, y, size, size);
    }

    static void DrawSheet(Graphics g, float x, float y, float size)
    {
        using var brush = new SolidBrush(Color.FromArgb(40, 130, 70));
        g.FillRectangle(brush, x + size * 0.1f, y, size * 0.8f, size);
        using var pen = new Pen(Color.White, Math.Max(1f, size / 9f));
        g.DrawLine(pen, x + size * 0.28f, y + size * 0.35f, x + size * 0.72f, y + size * 0.35f);
        g.DrawLine(pen, x + size * 0.28f, y + size * 0.65f, x + size * 0.72f, y + size * 0.65f);
    }
}
