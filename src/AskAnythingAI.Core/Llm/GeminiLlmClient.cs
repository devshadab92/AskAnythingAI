using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AskAnythingAI.Core.Llm;

/// <summary>
/// Streams answers from Google's Gemini API (streamGenerateContent, SSE mode).
/// Implements the same ILlmClient contract as AnthropicLlmClient, so swapping
/// providers is a one-line change wherever the client is constructed.
/// </summary>
public sealed class GeminiLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _model;

    public GeminiLlmClient(HttpClient http, string apiKey, string model = "gemini-2.5-flash")
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://generativelanguage.googleapis.com/");
        _apiKey = apiKey;
        _model = model;
    }

    public async IAsyncEnumerable<string> StreamAnswerAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> conversation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Gemini uses "user"/"model" roles (not "assistant") and wants the
        // system prompt as a separate systemInstruction block.
        var payload = new
        {
            systemInstruction = new
            {
                parts = new[] { new { text = systemPrompt } }
            },
            contents = conversation.Select(m => new
            {
                role = m.Role == "assistant" ? "model" : "user",
                parts = new[] { new { text = m.Content } }
            })
        };

        var url = $"v1beta/models/{_model}:streamGenerateContent?alt=sse&key={_apiKey}";

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"Gemini request failed: {(int)response.StatusCode} {response.StatusCode} - {errorBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:")) continue;

            var data = line["data:".Length..].Trim();
            if (data.Length == 0) continue;

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            // candidates[0].content.parts[0].text carries each incremental chunk.
            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var content = candidates[0].GetProperty("content");
                if (content.TryGetProperty("parts", out var parts) && parts.GetArrayLength() > 0)
                {
                    var text = parts[0].GetProperty("text").GetString();
                    if (!string.IsNullOrEmpty(text))
                        yield return text;
                }
            }
        }
    }
}
