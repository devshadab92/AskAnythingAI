namespace AskAnythingAI.Core.Llm;

/// <summary>
/// Sends a conversation (system context + running transcript) to an LLM and
/// streams the answer back token-by-token for a responsive overlay UI.
/// </summary>
public interface ILlmClient
{
    IAsyncEnumerable<string> StreamAnswerAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> conversation,
        CancellationToken ct = default);
}
