namespace AskAnythingAI.Core.Session;

/// <summary>
/// Everything that shapes how answers are tailored: resume text, job description,
/// and any freeform extra instructions the user pastes in before a session.
/// </summary>
public sealed class SessionContext
{
    public string? ResumeText { get; set; }
    public string? JobDescription { get; set; }
    public string? ExtraInstructions { get; set; }

    public string BuildSystemPrompt()
    {
        var parts = new List<string>
        {
            "You are an assistant helping the user prepare thoughtful, accurate answers " +
            "to interview questions in real time. Be concise and structure answers so " +
            "they're easy to skim and speak from."
        };

        if (!string.IsNullOrWhiteSpace(ResumeText))
            parts.Add($"Candidate resume:\n{ResumeText}");

        if (!string.IsNullOrWhiteSpace(JobDescription))
            parts.Add($"Job description:\n{JobDescription}");

        if (!string.IsNullOrWhiteSpace(ExtraInstructions))
            parts.Add($"Extra instructions:\n{ExtraInstructions}");

        return string.Join("\n\n", parts);
    }
}
