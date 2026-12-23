namespace PcLogbook.Ui;

/// <summary>
/// Add a note, or edit one. When adding, several changes made at the same time can be entered
/// one after another; they are saved as a group and the app keeps them together.
/// </summary>
sealed class NoteDialog : Form
{
    readonly Note? editing;
    readonly DateTimePicker when = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd  HH:mm", Width = 200 };
    readonly TextBox title = new() { Dock = DockStyle.Fill, MaxLength = 200 };
    readonly ComboBox kind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly TextBox text = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 4000 };
    readonly ListBox together = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly Label togetherLabel = new() { AutoSize = true, Text = "Made at the same time:", Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(3, 6, 3, 3) };
    readonly Button another = new() { AutoSize = true, Text = "&Add another change made at the same time" };
    readonly List<(string Title, string Kind, string? Text)> queued = [];

    public NoteDialog(Note? existing = null)
    {
        editing = existing;
        Text = existing is null ? "Add a note" : "Edit note";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(this.Px(600), this.Px(existing is null ? 440 : 320));
        when.Width = kind.Width = this.Px(220);
        Padding = new Padding(10);

        kind.Items.AddRange(NoteKinds.All);
        kind.SelectedIndex = 0;
        when.Value = DateTime.Now;
        if (existing is not null)
        {
            when.Value = existing.TimeUtc.ToLocalTime();
            title.Text = existing.Title;
            text.Text = existing.Text ?? "";
            kind.SelectedItem = NoteKinds.All.Contains(existing.Kind) ? existing.Kind : NoteKinds.Other;
        }

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7 };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        grid.Controls.Add(Caption("&When"), 0, 0);
        grid.Controls.Add(when, 1, 0);
        grid.Controls.Add(Caption("What &changed"), 0, 1);
        grid.Controls.Add(title, 1, 1);
        grid.Controls.Add(Caption("&Kind"), 0, 2);
        grid.Controls.Add(kind, 1, 2);
        grid.Controls.Add(Caption("More &detail\n(optional)"), 0, 3);
        grid.Controls.Add(text, 1, 3);

        if (existing is null)
        {
            grid.Controls.Add(another, 1, 4);
            grid.Controls.Add(togetherLabel, 0, 5);
            grid.Controls.Add(together, 1, 5);
            togetherLabel.Visible = together.Visible = false;
            another.Click += (_, _) => QueueCurrent();
        }
        else
        {
            grid.RowStyles[5] = new RowStyle(SizeType.Absolute, 0);
        }

        var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.None };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) =>
        {
            // An empty form is fine if changes are already queued: save those.
            if (title.Text.Trim().Length == 0 && queued.Count == 0) { NeedTitle(); return; }
            DialogResult = DialogResult.OK;
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        grid.Controls.Add(buttons, 0, 6);
        grid.SetColumnSpan(buttons, 2);

        Controls.Add(grid);
        AcceptButton = save;
        CancelButton = cancel;
    }

    static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(3, 6, 12, 3) };

    void NeedTitle()
    {
        MessageBox.Show(this, "Say what changed, in a few words.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        title.Focus();
    }

    void QueueCurrent()
    {
        if (title.Text.Trim().Length == 0) { NeedTitle(); return; }
        queued.Add((title.Text.Trim(), (string)kind.SelectedItem!, text.Text.Trim()));
        together.Items.Add($"{title.Text.Trim()}  ({kind.SelectedItem})");
        togetherLabel.Visible = together.Visible = true;
        title.Clear();
        text.Clear();
        title.Focus();
    }

    /// <summary>Fills the form in, for the screenshots.</summary>
    public void Fill(DateTime localTime, string titleText, string kindName, string detail, params string[] alreadyQueued)
    {
        when.Value = localTime;
        foreach (var q in alreadyQueued)
        {
            title.Text = q;
            kind.SelectedItem = kindName;
            QueueCurrent();
        }
        title.Text = titleText;
        kind.SelectedItem = kindName;
        text.Text = detail;
    }

    /// <summary>The notes to save: one when editing; when adding, everything queued plus what is in the form.</summary>
    public List<Note> GetNotes()
    {
        var time = when.Value.ToUniversalTime();
        // To the minute; nobody knows the second they swapped a cable.
        time = new DateTime(time.Year, time.Month, time.Day, time.Hour, time.Minute, 0, DateTimeKind.Utc);

        if (editing is not null)
            return [editing with { TimeUtc = time, Title = title.Text.Trim(), Text = text.Text.Trim(), Kind = (string)kind.SelectedItem! }];

        var all = queued.ToList();
        if (title.Text.Trim().Length > 0) all.Add((title.Text.Trim(), (string)kind.SelectedItem!, text.Text.Trim()));
        var group = all.Count > 1 ? Note.NewGroupId() : null;
        return all.Select(n => new Note(Note.NewId(), time, n.Title, n.Text, n.Kind, group)).ToList();
    }
}

/// <summary>Asks for a few lines of text: the note attached to an automatic entry.</summary>
sealed class TextDialog : Form
{
    readonly TextBox box = new() { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 4000 };

    TextDialog(string caption, string prompt, string initial)
    {
        Text = caption;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(this.Px(520), this.Px(260));
        Padding = new Padding(10);
        box.Text = initial;

        var label = new Label { Text = prompt, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
        var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        Controls.Add(box);
        Controls.Add(buttons);
        Controls.Add(label);
        AcceptButton = null; // Enter makes a new line in the text
        CancelButton = cancel;
    }

    /// <summary>Returns the text, or null if cancelled. An empty text means "remove the attached note".</summary>
    public static string? Ask(IWin32Window owner, string caption, string prompt, string initial)
    {
        using var dialog = new TextDialog(caption, prompt, initial);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.box.Text.Trim() : null;
    }
}
