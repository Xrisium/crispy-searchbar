Read this in other languages: [简体中文](README.md), **English**

<br>
<div align="center">
  <img src="assets/icon/crispy-searchbar-256x.png" width="20%">
</div>
<br>

# Crispy Searchbar

A lightweight, modern and fast global search bar for Windows. Built with C# and Avalonia UI, it is designed around fast response, low background resource usage, and clean separation between search modes.

This project has **no** intention of becoming an integrated or all-in-one search tool. It is aimed at users who have a clear search or query intent and do not want to be distracted by irrelevant search results.

## Features

<br>
<div align="center">
  <img src="assets/preview.png" width="80%">
</div>
<br>

- **Quick summon**: stays resident in the system tray; press the hotkey (default `Alt+Space`) to bring up the search bar instantly.
- **Launch at sign-in**: optionally start automatically after signing in to Windows and stay quietly in the system tray.
- **Full-screen friendly**: by default the global shortcut stays inactive while the foreground app is full-screen, so games and videos are not interrupted; clicking the tray icon still opens the search bar.
- **Tab** keeps the query and moves to the next mode. **Shift+Tab** moves back. Hold the mode key or click the mode label to open the wheel. Navigate with the arrow keys or mouse wheel. Release the held key, press Enter or click to confirm. Esc cancels.
- **Settings → Shortcuts** lets you assign optional global shortcuts for Web, Wikipedia, DeepSeek and Dictionary. Disabling a mode releases its shortcut. The tray menu shows which shortcut remains active after a conflict and offers a shortcut editor.
- **Customizable modes**: users can enable or disable any search mode at any time from the settings panel, and drag modes to reorder them in the switcher wheel.
- **Settings → Appearance** lets you choose the primary display (default), the foreground window’s display or the pointer’s display. Offsets apply relative to the center of its work area. Popups open upward on the lower half of the screen.
- **Follow System Theme**: Supports light/dark modes and can automatically switch according to the system theme.

## Supported search modes

