using System.Drawing.Imaging;

namespace PcLogbook.Ui;

/// <summary>
/// <c>pclogbook --preview &lt;folder&gt;</c>: draws each screen, filled with the made-up data, to a
/// PNG file. For checking layouts and for the README's screenshots. The windows are shown far
/// off the screen while they are drawn, so nothing appears, and the made-up data lives in a
/// temporary folder that is deleted afterwards.
/// </summary>
static class Preview
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var data = Path.Combine(Path.GetTempPath(), "pclogbook-preview-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Store(data);
            Demo.Fill(store);

            using (var form = new MainForm(store, "Made-up data, for screenshots.", () => Demo.NowUtc)) // drawn off screen, so its buttons can't be pressed
            {
                Show(form);
                form.SelectRow(r => r.Kind == EntryKind.Problem && r.Attached is not null);
                Save(form, Path.Combine(folder, "timeline.png"));

                form.SelectRow(r => r.Kind == EntryKind.Problem && r.Category == Parsers.UnexpectedShutdown && r.Detail is not null && r.Detail.Contains("power button"));
                Save(form, Path.Combine(folder, "readings.png"));
                form.SelectRow(r => r.Kind == EntryKind.Problem && r.Attached is not null);

                form.OpenBefore(r => r.Title.Contains("MEMORY_MANAGEMENT") && r.Attached is null);
                Save(form, Path.Combine(folder, "before.png"));

                form.OpenAfter(r => r.Title == "Reseated both memory sticks");
                Save(form, Path.Combine(folder, "after.png"));

                form.OpenStability();
                Save(form, Path.Combine(folder, "stability.png"));
            }

            using (var dialog = new ReadingsDialog(store, () => Demo.NowUtc))
            {
                dialog.FillForPreview(@"D:\Apps\gamestats\data",
                [
                    "41 session(s) recorded by gamestats could be read, from 10 January 2025 to 8 March 2025.",
                    "41 would be added; 0 have been imported before. Nothing was stored.",
                    "The ten minutes of readings before 2 problem(s) would be copied.",
                    "3 file(s) not read: doesn't say which version of the format it is (written by a gamestats from before versions were recorded).",
                ]);
                Show(dialog);
                Save(dialog, Path.Combine(folder, "readings-dialog.png"));
            }
            using (var dialog = new PowerDialog(store, TimeZoneInfo.Local))
            {
                Show(dialog);
                Save(dialog, Path.Combine(folder, "starts-dialog.png"));
            }
            using (var dialog = new NoteDialog())
            {
                dialog.Fill(new DateTime(2025, 2, 13, 18, 0, 0), "Updated the BIOS from 1.00 to 1.10", NoteKinds.BiosSetting, "",
                    "Turned the memory profile off again", "Reseated both memory sticks");
                Show(dialog);
                Save(dialog, Path.Combine(folder, "add-note.png"));
            }
            {
                var (notes, marks) = store.LoadNotes();
                var rows = Timeline.Build(store.LoadEntriesWithIds(), notes, marks, includeHidden: false, TimeZoneInfo.Local);
                var copied = new ReadingsStore(store);
                using var dialog = new ExportDialog(rows, Demo.Pc, TimeZoneInfo.Local, () => Demo.NowUtc, ("EXAMPLE-PC", "example-user"),
                    ReadingsView.ByProblem(copied.LoadSessions(), copied.LoadWindows()), exportNames: false, PowerView.Rows(new PowerStore(store).Load()));
                dialog.Choose(new DateTime(2025, 2, 1), new DateTime(2025, 2, 14), ExportFormat.Markdown);
                Show(dialog);
                Save(dialog, Path.Combine(folder, "export.png"));
            }
            Console.WriteLine($"Wrote timeline.png, readings.png, before.png, after.png, stability.png, readings-dialog.png, starts-dialog.png, add-note.png and export.png to {Path.GetFullPath(folder)}");
            return 0;
        }
        finally
        {
            if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
        }
    }

    static void Show(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-30000, -30000);
        form.ShowInTaskbar = false;
        form.Show();
        Application.DoEvents();
    }

    static void Save(Form form, string path)
    {
        // Let a tab switch or a selection finish drawing before the picture is taken.
        for (var i = 0; i < 3; i++)
        {
            Application.DoEvents();
            form.Refresh();
            Thread.Sleep(50);
        }
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(path, ImageFormat.Png);
    }
}
