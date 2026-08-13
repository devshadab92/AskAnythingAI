using Deepgram;
using Deepgram.Models.Listen.v2.WebSocket;

namespace AskAnythingAI.Core.Transcription;

/// <summary>
/// Streams PCM audio to Deepgram using the official Deepgram .NET SDK
/// (NuGet package "Deepgram") and surfaces interim/final transcripts.
/// Swap this out for Azure Speech or AssemblyAI by writing another
/// ITranscriptionService - nothing else in the app changes.
/// </summary>
public sealed class DeepgramTranscriptionService : ITranscriptionService
{
    private static readonly object InitLock = new();
    private static bool _libraryInitialized;

    private readonly string _apiKey;
    private ListenWebSocketClient? _client;
    private bool _intentionalDisconnect;

    public event EventHandler<TranscriptSegment>? SegmentReceived;
    public event EventHandler? Connected;
    public event EventHandler<string>? ErrorOccurred;

    public DeepgramTranscriptionService(string apiKey)
    {
        _apiKey = apiKey;
    }

    /// <summary>
    /// Deepgram's Library.Initialize() sets up shared native logging/runtime state
    /// for the process - safe and cheap to call more than once, but we only do it
    /// on the first connection to avoid redundant setup on every session restart.
    /// </summary>
    private static void EnsureLibraryInitialized()
    {
        lock (InitLock)
        {
            if (_libraryInitialized) return;
            Library.Initialize();
            _libraryInitialized = true;
        }
    }

    /// <summary>Call once at app shutdown (not per-session) to release SDK-wide resources.</summary>
    public static void ShutdownLibrary() => Library.Terminate();

    public async Task ConnectAsync(int sampleRate, int channels, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
            throw new InvalidOperationException("Deepgram API key is empty - set it in Settings first.");

        EnsureLibraryInitialized();

        _intentionalDisconnect = false;
        _client = new ListenWebSocketClient(_apiKey);

        await _client.Subscribe(new EventHandler<OpenResponse>((_, __) =>
        {
            Connected?.Invoke(this, EventArgs.Empty);
        }));

        await _client.Subscribe(new EventHandler<ResultResponse>((_, e) =>
        {
            if (e.Channel?.Alternatives is not { Count: > 0 }) return;

            var transcript = e.Channel.Alternatives[0].Transcript;
            if (string.IsNullOrWhiteSpace(transcript)) return;

            SegmentReceived?.Invoke(this, new TranscriptSegment
            {
                Text = transcript,
                IsFinal = e.IsFinal?? false
            });
        }));

        await _client.Subscribe(new EventHandler<ErrorResponse>((_, e) =>
        {
            ErrorOccurred?.Invoke(this, e.Message ?? "Unknown Deepgram error");
        }));

        await _client.Subscribe(new EventHandler<CloseResponse>((_, __) =>
        {
            if (!_intentionalDisconnect)
                ErrorOccurred?.Invoke(this, "Deepgram connection closed unexpectedly.");
        }));

        var liveSchema = new LiveSchema
        {
            Model = "nova-3",
            Language = "en",
            Encoding = "linear16",
            SampleRate = sampleRate,
            Channels = channels,
            InterimResults = true,
            SmartFormat = true,
            Punctuate = true
        };

        if (!await _client.Connect(liveSchema))
        {
            throw new InvalidOperationException("Failed to connect to Deepgram - check the API key and network access.");
        }
    }

    public Task SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct = default)
    {
        if (_client is null)
            return Task.CompletedTask;

        if (!_client.IsConnected())
        {
            // Don't spam the UI with this per-frame (it can fire many times a
            // second during a brief connection race) - just drop silently and
            // log for diagnostics. If the connection never comes up, the
            // Connected event simply never fires, which is the real signal.
            System.Diagnostics.Debug.WriteLine("Deepgram: dropped an audio frame - not connected yet.");
            return Task.CompletedTask;
        }

        _client.Send(pcm.ToArray());
        return Task.CompletedTask;
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        _intentionalDisconnect = true;
        if (_client is not null)
        {
            await _client.Stop();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        // Note: Library.Terminate() is process-wide, not per-instance - call
        // ShutdownLibrary() once from app shutdown, not here.
    }
}
