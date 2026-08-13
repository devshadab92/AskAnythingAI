namespace AskAnythingAI.Core.Transcription;

/// <summary>
/// Streaming speech-to-text. Feed it raw PCM frames as they're captured;
/// it raises interim (fast, low-confidence) and final (settled) segments.
/// </summary>
public interface ITranscriptionService : IAsyncDisposable
{
    event EventHandler<TranscriptSegment>? SegmentReceived;

    /// <summary>Fires once the underlying connection is actually open and ready for audio.</summary>
    event EventHandler? Connected;

    /// <summary>Fires on any provider-reported error (auth failure, bad config, etc.) - never swallow this silently.</summary>
    event EventHandler<string>? ErrorOccurred;

    Task ConnectAsync(int sampleRate, int channels, CancellationToken ct = default);

    /// <summary>Push a chunk of raw PCM audio (already resampled to what the provider expects).</summary>
    Task SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken ct = default);

    Task DisconnectAsync(CancellationToken ct = default);
}
