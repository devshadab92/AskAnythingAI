using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AskAnythingAI.Core.Llm;

/// <summary>
/// Streams answers from a local Ollama server (POST /api/chat, stream = true).
/// Implements the same ILlmClient contract as GeminiLlmClient and AnthropicLlmClient,
/// so swapping providers is a one-line change wherever the client is constructed.
/// Ollama streams newline-delimited JSON (NDJSON), not SSE.
/// </summary>
public sealed class OllamaLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly int _numCtx;
    private readonly int _numPredict;
    private readonly string _keepAlive;
    private readonly bool _think;

    /// <summary>Timing of the most recent request, for showing where the time went.</summary>
    public OllamaStats? LastStats { get; private set; }

    /// <param name="numCtx">Context window in tokens (system prompt + history + question must fit). Smaller = faster.</param>
    /// <param name="numPredict">Maximum tokens in one answer. Caps generation time on CPU.</param>
    /// <param name="keepAlive">How long Ollama keeps the model loaded after a request (avoids cold-start reloads).</param>
    public OllamaLlmClient(
        HttpClient http,
        string model = "gemma4:e2b",
        string baseUrl = "http://localhost:11434/",
        int numCtx = 4096,
        int numPredict = 250,
        string keepAlive = "30m",
        bool think = false)
    {
        _http = http;
        _http.BaseAddress ??= new Uri(baseUrl);
        _model = model;
        _numCtx = numCtx;
        _numPredict = numPredict;
        _keepAlive = keepAlive;
        _think = think;
    }

    public async IAsyncEnumerable<string> StreamAnswerAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> conversation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Ollama uses "system"/"user"/"assistant" roles, with the system prompt
        // sent as the first message in the same messages array.
        var messages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };

        messages.AddRange(conversation.Select(m => (object)new
        {
            role = m.Role == "assistant" ? "assistant" : "user",
            content = m.Content
        }));

        var payload = new
        {
            model = _model,
            messages,
            stream = true,
            keep_alive = _keepAlive,
            think = _think,   // false: skip the hidden "reasoning" phase on models that support it
            options = new { num_ctx = _numCtx, num_predict = _numPredict }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        var clock = Stopwatch.StartNew();
        var firstTokenSeconds = 0.0;
        var thinkingChars = 0;
        LastStats = null;

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Ollama request failed: {(int)response.StatusCode} {response.StatusCode} - {errorBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line)) continue;

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            // Errors can arrive mid-stream as {"error": "..."}.
            if (root.TryGetProperty("error", out var error))
                throw new HttpRequestException($"Ollama stream error: {error.GetString()}");

            if (root.TryGetProperty("message", out var message))
            {
                // Thinking models stream their reasoning separately - not shown, but it costs time.
                if (message.TryGetProperty("thinking", out var thinkingEl))
                    thinkingChars += thinkingEl.GetString()?.Length ?? 0;

                // message.content carries each incremental chunk.
                if (message.TryGetProperty("content", out var contentEl))
                {
                    var text = contentEl.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (firstTokenSeconds == 0) firstTokenSeconds = clock.Elapsed.TotalSeconds;
                        yield return text;
                    }
                }
            }

            if (root.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
            {
                LastStats = new OllamaStats(
                    LoadSeconds: Ns(root, "load_duration"),
                    PromptTokens: Int(root, "prompt_eval_count"),
                    PromptSeconds: Ns(root, "prompt_eval_duration"),
                    AnswerTokens: Int(root, "eval_count"),
                    AnswerSeconds: Ns(root, "eval_duration"),
                    FirstTokenSeconds: firstTokenSeconds,
                    TotalSeconds: clock.Elapsed.TotalSeconds,
                    ThinkingChars: thinkingChars);
                yield break;
            }
        }
    }

    private static double Ns(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.TryGetInt64(out var ns) ? ns / 1_000_000_000.0 : 0;

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
}

/// <summary>Where the time went for one Ollama request.</summary>
public sealed record OllamaStats(
    double LoadSeconds,
    int PromptTokens,
    double PromptSeconds,
    int AnswerTokens,
    double AnswerSeconds,
    double FirstTokenSeconds,
    double TotalSeconds,
    int ThinkingChars)
{
    public string Summary
    {
        get
        {
            var rate = AnswerSeconds > 0 ? AnswerTokens / AnswerSeconds : 0;
            var text = $"Done in {TotalSeconds:0.0}s | first word {FirstTokenSeconds:0.0}s | " +
                       $"model load {LoadSeconds:0.0}s | prompt {PromptTokens} tok ({PromptSeconds:0.0}s) | " +
                       $"answer {AnswerTokens} tok @ {rate:0.0} tok/s";
            if (ThinkingChars > 0) text += $" | model spent ~{ThinkingChars / 4} tokens thinking";
            return text;
        }
    }
}
