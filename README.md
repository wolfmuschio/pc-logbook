# PC logbook

A small Windows app that keeps one timeline of what changed on a PC (drivers, BIOS, memory
speed, Windows updates, hardware) alongside what went wrong (unexpected shutdowns, blue screens,
hardware errors, graphics driver resets). It answers one question: **what changed before this
started?**

It only reads the PC. It needs no admin rights, installs no driver or service, uses no network,
and has no third-party packages.

![The timeline: changes, problems and notes, grouped by day](docs/screenshots/timeline.png)

*All screenshots show a made-up PC.*

## What it does

- **Notices changes on its own.** It reads Windows' own logs and compares the PC's details from
  one sign-in to the next: driver versions, BIOS version, memory running speed, Windows build,
  graphics cards, disks.
- **Records problems Windows logged:** the PC stopping without shutting down, blue screens,
  hardware error reports, the graphics driver being restarted.
- **Takes your notes** for what Windows can't see: a cable swapped, a BIOS setting, a card
  reseated. Several changes made in one go are saved as a group and kept together afterwards.
- **Answers three questions:**
  - *What changed before this?* Choose a problem. The app finds the run of problems it belongs
    to and lists what changed before the run started, with the changes made in the quiet time
    before it on top.
  - *What happened after this?* Choose a change. The app counts the problems in the weeks before
    and after it.
  - *How stable is it?* Days since the last problem of each kind, and problems per week.
- **Exports** a stretch of the timeline as Markdown (to paste into a forum post) or CSV, with a
  preview of exactly what will be written.

![What changed before this?](docs/screenshots/before.png)

![What happened after this?](docs/screenshots/after.png)

## What it doesn't do

- **It doesn't say what caused a problem.** It shows what was recorded and in what order. When
  several changes were made together it says so, and that any one of them could be responsible.
  The judgement is yours.
- **It doesn't fix or change anything.** It never writes to the PC outside its own data folder,
  with one exception you have to ask for: a sign-in entry (see below).
- **It doesn't see everything.** A change Windows doesn't log and no snapshot catches (a BIOS
  setting that leaves the versions and memory speed alone, a cable) only appears if you write a
  note.

## Privacy

- **Nothing leaves the PC.** The app has no network code.
- **Never read:** serial numbers, installed apps in general, anything about what you do on the
  PC.
- **Never stored:** the PC's name and your user name. The app asks Windows for them only to
  take them out of exports and out of the folder paths it shows.
- **Stored:** the entries on the timeline, the PC's details at the last snapshot (part models
  and versions), and your notes, as plain text files in `%LOCALAPPDATA%\PcLogbook`.
- **Exports** leave out hidden entries, and replace the PC's name and your user name if either
  turns up in a driver path or a note. Your notes are otherwise exported as you wrote them, so
  read the preview before you post it anywhere.

## Getting it

There is no installer yet. To build it you need Windows 10 or 11 and the
[.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build -c Release
```

```powershell
.\bin\Release\net10.0-windows\pclogbook.exe
```

The first run reads back as far as Windows' logs go, usually several months.

To try it without touching your own data, open it on a made-up PC:

```powershell
.\bin\Release\net10.0-windows\pclogbook.exe --demo
```

## Using it

- **Open the app** whenever you like. Each time, it takes a snapshot of the PC's details and
  adds anything new to the timeline.
- **A snapshot at each sign-in** dates changes more closely, because a change found by comparing
  two snapshots can only be placed between them. This is off until you turn it on:

  ```powershell
  .\bin\Release\net10.0-windows\pclogbook.exe --signin on
  ```

  It adds one entry for your user account (under `HKCU\...\Run`) that takes a snapshot and
  exits; it shows nothing and takes about a third of a second. `--signin off` removes it, and
  `--signin status` says whether it is on.
- **Add a note** when you change something by hand. Do it at the time; it is the part of the
  record nothing else can supply.
- **Hide** an entry that is only noise for you. It stays in the files and can be shown again.

### Commands

| Command | What it does |
| --- | --- |
| *(nothing)* | Take a snapshot, save what is new, open the window |
| `--demo` | Open the window on a made-up PC; your data isn't touched |
| `--snapshot` | Take a snapshot, save what is new, and exit |
| `--print` | Take a snapshot and print the timeline as text |
| `--export <file> [<from> <to>]` | Write the saved timeline to a file: Markdown, or CSV if the name ends in `.csv`. Dates as `2026-01-31`. |
| `--look` | Print what the PC's logs hold right now; saves nothing |
| `--signin on`, `off`, `status` | The sign-in snapshot, as above |
| `--selftest` | Run the built-in tests |
| `--preview <folder>` | Draw each screen, with the made-up PC, to PNG files |

Add `--data <folder>` to any of them to use a different data folder.

The app is a windowed one, so in a terminal the prompt comes back before a command's text does.
Add `| more` to wait for it.

## The data folder

Plain text, readable without the app:

- `entries-YYYY-MM.jsonl`: one line per timeline entry, one file per month. Lines are only ever
  added.
- `snapshot.json`: the PC's details at the last snapshot.
- `notes.jsonl`: your notes, edits, deletions, hidden entries and attached notes. Lines are only
  ever added, so it is also a history.

To start again, close the app and delete the folder. To move to a new PC, don't copy it: the
history belongs to the old one.

## Known limits

- **Three kinds of problem are read from formats that haven't been checked against a real
  event:** blue screens, hardware error reports, and graphics driver resets. The PC it was built
  on had had none. They are read as Windows documents them, and tested against made-up samples.
  If yours shows one wrongly, a bug report with the event (from Event Viewer, with the PC name
  removed) would help.
- **Often the only trace of a crash is "the PC stopped".** Windows can't always write down why.
- **A note and the app's own sighting of the same change are two entries.** If you note a BIOS
  update and the app later notices the new version, "What happened after this?" counts the
  second among the "other changes". Hiding one of them tidies that up.
- **Moving the window to a display with different scaling** keeps the layout but may blur the
  text until the app is restarted.

## Development

- C#, .NET 10, WinForms, drawn in code. No third-party packages, and so no test framework:
  `--selftest` runs the checks, including that nothing personal is read from the sample events
  and that exports hold no names or serials.
- `samples/` holds made-up Windows events used by the self-tests.

Built with help from Claude (Anthropic).

## Licence

MIT. See [LICENSE](LICENSE).
