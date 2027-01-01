using AiTestLab.Infrastructure.Persistence;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Checks repository guards without a database connection.</summary>
public class PostgresTestRunRepositoryTests
{
    private readonly PostgresTestRunRepository _repository = new(new UnexpectedFactory());

    /// <summary>A factory is required for context ownership.</summary>
    [Fact]
    public void Constructor_RejectsNullFactory() =>
        Assert.Throws<ArgumentNullException>("factory", () => new PostgresTestRunRepository(null!));

    /// <summary>Missing input is rejected before context creation.</summary>
    [Fact]
    public Task AddAsync_RejectsNullRun() =>
        Assert.ThrowsAsync<ArgumentNullException>("testRun", () => _repository.AddAsync(null!));

    /// <summary>Pre-canceled reads and writes preserve the caller's token without opening a context.</summary>
    [Fact]
    public async Task CanceledOperations_SkipContextCreation()
    {
        var token = new CancellationToken(true);
        var write = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _repository.AddAsync(new("Sensor", DateTimeOffset.UnixEpoch), token));
        var read = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _repository.GetByIdAsync(Guid.NewGuid(), token));
        var mutation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _repository.MutateAsync(Guid.NewGuid(), run => run.DeviceId, token));
        Assert.Equal(token, mutation.CancellationToken);
        Assert.Equal(token, write.CancellationToken);
        Assert.Equal(token, read.CancellationToken);
    }

    /// <summary>A missing callback is rejected before opening a context.</summary>
    [Fact]
    public Task MutateAsync_RejectsNullCallback() =>
        Assert.ThrowsAsync<ArgumentNullException>("mutation", () =>
            _repository.MutateAsync<string>(Guid.NewGuid(), null!));

    private sealed class UnexpectedFactory : IDbContextFactory<AiTestLabDbContext>
    {
        public AiTestLabDbContext CreateDbContext() => throw new InvalidOperationException("Unexpected context creation.");
    }
}
