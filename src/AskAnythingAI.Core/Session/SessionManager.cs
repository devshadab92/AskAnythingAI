using System.Text;
using AskAnythingAI.Core.Audio;
using AskAnythingAI.Core.Llm;
using AskAnythingAI.Core.Persistence;
using AskAnythingAI.Core.Transcription;

namespace AskAnythingAI.Core.Session;

/// <summary>
/// Wires the audio capture -> resample -> streaming STT -> LLM pipeline together
/// and exposes the events the UI cares about: live transcript updates and
/// streamed answer tokens. This is the class the ViewModel talks to.
/// </summary>
public sealed class SessionManager : IAsyncDisposable
{
    private readonly IAudioCaptureService _audio;
    private readonly ITranscriptionService _transcription;
    private readonly ILlmClient _llm;
    private readonly SessionContext _context;
    private readonly SessionHistoryRepository? _history;

    private readonly List<ChatMessage> _conversation = new();
    private const int MaxHistoryMessages = 6; // last 3 question/answer pairs
    private CancellationTokenSource? _answerCts;
    private AudioResampler? _resampler;

    // Question-boundary debounce state: a "?" triggers immediately, otherwise
    // wait for a pause in speech so we're not answering mid-sentence on every
    // single final transcript segment.
    private readonly StringBuilder _pendingQuestion = new();
    private readonly object _pendingLock = new();
    private Timer? _silenceTimer;
    private static readonly TimeSpan SilenceTimeout = TimeSpan.FromMilliseconds(1200);

    public event EventHandler<TranscriptSegment>? TranscriptUpdated;
    public event EventHandler<string>? AnswerTokenReceived;
    public event EventHandler? AnswerCompleted;
    public event EventHandler? TranscriptionConnected;

    /// <summary>Any pipeline failure worth surfacing to the UI - STT auth errors, LLM call
    /// failures, or an exception on the audio capture callback thread (which would
    /// otherwise silently kill capture with zero visible sign anything went wrong).</summary>
    public event EventHandler<string>? ErrorOccurred;

    /// <summary>
    /// When true, final transcript segments automatically flow through the
    /// question-boundary heuristic and trigger an LLM answer. When false, call
    /// TriggerAnswerAsync() manually (e.g. on a hotkey).
    /// </summary>
    public bool AutoAnswerEnabled { get; set; } = false;

    public int? CurrentSessionId { get; private set; }

    public SessionManager(
        IAudioCaptureService audio,
        ITranscriptionService transcription,
        ILlmClient llm,
        SessionContext context,
        SessionHistoryRepository? history = null)
    {
        _audio = audio;
        _transcription = transcription;
        _llm = llm;
        _context = context;
        _history = history;

        _transcription.SegmentReceived += OnSegmentReceived;
        _transcription.Connected += (_, __) => TranscriptionConnected?.Invoke(this, EventArgs.Empty);
        _transcription.ErrorOccurred += (_, msg) => ErrorOccurred?.Invoke(this, msg);
        _audio.FrameCaptured += OnFrameCaptured;
    }

    public async Task StartAsync(int sampleRate = 16000, int channels = 1, CancellationToken ct = default)
    {
        CurrentSessionId = _history?.StartSession();
        await _transcription.ConnectAsync(sampleRate, channels, ct);
        _audio.Start();
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        _audio.Stop();
        await _transcription.DisconnectAsync(ct);

        if (CurrentSessionId is { } id)
            _history?.EndSession(id);
    }

    private void OnFrameCaptured(object? sender, AudioFrameCapturedEventArgs e)
    {
        // This runs on NAudio's dedicated capture thread - an unhandled exception
        // here (e.g. from a resampler edge case) would otherwise kill that thread
        // silently, stopping all future frames with zero visible sign anything
        // went wrong. Always catch and surface instead.
        try
        {
            // Captured audio is typically 32-bit float at the device's native rate
            // (often 48kHz, stereo); resample down to 16-bit PCM mono @ 16kHz, which
            // is what the STT connection was opened for.
            _resampler ??= new AudioResampler(e.SourceFormat);
            var pcm = _resampler.Process(e.Buffer, e.BytesRecorded);
            if (pcm.Length > 0)
            {
                _ = _transcription.SendAudioAsync(pcm);
            }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Audio processing error: {ex.Message}");
        }
    }

    private void OnSegmentReceived(object? sender, TranscriptSegment segment)
    {
        TranscriptUpdated?.Invoke(this, segment);

        if (!segment.IsFinal || !AutoAnswerEnabled) return;

        lock (_pendingLock)
        {
            if (_pendingQuestion.Length > 0) _pendingQuestion.Append(' ');
            _pendingQuestion.Append(segment.Text);

            if (segment.Text.TrimEnd().EndsWith('?'))
            {
                // Clear question boundary - answer right away.
                FlushPendingQuestion();
                return;
            }

            _silenceTimer?.Dispose();
            _silenceTimer = new Timer(_ => FlushPendingQuestion(), null, SilenceTimeout, Timeout.InfiniteTimeSpan);
        }
    }

    private void FlushPendingQuestion()
    {
        string question;
        lock (_pendingLock)
        {
            if (_pendingQuestion.Length == 0) return;
            question = _pendingQuestion.ToString();
            _pendingQuestion.Clear();
            _silenceTimer?.Dispose();
            _silenceTimer = null;
        }

        _ = TriggerAnswerAsync(question);
    }

    public async Task TriggerAnswerAsync(string question, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question)) return;

        _answerCts?.Cancel();
        _answerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        _conversation.Add(new ChatMessage("user", question));

        // Keep only the last few exchanges: every extra turn is re-processed by the model on
        // each request, which makes local (CPU) answers slower and slower over a session.
        while (_conversation.Count > MaxHistoryMessages) _conversation.RemoveAt(0);
        while (_conversation.Count > 1 && _conversation[0].Role != "user") _conversation.RemoveAt(0);

        var answer = new StringBuilder();
        try
        {
            await foreach (var token in _llm.StreamAnswerAsync(_context.BuildSystemPrompt(), _conversation, _answerCts.Token))
            {
                answer.Append(token);
                AnswerTokenReceived?.Invoke(this, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when a newer question preempts this one - not an error.
            return;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"LLM request failed: {ex.Message}");
            return;
        }

        _conversation.Add(new ChatMessage("assistant", answer.ToString()));
        AnswerCompleted?.Invoke(this, EventArgs.Empty);

        if (CurrentSessionId is { } id)
            _history?.RecordQa(id, question, answer.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        _silenceTimer?.Dispose();
        _audio.Dispose();
        await _transcription.DisposeAsync();
    }
}
