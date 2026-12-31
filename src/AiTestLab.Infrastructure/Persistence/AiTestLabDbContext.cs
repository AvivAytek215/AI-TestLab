using Microsoft.EntityFrameworkCore;

namespace AiTestLab.Infrastructure.Persistence;

/// <summary>Provides the EF Core context for future test run persistence.</summary>
public sealed class AiTestLabDbContext : DbContext
{
    /// <summary>Initializes the context with the supplied EF Core options.</summary>
    /// <param name="options">The options configured by the caller for this context.</param>
    public AiTestLabDbContext(DbContextOptions<AiTestLabDbContext> options)
        : base(options)
    {
    }
}
