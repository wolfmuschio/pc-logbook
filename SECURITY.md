# Security

## What the app is allowed to do

PC logbook is built to be easy to trust, and the list of what it does is short on purpose:

- **Reads:** Windows' System and device-setup event logs, a few registry keys (BIOS, motherboard,
  processor, Windows build, display driver versions), the firmware's memory table, and each
  disk's model and size.
- **Writes:** its own data folder (`%LOCALAPPDATA%\PcLogbook`, or the one given with `--data`),
  files you export to a place you choose, and, only if you run `--signin on`, one value under
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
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
