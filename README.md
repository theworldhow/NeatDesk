# NeatDesk

**A tidy folder in three clicks.** NeatDesk is a small app for **macOS and Windows** that sorts a messy Desktop, Downloads folder or project share into clearly named folders, and can put everything back with one click.

Created by Ashok Kumar Venkatesan.

![NeatDesk on macOS: every file, where it goes, and why](docs/images/preview-mac.png)

## Download

Get the latest version from the [**Releases**](../../releases/latest) page.

| Your computer | Download |
| --- | --- |
| Mac with Apple Silicon (M1, M2, M3, M4…) | `NeatDesk-1.0.0-mac-arm64.dmg` |
| Mac with an Intel processor | `NeatDesk-1.0.0-mac-x64.dmg` |
| Windows 10 or 11 (64-bit) | `NeatDesk-1.0.0.zip` |

Not sure which Mac you have? Apple menu  → **About This Mac**. "Chip: Apple M…" means Apple Silicon; "Processor: Intel" means Intel.

### Install on a Mac

1. Open the `.dmg` and drag **NeatDesk** into **Applications**.
2. The first time only: NeatDesk is free and not yet notarized by Apple, so macOS blocks the first launch. Open NeatDesk once, click **Done**, then go to **System Settings → Privacy & Security**, scroll down and click **Open Anyway** next to the NeatDesk message.
   Or run this once in Terminal:
   ```bash
   xattr -dr com.apple.quarantine /Applications/NeatDesk.app
   ```
3. When you choose Desktop, Documents or Downloads, macOS asks whether NeatDesk may access it. Click **Allow**.

Requires macOS 12 (Monterey) or later.

### Install on Windows

Unzip `NeatDesk-1.0.0.zip` and double-click `NeatDesk.exe`. There is nothing to install and .NET is not required. The app is not yet code-signed, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**.

## How it works

1. **Select Folder.** Point it at any folder you want to tidy. On a Mac you can also drop a folder onto the window.
2. **Analyze.** See the full plan first: where each file would go, and why. Nothing has moved yet.
3. **Organize.** One click files everything. **Undo** restores it exactly as it was.

## What makes it smart

- **Groups by subject, not just file type.** A document, a spreadsheet, a deck and an image about the same project land in one folder.
- **Keeps a series together.** Monthly status reports and versions of the same document stay in one place.
- **Keeps sensitive files apart.** Password and login files go to their own `Credentials` folder.
- **Knows your platform.** `.dmg`/`.pkg` and `.exe`/`.msi` go to Installers; Mac screenshots *and* screen recordings go to Screenshots; Keynote, Numbers and Pages files are recognised.
- **Explains every move.** The preview shows the reason for each file before you approve it.

## Built to be safe

- Preview before anything moves, and full undo for every run.
- Never overwrites a file and never deletes a file.
- Works offline. It reads file names only; no file contents are read and nothing leaves your computer.
- Refuses system locations: on macOS `/System`, `/Library`, `/Applications`, `~/Library`, your home folder itself and the top of any disk; on Windows `Windows`, `Program Files`, `ProgramData`, `AppData`, drive roots and the user profile root.
- Leaves hidden files, `.DS_Store`, system files and shortcuts (`.webloc`, `.lnk`, `.url`) alone.
- Only loose items at the top of the chosen folder move; your existing subfolders are left as they are.

Settings and history are stored per user in `~/Library/Application Support/NeatDesk` (Mac) or `%LocalAppData%\NeatDesk` (Windows).

## Build from source

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet build NeatDesk.sln
```

```bash
dotnet test NeatDesk.sln
```

Run the Mac app from source:

```bash
dotnet run --project src/NeatDesk.Mac
```

Build the Mac `.app` and `.dmg` files (on a Mac; output in `dist/`):

```bash
build/package-mac.sh 1.0.0
```

Build the Windows `NeatDesk.exe` (on Windows):

```powershell
dotnet publish src/NeatDesk.App -c Release -o dist
```

## Repository layout

| Path | What it holds |
| --- | --- |
| `src/NeatDesk.Core` | Cross-platform engine: scanning, classification, subject grouping, planning, safe moves, history and undo |
| `src/NeatDesk.Mac` | macOS app (Avalonia UI) |
| `src/NeatDesk.App` | Windows app (WPF) |
| `tests/NeatDesk.Core.Tests` | xUnit tests, run on macOS and Windows |
| `build/` | Mac packaging: `package-mac.sh`, `Info.plist`, icon |
| `docs/DESIGN.md` | Architecture and the grouping algorithm |
| `package/` | Quick-start guides that ship with a release |
| `video/` | Scripts that capture real screenshots and render the demo video |

## Technology

.NET 8, Avalonia (Mac), WPF (Windows), CommunityToolkit.Mvvm, SQLite for history, local JSON for settings and rules.

## Feedback

If a grouping looks wrong, [open an issue](../../issues) with a screenshot of the preview. Your examples make the next version better.

## License

[MIT](LICENSE) © 2026 Ashok Kumar Venkatesan
