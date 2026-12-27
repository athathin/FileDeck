<p align="center"><img src="docs/icon.png" width="96" alt=""></p>
<h1 align="center">FileDeck</h1>
<p align="center"><b>Your files, faster.</b></p>
<p align="center">
  <a href="https://github.com/athathin/FileDeck/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/athathin/FileDeck?label=release&color=7C5CFF"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-2B2F3A">
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/github/license/athathin/FileDeck?color=2B2F3A"></a>
</p>
<p align="center">
  <a href="https://github.com/athathin/FileDeck/releases/latest/download/FileDeck-win-x64.exe"><b>Download FileDeck</b></a> ·
  <a href="https://github.com/athathin/FileDeck/releases">All releases</a> ·
  <a href="#build-from-source">Build from source</a> ·
  <a href="https://github.com/athathin/AppDeck#the-deck-apps">The Deck apps</a>
</p>

![FileDeck](docs/screenshots/tiles.png)

FileDeck is a file manager with what File Explorer lacks: tabs that stay in order, two folders side by side, a search that uses the whole processor, archives that open like folders, and copies that go on where they stopped. File Explorer stays where it is; FileDeck can take over the folders other programs open, if you want.

## Show, Don't Tell

| Feature | Preview |
| :-- | :-- |
| **Pictures and folders**<br>Large tiles with thumbnails, details at the side, drives and pinned folders on the left. | <a href="docs/screenshots/tiles.png"><img src="docs/screenshots/tiles.png" width="460" alt="Pictures and folders"></a> |
| **Details and preview**<br>How large folders are, and a preview of pictures, text, PDF, music and films. | <a href="docs/screenshots/preview.png"><img src="docs/screenshots/preview.png" width="460" alt="Details and preview"></a> |
| **Two folders side by side**<br>Copy or move across with a key, or compare the two and bring one up to date. | <a href="docs/screenshots/two.png"><img src="docs/screenshots/two.png" width="460" alt="Two folders side by side"></a> |
| **Archives like folders**<br>Look into .zip, .7z, .rar and more, search them, and drag files out. | <a href="docs/screenshots/archive.png"><img src="docs/screenshots/archive.png" width="460" alt="Archives like folders"></a> |

## Everything it does

