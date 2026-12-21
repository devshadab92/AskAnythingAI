namespace AskAnythingAI.App.Settings;

/// <summary>The only two kinds of LLM the app distinguishes.</summary>
public enum LlmMode
{
    /// <summary>Cloud API: needs a base URL, API key and model name.</summary>
    Online,
    /// <summary>Server on this PC (Ollama, LM Studio, llama.cpp...): base URL and model name; key optional.</summary>
    Local
}

/// <summary>Connection details for one LLM. Identical shape for every provider.</summary>
public sealed class LlmEndpoint
{
    /// <summary>OpenAI-compatible base URL including the version prefix, e.g. https://api.openai.com/v1</summary>
    public string BaseUrl { get; set; } = "";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "";

    /// <summary>Optional JSON object merged into each request, e.g. {"max_tokens":250}.</summary>
    public string ExtraBodyJson { get; set; } = "";
}

/// <summary>A convenience entry that pre-fills the base URL and a sample model. Pure data.</summary>
/// <param name="ExtraBodyJson">Request options that suit this provider (e.g. answer-length cap); "" = none.</param>
public sealed record LlmPreset(string Name, string BaseUrl, string SampleModel, string ExtraBodyJson = "")
{
    public bool IsCustom => BaseUrl.Length == 0;
}

/// <summary>
/// Known providers. Adding a provider = adding one line here (or just typing its URL in
/// Settings with "Custom"); no other code changes.
/// </summary>
public static class LlmPresets
{
    public const string GroqUrl = "https://api.groq.com/openai/v1";
    public const string GroqDefaultModel = "llama-3.3-70b-versatile";
    public const string ShortAnswers = "{\"max_tokens\":250}";
    public const string OpenAiUrl = "https://api.openai.com/v1";
    public const string GeminiUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
    public const string AnthropicUrl = "https://api.anthropic.com/v1";
    public const string OllamaUrl = "http://localhost:11434/v1";

    private static readonly LlmPreset[] OnlinePresets =
    {
        // Groq first: very fast inference (hundreds of tokens/s), so answers start and finish quickly.
        new("Groq (fast - recommended)", GroqUrl, GroqDefaultModel, ShortAnswers),
        new("OpenAI", OpenAiUrl, "gpt-4o"),
        new("Google Gemini", GeminiUrl, "gemini-2.5-flash"),
        new("Anthropic (OpenAI-compatible endpoint)", AnthropicUrl, "claude-sonnet-4-6"),
        // reasoning effort "none" skips the hidden thinking phase on models that allow it.
        new("OpenRouter", "https://openrouter.ai/api/v1", "openai/gpt-4o-mini",
            "{\"max_tokens\":250,\"reasoning\":{\"effort\":\"none\"}}"),
        new("Custom (any OpenAI-compatible API)", "", "")
    };

    private static readonly LlmPreset[] LocalPresets =
    {
        new("Ollama", OllamaUrl, "gemma4:e2b", ShortAnswers),
        new("LM Studio", "http://localhost:1234/v1", "", ShortAnswers),
        new("llama.cpp server", "http://localhost:8080/v1", "", ShortAnswers),
        new("Custom (any local OpenAI-compatible server)", "", "")
    };

    public static IReadOnlyList<LlmPreset> For(LlmMode mode) => mode == LlmMode.Local ? LocalPresets : OnlinePresets;
}
