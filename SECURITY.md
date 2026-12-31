# Security

## What the app is allowed to do

PC logbook is built to be easy to trust, and the list of what it does is short on purpose:

- **Reads:** Windows' System and device-setup event logs, a few registry keys (BIOS, motherboard,
  processor, Windows build, display driver versions), the firmware's memory table, and each
  disk's model and size.
- **Writes:** its own data folder (`%LOCALAPPDATA%\PcLogbook`, or the one given with `--data`),
  files you export to a place you choose, and, only if you run `--signin on`, one value under
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- **Reads another program's files only if you turn that on.** If you use
  [gamestats](https://github.com/wolfmuschio/gamestats), you can have the logbook copy game
  session times and readings from the folder you choose. It is off by default, the folder is
  never searched for or suggested, and nothing is stored until you have seen what was found
  and said yes. See "Readings from gamestats" below.
- **Reads when Windows started, shut down and restarted only if you turn that on.** Three kinds
  of record from the System log. The user name and PC name those records carry are not kept,
  and the rows go into an export only if you tick them there.
- **Never:** uses the network, asks for admin rights, installs a driver or service, runs another
  program, or reads serial numbers.
- **The PC's name and your user name are never stored.** The app asks Windows for them for one
  purpose: to take them out of exports and out of the folder paths it shows.
- **No third-party packages.** Everything comes from the .NET runtime and Windows.

A change that breaks any of these is a bug, and worth reporting as one.

## Things worth knowing

- **The data folder is plain text and not encrypted.** Anyone who can read your user profile can
  read your timeline and notes. It holds part models, versions, dates and whatever you typed.
- **Exports are yours to check.** The app replaces the PC's name and your user name if they
  appear, and leaves out hidden entries, but it can't know what else in your own notes you'd
  rather not post. The preview shows exactly what will be written.
- **CSV exports** put an apostrophe before any cell that starts with `=`, `+`, `-` or `@`, so a
  spreadsheet doesn't run a driver name or a note as a formula.
- **Files in the data folder are treated as data.** A damaged or hand-edited line is skipped and
  counted, never run and never rewritten.

## Readings from gamestats

This is the one place where the logbook takes in files it didn't write, so those files are
treated as untrusted: they may be the wrong folder, half-written, or made to cause trouble.

- **Only an ordinary folder on a local disk.** Network paths, device paths, mapped network
  drives, memory sticks, disc drives, links and cloud-only folders are refused before anything
  is opened. A hard drive or SSD plugged in by USB counts as a local disk, because Windows
  reports it as one. So
  "uses no network" stays true. The check is repeated before every import.
- **Read-only.** Nothing in that folder is written, renamed, deleted or locked.
- **Nothing a file says is followed.** No file name found inside the data is opened; the
  logbook lists the folder itself. Nothing is run or loaded.
- **A file must say which version of the format it is,** and be one this logbook knows.
- **Limits:** 4 KB a line (longer lines are skipped without being loaded), 32 MB a file, 5,000
  files, 20 seconds an import. A file where more than half the lines fail is dropped whole.
- **Little is believed.** Times must carry their offset from UTC and be plausible; readings
  must be finite and in a believable range; anything else is skipped and counted.
- **Only checked values are stored,** never the lines as read. The exe path in a session file
  is never stored. The game's name is stored only if you tick that, cleaned to one plain line.
- **Nothing is skipped silently.** Each import ends with counts of what was read and what was
  not, and why.
- **A changed file is not read twice.** Once a session is imported, a file that differs from
  what was imported is refused.

What turning it on means for privacy: the logbook's data folder then also holds when games
were played, and their names if you chose that. Turning it off stops the importing; the
"Remove" buttons in the window delete what was copied.

## Reporting a problem

Please report security problems privately, not in a public issue: on the repository's
**Security** tab, choose **Report a vulnerability**.

Useful to include: what you did, what happened, what you expected, and the app's version (in
the window's title, or from `pclogbook --version`) or
commit. Please leave out your PC's name, serial numbers and anything else you wouldn't want
published; none of it is needed.

This is a personal project maintained in spare time. Reports are read, and fixes for real
problems come first, but there is no guaranteed response time.

## Supported versions

Only the latest version gets fixes.