- **Tabs and two sides**, workspaces to bring back, and a **shelf** to collect files from several folders.
- **Search** below a folder or on the whole PC, with filters for kind, date, size and the text inside. With [BarDeck](https://github.com/athathin/BarDeck) its list of files answers at once.
- **Copying, moving and deleting** on several threads, with time left, pause and stop. Copies that were cut short **go on where they stopped**; copies to USB sticks are **read back and compared**.
- **Undo and redo**, renaming many files at once, new files from templates, pasting a picture or text as a file.
- **Compare two folders** (F8): update one side, both, or make an exact copy. **Find duplicates**: one of each always stays.
- **Preview** (Alt+P) and **quick look** (Space) for pictures, text, PDF, Office documents, music and films.
- **Colours** for files and folders, and a page for each colour.
- **Recycle Bin, phones, network and libraries** open in FileDeck itself; **Eject** beside each stick.
- **Right-click menu** in the same look, with the lines of other programs; Shift+F10 has the full one of Windows.
- **Every command by name**: Ctrl+Shift+P.

## Downloads

- [**FileDeck-win-x64.exe**](https://github.com/athathin/FileDeck/releases/latest/download/FileDeck-win-x64.exe): the latest version for 64-bit Windows 10 and 11.
  One file, nothing to install first (.NET is built in). Put it in a folder of its own and start it.
- [All releases and their notes](https://github.com/athathin/FileDeck/releases).
- Windows may say it "protected your PC" the first time, because the file isn't signed with a paid certificate: choose **More info › Run anyway**.

## Updates

FileDeck keeps itself up to date from this page's releases (**Settings › System**, on by default): when it starts, and once a day while it is open, it looks for the latest release and installs it. A new version that fails to start is swapped back for the one before. After an update the **release notes** show what changed, once (*Don't show again* turns that off; Settings shows them any time). [Report a bug, request a feature, or share a thought](https://github.com/athathin/FileDeck/issues/new/choose).

## Removing it

Use **Settings › System › Uninstall FileDeck…**, or AppDeck. Don't just delete the file while **Open them in FileDeck and not in File Explorer** is on: Windows would go on sending folders to a program that is gone, and they wouldn't open. If that happened, put FileDeck.exe back in any folder, start it once, and turn the switch off.

## Build from source

With the [.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/athathin/FileDeck
cd FileDeck
dotnet publish FileDeck/FileDeck.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out
```

Releases are built and signed on the developer's PC. The app only installs an update with that signature (`<file>.sig`, checked in `Signing.cs`), whoever put it on GitHub.

## The Deck apps

FileDeck is one of the Deck apps: small Windows (and Android) apps that work offline, in the same look. [AppDeck](https://github.com/athathin/AppDeck) installs and updates all of them.

| | App | What it's for |
| :-: | :-- | :-- |
| <img src="https://raw.githubusercontent.com/athathin/AppDeck/main/docs/icon.png" width="32" alt=""> | [AppDeck](https://github.com/athathin/AppDeck) | One place for all the Deck apps: open, install, update and remove them, PC and phone. |
| <img src="https://raw.githubusercontent.com/athathin/BarDeck/main/docs/icon.png" width="32" alt=""> | [BarDeck](https://github.com/athathin/BarDeck) | A floating bar in place of the Windows 11 taskbar, with its own Start, search, Alt+Tab and quick settings. |
| <img src="https://raw.githubusercontent.com/athathin/ChatDeck/main/docs/icon.png" width="32" alt=""> | [ChatDeck](https://github.com/athathin/ChatDeck) | Offline AI chat on your own PC (Ollama), with a Code mode and a memory. |
| <img src="https://raw.githubusercontent.com/athathin/CleanDeck/main/docs/icon.png" width="32" alt=""> | [CleanDeck](https://github.com/athathin/CleanDeck) | Uninstaller that also removes the leftovers, with a backup of everything it removes. |
| <img src="https://raw.githubusercontent.com/athathin/DiskDeck/main/docs/icon.png" width="32" alt=""> | [DiskDeck](https://github.com/athathin/DiskDeck) | Shows what fills your drives as a map of blocks, with clean-up and duplicates. |
| <img src="https://raw.githubusercontent.com/athathin/FileDeck/main/docs/icon.png" width="32" alt=""> | **FileDeck** | File manager with tabs, two folders side by side, instant search, previews and fast copying. |
| <img src="https://raw.githubusercontent.com/athathin/GameDeck/main/GameDeck/Assets/icon.png" width="32" alt=""> | [GameDeck](https://github.com/athathin/GameDeck) · [for Android](https://github.com/athathin/GameDeck-Android) | Every PC game launcher in one library, with a controller-driven Big Picture mode. |
| <img src="https://raw.githubusercontent.com/athathin/MusicDeck/main/docs/icon.png" width="32" alt=""> | [MusicDeck](https://github.com/athathin/MusicDeck) · [for Android](https://github.com/athathin/MusicDeck-Android) | Music player for your own files, plus streaming from YouTube, SoundCloud and Bandcamp. |
| <img src="https://raw.githubusercontent.com/athathin/NetDeck/main/docs/icon.png" width="32" alt=""> | [NetDeck](https://github.com/athathin/NetDeck) | The devices on your network, watched from the tray, with alerts, health and tools. |
| <img src="https://raw.githubusercontent.com/athathin/PackDeck/main/docs/icon.png" width="32" alt=""> | [PackDeck](https://github.com/athathin/PackDeck) | Archive tool on 7-Zip: open, extract and create .zip, .7z, .rar and more from the right-click menu. |
| <img src="https://raw.githubusercontent.com/athathin/PlanDeck/main/docs/icon.png" width="32" alt=""> | [PlanDeck](https://github.com/athathin/PlanDeck) · [for Android](https://github.com/athathin/PlanDeck-Android) | Notes, tasks, calendar and reminders, with desktop sticky notes and a phone app. |
| <img src="https://raw.githubusercontent.com/athathin/SenseDeck/main/docs/icon.png" width="32" alt=""> | [SenseDeck](https://github.com/athathin/SenseDeck) | Hardware monitor: temperatures, loads, fans, battery and drive health, with history and alerts. |
| <img src="https://raw.githubusercontent.com/athathin/SpecDeck/main/docs/icon.png" width="32" alt=""> | [SpecDeck](https://github.com/athathin/SpecDeck) | Everything that's in your PC, part by part, with upgrade advice and reports that are safe to share. |
| <img src="https://raw.githubusercontent.com/athathin/SyncDeck/main/docs/icon.png" width="32" alt=""> | [SyncDeck](https://github.com/athathin/SyncDeck) · [for Android](https://github.com/athathin/SyncDeck-Android) | Keeps folders in step between your PC and phone over Wi-Fi, plus phone notifications and calls on the PC. |
| <img src="https://raw.githubusercontent.com/athathin/TapDeck/main/docs/icon.png" width="32" alt=""> | [TapDeck](https://github.com/athathin/TapDeck) · [for Android](https://github.com/athathin/TapDeck-Android) | Turns your phone into a button panel for your PC: programs, games, keys and more, one tap each. |
| <img src="https://raw.githubusercontent.com/athathin/TidyDeck/main/docs/icon.png" width="32" alt=""> | [TidyDeck](https://github.com/athathin/TidyDeck) | Boxes on your desktop that keep its files and shortcuts in order. |

## License

[MIT](LICENSE) for FileDeck. Copyright (c) 2026 athathin. 7-Zip's engine (`7z.dll` in `FileDeck/Native`) is by Igor Pavlov under the GNU LGPL with the unRAR restriction: see [its license](FileDeck/Native/7-Zip%20License.txt). It is used through [SevenZipSharp](https://github.com/squid-box/SevenZipSharp) (LGPL-3.0).
