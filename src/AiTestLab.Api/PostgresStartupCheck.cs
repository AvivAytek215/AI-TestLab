using System.Data.Common;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace AiTestLab.Api;

/// <summary>Checks storage before host startup so provider failures never reach host exception logging.</summary>
public static class PostgresStartupCheck
{
    /// <summary>Returns a safe failure message, or null for ready storage or in-memory mode.</summary>
    public static async Task<string?> CheckStorageAsync(this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        var options = services.GetService<DbContextOptions<AiTestLabDbContext>>();
        if (options is null)
            return null;

        // EF logs connection failures before throwing. Isolate only this probe from host log providers.
        var probe = new DbContextOptionsBuilder<AiTestLabDbContext>(options)
            .UseLoggerFactory(NullLoggerFactory.Instance).Options;
        try
        {
            await using var context = new AiTestLabDbContext(probe);
            await context.ValidateSchemaAsync(cancellationToken);
            return null;
        }
        catch (InvalidDataException)
        {
            return "PostgreSQL startup failed: incompatible schema or migration history.";
        }
        catch (PostgresException error) when (error.SqlState is "28P01" or "28000")
        {
            return "PostgreSQL startup failed: authentication rejected.";
        }
        catch (Exception error) when (error is DbException or TimeoutException or ArgumentException or InvalidOperationException)
        {
            return "PostgreSQL startup failed: check connectivity, configuration and permissions.";
        }
    }
}
