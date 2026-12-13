# Owl AI — Stealth Windows Meeting & Interview Copilot

Owl AI is a native Windows 10/11 desktop overlay inspired by Parakeet AI. It stays **invisible during screen sharing**, listens directly to your **meeting audio** (via Windows WASAPI Loopback), captures & analyzes your **screen** with AI vision, detects questions automatically, and renders **interactive AI answer cards**.

## Key Features

- **Screen-Share Invisible (`WDA_EXCLUDEFROMCAPTURE`)**: Uses Win32 `SetWindowDisplayAffinity` so both the main HUD and Settings window are excluded from Zoom, Google Meet, Microsoft Teams, Discord, OBS, and Snipping Tool captures while remaining visible on your physical display.
- **6-Part Screen Grid Positioning**: Click **Grid 6** in the header (or press `Ctrl + Alt + 1..6`) to snap Owl AI cleanly into any of the 6 screen zones (`Top-Left`, `Top-Center`, `Top-Right`, `Bottom-Left`, `Bottom-Center`, `Bottom-Right`).
- **Analyze Screen (`Scan Screen` / `Ctrl + Shift + A`)**: Captures the screen (with Owl AI automatically excluded) and sends it to a vision-capable AI model (Gemini, OpenAI, OpenRouter, Groq Vision, or Ollama Vision) to solve coding problems, quizzes, diagrams, or errors.
- **Live Meeting Audio & Auto-Answer**:
  - Captures system audio (`[Meeting]`) via Windows WASAPI Loopback + optional microphone (`[You]`).
  - Supports **SmartQuestions** mode (auto-triggers on detected questions/prompts) and **AllMeetingSpeech** mode (auto-triggers on every spoken phrase), plus optional **Auto-Answer on Mic** for solo testing.
- **Interactive Answer Cards**:
  - Formatted headings, bold highlights, clickable bullet points (1-click copy), and fenced code blocks with built-in **Copy Code** buttons.
  - Per-card controls: **Collapse/Expand**, **Pin to Top**, **Select Raw Text**, **Copy**, **Shorter**, **Deeper**, **Code**, **Retry**, **Inline Follow-up**, and **Dismiss**.

## Global Hotkeys

| Shortcut | Action |
|---|---|
| `Ctrl + Shift + A` | Capture & Analyze Screen with AI Vision |
| `Ctrl + Shift + Space` | Answer latest meeting context immediately |
| `Ctrl + Shift + L` | Start / Pause listening to meeting audio |
| `Ctrl + Shift + H` | Hide / Show overlay (panic toggle) |
| `Ctrl + Shift + T` | Toggle Ghost Click-Through mode |
| `Ctrl + Shift + S` | Toggle Screen-Share Capture Exclusion |
| `Ctrl + Alt + 1..6` | Snap window to 6-zone screen grid |

## Subscription Backend & Web Portal (Managed Cloud AI)

Owl AI runs in **Managed Cloud Subscription** mode by default (no personal AI API keys required by end users):

1. **Configure & Start the Backend (`backend/`, port `4000`)**:
   ```powershell
   Copy-Item backend\.env.example backend\.env
   # Add your GEMINI_API_KEY / GROQ_API_KEY / OPENAI_API_KEY and JWT_SECRET in backend\.env
   node backend/src/index.js
   ```
   - Default Admin account seeded on first run: `admin@owlai.local` / `Admin@123456` (configurable via `ADMIN_EMAIL` / `ADMIN_PASSWORD`).
   - Plans seeded in SQLite (`backend/data/owlai.db`): `free` (14-day trial), `pro`, `enterprise`.

2. **Start the Separate Web Portal (`frontend/`, port `5173`)**:
   ```powershell
   node frontend/server.js
   ```
   Open `http://localhost:5173` for:
   - User Sign Up / Sign In, Plan & Monthly Quota Dashboard, License Key Activation
   - **Admin Console** (manage user subscriptions & generate `OWL-PRO-...` license keys)
   - **Windows & macOS Installer Downloads**

## Install on Windows

Run the GUI installer at `dist\Setup\OwlAI-Setup.exe` (or extract `dist\OwlAI-Windows-Setup.zip` on another Windows PC with [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/)):

- Installs per-user to `%LocalAppData%\Programs\OwlAI` (no Administrator prompt needed)
- Creates **Desktop** and **Start Menu** shortcuts with the Owl AI icon
- Optional **Run at Windows startup**
- Registers **Owl AI** in **Windows Settings → Apps → Installed Apps** with a built-in GUI uninstaller

To rebuild the Windows installer from source:

```powershell
.\installer\Build-Installer.ps1
```

## Install / Build on macOS (`.dmg` & `.pkg`)

The native macOS version (`macOS 13+`, Universal Apple Silicon + Intel) lives in `macos/OwlAI-Mac/`:

- **Screen-Share Stealth**: `NSWindow.sharingType = .none` + `.accessory` Dock/Switcher hiding
- **System Meeting Audio**: Native `ScreenCaptureKit` audio loopback (no virtual audio driver needed) + `AVAudioEngine` mic
- **Analyze Screen**: `SCScreenshotManager` capture excluding Owl AI + AI Vision streaming
- **Global Hotkeys**: `Cmd+Shift+A` (Scan Screen), `Cmd+Shift+Space` (Answer), `Cmd+Shift+L` (Listen), `Cmd+Shift+H` (Hide), `Cmd+Shift+T` (Ghost), `Cmd+Opt+1..6` (6-Zone Grid)

Build the `.app`, `.dmg`, and `.pkg` installers on any Mac (Xcode Command Line Tools required):

```bash
cd macos/OwlAI-Mac
swift test
chmod +x scripts/build-dmg.sh
./scripts/build-dmg.sh
```

Outputs are created at:
- `dist/macos/Owl AI.app`
- `dist/macos/OwlAI-macOS.dmg`
- `dist/macos/OwlAI-macOS.pkg`

Or run the included GitHub Actions workflow (`.github/workflows/build-macos-dmg.yml`) on `macos-15` to download `OwlAI-macOS.dmg` and `OwlAI-macOS.pkg` without a local Mac.

## Build & Run from Source (Windows)

Requires [.NET 9 Desktop Runtime / SDK](https://dotnet.microsoft.com/) on Windows 10 (2004+) or Windows 11.

```powershell
dotnet build OwlAI.sln -c Release
dotnet run --project src/OwlAI/OwlAI.csproj -c Release
```

Or launch the compiled executable directly:
`src\OwlAI\bin\Release\net9.0-windows\OwlAI.exe`

## Run Tests

```powershell
dotnet run --project tests/OwlAI.Tests/OwlAI.Tests.csproj -c Release
```
