using System.Data;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiTestLab.Infrastructure.Repositories;

/// <summary>Stores detached test runs and serializes callbacks per run in PostgreSQL.</summary>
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

    /// <inheritdoc />
    /// <remarks>
    /// Holds the parent lock through commit. The callback must not retain the working run or perform I/O.
    /// Failure before commit rolls back appends. Cancellation cannot interrupt an initiated commit.
    /// A connection failure during commit can leave the outcome unknown. Callbacks are never retried.
    /// </remarks>
    public async Task<TResult?> MutateAsync<TResult>(
        Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(mutation);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = await _factory.CreateDbContextAsync(cancellationToken);
        // Disposal rolls back any uncommitted transaction, including early returns and exceptions.
        await using var transaction = await context.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, cancellationToken);

        var parents = await context.TestRuns
            .FromSql($"SELECT * FROM test_runs WHERE id = {id} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        var parent = parents.SingleOrDefault();
        if (parent is null)
            return null;

        // A new statement sees measurements committed by the previous lock holder while we waited.
        var original = await context.Measurements.AsNoTracking()
            .Where(item => item.TestRunId == id).OrderBy(item => item.Position)
            .ToListAsync(cancellationToken);
        foreach (var item in original)
            parent.Measurements.Add(item);

        var run = TestRunPersistenceMapper.ToDomain(parent);
        var count = run.MeasurementCount;
        cancellationToken.ThrowIfCancellationRequested();
        var result = mutation(run);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null || ReferenceEquals(result, run))
            throw new InvalidOperationException("Return a non-null result independent of the working run.");

        // Existing measurements are immutable, so their ordered IDs identify the original prefix.
        if (!run.Measurements.Take(count).Select(m => m.Id).SequenceEqual(original.Select(m => m.Id)))
            throw new InvalidOperationException("Only measurement appends are supported.");

        if (run.MeasurementCount > count)
        {
            for (var position = count; position < run.MeasurementCount; position++)
                context.Measurements.Add(TestRunPersistenceMapper.ToRow(id, run.Measurements[position], position));

            await context.SaveChangesAsync(cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None);
        return result;
    }
}
