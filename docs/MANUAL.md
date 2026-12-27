# Mr.index manual

[Nederlands](HANDLEIDING.md)

On Linux the menu is the **☰** button at the top right. On Windows the same items are in the **Catalog**, **Disk** and **Help** menus.

## Index a disk

1. Connect the disk or USB stick and click **Add disk...** (Ctrl+T).
2. Select the disk, or click **Choose just a folder...** to index a single folder.
3. Give it a name, and if you like a storage place such as "box 3, basement".
4. Click **Index**. You can now search the disk, also after disconnecting it.

Options in that window:

| Option | What it does |
|---|---|
| Index archives | also lists what is inside `.zip` files, and with 7-Zip installed `.rar`, `.7z`, `.tar`, `.iso`... This takes most of the time |
| If password-protected | ask for the password, or skip the archive |
| On read errors | skip and continue, or ask every time |
| Save in | where this index file goes. Every disk has its own file |

**System disk:** protected folders can only be read with administrator rights. On Linux, tick **Index as administrator**.
On Windows, click **Restart as administrator**.

## The bar at the top

The bar shows information about the selected disk. While indexing it shows the progress, and afterwards the result.

| Button | What it does |
|---|---|
| ▶ Update | reads the selected disk again. With "All disks" selected: every connected disk |
| ⏸ Pause / ▶ Resume | pauses between two folders |
| ⏹ | stops, and also clears the queue. The existing index stays as it was |

You can keep searching while it works. Disks that you add meanwhile are put in a queue.

Colours of the result: green is finished, orange is finished but incomplete, red is failed, grey is stopped by you.
After an update you also see how many files were added, removed and changed.

## Signs in the disk list

- **Green dot** (Windows: green disk icon): the disk is connected now.
- **Orange triangle**: the index is incomplete, because something could not be read. **Show read errors...** lists what.
  A damaged archive counts too, so it does not always mean that the disk itself is failing.

## Search

| Type | Finds |
|---|---|
| `holiday 2019` | both words, in the name or in a parent folder |
| `"my holiday"` | exactly this phrase |
| `holiday *.jpg` | `*` is anything, `?` is one character |
| `holiday -2019` | without 2019 in the name or folder |
| `box3 *.mkv` | disk name and storage place count too |

Next to the search box you can filter by type, size and disk.

## Update an index

Press **F5** for the selected disk, or **Shift+F5** for all connected disks.

A disk is recognised by the serial number of its partition, so a different drive letter or USB port does not matter.
If you formatted the disk or copied it to a new one, that number has changed: press F5 and choose **Locate...**

If an update runs into new read errors, Mr.index asks which index you want to keep. Keep the old one if the disk is failing.

## Where everything is stored

Indexes are saved automatically, by default in the folder `Mr.index` in your documents. You can change that folder in **Settings...**
Each save keeps the previous version next to it as `.bak`. The files work on Windows and Linux alike.

Program settings are in `~/.config/mrindex` (Linux) or `%APPDATA%\Mr.index` (Windows). Uninstalling does not remove your indexes.

## Encryption

With **Encryption...** all your indexes are encrypted with one key file and a password. To open them you need three things:
the index files, the key file and the password.

- **Without encryption an index is only compressed.** It looks unreadable in a text editor, but anyone can open it with Mr.index.
- You set this up once. It covers all existing indexes and every new one.
- **Make a backup of the key file, and remember the password.** Without them nobody can open the indexes any more.
- If you skip the password at startup, your indexes are listed with a lock. You cannot see their contents or search them until you click **Unlock**.
- Keep the key file out of the cloud folder where your indexes are. Mr.index refuses to store both in the same place.
- Only the indexes are encrypted, not the files on your disks.

## Language and theme

Both are in the menu, under **Language** and **Theme**. By default they follow your system.

## Keys

| Key | |
|---|---|
| Ctrl+T | add a disk |
| Ctrl+F | search |
| Esc | clear the search |
| F5 / Shift+F5 | update the selected disk / all connected disks |
| F2 | properties: name, storage place and options |
| Ctrl+O | open an index file from another folder |
| Ctrl+E | export the list to CSV |
| F1 | search tips |
