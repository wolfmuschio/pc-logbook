using System.Globalization;

namespace PcLogbook.Ui;

/// <summary>
/// Readings from gamestats: one of the two places where the logbook can be told to read something
/// about how the PC is used (the other is starts and shutdowns). Everything starts off. Nothing is stored from a folder until the
/// owner has looked at what is in it and said yes, and the folder is never suggested or
/// searched for, so nothing here can be mistaken for the logbook already reading it.
/// </summary>
sealed class ReadingsDialog : Form
{
    readonly Store store;
    readonly ReadingsStore readings;
    readonly Func<DateTime> now;
    ReadingsSettings settings;

    readonly Label state = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly TextBox folder = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly Button browse = new() { Text = "&Browse…", AutoSize = true };
    readonly Button look = new() { Text = "&Look", AutoSize = true };
    readonly TextBox report = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window, TabStop = false };
    readonly CheckBox importNames = new() { Text = "Import the game's &name (off: only \"a game was running\" is kept)", AutoSize = true };
    readonly CheckBox exportNames = new() { Text = "Include the game's name in e&xports", AutoSize = true };
    readonly Button turnOn = new() { Text = "Turn &on and import", AutoSize = true, Enabled = false };
    readonly Button turnOff = new() { Text = "Turn o&ff", AutoSize = true };
    readonly Button remove = new() { Text = "&Remove imported readings…", AutoSize = true };
    readonly Button removeNames = new() { Text = "Remove imported na&mes…", AutoSize = true };

    /// <summary>The folder the report in the box is about, once a look has found sessions in it.</summary>
    string? looked;
    bool filling;

    public ReadingsDialog(Store store, Func<DateTime> now)
    {
        this.store = store;
        this.now = now;
        readings = new ReadingsStore(store);
        settings = readings.LoadSettings();

        Text = "Readings from gamestats";
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(this.Px(760), this.Px(600));
        MinimumSize = new Size(this.Px(620), this.Px(520));
        Padding = new Padding(10);

        var about = new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 3, 3, 8),
            Text = "gamestats is a separate program that records a PC's readings (graphics memory, temperature, power, frame rate) while a game runs. " +
                   "If you use it, the logbook can copy from its files when each game session was, and the ten minutes of readings before each problem, " +
                   "so a problem's entry can show what the PC was doing just before." + Environment.NewLine + Environment.NewLine +
                   "This says something about what you do on the PC, so it is off unless you turn it on here. " +
                   "It reads only the folder you choose, never changes anything in it, and keeps its copy in the logbook's own data folder.",
        };

        var choose = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        choose.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        choose.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choose.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choose.Controls.Add(new Label { Text = "gamestats' &data folder:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, 0);
        choose.Controls.Add(folder, 1, 0);
        choose.Controls.Add(browse, 2, 0);
        choose.Controls.Add(look, 3, 0);

        var hint = new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 0, 3, 6),
            ForeColor = SystemColors.GrayText,
            Text = "It is the \"data\" folder beside gamestats' exe. \"Look\" reads it and reports below what it found, without storing anything.",
        };

        var switches = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        switches.Controls.Add(importNames);
        switches.Controls.Add(exportNames);

        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        foreach (var button in new[] { turnOn, turnOff, remove, removeNames }) buttons.Controls.Add(button);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        bottom.Controls.Add(close);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8 };
        foreach (var size in new[] { SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize, SizeType.AutoSize, SizeType.AutoSize })
            grid.RowStyles.Add(size == SizeType.Percent ? new RowStyle(size, 100) : new RowStyle(size));
        grid.Controls.Add(about, 0, 0);
        grid.Controls.Add(state, 0, 1);
        grid.Controls.Add(choose, 0, 2);
        grid.Controls.Add(hint, 0, 3);
        grid.Controls.Add(report, 0, 4);
        grid.Controls.Add(switches, 0, 5);
        grid.Controls.Add(buttons, 0, 6);
        grid.Controls.Add(bottom, 0, 7);
        Controls.Add(grid);
        CancelButton = close;

        void Wrap()
        {
            var width = Math.Max(200, ClientSize.Width - this.Px(36));
            about.MaximumSize = state.MaximumSize = hint.MaximumSize = new Size(width, 0);
        }
        Wrap();
        Resize += (_, _) => Wrap();

        browse.Click += (_, _) => Browse();
        look.Click += (_, _) => Look();
        folder.TextChanged += (_, _) => { if (!filling) { looked = null; Refill(); } };
        turnOn.Click += (_, _) => TurnOn();
        turnOff.Click += (_, _) => TurnOff();
        remove.Click += (_, _) => Remove();
        removeNames.Click += (_, _) => RemoveNames();
        importNames.CheckedChanged += (_, _) => { if (!filling) SwitchChanged(); };
        exportNames.CheckedChanged += (_, _) => { if (!filling) SwitchChanged(); };

        filling = true;
        folder.Text = settings.Folder ?? "";
        importNames.Checked = settings.ImportNames;
        exportNames.Checked = settings.ExportNames;
        filling = false;
        if (readings.LoadReport() is { } last)
            Show($"The last import, {Timeline.Local(last.AtUtc, TimeZoneInfo.Local).ToString("d MMMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture)}:", last.Lines);
        Refill();
    }

    /// <summary>Fills the folder and the report with made-up text. Used for the screenshots.</summary>
    public void FillForPreview(string madeUpFolder, IEnumerable<string> lines)
    {
        filling = true;
        folder.Text = madeUpFolder;
        filling = false;
        looked = madeUpFolder;
        Show("Found in that folder:", lines);
        Refill();
    }

    string Chosen => folder.Text.Trim();

    void Show(string heading, IEnumerable<string> lines) =>
        report.Text = heading + Environment.NewLine + string.Join(Environment.NewLine, lines.Select(l => "  " + Store.Shown(l)));

    /// <summary>Sets the status line and which buttons make sense right now.</summary>
    void Refill()
    {
        var sessions = TryRead(() => readings.LoadSessions()) ?? [];
        var named = sessions.Count(s => s.Name is not null);
        var stored = sessions.Count == 0 ? "Nothing is stored." : $"Stored: {sessions.Count} session summar{(sessions.Count == 1 ? "y" : "ies")}{(named > 0 ? $", {named} with the game's name" : ", none with a name")}.";
        state.Text = (settings.On
            ? settings.FolderIsConfirmed
                ? $"On. At each snapshot the logbook reads {Store.Shown(settings.Folder!)}."
                : "On, but the folder isn't the one you confirmed, so nothing is being imported. Look at it and turn it on again."
            : "Off. The logbook reads nothing from gamestats.") + "  " + stored;

        var sameAsConfirmed = settings.On && settings.FolderIsConfirmed && string.Equals(Chosen.TrimEnd('\\'), settings.Folder!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        turnOn.Enabled = looked is not null && looked == Chosen && !sameAsConfirmed;
        turnOn.Text = settings.On ? "Use this folder and &import" : "Turn &on and import";
        turnOff.Enabled = settings.On;
        remove.Enabled = sessions.Count > 0;
        removeNames.Enabled = named > 0;
        look.Enabled = Chosen.Length > 0;
    }

    void Browse()
    {
        // No starting folder is given: the logbook doesn't know where gamestats is, and doesn't guess.
        using var dialog = new FolderBrowserDialog { Description = "Choose gamestats' data folder", UseDescriptionForTitle = true, ShowNewFolderButton = false };
        if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
    }

    void Look()
    {
        var chosen = Chosen;
        ImportReport? found = null;
        Busy(() => found = ReadingsImport.Run(store, chosen, save: false, importNames.Checked, now(), ReadingsFolder.Probe.Windows));
        if (found is null) return;
        looked = found.Problem is null && found.Readable > 0 ? chosen : null;
        Show(looked is null ? "This folder can't be used:" : "Found in that folder (nothing has been stored):", found.Lines());
        Refill();
    }

    void TurnOn()
    {
        if (looked is null || looked != Chosen) return;
        var chosen = looked;
        ImportReport? done = null;
        // Two steps, so that what the window says afterwards is true whichever one fails.
        var on = new ReadingsSettings { On = true, Folder = chosen, ConfirmedFolder = chosen, ImportNames = importNames.Checked, ExportNames = exportNames.Checked };
        if (!Busy(() => { using var _ = store.Lock(attempts: 8); readings.SaveSettings(on); settings = on; })) { Synchronise(); return; }
        var imported = Busy(() => done = Import(chosen), "Readings are now on, but the first import couldn't be finished. It will be tried again at the next snapshot.");
        if (imported && done is not null) Show("Turned on. Imported just now:", done.Lines());
        else report.Text = "Turned on. The first import couldn't be finished; it will be tried again at the next snapshot.";
        Synchronise();
    }

    /// <summary>
    /// An import that stores. It takes the data folder's lock itself, and only while it stores,
    /// so it must not be called with the lock held. Just before storing it asks again what is set.
    /// </summary>
    ImportReport Import(string from)
    {
        var done = ReadingsImport.Run(store, from, save: true, settings.ImportNames, now(), ReadingsFolder.Probe.Windows, () =>
        {
            var set = readings.LoadSettings();
            return (set.On && set.FolderIsConfirmed, set.ImportNames);
        });
        using var _ = store.Lock(attempts: 8);
        readings.SaveReport(done);
        return done;
    }

    /// <summary>Saves a changed copy of the settings. What the window holds changes only if the save worked.</summary>
    bool Save(Action<ReadingsSettings> change) => Busy(() =>
    {
        using var _ = store.Lock(attempts: 8);
        var next = new ReadingsSettings { On = settings.On, Folder = settings.Folder, ConfirmedFolder = settings.ConfirmedFolder, ImportNames = settings.ImportNames, ExportNames = settings.ExportNames };
        change(next);
        readings.SaveSettings(next);
        settings = next;
    });

    /// <summary>Puts the tick-boxes and the status line back in step with what is really set.</summary>
    void Synchronise()
    {
        filling = true;
        importNames.Checked = settings.ImportNames;
        exportNames.Checked = settings.ExportNames;
        filling = false;
        Refill();
    }

    void TurnOff()
    {
        if (Save(s => s.On = false))
            report.Text = "Turned off. Nothing more will be imported. What was imported before is kept until you remove it.";
        Synchronise();
    }

    /// <summary>A name switch was ticked or cleared. It takes effect at once; nothing already stored is removed.</summary>
    void SwitchChanged()
    {
        ImportReport? done = null;
        var fill = importNames.Checked && !settings.ImportNames && settings.On && settings.FolderIsConfirmed;
        var (wantImport, wantExport) = (importNames.Checked, exportNames.Checked);
        // If the save fails, the tick-boxes go back to what is really set.
        if (!Save(s => { s.ImportNames = wantImport; s.ExportNames = wantExport; })) { Synchronise(); return; }
        // Names are filled in for sessions imported before, where gamestats still has their files.
        if (fill && Busy(() => done = Import(settings.Folder!), "Names will be imported from now on, but filling in the earlier ones couldn't be finished. It will be tried again at the next snapshot.") && done is not null)
            Show("Names are now imported. Just now:", done.Lines());
        Synchronise();
    }

    void Remove()
    {
        var answer = MessageBox.Show(this,
            "Remove every session summary and reading the logbook has copied from gamestats?\n\n" +
            "The timeline, your notes and gamestats' own files are not touched. This can't be undone, " +
            "though whatever gamestats still holds can be imported again.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        if (!Busy(() => { using var _ = store.Lock(attempts: 8); readings.RemoveAll(); }, "Removing couldn't be finished, so some of what was imported may still be there. Try again.")) { Synchronise(); return; }
        report.Text = "Everything imported has been removed." + (settings.On ? " Readings are still on, so the next snapshot imports again; turn them off to stop that." : "");
        Refill();
    }

    void RemoveNames()
    {
        var answer = MessageBox.Show(this,
            "Remove the game names the logbook has stored? The session summaries and readings stay, shown as \"a game was running\".\n\n" +
            (settings.ImportNames ? "Importing names will be switched off as well, or they would be filled in again." : "Names are not being imported, so none will come back."),
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        var removed = 0;
        // Importing names is switched off first, so that a failure after it can't bring names back.
        if (Save(s => s.ImportNames = false)
            && Busy(() => { using var _ = store.Lock(attempts: 8); removed = readings.RemoveNames(); }, "Importing names is now off, but the stored names couldn't be removed. Try again."))
            report.Text = $"The game's name was removed from {removed} session(s).";
        Synchronise();
    }

    /// <summary>
    /// Runs something that reads or writes files. True if it worked; otherwise it says plainly
    /// what didn't happen, and the caller must not then say that it did.
    /// </summary>
    bool Busy(Action work, string failed = "That couldn't be done, so nothing was changed.")
    {
        try
        {
            UseWaitCursor = true;
            work();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, failed + "\n\n" + Store.Shown(e.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        finally { UseWaitCursor = false; }
    }

    static T? TryRead<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
