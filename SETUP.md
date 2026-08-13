# AskAnythingAI — Setup Guide

A detailed, step-by-step walkthrough for getting AskAnythingAI running from a
fresh clone. For a quick overview see [README.md](README.md); this document
goes deeper on each step and includes troubleshooting for the most common
setup issues.

## Table of contents

1. [Prerequisites](#1-prerequisites)
2. [Get your API keys](#2-get-your-api-keys)
3. [Clone and build](#3-clone-and-build)
4. [First run](#4-first-run)
5. [Configure Settings](#5-configure-settings)
6. [Choose an input device](#6-choose-an-input-device)
7. [Run your first session](#7-run-your-first-session)
8. [Troubleshooting](#8-troubleshooting)
9. [Resetting / uninstalling](#9-resetting--uninstalling)

---

## 1. Prerequisites

| Requirement | Notes |
|---|---|
| **Windows 10 (version 2004+) or Windows 11** | Required for the overlay's screen-capture exclusion (`SetWindowDisplayAffinity`). The app will still build and run on older Windows 10 builds, but the overlay will be visible in screen shares. |
| **.NET 8 SDK** | Not just the runtime — you need the SDK to build. |
| **Visual Studio 2022 (17.8+)** *or* the `dotnet` CLI | Either works; steps below cover both. |
| **A working audio output device** | The app captures *playback* audio (what a device outputs), not a microphone — see [step 6](#6-choose-an-input-device). |

### Installing the .NET 8 SDK

1. Download it from https://dotnet.microsoft.com/download/dotnet/8.0 (choose the **SDK**, not just the runtime).
2. Run the installer.
3. Verify it installed correctly by opening a terminal (PowerShell, Command Prompt, or the VS Developer terminal) and running:

   ```powershell
   dotnet --version
   ```

   You should see `8.x.x`. If the command isn't recognized, restart your terminal (and your machine, if it's still not found) so the updated `PATH` takes effect.

### Visual Studio (optional but recommended)

If you'd rather use the CLI exclusively, skip this — everything in this guide has a `dotnet` CLI equivalent. Otherwise:

1. Install [Visual Studio 2022 Community](https://visualstudio.microsoft.com/vs/community/) (free) or higher.
2. In the installer, make sure the **".NET desktop development"** workload is checked.

---

## 2. Get your API keys

You need **two** keys at minimum: Deepgram (transcription) and **one** LLM provider (Anthropic, Gemini, or OpenAI).

### Deepgram (required)

1. Go to https://console.deepgram.com/signup and create an account (they offer free trial credit).
2. Once logged in, go to **API Keys** in the left sidebar.
3. Click **Create a New API Key**, give it a name, and copy the key immediately — it's only shown once.

### Anthropic Claude (pick one LLM provider)

1. Go to https://console.anthropic.com/ and create an account.
2. Go to **API Keys** and click **Create Key**.
3. Copy the key (starts with `sk-ant-`).
4. Note: Anthropic requires a funded account (no free tier) to make API calls — add a payment method under **Billing** first.

### Google Gemini (pick one LLM provider)

1. Go to https://aistudio.google.com/apikey.
2. Sign in with a Google account and click **Create API key**.
3. Copy the key.

### OpenAI (pick one LLM provider)

1. Go to https://platform.openai.com/api-keys and sign in.
2. Click **Create new secret key**, copy it immediately.
3. Go to **Settings → Billing** and add a payment method — a 429 error with `insufficient_quota` means no billing is set up (this is the single most common OpenAI setup issue; see [Troubleshooting](#8-troubleshooting)).

> Keep all of these somewhere safe temporarily (a password manager, not a text file) — you'll paste them into the app's Settings dialog in step 5, after which they're encrypted at rest and you won't need the plaintext copies again unless a key is revoked/rotated.

---

## 3. Clone and build

```bash
git clone https://github.com/<your-username>/AskAnythingAI.git
cd AskAnythingAI
dotnet restore
dotnet build
```

If `dotnet restore` fails on `UglyToad.PdfPig`, check `src/AskAnythingAI.Core/AskAnythingAI.Core.csproj` — if the version there points at a custom/private package build, you'll need that package source added to your NuGet config (`nuget.exe sources add ...` or via Visual Studio's **Tools → NuGet Package Manager → Package Sources**). Otherwise pin it back to a public release version from https://www.nuget.org/packages/UglyToad.PdfPig.

**Using Visual Studio instead:** open `AskAnythingAI.sln`, let it restore NuGet packages automatically (or right-click the solution → **Restore NuGet Packages**), then **Build → Build Solution** (Ctrl+Shift+B).

---

## 4. First run

```bash
dotnet run --project src/AskAnythingAI.App
```

Or in Visual Studio: make sure **AskAnythingAI.App** is set as the startup project (right-click it → **Set as Startup Project**), then press **F5**.

A small dark overlay panel should appear in the top-left corner of your screen with **Start / Stop / Answer / ⚙ / ✕** buttons, an input-device dropdown, and empty "Question:" / "Answer:" panes. You can drag it anywhere by clicking and holding on the panel background.

If nothing appears, check your taskbar/other monitors — `ShowInTaskbar` is off by design (it's meant to stay unobtrusive), so if it opened off-screen you won't see an icon to click. Deleting `%AppData%\AskAnythingAI\settings.dat` resets its saved position (see [step 9](#9-resetting--uninstalling)).

---

## 5. Configure Settings

Click **⚙** on the overlay. Fill in:

1. **LLM Provider** — pick Anthropic, Gemini, or OpenAI.
2. **API key** for that provider (paste into the corresponding password field).
3. **Model** (optional) — defaults are pre-filled (`claude-sonnet-4-6`, `gemini-2.5-flash`, `gpt-4o`); change only if you want a specific model version.
4. **Deepgram API key** — required regardless of which LLM you picked.
5. **Resume / Job description** (optional) — click **Load Resume** / **Load Job Description** and pick a `.pdf`, `.docx`, or `.txt` file. The extracted text is saved and injected into every answer's context.
6. **Overlay opacity** — adjust to taste.

Click **Save**. Settings are written to `%AppData%\AskAnythingAI\settings.dat`, encrypted with Windows DPAPI (tied to your Windows user account — the file won't decrypt if copied to another machine or user profile).

---

## 6. Choose an input device

The dropdown on the overlay lists **playback (output) devices** — speakers, headphones, virtual audio devices — not microphones. This is intentional: the app uses **WASAPI loopback capture**, which records whatever a playback device is *outputting*, so it can transcribe the other side of a call (or any audio) without needing a virtual audio cable or touching your microphone.

- To transcribe **audio from a call/video** (e.g. a Zoom/Teams call, a YouTube video, a podcast app): select whichever device that audio is actually playing through — usually your default speakers or headphones.
- If you have multiple playback devices (e.g. a USB headset *and* your monitor's speakers), make sure you pick the one that's actually active — Windows' "default" device isn't always the one you expect. Check **Windows Settings → System → Sound** if unsure.

The app remembers your last selection and preselects it next time.

---

## 7. Run your first session

1. Play some audio through your selected device (a video with speech works well for testing).
2. Click **Start**. The status line (amber text) should read **"Connecting..."** then **"Listening"**.
3. Watch the "Question:" pane — live transcript text should start appearing within a couple seconds.
4. Once a question boundary is detected (a `?` or a short pause), the "Answer:" pane starts streaming a response automatically.
5. You can also trigger an answer manually anytime with the **Answer** button, or `Ctrl+Shift+A` — this works even if another window has focus.
6. Click **Stop** when done.

---

## 8. Troubleshooting

| Symptom | Likely cause | Fix |
|---|---|---|
| Status shows `Error: Failed to connect to Deepgram` | Invalid/expired Deepgram key, or no network access | Double-check the key in Settings; confirm you can reach `api.deepgram.com` |
| Status shows `401` from Deepgram | Same as above — auth failure | Regenerate the key in the Deepgram console and re-paste it |
| `429 (Too Many Requests)` from OpenAI | Either rate-limited, or (most commonly) **no billing set up** | Check **platform.openai.com/account/billing** — the error body (visible in the status line / error dialog) will say `insufficient_quota` if this is the cause |
| `429` from Anthropic or Gemini | Rate limit on your account tier | Wait and retry, or check your usage tier in that provider's console |
| Overlay shows "No transcript captured yet" when you click Answer | Live transcription isn't producing text | Confirm audio is actually playing through the **selected** device (see [step 6](#6-choose-an-input-device)); confirm status says "Listening" |
| `dotnet restore` fails on `UglyToad.PdfPig` | Custom/private package version with no matching feed | See [step 3](#3-clone-and-build) |
| `Error opening Win32 manifest file ... app.manifest` | Stale `<ApplicationManifest>` reference in a `.csproj` (fixed in this repo, but if you see it after modifying the project file) | Remove the `<ApplicationManifest>app.manifest</ApplicationManifest>` line from `AskAnythingAI.App.csproj` |
| Overlay never appears / seems to do nothing | Check for an unhandled-exception dialog (a `MessageBox` should appear with the error) — if none appears, check the Debug Output window in Visual Studio | Report the exact exception text |
| Settings won't decrypt / reset to defaults after moving to a new PC | DPAPI encryption is tied to the Windows user account it was saved under | Expected — re-enter your keys on the new machine |

If you hit something not listed here, the overlay's status line and any error dialog will generally contain the actual provider error message (not just a generic status code) — include that text when asking for help.

---

## 9. Resetting / uninstalling

All app data lives under `%AppData%\AskAnythingAI\`:

- `settings.dat` — encrypted settings (API keys, provider, resume/JD text, overlay position/opacity)
- `history.db` — SQLite session/answer history

To fully reset the app, close it and delete that folder:

```powershell
Remove-Item -Recurse -Force "$env:AppData\AskAnythingAI"
```

To uninstall, just delete the cloned repo folder and the `%AppData%\AskAnythingAI` folder above — there's no installer or registry entries to clean up.
