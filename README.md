# PlaylistRepath

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/yotam1001)

Repair local M3U playlists after moving a music or video library. PlaylistRepath scans a folder you choose, previews proposed replacements, and exports new playlists. It does not alter your original playlists or media files.

**[Download the latest Windows release](https://github.com/yotam1001/playlist-repath/releases/latest)** · **[Product page](https://yotam1001.github.io/playlist-repath/)**

## Why

Moving a library to a new drive or computer can leave playlist entries pointing at old paths. A [June 2026 MusicBee user](https://www.reddit.com/r/musicbee/comments/1uc05v9/having_trouble_importing_playlists_to_other_laptop/) reported that their exported playlists still referenced the old drive; in [September 2026](https://www.reddit.com/r/musicbee/comments/1wpq90y/any_options_for_bulk_locating_missing_files_from/), another user asked how to repair many entries after a drive crash changed the folder structure. [listFix](https://github.com/Borewit/listFix) and MusicBee's relink command already address parts of this problem. PlaylistRepath focuses on a short, reviewable path from M3U files to repaired copies.

## Use

1. Download `PlaylistRepath-win-x64.zip` from the latest release and extract it.
2. Run `PlaylistRepath.exe` on Windows 10 or 11 (64-bit). No installer or separate .NET installation is needed.
3. Choose one or more `.m3u` or `.m3u8` playlists and the folder containing the media files.
4. Select **Scan and preview**. Check the proposed files. A unique match of at least two trailing path parts is selected by default; a filename-only match requires your review. Double-click a row to choose among candidates.
5. Select **Export repaired copies** and choose an output folder. The app creates new files named `*.repaired.m3u` or `*.repaired.m3u8`; it never overwrites an existing file.

The exported paths are relative to the output playlist when the files are on the same drive. Keep the exported playlists in a stable location relative to the media folder. The app does not move, delete, rename, or hash media files.

## How matching works

PlaylistRepath first checks whether each local entry already resolves. For a broken entry, it looks for files with the same filename under the chosen media folder and ranks candidates by matching path components from the end. A single best match with at least two matching trailing parts is preselected. Filename-only matches and ties are left for review. Entries with no match remain unchanged in the exported copy. Network URLs and `#` metadata lines remain unchanged.

The preview is a suggestion, not proof that two recordings are identical. Check proposed matches before exporting, especially when albums contain alternate editions or repeated filenames. The app does not repair renamed files or proprietary MusicBee `.mbp` files.

## Privacy and limits

- The app works offline. It reads playlist contents and file names beneath the selected media folder; it does not read media content or contact a server.
- Exported playlists can contain local folder names and unresolved old paths. Review them before sharing.
- It accepts UTF-8, UTF-8 with BOM, and UTF-16 with BOM. For other byte sequences it preserves bytes through a Latin-1 fallback, but non-Latin path names from legacy code pages may not match correctly.
- Scanning a very large media tree may take time. The scan can be canceled.
- The binary is not code-signed, so Windows may display a reputation warning. The release includes `SHA256SUMS` for download verification.

## Build and verify

Requires .NET SDK 10:

```powershell
dotnet run --project tests/PlaylistRepath.Tests/PlaylistRepath.Tests.csproj -c Release
dotnet build src/PlaylistRepath.App/PlaylistRepath.App.csproj -c Release
dotnet publish src/PlaylistRepath.App/PlaylistRepath.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist/win-x64
```

The fixture checks path ranking, ambiguous and missing entries, manual approval, stream preservation, BOM and line endings, and that originals are not modified or overwritten. See [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).

MIT licensed. Copyright © 2026 yotam1001.
