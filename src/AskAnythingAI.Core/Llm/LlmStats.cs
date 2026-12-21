namespace AskAnythingAI.Core.Llm;

/// <summary>Implemented by clients that can report how long the last request took.</summary>
public interface IReportsLlmStats
{
    LlmStats? LastStats { get; }
}

/// <summary>Where the time went for one request (works for any provider).</summary>
public sealed record LlmStats(
    double FirstTokenSeconds,
    double TotalSeconds,
    int PromptTokens,
    int AnswerTokens,
    bool AnswerTokensEstimated,
    int ThinkingChars,
    double FirstChunkSeconds)   // first thinking OR answer text, whichever came first
{
    public string Summary
    {
        get
        {
            // Reasoning tokens are part of the generated count, so measure speed from the first
            // chunk of any kind (thinking or answer) - not from the first visible word.
            var start = FirstChunkSeconds > 0 ? FirstChunkSeconds : FirstTokenSeconds;
            var generating = TotalSeconds - start;
            var rate = generating > 0 ? AnswerTokens / generating : 0;
            var approx = AnswerTokensEstimated ? "~" : "";

            var text = $"Done in {TotalSeconds:0.0}s | first word {FirstTokenSeconds:0.0}s | " +
                       (PromptTokens > 0 ? $"prompt {PromptTokens} tok | " : "") +
                       $"generated {approx}{AnswerTokens} tok @ {approx}{rate:0.0} tok/s";

            if (ThinkingChars > 0)
            {
                var thinkingSeconds = FirstTokenSeconds - start;
                text += $" | thinking ~{ThinkingChars / 4} tok" +
                        (thinkingSeconds > 0.2 ? $" (~{thinkingSeconds:0.0}s before the answer started)" : "");
            }
            return text;
        }
    }
}
