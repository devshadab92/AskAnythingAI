using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace AskAnythingAI.Core.Llm;

/// <summary>
/// Streams answers from OpenAI's Chat Completions API (stream: true, SSE).
/// Implements the same ILlmClient contract as the Anthropic/Gemini clients,
/// so switching providers is a one-line change wherever the client is built.
/// </summary>
public sealed class OpenAiLlmClient : ILlmClient
{
    private readonly HttpClient _http;
    private readonly string _model;

    public OpenAiLlmClient(HttpClient http, string apiKey, string model = "gpt-4o")
    {
        _http = http;
        _http.BaseAddress ??= new Uri("https://api.openai.com/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        _model = model;
    }

    public async IAsyncEnumerable<string> StreamAnswerAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> conversation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // OpenAI's Chat Completions API takes the system prompt as a normal
        // message with role "system", prepended to the conversation.
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        messages.AddRange(conversation.Select(m => (object)new { role = m.Role, content = m.Content }));

        var payload = new
        {
            model = _model,
            stream = true,
            messages
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
        {
            // EnsureSuccessStatusCode() throws without the response body, which is
            // where OpenAI actually explains a 429 - rate limit vs. no billing/quota
            // set up both return 429, and only the body tells you which.
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(
                $"OpenAI request failed: {(int)response.StatusCode} {response.StatusCode} - {errorBody}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream)
        {
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:")) continue;

            var data = line["data:".Length..].Trim();
            if (data == "[DONE]") yield break;

            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;

            // choices[0].delta.content carries each incremental token.
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var delta = choices[0].GetProperty("delta");
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    var text = content.GetString();
                    if (!string.IsNullOrEmpty(text))
                        yield return text;
                }
            }
        }
    }
}
