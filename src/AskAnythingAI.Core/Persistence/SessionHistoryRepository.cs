namespace AskAnythingAI.Core.Persistence;

/// <summary>
/// Thin persistence layer over SQLite for session/answer history. Each public
/// method opens a short-lived DbContext - the simplest safe pattern for a
/// desktop app where calls are infrequent and not perf-critical.
/// </summary>
public sealed class SessionHistoryRepository
{
    private readonly string _dbPath;

    public SessionHistoryRepository(string? dbPath = null)
    {
        _dbPath = dbPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AskAnythingAI", "history.db");

        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);

        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    private AppDbContext CreateContext() => new(_dbPath);

    public int StartSession()
    {
        using var db = CreateContext();
        var record = new SessionRecord();
        db.Sessions.Add(record);
        db.SaveChanges();
        return record.Id;
    }

    public void EndSession(int sessionId)
    {
        using var db = CreateContext();
        var record = db.Sessions.Find(sessionId);
        if (record is null) return;
        record.EndedAt = DateTimeOffset.UtcNow;
        db.SaveChanges();
    }

    public void RecordQa(int sessionId, string question, string answer)
    {
        using var db = CreateContext();
        db.QaEntries.Add(new QaEntry { SessionId = sessionId, Question = question, Answer = answer });
        db.SaveChanges();
    }

    public List<QaEntry> GetHistory(int sessionId)
    {
        using var db = CreateContext();
        return db.QaEntries.Where(q => q.SessionId == sessionId).OrderBy(q => q.CreatedAt).ToList();
    }
}
