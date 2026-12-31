using System.Globalization;

namespace PcLogbook.Ui;

/// <summary>
/// The window: the timeline, with a detail pane and the actions that fit the selected row, and
/// the "What changed before this?" view.
/// </summary>
sealed class MainForm : Form
{
    readonly Store store;
    readonly TimeZoneInfo zone = TimeZoneInfo.Local;
    readonly ImageList icons;

    /// <summary>Every row that isn't hidden. The "before" view reasons over these, whatever the timeline's filter says.</summary>
    List<Row> all = [];

    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly TabPage timelinePage = new("Timeline");
    readonly TabPage beforePage = new("What changed before this?");
    readonly TabPage afterPage = new("What happened after this?");
    readonly TabPage stabilityPage = new("Stability");

    /// <summary>The time "now" is counted from. The real clock, except for the made-up PC, whose history is in the past.</summary>
    readonly Func<DateTime> now;

    // What happened after this?
    readonly ComboBox changePicker = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly NumericUpDown weeks = new() { Minimum = 1, Maximum = 26, Value = 8 };
    readonly Label afterSummary = new() { AutoSize = true, Margin = new Padding(6, 6, 6, 8) };
    readonly WeekChart afterChart = new() { Dock = DockStyle.Fill };
    readonly ListView afterList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, ShowGroups = true, ShowItemToolTips = true };

    // Stability
    readonly Label stabilitySummary = new() { AutoSize = true, Margin = new Padding(6, 8, 6, 8) };
    readonly WeekChart stabilityChart = new() { Dock = DockStyle.Fill };
    readonly ListView kindList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };

    // Timeline
    readonly ListView list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowGroups = true, ShowItemToolTips = true };
    // Which kinds of row the timeline shows. All ticked to begin with.
    readonly CheckBox showProblems = Shows("&Problems");
    readonly CheckBox showChanges = Shows("Chan&ges");
    readonly CheckBox showNotes = Shows("My &notes");
    /// <summary>Only there when game sessions have been copied from gamestats.</summary>
    readonly CheckBox showSessions = Shows("Ga&me sessions");
    /// <summary>Only there when starts and shutdowns have been recorded, which the owner has to turn on.</summary>
    readonly CheckBox showPower = Shows("Starts and shut&downs");
    static CheckBox Shows(string text) => new() { Text = text, Checked = true, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly CheckBox showHidden = new() { Text = "Show &hidden entries", AutoSize = true, Margin = new Padding(12, 6, 3, 3) };
    readonly TextBox detail = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window, TabStop = false };
    readonly FlowLayoutPanel actions = new() { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
    readonly SplitContainer split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
    readonly ReadingsChart readingsChart = new() { Dock = DockStyle.Fill, Visible = false };
    TableLayoutPanel? lowerPanel;

    // Readings copied from gamestats, if the owner turned that on.
    List<ImportedSession> sessions = [];
    // Starts, shutdowns and restarts, if the owner turned those on.
    List<PowerEvent> powerEvents = [];
    Dictionary<string, ProblemReadings> readingsByProblem = [];

    // What changed before this?
    readonly ComboBox problemPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 560 };
    readonly NumericUpDown lookBack = new() { Minimum = 1, Maximum = 365, Value = 14, Width = 60 };
    readonly NumericUpDown quiet = new() { Minimum = 1, Maximum = 365, Value = 7, Width = 60 };
    readonly Label beforeSummary = new() { AutoSize = true, Margin = new Padding(6, 6, 6, 8) };
    readonly ListView beforeList = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, ShowGroups = true, ShowItemToolTips = true };

    readonly Label status = new() { Dock = DockStyle.Bottom, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 6, 0) };
    bool filling;
    readonly bool madeUp;
    /// <summary>What the last snapshot or action reported. Kept so a reload can add to it without losing it.</summary>
    string lastStatus;

    sealed record ProblemChoice(Row Row, string Text)
    {
        public override string ToString() => Text;
    }

    /// <param name="madeUp">
    /// The window is showing the made-up PC. Then nothing in it may read the real one: a real
    /// snapshot would mix this PC's details into data the window says is made up.
    /// </param>
    public MainForm(Store store, string statusText, Func<DateTime>? clock = null, bool madeUp = false)
    {
        this.store = store;
        this.madeUp = madeUp;
        lastStatus = statusText;
        now = clock ?? (() => DateTime.UtcNow);
        Text = "PC logbook";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(Px(1180), Px(720));
        MinimumSize = new Size(Px(820), Px(520));
        StartPosition = FormStartPosition.CenterScreen;
        icons = Icons.Create(Px(16));

        BuildTimelinePage();
        BuildBeforePage();
        BuildAfterPage();
        BuildStabilityPage();
        tabs.TabPages.Add(timelinePage);
        tabs.TabPages.Add(beforePage);
        tabs.TabPages.Add(afterPage);
        tabs.TabPages.Add(stabilityPage);

        status.Text = statusText;
        status.Height = Px(26);
        problemPicker.Width = Px(820);
        lookBack.Width = quiet.Width = Px(60);
        Controls.Add(tabs);
        Controls.Add(status);

        Load += (_, _) =>
        {
            try { split.SplitterDistance = (int)(split.Height * 0.66); } catch (InvalidOperationException) { }
            Reload();
        };
    }

    int Px(int pixels) => Dpi.Px(this, pixels);

    // ---- Building the pages -------------------------------------------------------------------

    void BuildTimelinePage()
    {
        var add = new Button { Text = "&Add a note…", AutoSize = true };
        add.Click += (_, _) => AddNote();
        var check = new Button { Text = "&Check the PC again now", AutoSize = true };
        check.Click += (_, _) => CheckAgain();
        CheckBox[] kinds = [showProblems, showChanges, showNotes, showSessions, showPower];
        foreach (var kind in kinds) kind.CheckedChanged += (_, _) => Reload(SelectedId());
        showSessions.Visible = showPower.Visible = false;
        showHidden.CheckedChanged += (_, _) => Reload(SelectedId());

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(3) };
        var export = new Button { Text = "E&xport…", AutoSize = true };
        export.Click += (_, _) =>
        {
            List<StateItem>? pc = null;
            if (!Read(() => pc = store.LoadSnapshot()?.Items)) return;
            var exportNames = false;
            if (!Read(() => exportNames = new ReadingsStore(store).LoadSettings().ExportNames)) return;
            using var dialog = new ExportDialog(all, pc, zone, now, Export.NamesHere(), readingsByProblem, exportNames, PowerView.Rows(powerEvents));
            dialog.ShowDialog(this);
        };
        bar.Controls.Add(add);
        if (!madeUp) bar.Controls.Add(check);
        bar.Controls.Add(export);
        // Not on the made-up PC: the dialog reads a real folder.
        var readings = new Button { Text = "&Readings…", AutoSize = true };
        readings.Click += (_, _) =>
        {
            using var dialog = new ReadingsDialog(store, now);
            dialog.ShowDialog(this);
            Reload(SelectedId());
        };
        if (!madeUp) bar.Controls.Add(readings);
        // Not on the made-up PC either: turning it on reads this PC's log.
        var power = new Button { Text = "&Starts and shutdowns…", AutoSize = true };
        power.Click += (_, _) =>
        {
            using var dialog = new PowerDialog(store, zone);
            dialog.ShowDialog(this);
            Reload(SelectedId());
        };
        if (!madeUp) bar.Controls.Add(power);
        bar.Controls.Add(new Label { Text = "Show:", AutoSize = true, Margin = new Padding(18, 7, 3, 3) });
        bar.Controls.AddRange(kinds);
        bar.Controls.Add(showHidden);

        list.SmallImageList = icons;
        list.Columns.Add("Kind", Px(100));
        list.Columns.Add("Time", Px(60));
        list.Columns.Add("Category", Px(190));
        list.Columns.Add("What", Px(440));
        list.Columns.Add("More", Px(700));
        list.SelectedIndexChanged += (_, _) => { if (!filling) ShowDetail(SelectedRow()); };

        var lower = lowerPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(8, 6, 8, 4), BackColor = SystemColors.Window };
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0)); // the readings chart, when there is one
        lower.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lower.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lower.Controls.Add(detail, 0, 0);
        lower.Controls.Add(readingsChart, 1, 0);
        lower.Controls.Add(actions, 0, 1);
        lower.SetColumnSpan(actions, 2);

        split.Panel1.Controls.Add(list);
        split.Panel2.Controls.Add(lower);

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(bar, 0, 0);
        page.Controls.Add(split, 0, 1);
        timelinePage.Controls.Add(page);
    }

    void BuildBeforePage()
    {
        static Label Words(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(3) };
        bar.Controls.Add(Words("&Problem:"));
        bar.Controls.Add(problemPicker);
        bar.SetFlowBreak(problemPicker, true);
        bar.Controls.Add(Words("&Look back"));
        bar.Controls.Add(lookBack);
        bar.Controls.Add(Words("days.    A &quiet spell is"));
        bar.Controls.Add(quiet);
        bar.Controls.Add(Words("days without a problem."));

        problemPicker.SelectedIndexChanged += (_, _) => { if (!filling) FillBefore(); };
        lookBack.ValueChanged += (_, _) => FillBefore();
        quiet.ValueChanged += (_, _) => FillBefore();

        beforeList.SmallImageList = icons;
        beforeList.Columns.Add("Kind", Px(90));
        beforeList.Columns.Add("When", Px(150));
        beforeList.Columns.Add("How long before", Px(130));
        beforeList.Columns.Add("Category", Px(170));
        beforeList.Columns.Add("What", Px(460));
        beforeList.Columns.Add("More", Px(600));

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(bar, 0, 0);
        page.Controls.Add(beforeSummary, 0, 1);
        page.Controls.Add(beforeList, 0, 2);
        page.Resize += (_, _) => beforeSummary.MaximumSize = new Size(Math.Max(200, page.ClientSize.Width - Px(16)), 0);
        beforePage.Controls.Add(page);
    }

    // ---- The timeline -------------------------------------------------------------------------

    Row? SelectedRow() => list.SelectedItems.Count == 1 ? list.SelectedItems[0].Tag as Row : null;
    string? SelectedId() => SelectedRow()?.Ids[0];

    /// <summary>
    /// Runs something that reads the data folder. If the files can't be read just now (another
    /// program has one open, say), says so in the status line and leaves the window as it was.
    /// </summary>
    bool Read(Action read)
    {
        try
        {
            read();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            status.Text = "The data folder couldn't be read just now, so what you see may be out of date: " + Store.Shown(e.Message);
            return false;
        }
    }

    void Reload(string? selectId = null)
    {
        List<(string Id, Entry Entry)> entries = [];
        List<Note> notes = [];
        Dictionary<string, Mark> marks = [];
        List<ImportedWindow> windows = [];
        if (!Read(() =>
            {
                entries = store.LoadEntriesWithIds();
                (notes, marks) = store.LoadNotes();
                var readings = new ReadingsStore(store);
                sessions = readings.LoadSessions();
                windows = readings.LoadWindows();
                powerEvents = new PowerStore(store).Load();
            })) return;
        readingsByProblem = ReadingsView.ByProblem(sessions, windows);
        all = Timeline.Build(entries, notes, marks, includeHidden: false, zone);
        var shown = showHidden.Checked ? Timeline.Build(entries, notes, marks, includeHidden: true, zone) : all;
        // Game sessions copied from gamestats, and starts and shutdowns, are slotted in by time. They are not
        // in `all`, so no count or comparison sees them.
        showSessions.Visible = sessions.Count > 0;
        showPower.Visible = powerEvents.Count > 0;
        shown = Timeline.Ticked(shown, ReadingsView.SessionRows(sessions, zone), PowerView.Rows(powerEvents),
            showProblems.Checked, showChanges.Checked, showNotes.Checked, showSessions.Checked, showPower.Checked);

        filling = true;
        list.BeginUpdate();
        list.Items.Clear();
        list.Groups.Clear();
        ListViewItem? select = null;
        foreach (var day in shown.GroupBy(r => Timeline.Local(r.TimeUtc, zone).Date))
        {
            var group = new ListViewGroup(day.Key.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture));
            list.Groups.Add(group);
            foreach (var row in day)
            {
                var item = new ListViewItem(row.KindWord + (row.Hidden ? " (hidden)" : ""), Icons.For(row), group) { Tag = row };
                item.SubItems.Add(Timeline.Local(row.TimeUtc, zone).ToString("HH:mm", CultureInfo.InvariantCulture));
                item.SubItems.Add(row.Category);
                item.SubItems.Add(row.Title + (row.Count > 1 ? $"  (x{row.Count})" : ""));
                item.SubItems.Add(More(row));
                if (row.Hidden) item.ForeColor = SystemColors.GrayText;
                list.Items.Add(item);
                if (selectId is not null && row.Ids.Contains(selectId)) select = item;
            }
        }
        list.EndUpdate();
        filling = false;

        if (select is not null) { select.Selected = true; select.EnsureVisible(); }
        ShowDetail(SelectedRow());
        FillProblemPicker();
        FillChangePicker();
        FillStability();

        // Added to what the last snapshot reported, not put in its place.
        var unreadable = store.UnreadableLines + store.UnreadableNoteLines;
        var unreadableText = $"{unreadable} line(s) in the data folder couldn't be read. They were left as they are.";
        status.Text = unreadable == 0 || lastStatus.Contains("in the data folder couldn't be read") ? lastStatus : $"{unreadableText}   {lastStatus}";
    }

    /// <summary>The last column: everything about a row that isn't its title, on one line.</summary>
    string More(Row row)
    {
        var parts = new List<string>();
        if (row.Detail is not null) parts.Add(row.Detail.ReplaceLineEndings(" "));
        if (row.NotBeforeUtc is { } after) parts.Add($"noticed at this time; it happened some time after {Stamp(after)}");
        if (row.GroupSize > 1) parts.Add($"one of {row.GroupSize} changes made together");
        if (row.Attached is not null) parts.Add("Your note: " + row.Attached.ReplaceLineEndings(" "));
        if (ReadingsView.For(row, readingsByProblem) is not null) parts.Add("a game was running (readings from gamestats)");
        return string.Join("  |  ", parts);
    }

    string Stamp(DateTime utc) => Timeline.Local(utc, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    void ShowDetail(Row? row)
    {
        actions.Controls.Clear();
        var found = row is null ? null : ReadingsView.For(row, readingsByProblem);
        var chart = found is { Window.Readings.Count: >= 2 };
        readingsChart.SetData(chart ? found!.Window.Readings : null);
        readingsChart.Visible = chart;
        if (lowerPanel is not null) lowerPanel.ColumnStyles[1].Width = chart ? Px(430) : 0;
        if (row is null)
        {
            detail.Text = list.Items.Count == 0
                ? "Nothing to show yet."
                : "Select an entry to see it in full and what you can do with it.";
            return;
        }

        if (row.IsSession)
        {
            detail.Text = string.Join(Environment.NewLine,
            [
                row.Title,
                $"{row.KindWord}  ·  {row.Category}  ·  {Timeline.Local(row.TimeUtc, zone).ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}",
                "",
                "Copied from gamestats, a separate program. The logbook didn't measure this.",
                .. row.Detail!.Split(". ").Select(s => char.ToUpperInvariant(s[0]) + s[1..].TrimEnd('.') + "."),
                "",
                "It is shown here for context only. It isn't counted as a change or a problem, and it isn't in exports.",
            ]);
            return; // nothing to do with a session: it can't be hidden, annotated or compared
        }

        if (row.IsPower)
        {
            var words = new List<string>
            {
                row.Title,
                $"{row.KindWord}  ·  {row.Category}  ·  {Timeline.Local(row.TimeUtc, zone).ToString("dddd d MMMM yyyy, HH:mm:ss", CultureInfo.InvariantCulture)}",
                "",
            };
            if (row.Detail is not null) { words.Add(row.Detail); words.Add(""); }
            words.Add("From Windows' own log, read because you turned on starts and shutdowns.");
            words.Add("It is shown here for context only. It isn't counted as a change or a problem, and it is left out of exports unless you tick it there.");
            detail.Text = string.Join(Environment.NewLine, words);
            return; // nothing to do with one of these: it can't be hidden, annotated or compared
        }

        var lines = new List<string>
        {
            row.Title,
            $"{row.KindWord}  ·  {row.Category}  ·  {Timeline.Local(row.TimeUtc, zone).ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}",
            "",
        };
        if (row.Count > 1) lines.Add($"This happened {row.Count} times that day. The time shown is the first.");
        if (row.Detail is not null) lines.Add(row.Detail);
        if (row.NotBeforeUtc is { } after)
            lines.Add($"This was found by comparing the PC's details at two moments, so its exact time isn't known. It happened some time between {Stamp(after)} and {Stamp(row.TimeUtc)}.");
        if (row.GroupSize > 1) lines.Add($"Added together with {row.GroupSize - 1} other change{(row.GroupSize == 2 ? "" : "s")} made at the same time.");
        if (row.Attached is not null) { lines.Add(""); lines.Add("Your note: " + row.Attached); }
        if (found is not null) { lines.Add(""); lines.AddRange(ReadingsView.Lines(found, found.Window.ProblemUtc, zone, withName: true)); }
        if (row.Hidden) { lines.Add(""); lines.Add("Hidden. It is left out of the timeline and of \"What changed before this?\" until you show it again."); }
        detail.Text = string.Join(Environment.NewLine, lines);

        // Only the actions that make sense for this row.
        if (row.IsNote)
        {
            AddAction("What happened &after this?", () => OpenAfter(r => r.Ids[0] == row.Ids[0]));
            AddAction("&Edit…", () => EditNote(row));
            AddAction("&Delete…", () => DeleteNote(row));
        }
        else
        {
            if (row.Kind == EntryKind.Problem && !row.Hidden) AddAction("&What changed before this?", () => OpenBefore(r => r.Ids[0] == row.Ids[0]));
            if (row.Kind == EntryKind.Change && !row.Hidden) AddAction("What happened &after this?", () => OpenAfter(r => r.Ids[0] == row.Ids[0]));
            AddAction(row.Attached is null ? "Attach a &note…" : "Edit attached &note…", () => AttachNote(row));
            AddAction(row.Hidden ? "Show a&gain" : "H&ide", () => SetHidden(row, !row.Hidden));
        }
    }

    void AddAction(string text, Action run)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => run();
        actions.Controls.Add(button);
    }

    // ---- Actions ------------------------------------------------------------------------------

    /// <summary>Runs something that writes to the data folder, and says so plainly if it can't.</summary>
    bool Write(Action write)
    {
        try
        {
            using (store.Lock(attempts: 8)) write();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "That couldn't be saved, so nothing was changed.\n\n" + Store.Shown(e.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    void AddNote()
    {
        using var dialog = new NoteDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var notes = dialog.GetNotes();
        if (notes.Count > 0 && Write(() => store.SaveNotes(notes))) Reload(notes[0].Id);
    }

    void EditNote(Row row)
    {
        Note? note = null;
        if (!Read(() => note = store.LoadNotes().Notes.FirstOrDefault(n => n.Id == row.Ids[0]))) return;
        if (note is null) { Reload(); return; }
        using var dialog = new NoteDialog(note);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (Write(() => store.SaveNotes(dialog.GetNotes()))) Reload(note.Id);
    }

    void DeleteNote(Row row)
    {
        var answer = MessageBox.Show(this, $"Delete this note?\n\n{row.Title}", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.OK && Write(() => store.DeleteNote(row.Ids[0]))) Reload();
    }

    void AttachNote(Row row)
    {
        var text = TextDialog.Ask(this, "Note on this entry", "Your note on this entry. Leave it empty to remove the note.", row.Attached ?? "");
        if (text is null) return;
        if (Write(() => store.SaveMarks(row.Ids.Select(id => new Mark(id, row.Hidden, text))))) Reload(row.Ids[0]);
    }

    void SetHidden(Row row, bool hidden)
    {
        if (Write(() => store.SaveMarks(row.Ids.Select(id => new Mark(id, hidden, row.Attached))))) Reload(row.Ids[0]);
    }

    void CheckAgain()
    {
        try
        {
            UseWaitCursor = true;
            if (madeUp) return; // the button isn't shown then; this is the second lock on that door
            var result = Collector.TakeSnapshot(store);
            lastStatus = Program.DescribeWithNotes(result);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lastStatus = "The PC couldn't be checked just now: " + Store.Shown(e.Message);
        }
        finally { UseWaitCursor = false; }
        Reload(SelectedId());
    }

    // ---- What changed before this? ------------------------------------------------------------

    void FillProblemPicker()
    {
        var chosen = (problemPicker.SelectedItem as ProblemChoice)?.Row.Ids[0];
        filling = true;
        problemPicker.Items.Clear();
        foreach (var p in all.Where(r => r.Kind == EntryKind.Problem))
        {
            var text = $"{Stamp(p.TimeUtc)}   {p.Category}: {p.Title}{(p.Count > 1 ? $"  (x{p.Count})" : "")}";
            problemPicker.Items.Add(new ProblemChoice(p, text));
        }
        var index = chosen is null ? -1 : problemPicker.Items.Cast<ProblemChoice>().ToList().FindIndex(c => c.Row.Ids.Contains(chosen));
        if (problemPicker.Items.Count > 0) problemPicker.SelectedIndex = Math.Max(0, index);
        problemPicker.Enabled = problemPicker.Items.Count > 0;
        filling = false;
        FillBefore();
    }

    /// <summary>Shows the "before" view for the first problem that matches. Also used for the screenshots.</summary>
    public void OpenBefore(Func<Row, bool> which)
    {
        var index = problemPicker.Items.Cast<ProblemChoice>().ToList().FindIndex(c => which(c.Row));
        if (index >= 0) problemPicker.SelectedIndex = index;
        tabs.SelectedTab = beforePage;
        FillBefore();
    }

    /// <summary>Selects the first timeline row that matches. Used for the screenshots.</summary>
    public void SelectRow(Func<Row, bool> which)
    {
        foreach (ListViewItem item in list.Items)
        {
            if (item.Tag is Row row && which(row)) { item.Selected = true; item.EnsureVisible(); return; }
        }
    }

    void FillBefore()
    {
        beforeList.BeginUpdate();
        beforeList.Items.Clear();
        beforeList.Groups.Clear();
        if (problemPicker.SelectedItem is not ProblemChoice choice)
        {
            beforeSummary.Text = "No problems are recorded, so there is nothing to look back from.";
            beforeList.EndUpdate();
            return;
        }

        var result = Timeline.Before(all, choice.Row, (int)lookBack.Value, (int)quiet.Value);
        beforeSummary.Text = Wording.Run(result, zone) + Environment.NewLine + Wording.Summary(result, (int)lookBack.Value);

        // The quiet-time changes come first; within each heading, the closest to the problem first.
        foreach (var timing in new[] { Timing.WhileQuiet, Timing.Uncertain, Timing.AfterStart, Timing.BeforeEarlierProblem })
        {
            var rows = result.Changes.Where(c => c.Timing == timing).ToList();
            if (rows.Count == 0) continue;
            var group = new ListViewGroup(Wording.TimingText(timing, result.RunCount));
            beforeList.Groups.Add(group);
            foreach (var (row, _) in rows)
            {
                var item = new ListViewItem(row.KindWord, Icons.For(row), group) { Tag = row };
                item.SubItems.Add(Stamp(row.TimeUtc));
                item.SubItems.Add(Wording.HowLongBefore(row.TimeUtc, choice.Row.TimeUtc));
                item.SubItems.Add(row.Category);
                item.SubItems.Add(row.Title);
                var more = More(row);
                if (row.GroupSize > 1) more = Wording.MadeTogether(row.GroupSize) + (row.Detail is null ? "" : "  |  " + row.Detail.ReplaceLineEndings(" "));
                item.SubItems.Add(more);
                beforeList.Items.Add(item);
            }
        }
        beforeList.EndUpdate();
    }

    // ---- What happened after this? ------------------------------------------------------------

    sealed record ChangeChoice(Row Row, string Text)
    {
        public override string ToString() => Text;
    }

    void BuildAfterPage()
    {
        static Label Words(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };

        changePicker.Width = Px(820);
        weeks.Width = Px(60);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(3) };
        bar.Controls.Add(Words("&Change:"));
        bar.Controls.Add(changePicker);
        bar.SetFlowBreak(changePicker, true);
        bar.Controls.Add(Words("Compare"));
        bar.Controls.Add(weeks);
        bar.Controls.Add(Words("&weeks on each side."));

        changePicker.SelectedIndexChanged += (_, _) => { if (!filling) FillAfter(); };
        weeks.ValueChanged += (_, _) => FillAfter();

        afterList.SmallImageList = icons;
        afterList.Columns.Add("Kind", Px(90));
        afterList.Columns.Add("When", Px(150));
        afterList.Columns.Add("Category", Px(200));
        afterList.Columns.Add("What", Px(460));
        afterList.Columns.Add("More", Px(600));

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(230)));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        page.Controls.Add(bar, 0, 0);
        page.Controls.Add(afterSummary, 0, 1);
        page.Controls.Add(afterChart, 0, 2);
        page.Controls.Add(afterList, 0, 3);
        page.Resize += (_, _) => afterSummary.MaximumSize = new Size(Math.Max(200, page.ClientSize.Width - Px(16)), 0);
        afterPage.Controls.Add(page);
    }

    void FillChangePicker()
    {
        var chosen = (changePicker.SelectedItem as ChangeChoice)?.Row.Ids[0];
        filling = true;
        changePicker.Items.Clear();
        foreach (var c in all.Where(r => r.Kind == EntryKind.Change))
        {
            var text = $"{Stamp(c.TimeUtc)}   {c.Category}: {c.Title}{(c.GroupSize > 1 ? $"  (one of {c.GroupSize} made together)" : "")}";
            changePicker.Items.Add(new ChangeChoice(c, text));
        }
        var index = chosen is null ? -1 : changePicker.Items.Cast<ChangeChoice>().ToList().FindIndex(c => c.Row.Ids.Contains(chosen));
        if (changePicker.Items.Count > 0) changePicker.SelectedIndex = Math.Max(0, index);
        changePicker.Enabled = changePicker.Items.Count > 0;
        filling = false;
        FillAfter();
    }

    /// <summary>Shows the "after" view for the first change that matches. Also used for the screenshots.</summary>
    public void OpenAfter(Func<Row, bool> which)
    {
        var index = changePicker.Items.Cast<ChangeChoice>().ToList().FindIndex(c => which(c.Row));
        if (index >= 0) changePicker.SelectedIndex = index;
        tabs.SelectedTab = afterPage;
        FillAfter();
    }

    void FillAfter()
    {
        afterList.BeginUpdate();
        afterList.Items.Clear();
        afterList.Groups.Clear();
        if (changePicker.SelectedItem is not ChangeChoice choice)
        {
            afterSummary.Text = "No changes are recorded yet. Add a note, or wait for the app to notice one.";
            afterChart.SetData([], "");
            afterList.EndUpdate();
            return;
        }

        var result = Analysis.After(all, choice.Row, now(), (int)weeks.Value);
        afterSummary.Text = string.Join(Environment.NewLine, Wording.After(result));
        afterChart.SetData(result.Bars, "Problems a week, counted from the change. A dash is a week the logbook doesn't cover.",
            result.BarsBefore, choice.Row.GroupSize > 1 ? "these changes" : "this change");

        foreach (var (side, heading) in new[] { (Side.After, "After"), (Side.Unknown, "Not known which side"), (Side.Before, "Before") })
        {
            var rows = result.Problems.Where(p => p.Side == side).ToList();
            if (rows.Count == 0) continue;
            var group = new ListViewGroup($"{heading} ({rows.Count})");
            afterList.Groups.Add(group);
            foreach (var (row, _) in rows)
            {
                var item = new ListViewItem(row.KindWord, Icons.For(row), group) { Tag = row };
                item.SubItems.Add(Stamp(row.TimeUtc));
                item.SubItems.Add(row.Category);
                item.SubItems.Add(row.Title + (row.Count > 1 ? $"  (x{row.Count})" : ""));
                item.SubItems.Add(More(row));
                afterList.Items.Add(item);
            }
        }
        afterList.EndUpdate();
    }

    // ---- Stability ----------------------------------------------------------------------------

    void BuildStabilityPage()
    {
        kindList.Columns.Add("Kind of problem", Px(280));
        kindList.Columns.Add("Last time", Px(170));
        kindList.Columns.Add("Quiet for", Px(140));
        kindList.Columns.Add("Recorded in all", Px(140));

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        page.Controls.Add(stabilitySummary, 0, 0);
        page.Controls.Add(stabilityChart, 0, 1);
        page.Controls.Add(kindList, 0, 2);
        page.Resize += (_, _) => stabilitySummary.MaximumSize = new Size(Math.Max(200, page.ClientSize.Width - Px(16)), 0);
        stabilityPage.Controls.Add(page);
    }

    /// <summary>Shows the Stability tab. Used for the screenshots.</summary>
    public void OpenStability() => tabs.SelectedTab = stabilityPage;

    void FillStability()
    {
        var result = Analysis.Stability(all, now(), zone);
        var games = ReadingsView.StabilityLine(all, sessions, zone);
        stabilitySummary.Text = Wording.Stability(result) + (games is null ? "" : Environment.NewLine + games);
        stabilityChart.SetData(result.Bars, "Problems a week. Weeks start on Monday; the date under a bar is that Monday.");

        kindList.BeginUpdate();
        kindList.Items.Clear();
        foreach (var kind in result.Kinds)
        {
            var item = new ListViewItem(kind.Category);
            item.SubItems.Add(Stamp(kind.LastUtc));
            item.SubItems.Add(Wording.Days(kind.DaysSince));
            item.SubItems.Add(kind.Recorded.ToString(CultureInfo.InvariantCulture));
            kindList.Items.Add(item);
        }
        kindList.EndUpdate();
    }
}
