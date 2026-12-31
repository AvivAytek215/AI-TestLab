using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Inserts complete test runs and reads detached aggregates from PostgreSQL.</summary>
/// <remarks>Not registered for API use until serialized mutations are supported.</remarks>
public sealed class PostgresTestRunRepository : ITestRunRepository
{
    private readonly IDbContextFactory<AiTestLabDbContext> _factory;

    /// <summary>Initializes the repository with a factory for operation-local contexts.</summary>
    /// <param name="factory">Creates a fresh PostgreSQL context for each operation.</param>
    /// <exception cref="ArgumentNullException">The factory is null.</exception>
    public PostgresTestRunRepository(IDbContextFactory<AiTestLabDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <inheritdoc />
    /// <remarks>Keep the run stable during the copy. One transactional save inserts the complete graph.</remarks>
    /// <exception cref="ArgumentNullException">The run is null.</exception>
    /// <exception cref="InvalidOperationException">A run with the same identifier already exists.</exception>
    public async Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(testRun);

        var row = TestRunPersistenceMapper.ToRow(testRun);
        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        context.TestRuns.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, TableName: "test_runs", ConstraintName: "PK_test_runs" })
        {
            throw new InvalidOperationException($"A test run with ID '{testRun.Id}' already exists.", error);
        }
    }

    /// <inheritdoc />
    /// <remarks>Loads all readings in one statement. Changes to the returned run are never tracked.</remarks>
    /// <exception cref="InvalidDataException">The stored aggregate failed restoration.</exception>
    public async Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        var row = await context.TestRuns.AsNoTracking().AsSingleQuery()
            .Include(run => run.Measurements.OrderBy(reading => reading.Position))
            .SingleOrDefaultAsync(run => run.Id == id, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return row is null ? null : TestRunPersistenceMapper.ToDomain(row);
    }

    /// <summary>Serialized mutations and snapshot callbacks are not supported yet.</summary>
    /// <exception cref="NotSupportedException">Always thrown without invoking the callback.</exception>
    public Task<TResult?> MutateAsync<TResult>(
        Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
        where TResult : class =>
        throw new NotSupportedException("PostgreSQL test run mutations are not implemented.");
}
