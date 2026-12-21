using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AskAnythingAI.App.Settings;

/// <summary>
/// API keys, provider choice, resume/JD text, and overlay preferences.
/// The whole file is encrypted at rest with Windows DPAPI (tied to the current
/// Windows user account) so keys aren't sitting around as plain JSON on disk.
/// This is a reasonable middle ground for a single-user desktop app; a proper
/// Windows Credential Manager integration would be the next step up.
/// </summary>
public sealed class AppSettings
{
    public string DeepgramApiKey { get; set; } = "";
    public string AnthropicApiKey { get; set; } = "";
    public string GeminiApiKey { get; set; } = "";
    public string OpenAiApiKey { get; set; } = "";
    public string AnthropicModel { get; set; } = "claude-sonnet-4-6";
    public string GeminiModel { get; set; } = "gemini-2.5-flash";
    public string OpenAiModel { get; set; } = "gpt-4o";

    public string OllamaModel { get; set; } = "gemma4:e2b";

    /// <summary>"Deepgram" (cloud) or "Whisper" (local, offline).</summary>
    public string TranscriptionProvider { get; set; } = "Deepgram";

    /// <summary>Whisper ggml model file name (auto-downloaded) or a full path.</summary>
    public string WhisperModel { get; set; } = "ggml-base.en.bin";

    /// <summary>System prompt: who the model should act as.</summary>
    public string SystemPrompt { get; set; } = "You are a Sr. Full Stack .NET application developer (C#, ASP.NET Core, Angular, SQL Server). Answer the interview question directly in at most 6 short sentences or one short code block, then one line of explanation. No preamble, no alternatives unless asked.";

    /// <summary>Off by default: resume + job description make every prompt much longer (slow on local models).</summary>
    public bool IncludeResumeAndJd { get; set; } = false;

    // ---- LLM: one shape for every provider -------------------------------------------
    // Two modes only (Online / Local); each has its own base URL, API key and model name,
    // so switching mode keeps both configurations. New providers need no code changes.

    public LlmMode Mode { get; set; } = LlmMode.Online;

    public LlmEndpoint Online { get; set; } = new()
    {
        BaseUrl = LlmPresets.GroqUrl,
        Model = LlmPresets.GroqDefaultModel,
        ExtraBodyJson = LlmPresets.ShortAnswers
    };

    public LlmEndpoint Local { get; set; } = new()
    {
        BaseUrl = LlmPresets.OllamaUrl,
        Model = "gemma4:e2b",
        ExtraBodyJson = "{\"max_tokens\":250}"   // cap answer length: generation time on CPU is tokens / speed
    };

    [JsonIgnore]
    public LlmEndpoint ActiveLlm => Mode == LlmMode.Local ? Local : Online;

    public bool LlmMigrated { get; set; }

    // Legacy fields (old per-provider settings). Only read once, by MigrateLegacyLlm().
    public string Provider { get; set; } = "";

    public string ResumeText { get; set; } = "";
    public string JobDescription { get; set; } = "";

    public string? SelectedDeviceId { get; set; }

    public double OverlayOpacity { get; set; } = 0.9;
    public double OverlayLeft { get; set; } = 40;
    public double OverlayTop { get; set; } = 40;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AskAnythingAI", "settings.dat");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var protectedBytes = File.ReadAllBytes(FilePath);
                var plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(plainBytes);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null)
                {
                    if (loaded.MigrateLegacyLlm()) loaded.Save();
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupt, unreadable, or undecryptable (e.g. copied from another
            // machine/user) - fall back to defaults rather than crash startup.
        }

        var defaults = new AppSettings();
        defaults.Save();
        return defaults;
    }

    /// <summary>
    /// Converts the old Anthropic/Gemini/OpenAI/Ollama settings into the generic Online/Local
    /// endpoints the first time a settings file from an older version is loaded.
    /// </summary>
    public bool MigrateLegacyLlm()
    {
        if (LlmMigrated) return false;
        LlmMigrated = true;

        LlmEndpoint? FromLegacy(string provider) => provider switch
        {
            "Gemini" => new() { BaseUrl = LlmPresets.GeminiUrl, ApiKey = GeminiApiKey, Model = GeminiModel },
            "OpenAI" => new() { BaseUrl = LlmPresets.OpenAiUrl, ApiKey = OpenAiApiKey, Model = OpenAiModel },
            "Anthropic" => new() { BaseUrl = LlmPresets.AnthropicUrl, ApiKey = AnthropicApiKey, Model = AnthropicModel },
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(OllamaModel)) Local.Model = OllamaModel;

        if (Provider == "Ollama")
        {
            Mode = LlmMode.Local;
            // Keep a cloud config too, if the user ever filled one in.
            Online = new[] { "OpenAI", "Gemini", "Anthropic" }
                .Select(FromLegacy)
                .FirstOrDefault(e => e is not null && !string.IsNullOrWhiteSpace(e.ApiKey)) ?? Online;
        }
        else if (FromLegacy(Provider) is { } cloud)
        {
            Mode = LlmMode.Online;
            Online = cloud;
        }

        return true;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(plainBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);

        File.WriteAllBytes(FilePath, protectedBytes);
    }
}
