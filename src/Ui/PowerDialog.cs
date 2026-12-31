namespace PcLogbook.Ui;

/// <summary>
/// Starts and shutdowns: when the PC was switched on and off says something about when it is
/// used, so the logbook reads none of it until the owner ticks the box here. Turning it off
/// removes nothing; a button does that.
/// </summary>
sealed class PowerDialog : Form
{
    readonly Store store;
    readonly PowerStore power;
    readonly TimeZoneInfo zone;

    readonly CheckBox on = new() { Text = "&Record when Windows starts, shuts down and restarts", AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly Label stored = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly Label said = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 8) };
    readonly Button remove = new() { Text = "Re&move the recorded times…", AutoSize = true };
    bool filling;

    public PowerDialog(Store store, TimeZoneInfo zone)
    {
        this.store = store;
        this.zone = zone;
        power = new PowerStore(store);

        Text = "Starts and shutdowns";
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(this.Px(640), this.Px(380));
        MinimumSize = new Size(this.Px(520), this.Px(380));
        Padding = new Padding(10);

        var about = new Label
        {
            AutoSize = true,
            Margin = new Padding(3, 3, 3, 10),
            Text = "The logbook can put each start, shutdown and restart of Windows on the timeline: when it happened, whether a start was a full one, " +
                   "and which program asked for a shutdown or restart (Windows Update, say)." + Environment.NewLine + Environment.NewLine +
                   "When a PC is switched on and off says something about when it is used, so this is off unless you turn it on here. " +
                   "While it is on, each snapshot reads these records from Windows' own log. The user name and PC name in them are not kept." + Environment.NewLine + Environment.NewLine +
                   "They are shown for context only: never counted as changes or problems, and left out of exports unless you tick them there. " +
                   "Windows keeps its log for some months, so that is how far back they go. Sleep and waking are not recorded.",
        };

        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
        buttons.Controls.Add(close);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        foreach (var _ in Enumerable.Range(0, 5)) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(about, 0, 0);
        grid.Controls.Add(on, 0, 1);
        grid.Controls.Add(stored, 0, 2);
        grid.Controls.Add(remove, 0, 3);
        grid.Controls.Add(said, 0, 4);
        grid.Controls.Add(buttons, 0, 6);
        Controls.Add(grid);
        CancelButton = close;

        void Wrap()
        {
            var width = Math.Max(200, ClientSize.Width - this.Px(36));
            about.MaximumSize = stored.MaximumSize = said.MaximumSize = new Size(width, 0);
        }
        Wrap();
        Resize += (_, _) => Wrap();

        on.CheckedChanged += (_, _) => { if (!filling) Turn(on.Checked); };
        remove.Click += (_, _) => Remove();
        Fill();
    }

    /// <summary>Shows what is set and stored. If the folder can't be read just now, says so and shows nothing as on.</summary>
    void Fill()
    {
        filling = true;
        try
        {
            on.Checked = power.LoadSettings().On;
            var events = power.Load();
            stored.Text = PowerView.Stored(events, zone);
            remove.Enabled = events.Count > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            stored.Text = "The data folder couldn't be read just now: " + Store.Shown(e.Message);
            remove.Enabled = false;
        }
        finally { filling = false; }
    }

    void Turn(bool wanted)
    {
        try
        {
            UseWaitCursor = true;
            using (store.Lock(attempts: 8)) power.SaveSettings(new PowerSettings { On = wanted });
            if (!wanted)
            {
                said.Text = "Off. Windows' log is no longer read for these. What was recorded is kept until you remove it.";
                return;
            }
            // Read straight away, so the timeline has them without waiting for the next snapshot.
            var notes = new List<string>();
            var added = PowerLog.Run(store, notes) ?? 0;
            said.Text = notes.Count > 0
                ? "On, but Windows' log couldn't be read just now; it will be tried again at the next snapshot. " + string.Join(" ", notes)
                : $"On. {added} found in Windows' log and added.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            said.Text = "That couldn't be saved: " + Store.Shown(e.Message);
        }
        finally
        {
            UseWaitCursor = false;
            Fill(); // the tick-box goes back to what is really set
        }
    }

    void Remove()
    {
        var answer = MessageBox.Show(this, "Remove every recorded start, shutdown and restart from the logbook?\n\nWindows' own log is not touched.",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.OK) return;
        try
        {
            using (store.Lock(attempts: 8)) power.RemoveAll();
            said.Text = "Removed." + (on.Checked ? " It is still on, so the next snapshot will read Windows' log again. Untick the box to stop that." : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            said.Text = "They couldn't be removed: " + Store.Shown(e.Message);
        }
        Fill();
    }
}
