# AskAnythingAI

A real-time desktop copilot for Windows: it listens to any audio device output,
transcribes it live, and streams back an AI-generated answer in a small
always-on-top overlay — built with WPF and .NET 8.

Point it at system/meeting audio, and it turns spoken questions into typed,
tailored answers in seconds, using whichever LLM you prefer (Anthropic, Gemini,
or OpenAI) and your own resume/job description as context.

> **Heads up on intended use.** This is best suited as a **practice tool** —
> record mock interviews or calls and review the AI's answers afterward. Using
> it as a live-assist overlay during a real interview raises obvious honesty
> concerns with whoever you're talking to, and most platforms/employers would
> consider it undisclosed AI assistance. Decide up front which one you're
> building before you rely on the overlay/screen-capture-exclusion features.

## Features

- 🎙️ **Live audio capture** from any playback (WASAPI loopback) device — pick
  your source from a dropdown, no virtual audio cable required
- ✍️ **Real-time streaming transcription** via [Deepgram](https://deepgram.com)
- 🤖 **Pluggable LLM backends** — switch between Anthropic Claude, Google
  Gemini, and OpenAI from a Settings dropdown, no rebuild needed
- 📄 **Resume / job description ingestion** (`.pdf`, `.docx`, `.txt`) so
  answers are tailored to your background and the role
- 🪟 **Overlay window** — always-on-top, draggable, excluded from screen
  capture (`SetWindowDisplayAffinity`), with a global `Ctrl+Shift+A` hotkey
  that works even when another app has focus
- 🧠 **Question-boundary detection** — answers trigger on a clear `?` or a
  short pause in speech, not on every transcript fragment
- 🗄️ **Session history** — every question/answer pair is logged to a local
  SQLite database
- 🔒 **Encrypted local settings** — API keys and resume text are stored in
  `%AppData%`, encrypted at rest with Windows DPAPI

## Architecture

```
Selected playback device
        |
        v
WasapiLoopbackCaptureService  --(float32 @ device rate)-->  AudioResampler
        |                                                          |
        |                                            (16-bit PCM mono @ 16kHz)
        |                                                          v
        |                                          DeepgramTranscriptionService
        |                                                          |
        |                                          interim/final transcript segments
        |                                                          v
        |                                              SessionManager (question-
        |                                              boundary debounce: "?" or
        |                                              a pause in speech triggers)
        |                                                          |
        |                                                          v
        |                                     AnthropicLlmClient / GeminiLlmClient / OpenAiLlmClient
        |                                                          |
        v                                                          v
   OverlayWindow  <---------- streamed tokens ----------  SessionHistoryRepository (SQLite)
   "Question:" / "Answer:"
```

Two projects:

- **`AskAnythingAI.Core`** — platform-agnostic pipeline logic: audio capture,
  resampling, transcription, LLM clients, resume/JD extraction, SQLite
  history. No WPF references — unit-testable on its own.
- **`AskAnythingAI.App`** — WPF shell: a single overlay window plus a Settings
  dialog. There's no separate control window; the overlay owns everything.

## Prerequisites

- Windows 10 (2004+) or Windows 11 — `SetWindowDisplayAffinity` (capture
  exclusion) requires this; the app will still run on older builds, it just
  won't be excluded from screen shares
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Visual Studio 2022 (17.8+) or the `dotnet` CLI
- API keys for:
  - [Deepgram](https://console.deepgram.com/signup) (required, for transcription)
  - **One of** [Anthropic](https://console.anthropic.com/), [Google AI Studio](https://aistudio.google.com/apikey) (Gemini), or [OpenAI](https://platform.openai.com/api-keys) — whichever LLM you want to use

## Setup

> For a more detailed, step-by-step walkthrough (including how to get each
> API key and troubleshooting common errors), see **[SETUP.md](SETUP.md)**.

1. **Clone the repo**

   ```bash
   git clone https://github.com/<your-username>/AskAnythingAI.git
   cd AskAnythingAI
   ```

2. **Restore and build**

   ```bash
   dotnet restore
   dotnet build
   ```

   Or open `AskAnythingAI.sln` in Visual Studio and build from there.

3. **Run it**

   ```bash
   dotnet run --project src/AskAnythingAI.App
   ```

   Or press F5 in Visual Studio with `AskAnythingAI.App` as the startup
   project. The overlay should appear in the top-left of your screen.

4. **Add your API keys.** Click the **⚙** button on the overlay to open
   Settings:
   - Paste in your **Deepgram API key**
   - Pick an **LLM provider** (Anthropic / Gemini / OpenAI) and paste its key
   - *(Optional)* Load a resume and/or job description (`.pdf`/`.docx`/`.txt`)
     so answers are tailored to you
   - *(Optional)* Adjust overlay opacity
   - Click **Save** — settings are encrypted and written to
     `%AppData%\AskAnythingAI\settings.dat`

5. **Pick an input device and start.** Choose which playback device to
   listen to from the dropdown (defaults to your system's default device),
   then click **Start**.

6. **Talk.** Audio played through the selected device gets transcribed live
   under "Question:". Once a question boundary is detected (a `?` or a short
   pause), the answer streams in under "Answer:". You can also trigger an
   answer manually with the **Answer** button or `Ctrl+Shift+A` from
   anywhere.

## Configuration reference

| Setting | Where | Notes |
|---|---|---|
| Deepgram API key | Settings | Required |
| LLM provider | Settings | Anthropic / Gemini / OpenAI |
| LLM API key + model | Settings | Model field lets you override the default (e.g. `claude-sonnet-4-6`, `gemini-2.5-flash`, `gpt-4o`) |
| Resume / job description | Settings | Extracted to plain text and injected into the LLM's system prompt |
| Overlay opacity | Settings | Applies immediately after Save |
| Input device | Overlay dropdown | Saved as the default for next launch |
| Global hotkey | Fixed at `Ctrl+Shift+A` | See [Roadmap](#roadmap--known-limitations) to make this configurable |

## Roadmap / known limitations

- **Question-boundary heuristic is simple** (punctuation + a fixed ~1.2s
  silence timeout) — a VAD-based or classifier-based approach would be more
  robust
- **No history browsing UI yet** — `SessionHistoryRepository.GetHistory()`
  exists, but nothing in the UI surfaces past sessions
- **Hotkey is fixed**, not yet exposed as a configurable Settings field
- **EF Core uses `EnsureCreated()`**, not migrations — fine today, but swap
  to real migrations before changing the schema on top of existing data
- Secrets are DPAPI-encrypted (tied to the current Windows user) rather than
  using Windows Credential Manager — good enough for single-user local use

Contributions addressing any of the above are welcome.

## Contributing

Issues and PRs are welcome. Please open an issue describing the change
before submitting a large PR.

## License

*(Add your chosen license here — e.g. MIT — and include a `LICENSE` file in
the repo root before publishing.)*

## Disclaimer

This project is provided for educational and personal-practice purposes.
You're responsible for using it in a way that complies with the terms and
expectations of any platform, employer, or person you interact with while
using it.
