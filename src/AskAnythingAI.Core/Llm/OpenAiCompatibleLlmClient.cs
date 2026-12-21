using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AskAnythingAI.Core.Llm;

/// <summary>
/// One client for every provider that speaks the OpenAI "chat completions" protocol
/// (POST {baseUrl}/chat/completions, streamed as SSE). That covers OpenAI, Gemini, Groq,
/// OpenRouter, Mistral, DeepSeek, ... online, and Ollama, LM Studio, llama.cpp server, ...
/// locally - so adding a provider is just a different base URL / API key / model name,
/// never new code.
///
/// baseUrl includes the version prefix, e.g. https://api.openai.com/v1 or
/// http://localhost:11434/v1. apiKey may be empty (local servers). extraBodyJson is an
/// optional JSON object merged into every request body for provider-specific options,
/// e.g. {"max_tokens":250} or {"reasoning_effort":"none"}; use null to remove a field
/// the client sends by default (e.g. {"stream_options":null}).
/// </summary>
public sealed class OpenAiCompatibleLlmClient : ILlmClient, IReportsLlmStats
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly JsonObject? _extraBody;

    public LlmStats? LastStats { get; private set; }

    public OpenAiCompatibleLlmClient(
        HttpClient http, string baseUrl, string apiKey, string model, string? extraBodyJson = null)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("Base URL is empty.", nameof(baseUrl));
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("Model name is empty.", nameof(model));

        _http = http;
        _endpoint = baseUrl.Trim().TrimEnd('/') + "/chat/completions";
        _apiKey = apiKey?.Trim() ?? "";
        _model = model.Trim();
        _extraBody = ParseExtraBody(extraBodyJson);
    }

    public async IAsyncEnumerable<string> StreamAnswerAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> conversation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = systemPrompt }
        };
        foreach (var m in conversation)
            messages.Add(new JsonObject
            {
                ["role"] = m.Role == "assistant" ? "assistant" : "user",
                ["content"] = m.Content
            });

        var body = new JsonObject
        {
            ["model"] = _model,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true }, // token counts for the status line
            ["messages"] = messages
        };

        if (_extraBody is not null)
            foreach (var (key, value) in _extraBody)
                body[key] = value?.DeepClone();

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        if (_apiKey.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        var clock = Stopwatch.StartNew();
        var firstTokenSeconds = 0.0;
        var firstChunkSeconds = 0.0;
        var answerChars = 0;
        var thinkingChars = 0;
        var promptTokens = 0;
        var completionTokens = 0;
        LastStats = null;

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            // The body is where providers explain a 401/404/429 (bad key, unknown model, no quota).
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"LLM request failed: {(int)response.StatusCode} {response.StatusCode} - {errorBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:")) continue;

            var data = line["data:".Length..].Trim();
            if (data == "[DONE]") break;

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            if (root.TryGetProperty("error", out var error))
                throw new HttpRequestException($"LLM stream error: {error}");

            // The final chunk (empty "choices") carries token usage when include_usage is honoured.
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokens = GetInt(usage, "prompt_tokens");
                completionTokens = GetInt(usage, "completion_tokens");
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
            if (!choices[0].TryGetProperty("delta", out var delta)) continue;

            // Reasoning models stream their "thinking" separately; not shown, but it costs time.
            foreach (var name in new[] { "reasoning_content", "reasoning" })
                if (delta.TryGetProperty(name, out var r) && r.ValueKind == JsonValueKind.String)
                {
                    var thought = r.GetString();
                    if (!string.IsNullOrEmpty(thought))
                    {
                        if (firstChunkSeconds == 0) firstChunkSeconds = clock.Elapsed.TotalSeconds;
                        thinkingChars += thought.Length;
                    }
                }

            if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
            {
                var text = content.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    if (firstTokenSeconds == 0) firstTokenSeconds = clock.Elapsed.TotalSeconds;
                    if (firstChunkSeconds == 0) firstChunkSeconds = firstTokenSeconds;
                    answerChars += text.Length;
                    yield return text;
                }
            }
        }

        var estimated = completionTokens == 0;
        LastStats = new LlmStats(
            FirstTokenSeconds: firstTokenSeconds,
            TotalSeconds: clock.Elapsed.TotalSeconds,
            PromptTokens: promptTokens,
            AnswerTokens: estimated ? answerChars / 4 : completionTokens,
            AnswerTokensEstimated: estimated,
            ThinkingChars: thinkingChars,
            FirstChunkSeconds: firstChunkSeconds);
    }

    private static JsonObject? ParseExtraBody(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            throw new FormatException($"'Extra request JSON' is not valid JSON: {ex.Message}");
        }

        return node as JsonObject
            ?? throw new FormatException("'Extra request JSON' must be a JSON object, e.g. {\"max_tokens\":250}");
    }

    private static int GetInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;
}
