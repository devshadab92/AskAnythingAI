namespace AskAnythingAI.Core.Transcription;

public sealed record TranscriptSegment
{
    public required string Text { get; init; }
    public required bool IsFinal { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}
