using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using AskAnythingAI.App.Settings;
using AskAnythingAI.Core.Audio;
using AskAnythingAI.Core.Llm;
using AskAnythingAI.Core.Persistence;
using AskAnythingAI.Core.Session;
using AskAnythingAI.Core.Transcription;

namespace AskAnythingAI.App.ViewModels;

/// <summary>
/// Drives the overlay: lets the user pick an input device, start/stop a
/// session, and shows the live question transcript + streamed answer. The
/// audio/STT/LLM pipeline (SessionManager) is rebuilt fresh every time Start
/// is pressed, using whatever is currently saved in AppSettings - so changes
/// made in Settings take effect on the next Start without an app restart.
/// </summary>
public sealed class OverlayViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly SessionHistoryRepository _history = new();
    private readonly StringBuilder _liveTranscript = new();
    private readonly StringBuilder _liveAnswer = new();

    // Only the most recent part of the Question box is sent: the box accumulates the whole
    // transcript, and a long prompt is what makes local CPU models slow.
    private const int MaxQuestionChars = 600;
    private const int MaxAdHocHistoryMessages = 6;

    // Shared HttpClient for every LLM (online or local). A local model's first request after
    // idle can take minutes while it loads into RAM/VRAM, so the default 100s timeout is too short.
    private static readonly HttpClient LlmHttp = new() { Timeout = TimeSpan.FromMinutes(10) };

    // Used when Answer is pressed with no live session running.
    private readonly List<ChatMessage> _adHocConversation = new();
    private CancellationTokenSource? _adHocCts;
    private int? _adHocSessionId;

    private SessionManager? _session;
    private IReportsLlmStats? _sessionStats;   // for showing timing after live-session answers

    private string _transcriptText = string.Empty;
    private string _answerText = string.Empty;
    private string _statusText = "Idle";
    private bool _isRunning;
    private AudioDeviceInfo? _selectedDevice;

    public string TranscriptText
    {
        get => _transcriptText;
        set { _transcriptText = value; OnPropertyChanged(); }
    }

    public string AnswerText
    {
        get => _answerText;
        private set { _answerText = value; OnPropertyChanged(); }
    }

    /// <summary>Bind this in the overlay so connection/error state is always visible -
    /// never let a failure happen with nothing shown on screen.</summary>
    public string StatusText
    {
        get => _statusText;
        private set { _statusText = value; OnPropertyChanged(); }
    }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            _isRunning = value;
            OnPropertyChanged();
            StartCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
        }
    }

    public ObservableCollection<AudioDeviceInfo> AvailableDevices { get; } = new();

    public AudioDeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set { _selectedDevice = value; OnPropertyChanged(); }
    }

    public RelayCommand StartCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand TriggerAnswerCommand { get; }
    public RelayCommand ClearQuestionCommand { get; }

    public OverlayViewModel()
    {
        foreach (var device in WasapiLoopbackCaptureService.ListRenderDevices())
            AvailableDevices.Add(device);

        var settings = AppSettings.Load();
        SelectedDevice =
            AvailableDevices.FirstOrDefault(d => d.Id == settings.SelectedDeviceId)
            ?? AvailableDevices.FirstOrDefault(d => d.IsDefault)
            ?? AvailableDevices.FirstOrDefault();

        if (AvailableDevices.Count == 0)
            StatusText = "No playback devices found - is anything plugged in / enabled in Windows Sound settings?";

        StartCommand = new RelayCommand(async () => await StartAsync(), () => !IsRunning);
        StopCommand = new RelayCommand(async () => await StopAsync(), () => IsRunning);
        TriggerAnswerCommand = new RelayCommand(async () => await TriggerAnswerAsync());
        ClearQuestionCommand = new RelayCommand(() =>
        {
            _liveTranscript.Clear();
            TranscriptText = string.Empty;
        });
    }

    private async Task StartAsync()
    {
        try
        {
            StatusText = "Connecting...";

            var settings = AppSettings.Load();

            var useWhisper = settings.TranscriptionProvider == "Whisper";

            if (!useWhisper && string.IsNullOrWhiteSpace(settings.DeepgramApiKey))
            {
                StatusText = "Error: Deepgram API key is empty - open Settings and add it.";
                return;
            }

            var llmError = ValidateLlmSettings(settings);
            if (llmError is not null)
            {
                StatusText = $"Error: {llmError}";
                return;
            }

            if (SelectedDevice is null)
            {
                StatusText = "Error: no input device selected.";
                return;
            }

            settings.SelectedDeviceId = SelectedDevice.Id;
            settings.Save();

            IAudioCaptureService audio = new WasapiLoopbackCaptureService(SelectedDevice.Id);
            ITranscriptionService transcription = useWhisper
                ? new WhisperTranscriptionService(settings.WhisperModel)
                : new DeepgramTranscriptionService(settings.DeepgramApiKey);

            if (useWhisper)
                StatusText = "Loading Whisper model (first run downloads it - this can take a few minutes)...";

            ILlmClient llm = CreateLlmClient(settings);

            var context = BuildContext(settings);
            _sessionStats = llm as IReportsLlmStats;

            _session = new SessionManager(audio, transcription, llm, context, _history)
            {
                AutoAnswerEnabled = false
            };

            _session.TranscriptUpdated += OnTranscriptUpdated;
            _session.AnswerTokenReceived += OnAnswerToken;
            _session.AnswerCompleted += OnAnswerCompleted;
            _session.TranscriptionConnected += OnTranscriptionConnected;
            _session.ErrorOccurred += OnPipelineError;

            _liveTranscript.Clear();
            _liveAnswer.Clear();
            TranscriptText = string.Empty;
            AnswerText = string.Empty;

            await _session.StartAsync();
            IsRunning = true;
            // StatusText flips to "Listening" once TranscriptionConnected fires;
            // if it never does, that itself is the next thing to investigate.
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
            IsRunning = false;
        }
    }

    private async Task StopAsync()
    {
        if (_session is null) return;

        try
        {
            await _session.StopAsync();
        }
        finally
        {
            _session.TranscriptUpdated -= OnTranscriptUpdated;
            _session.AnswerTokenReceived -= OnAnswerToken;
            _session.AnswerCompleted -= OnAnswerCompleted;
            _session.TranscriptionConnected -= OnTranscriptionConnected;
            _session.ErrorOccurred -= OnPipelineError;
            await _session.DisposeAsync();
            _session = null;

            IsRunning = false;
            StatusText = "Idle";
        }
    }

    private async Task TriggerAnswerAsync()
    {
        // What is shown in the Question box is what gets sent: live transcript,
        // or text the user typed/edited there.
        var question = LatestPart(TranscriptText);
        if (string.IsNullOrWhiteSpace(question))
        {
            StatusText = "No question yet - speak, or type one in the Question box.";
            return;
        }

        var settings = AppSettings.Load();

        // Normal path: a live session owns the LLM client and conversation history.
        if (_session is not null)
        {
            try
            {
                _liveAnswer.Clear();          // drop any partial text from a pre-empted answer
                AnswerText = string.Empty;
                StatusText = "Generating answer...";
                await _session.TriggerAnswerAsync(question);
            }
            catch (Exception ex)
            {
                StatusText = $"Error: {ex.Message}";
            }
            return;
        }

        // No session (so no audio / speech-to-text needed): call the configured LLM directly.
        await AskDirectAsync(question, settings);
    }

    /// <summary>
    /// Creates the one generic client for whichever LLM (online or local) is configured in
    /// Settings. Provider differences live entirely in the base URL, key and model name.
    /// </summary>
    private static ILlmClient CreateLlmClient(AppSettings settings)
    {
        var ep = settings.ActiveLlm;
        return new OpenAiCompatibleLlmClient(LlmHttp, ep.BaseUrl, ep.ApiKey, ep.Model, ep.ExtraBodyJson);
    }

    private static string? ValidateLlmSettings(AppSettings settings)
    {
        var ep = settings.ActiveLlm;
        var which = settings.Mode == LlmMode.Local ? "Local" : "Online";

        if (string.IsNullOrWhiteSpace(ep.BaseUrl)) return $"{which} LLM base URL is empty - open Settings.";
        if (string.IsNullOrWhiteSpace(ep.Model)) return $"{which} LLM model name is empty - open Settings.";
        if (settings.Mode == LlmMode.Online && string.IsNullOrWhiteSpace(ep.ApiKey))
            return "Online LLM API key is empty - open Settings and add it.";
        return null;
    }

    /// <summary>
    /// Calls the configured LLM straight from the Answer button, with no audio capture or
    /// transcription involved. Tokens stream into AnswerText as they arrive.
    /// </summary>
    private async Task AskDirectAsync(string question, AppSettings settings)
    {
        var validationError = ValidateLlmSettings(settings);
        if (validationError is not null)
        {
            StatusText = $"Error: {validationError}";
            return;
        }

        ILlmClient llm;
        try
        {
            llm = CreateLlmClient(settings);
        }
        catch (Exception ex)   // e.g. malformed "Extra request JSON"
        {
            StatusText = $"Error: {ex.Message}";
            return;
        }

        _adHocCts?.Cancel();
        _adHocCts = new CancellationTokenSource();
        var ct = _adHocCts.Token;

        var ep = settings.ActiveLlm;
        var context = BuildContext(settings);

        _adHocConversation.Add(new ChatMessage("user", question));
        while (_adHocConversation.Count > MaxAdHocHistoryMessages) _adHocConversation.RemoveAt(0);
        while (_adHocConversation.Count > 1 && _adHocConversation[0].Role != "user") _adHocConversation.RemoveAt(0);

        _liveAnswer.Clear();
        AnswerText = string.Empty;
        StatusText = settings.Mode == LlmMode.Local
            ? $"Asking local model {ep.Model}... first reply can be slow while it loads."
            : $"Asking {ep.Model}...";

        var answer = new StringBuilder();
        try
        {
            await foreach (var token in llm.StreamAnswerAsync(context.BuildSystemPrompt(), _adHocConversation, ct))
            {
                if (answer.Length == 0) StatusText = "Generating answer...";
                answer.Append(token);
                _liveAnswer.Append(token);
                AnswerText = _liveAnswer.ToString();
            }

            _adHocConversation.Add(new ChatMessage("assistant", answer.ToString()));
            _adHocSessionId ??= _history.StartSession();
            _history.RecordQa(_adHocSessionId.Value, question, answer.ToString());
            StatusText = (llm as IReportsLlmStats)?.LastStats?.Summary ?? (IsRunning ? "Listening" : "Done");
        }
        catch (OperationCanceledException)
        {
            // A newer Answer press pre-empted this one - not an error.
            RemoveLastUserMessage();
        }
        catch (HttpRequestException ex) when (ex.InnerException is System.Net.Sockets.SocketException)
        {
            RemoveLastUserMessage();
            StatusText = $"Error: can't reach {ep.BaseUrl} - is the server running?";
        }
        catch (Exception ex)
        {
            RemoveLastUserMessage();
            // Providers explain 401 (bad key), 404 (unknown model) and 429 (quota) in the message body.
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            _liveAnswer.Clear();
        }
    }

    private static SessionContext BuildContext(AppSettings settings) => new()
    {
        RolePrompt = settings.SystemPrompt,
        // Resume / job description are optional and off by default to keep prompts short.
        ResumeText = settings.IncludeResumeAndJd ? settings.ResumeText : null,
        JobDescription = settings.IncludeResumeAndJd ? settings.JobDescription : null
    };

    /// <summary>Last ~MaxQuestionChars of the text, starting at a line boundary when possible.</summary>
    private static string LatestPart(string? text)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length <= MaxQuestionChars) return text;

        var tail = text[^MaxQuestionChars..];
        var newline = tail.IndexOf('\n');
        if (newline >= 0 && newline < tail.Length - 1) tail = tail[(newline + 1)..];
        return tail.Trim();
    }

    private void RemoveLastUserMessage()
    {
        if (_adHocConversation.Count > 0 && _adHocConversation[^1].Role == "user")
            _adHocConversation.RemoveAt(_adHocConversation.Count - 1);
    }

    private void OnTranscriptUpdated(object? sender, TranscriptSegment segment)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (segment.IsFinal) _liveTranscript.AppendLine(segment.Text);
            TranscriptText = _liveTranscript + (segment.IsFinal ? "" : segment.Text);
        });
    }

    private void OnAnswerToken(object? sender, string token)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _liveAnswer.Append(token);
            AnswerText = _liveAnswer.ToString();
        });
    }

    private void OnAnswerCompleted(object? sender, EventArgs e)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            _liveAnswer.Clear();
            var stats = _sessionStats?.LastStats;
            StatusText = stats is null ? "Listening" : stats.Summary;
        });
    }

    private void OnTranscriptionConnected(object? sender, EventArgs e)
    {
        Application.Current.Dispatcher.Invoke(() => StatusText = "Listening");
    }

    private void OnPipelineError(object? sender, string message)
    {
        Application.Current.Dispatcher.Invoke(() => StatusText = $"Error: {message}");
    }

    public async ValueTask DisposeAsync()
    {
        _adHocCts?.Cancel();
        if (_adHocSessionId is { } adHocId) _history.EndSession(adHocId);

        if (_session is not null)
        {
            await _session.StopAsync();
            await _session.DisposeAsync();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
