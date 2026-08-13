using Microsoft.EntityFrameworkCore;

namespace AskAnythingAI.Core.Persistence;

public sealed class SessionRecord
{
    public int Id { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class QaEntry
{
    public int Id { get; set; }
    public int SessionId { get; set; }
    public string Question { get; set; } = "";
    public string Answer { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AppDbContext : DbContext
{
    private readonly string _dbPath;

    public AppDbContext(string dbPath)
    {
        _dbPath = dbPath;
    }

    public DbSet<SessionRecord> Sessions => Set<SessionRecord>();
    public DbSet<QaEntry> QaEntries => Set<QaEntry>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseSqlite($"Data Source={_dbPath}");
}
