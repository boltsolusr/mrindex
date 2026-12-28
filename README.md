# Mr.index

A small, searchable catalog of all your disks, for **Windows and Linux**. Index a USB stick, external drive, CD or folder once,
put it back in its box, and still find every file on it later.

The user interface is available in English, Dutch and French. It follows the system language; you can change it in the menu.

![Mr.index](shared/splash.jpg)

**Manual:** [English](docs/MANUAL.md) | [Nederlands](docs/HANDLEIDING.md)

![Searching all disks at once](docs/linux.png)

![Updating an index](docs/indexing.png)

## Features

- One index file (`.mrindex`) per disk, saved automatically and interchangeable between Windows and Linux. Searching covers all of them at once
- Search as you type, with `*` and `?`, `"exact phrases"` and `-excluded` words. Words may match parent folders too:
  `holiday *.jpg` finds photos inside a folder called "Holiday"
- Filter by file type, size and disk
- Optionally indexes the contents of archives: `.zip`, and with [7-Zip](https://www.7-zip.org) installed also `.rar`, `.7z`, `.tar`, `.iso`, `.cab`...
  Per disk you choose whether to be asked for passwords or skip protected archives, and whether to skip read errors or decide each time.
  Passwords are kept in memory during indexing only and are never stored
- Remembers where you keep a disk ("box 3, basement") and tells you when a file is on a disk that is not connected
- Recognises a disk by its volume serial number, whatever its drive letter or mount point. Each partition is a disk of its own
- Update the index of one disk (F5) or of all connected disks (Shift+F5)
- Can index the system disk with administrator rights: Windows restarts the program elevated, Linux asks for your password (polkit)
- Light and dark theme
- Optional encryption (AES-256), so you can sync your indexes to a cloud folder. Opening them then takes three things: the index files,
  the key file and your password. The key file lives in its own folder; the program refuses to store it next to an index.
  Make a backup of the key file: there is no recovery
- A bar at the top of the window shows the selected disk, with play (update), pause and stop, and afterwards what was added, removed and changed. You can keep searching, and add more disks to the queue
- Marks an index as incomplete when parts of the disk could not be read, with a list of what is missing.
  If updating runs into new read errors, you choose whether to keep the old index
- CSV export
- No account, no network access, no background service

## Install

Download from the [Releases page](https://github.com/boltsolusr/mrindex/releases).

**Windows 10/11:** run `MrIndex.exe`; there is nothing to install. The file is not code-signed, so SmartScreen may warn you.

**Ubuntu 22.04 or newer, Zorin OS 17 or newer, Debian 12 or newer:**

    sudo apt install ./mrindex_*_all.deb

**Other Linux distributions:** install Python 3.10+, PyGObject, python-cryptography and GTK 4.6+, then run `python3 linux/mrindex` from this repository.

## Build

| | |
|---|---|
| Windows | `windows\bouw.bat` (uses the C# compiler that is part of Windows) |
| Linux package | `sh linux/build-deb.sh` |
| Tests | `python3 -m unittest discover tests` |

All texts for both versions are in `shared/strings.tsv`, one line per text and one column per language. The Dutch text is the key.

Pushing a tag such as `v1.9.6` makes GitHub Actions build both versions and publish them as a release.

`windows/src/app.res` (icon, manifest and version) is generated from `app.rc`; after changing that file, run
`windres app.rc -O res -o app.res`.

## Good to know

- Catalogs from before version 1.7 that hold several disks are split into one file per disk; the original is kept as `.bak`.
- Indexing as administrator on Linux does not look inside `.rar`, `.7z`, `.tar`... archives, only `.zip`.
- Compressed tar files (`.tar.gz`, `.tar.xz`...) are listed, but their contents are not indexed.
- On Ubuntu and Debian, reading `.rar` files also needs the package `7zip-rar` (or `p7zip-rar` on older versions).
- For file systems that Windows and Linux number differently (such as CD/DVD), a disk indexed on one system
  is not recognised as the same disk on the other. Searching works regardless.

The file format, including the encryption, is described in [docs/FORMAT.md](docs/FORMAT.md).

## Credits

Idea, design and testing by boltsolusr. Code written with [Claude](https://claude.ai) by Anthropic.

## License

[MIT](LICENSE)
