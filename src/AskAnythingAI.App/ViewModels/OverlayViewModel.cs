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

public enum LlmProvider
{
    Anthropic,
    Gemini,
    OpenAI
}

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

    private SessionManager? _session;

    private string _transcriptText = string.Empty;
    private string _answerText = string.Empty;
    private string _statusText = "Idle";
    private bool _isRunning;
    private AudioDeviceInfo? _selectedDevice;

    public string TranscriptText
    {
        get => _transcriptText;
        private set { _transcriptText = value; OnPropertyChanged(); }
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
    }

    private async Task StartAsync()
    {
        try
        {
            StatusText = "Connecting...";

            var settings = AppSettings.Load();

            if (string.IsNullOrWhiteSpace(settings.DeepgramApiKey))
            {
                StatusText = "Error: Deepgram API key is empty - open Settings and add it.";
                return;
            }

            var providerKey = settings.Provider switch
            {
                nameof(LlmProvider.Gemini) => settings.GeminiApiKey,
                nameof(LlmProvider.OpenAI) => settings.OpenAiApiKey,
                _ => settings.AnthropicApiKey
            };
            if (string.IsNullOrWhiteSpace(providerKey))
            {
                StatusText = $"Error: {settings.Provider} API key is empty - open Settings and add it.";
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
            ITranscriptionService transcription = new DeepgramTranscriptionService(settings.DeepgramApiKey);

            ILlmClient llm = settings.Provider switch
            {
                nameof(LlmProvider.Gemini) => new GeminiLlmClient(new HttpClient(), settings.GeminiApiKey, settings.GeminiModel),
                nameof(LlmProvider.OpenAI) => new OpenAiLlmClient(new HttpClient(), settings.OpenAiApiKey, settings.OpenAiModel),
                _ => new AnthropicLlmClient(new HttpClient(), settings.AnthropicApiKey, settings.AnthropicModel)
            };

            var context = new SessionContext
            {
                ResumeText = settings.ResumeText,
                JobDescription = settings.JobDescription
            };

            _session = new SessionManager(audio, transcription, llm, context, _history)
            {
                AutoAnswerEnabled = true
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
        if (_session is null)
        {
            StatusText = "Start a session first.";
            return;
        }

        var question = _liveTranscript.ToString();
        if (string.IsNullOrWhiteSpace(question))
        {
            StatusText = "No transcript captured yet - is audio actually playing through the selected input device?";
            return;
        }

        try
        {
            StatusText = "Generating answer...";
            await _session.TriggerAnswerAsync(question);
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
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
            StatusText = "Listening";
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
