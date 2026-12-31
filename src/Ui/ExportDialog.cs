using System.Text;

namespace PcLogbook.Ui;

/// <summary>
/// Export a stretch of the timeline. The box shows the exact text that "Save as" writes and
/// "Copy" copies; changing any choice redraws it at once.
/// </summary>
sealed class ExportDialog : Form
{
    readonly IReadOnlyList<Row> rows;
    /// <summary>The logbook's rows with the starts and shutdowns beside them. Those go out only if their box is ticked.</summary>
    readonly List<Row> withPower;
    readonly IReadOnlyList<StateItem>? pc;
    readonly TimeZoneInfo zone;
    readonly Func<DateTime> now;
    readonly (string? PcName, string? UserName) names;
    readonly Dictionary<string, string> readingTexts;
    readonly bool namesInReadings;

    readonly DateTimePicker from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd" };
    readonly DateTimePicker to = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd" };
    readonly ComboBox format = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly CheckBox problems = new() { Text = "&Problems", AutoSize = true, Checked = true };
    readonly CheckBox changes = new() { Text = "C&hanges the app noticed", AutoSize = true, Checked = true };
    readonly CheckBox notes = new() { Text = "My &notes", AutoSize = true, Checked = true };
    readonly CheckBox pcDetails = new() { Text = "The PC's &details (parts, BIOS and driver versions)", AutoSize = true, Checked = true };
    readonly CheckBox readings = new() { Text = "&Readings copied from gamestats", AutoSize = true, Checked = false };
    readonly CheckBox power = new() { Text = "Starts and sh&utdowns", AutoSize = true, Checked = false };
    readonly TextBox preview = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, BackColor = SystemColors.Window };
    readonly Label about = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
    bool ready;

    public ExportDialog(IReadOnlyList<Row> rows, IReadOnlyList<StateItem>? pc, TimeZoneInfo zone, Func<DateTime> now, (string? PcName, string? UserName) names,
        IReadOnlyDictionary<string, ProblemReadings>? problemReadings = null, bool exportNames = false, IReadOnlyList<Row>? powerRows = null)
    {
        withPower = [.. rows, .. powerRows ?? []];
        (this.rows, this.pc, this.zone, this.now, this.names) = (rows, pc, zone, now, names);
        namesInReadings = exportNames;
        readingTexts = problemReadings is null ? [] : ReadingsExport.Texts(problemReadings, zone, exportNames);
        Text = "Export";
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(this.Px(900), this.Px(640));
        MinimumSize = new Size(this.Px(640), this.Px(420));
        Padding = new Padding(10);
        preview.Font = new Font("Consolas", Font.SizeInPoints);   // falls back to the default font if missing

        // The whole logbook to begin with.
        var today = Timeline.Local(now(), zone).Date;
        var visible = rows.Where(r => !r.Hidden).ToList();
        var first = visible.Count > 0 ? Timeline.Local(visible.Min(r => r.TimeUtc), zone).Date : today;
        from.Value = first < from.MinDate ? from.MinDate : first;
        to.Value = today < from.Value ? from.Value : today;
        from.Width = to.Width = this.Px(130);

        format.Items.AddRange(["Markdown, to read or to paste into a forum post", "CSV, for a spreadsheet"]);
        format.SelectedIndex = 0;
        format.Width = this.Px(360);

        static Label Words(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        var range = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        range.Controls.Add(Words("&From"));
        range.Controls.Add(from);
        range.Controls.Add(Words("&to"));
        range.Controls.Add(to);
        range.Controls.Add(Words("   &As"));
        range.Controls.Add(format);

        var include = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        include.Controls.Add(Words("Include:"));
        foreach (var box in new[] { problems, changes, notes, pcDetails })
        {
            box.Margin = new Padding(3, 6, 12, 3);
            include.Controls.Add(box);
        }

        // Offered only when there are readings to include, and never ticked to begin with.
        if (readingTexts.Count > 0)
        {
            readings.Margin = new Padding(3, 6, 12, 3);
            include.Controls.Add(readings);
            readings.CheckedChanged += (_, _) => Redraw();
        }

        // The same for starts and shutdowns: only if some were recorded, and never ticked to begin with.
        if (powerRows is { Count: > 0 })
        {
            power.Margin = new Padding(3, 6, 12, 3);
            include.Controls.Add(power);
            power.CheckedChanged += (_, _) => Redraw();
        }

        var save = new Button { Text = "&Save as…", AutoSize = true };
        var copy = new Button { Text = "&Copy", AutoSize = true };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => SaveAs();
        copy.Click += (_, _) => { if (preview.TextLength > 0) Clipboard.SetText(preview.Text); };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(save);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(range, 0, 0);
        grid.Controls.Add(include, 0, 1);
        grid.Controls.Add(about, 0, 2);
        grid.Controls.Add(preview, 0, 3);
        grid.Controls.Add(buttons, 0, 4);
        Controls.Add(grid);
        CancelButton = close;
        // The line of explanation wraps to the window; left to itself it would stretch the
        // layout past the window's edge and take the buttons with it.
        void Wrap() => about.MaximumSize = new Size(Math.Max(200, ClientSize.Width - this.Px(36)), 0);
        Wrap();
        Resize += (_, _) => Wrap();

        from.ValueChanged += (_, _) => Redraw();
        to.ValueChanged += (_, _) => Redraw();
        format.SelectedIndexChanged += (_, _) => Redraw();
        foreach (var box in new[] { problems, changes, notes, pcDetails }) box.CheckedChanged += (_, _) => Redraw();
        ready = true;
        Redraw();
    }

    /// <summary>Sets the choices. Used for the screenshots.</summary>
    public void Choose(DateTime fromDay, DateTime toDay, ExportFormat as_)
    {
        ready = false;
        from.Value = fromDay;
        to.Value = toDay;
        format.SelectedIndex = as_ == ExportFormat.Csv ? 1 : 0;
        ready = true;
        Redraw();
    }

    ExportFormat Format => format.SelectedIndex == 1 ? ExportFormat.Csv : ExportFormat.Markdown;

    ExportOptions Options => new(from.Value.Date, to.Value.Date, Format, problems.Checked, changes.Checked, notes.Checked, pcDetails.Checked, readings.Checked, power.Checked);

    void Redraw()
    {
        if (!ready) return;
        pcDetails.Enabled = Format == ExportFormat.Markdown && pc is { Count: > 0 };
        var options = Options;
        if (options.To < options.From)
        {
            preview.Text = "";
            about.Text = "The first day is after the last day.";
            return;
        }
        preview.Text = Export.Build(withPower, pc, options, zone, now(), names, readingTexts);
        var count = Export.Select(withPower, options, zone).Count;
        about.Text = $"{count} {(count == 1 ? "entry" : "entries")}. The box shows exactly what will be saved or copied. " +
            "Serial numbers are never recorded, hidden entries are left out, and this PC's name and your user name are replaced if they appear. " +
            "Your own notes go out as you wrote them, so read them through before posting." +
            (options.Readings ? " Readings say that a game was running and when" + (namesInReadings ? ", and which game." : "; the game isn't named.") : "") +
            (options.Power ? " Starts and shutdowns show when the PC was switched on and off." : "");
    }

    void SaveAs()
    {
        if (preview.TextLength == 0) return;
        var csv = Format == ExportFormat.Csv;
        using var dialog = new SaveFileDialog
        {
            Title = "Export",
            Filter = csv ? "CSV (*.csv)|*.csv" : "Markdown (*.md)|*.md",
            DefaultExt = csv ? "csv" : "md",
            FileName = $"pc-logbook-{from.Value:yyyy-MM-dd}-to-{to.Value:yyyy-MM-dd}",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Export.Save(dialog.FileName, preview.Text, Format);
            about.Text = "Saved to " + dialog.FileName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Couldn't save the file: " + Store.Shown(e.Message), "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
