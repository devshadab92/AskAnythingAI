namespace AskAnythingAI.Core.Session;

/// <summary>
/// Everything that shapes how answers are tailored: resume text, job description,
/// and any freeform extra instructions the user pastes in before a session.
/// </summary>
public sealed class SessionContext
{
    public const string DefaultRolePrompt =
        "You are a Sr. Full Stack .NET application developer (C#, ASP.NET Core, Angular, SQL Server). " +
        "Answer the interview question directly in at most 6 short sentences or one short code block, " +
        "then one line of explanation. No preamble, no alternatives unless asked.";

    /// <summary>Who the model should act as. Falls back to <see cref="DefaultRolePrompt"/> when empty.</summary>
    public string? RolePrompt { get; set; }

    // Optional: leave empty to keep the prompt short (much faster on local models).
    public string? ResumeText { get; set; }
    public string? JobDescription { get; set; }
    public string? ExtraInstructions { get; set; }

    public string BuildSystemPrompt()
    {
        var parts = new List<string>
        {
            string.IsNullOrWhiteSpace(RolePrompt) ? DefaultRolePrompt : RolePrompt.Trim()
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
