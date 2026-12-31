using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Provides a connection-free PostgreSQL model for EF migration tooling.</summary>
public sealed class AiTestLabDbContextFactory : IDesignTimeDbContextFactory<AiTestLabDbContext>
{
    /// <inheritdoc />
    public AiTestLabDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AiTestLabDbContext>().UseNpgsql().Options);
}