- **Web search**: search your input with the preconfigured search engine in the default browser. Supports [Baidu](https://www.baidu.com), [Google](https://www.google.com/) and [Bing](https://www.bing.com/).
- **Wikipedia**: look up your input on [Wikipedia](https://en.wikipedia.org/); the Wikipedia language follows the UI language automatically.
- **Ask DeepSeek**: ask your question in the [DeepSeek web app](https://chat.deepseek.com/) using the default browser. Requires a DeepSeek account and signing in beforehand in the browser.
- **Dictionary**: English–Chinese and Chinese–English word lookup with real-time candidates as you type. Lookups run offline using [CC-CEDICT](https://www.mdbg.net/chinese/dictionary?page=cedict) (Chinese → English) and [ECDICT](https://github.com/skywind3000/ECDICT) (English → Chinese). The offline dictionary data ships with the app itself (embedded inside the executable), so no separate download is needed. You can download third-party dictionary sources yourself and configure them; the following dictionary formats are supported: `.txt` (CC-CEDICT text, or generic lines of "headword + tab + definition"), `.csv`, `.gz`/`.zip` archives, and [StarDict](https://en.wikipedia.org/wiki/StarDict) dictionaries (`.ifo`, with `.idx` and `.dict`/`.dict.dz` of the same base name beside it). The parsing direction is decided by whether you point it at the Chinese–English or the English–Chinese setting. The current version does not support dictionaries in additional languages yet.

### Dictionary tips

- Press Enter while results are loading to open the first match when it arrives. Editing the query, switching modes or hiding the bar cancels the request. Esc returns from an entry to the selected row. A second Esc hides the bar if enabled.
- Select and copy definitions, headwords and phonetic transcriptions. Click a word form to look it up, for instance to jump from `went` to `go`. Click a spelling suggestion to apply it.
- Save favorites from the detail view and clear the query to browse them. Optional history is off by default. Enable it in **Settings → Dictionary** to keep up to 50 recently opened headwords. Clear history from the empty search view or disable it to remove history and keep favorites. Both live in `%LOCALAPPDATA%\CrispySearchbar\dictionary-notebook.json`.
- Each dictionary becomes available as soon as its background load finishes. Changing a dictionary path only reloads that direction. Disabling Dictionary or Emoji releases its index.

### Emoji mode

**Win+.** opens Emoji temporarily and restores your previous mode on hide. Choosing a mode using Tab or the wheel keeps that mode selected.

Choose List (default) or Grid under Settings → Appearance → Emoji candidate style. Grid browses all Emoji in nine categories plus Recent. Typing turns Recent into Results and selects it automatically; other categories show only matching results. With no history, the grid opens Smileys. Use ←/→ to move between Emoji, ↑/↓ to move by row, and Alt+←/→ to switch categories.

Press **Win+.** or switch modes with Tab. Search in English, Chinese, full pinyin or initials (for example `smile`, `weixiao`, `wx`, `dianzan`, `dz`), with limited typo tolerance. Select with ↑/↓ and insert with Enter or a click. Enable “Keep Emoji panel open after inserting” for repeated input.

- `Alt+↓` opens skin-tone variants; Enter confirms and Esc returns. The default tone is configurable.
- Place the caret in the destination before opening the picker. Enter waits for the current search. Changing the query or switching modes cancels that request.
- Normal insertion leaves the clipboard unchanged. If the original window closes or focus moves, reopen the picker at the intended location. For applications that restrict external input, use `Ctrl+Shift+C` to copy and then paste.
- Usage history lives in `%LOCALAPPDATA%\CrispySearchbar\emoji-history.json`; queries and target windows are never recorded.
- Unicode Emoji 17.0, CLDR 48 and Twemoji 17.0.3 are embedded for offline use. Destination applications choose their own rendering.
- To regenerate data, install the pinned tool with `python -m pip install --require-hashes -r scripts/emoji-requirements.txt`, then run `python scripts/generate-emoji.py`. Sources and hashes are pinned in `scripts/emoji-sources.lock.json`; output metadata is in `scripts/emoji-manifest.json`. Use `--refresh-lock` only for intentional source updates.

## Requirements

- Windows 10 x64

## Installation and usage

This app is designed as a self-contained, portable single `.exe` file. Download it, drop it into any directory and double-click to run — no additional installation steps are required.

Settings live in `%APPDATA%\CrispySearchbar\settings.json`. No configuration or history files are created beside the executable. Legacy settings are migrated automatically and archived in the configuration directory’s `backups` folder before removal.

## Building and manual review

The [performance report (Chinese)](docs/dictionary-performance.md) covers memory, preload time, warm activation and dictionary searches, with instructions for repeating the comparison.

Install the .NET 10 SDK, PowerShell 7 and Git, then run from the repository root:

```powershell
dotnet test CrispySearchbar.sln
pwsh ./scripts/publish-portable.ps1
```

The publish script produces the current release format: a self-contained win-x64 Portable executable.
By default it writes to `artifacts/<current HEAD short commit>/crispy-searchbar-{version}-win-x64.exe`
(for example, `artifacts/086697c/crispy-searchbar-0.1.0-win-x64.exe`) and prints its size and SHA-256.
The version comes from the project file unless overridden with `-Version`. `-OutputDirectory` overrides the final output directory; relative paths resolve from the repository root.

Every completed task, including documentation or configuration changes, must produce the latest application for manual review.
When files change, complete the relevant checks and create a local commit before publishing against the final HEAD; a development build or tests alone do not replace publishing.
The script builds the current working tree and does not commit or check out HEAD automatically; review artifacts should correspond to committed code.
Run the executable in the matching commit directory to review it. `artifacts/` is ignored by Git and must not be committed.

## Repository layout

```text
src/CrispySearchbar/           Avalonia UI app (window, tray, Windows hotkey)
src/CrispySearchbar.Core/      Platform-independent core (settings, modes, URL building, dictionary index)
tests/CrispySearchbar.Core.Tests/  Unit tests for the core logic
licenses/                      Centralized full texts of third-party licenses
assets/icon/                   App icon source PNG and multi-size ICO assets
locales/                       Per-language UI translations (see locales/README.md)
data/cc-cedict/                Bundled CC-CEDICT data (gzip, packaged into the app as an embedded resource)
data/ecdict/                   Bundled ECDICT data (gzip, packaged into the app as an embedded resource)
scripts/publish-portable.ps1   Portable single-file publish script
```

## License

The project code is licensed under the [MIT License](LICENSE);

Third-party dependency and dictionary data licenses are summarized in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md);

Full texts are centralized under `licenses/`.
