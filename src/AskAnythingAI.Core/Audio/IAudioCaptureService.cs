using NAudio.Wave;

namespace AskAnythingAI.Core.Audio;

/// <summary>
/// Captures audio from a chosen device and raises PCM frames as they arrive so
/// they can be piped straight into a streaming transcription service.
/// </summary>
public interface IAudioCaptureService : IDisposable
{
    /// <summary>Fired on the capture thread with raw PCM bytes + the source format.</summary>
    event EventHandler<AudioFrameCapturedEventArgs>? FrameCaptured;

    bool IsCapturing { get; }

    void Start();
    void Stop();
}

public sealed class AudioFrameCapturedEventArgs : EventArgs
{
    public required byte[] Buffer { get; init; }
    public required int BytesRecorded { get; init; }

    /// <summary>The exact format (sample rate, bit depth, channels) of Buffer's contents.</summary>
    public required WaveFormat SourceFormat { get; init; }
}
