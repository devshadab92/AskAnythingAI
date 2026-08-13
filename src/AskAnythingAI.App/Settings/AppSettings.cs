using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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

    /// <summary>"Anthropic", "Gemini", or "OpenAI".</summary>
    public string Provider { get; set; } = "Anthropic";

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
                if (loaded is not null) return loaded;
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
