using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using Xunit;

namespace AiTestLab.Application.Tests;

/// <summary>Verifies lookup delegation and repository outcomes.</summary>
public class GetTestRunServiceTests
{
    /// <summary>Lookup requires a repository.</summary>
    [Fact]
    public void Constructor_RejectsNullRepository() =>
        Assert.Throws<ArgumentNullException>("repository", () => new GetTestRunService(null!));

    /// <summary>The repository receives the requested ID and original cancellation token.</summary>
    [Fact]
    public async Task ExecuteAsync_ForwardsArgumentsAndReturnsSnapshot()
    {
        var run = new TestRun("A", DateTimeOffset.UnixEpoch);
        using var source = new CancellationTokenSource();
        var service = new GetTestRunService(new LookupRepository((id, token) =>
        {
            Assert.Equal(run.Id, id);
            Assert.Equal(source.Token, token);
            return Task.FromResult<TestRun?>(run);
        }));

        var snapshot = await service.ExecuteAsync(run.Id, source.Token);
        Assert.NotNull(snapshot);
        Assert.Equal(run.Id, snapshot.Id);
        Assert.Empty(snapshot.Measurements);
    }

    /// <summary>A missing run remains a null result.</summary>
    [Fact]
    public async Task ExecuteAsync_ReturnsNullWhenMissing()
    {
        var service = new GetTestRunService(new LookupRepository((_, _) => Task.FromResult<TestRun?>(null)));
        Assert.Null(await service.ExecuteAsync(Guid.NewGuid()));
    }

    /// <summary>Cancellation reaches the caller with the original token.</summary>
    [Fact]
    public async Task ExecuteAsync_PropagatesCancellation()
    {
        var token = new CancellationToken(true);
        var service = new GetTestRunService(new LookupRepository((_, ct) => Task.FromCanceled<TestRun?>(ct)));
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(Guid.NewGuid(), token));
        Assert.Equal(token, error.CancellationToken);
    }

    /// <summary>Storage failures are distinct from missing records.</summary>
    [Fact]
    public async Task ExecuteAsync_PropagatesFailure()
    {
        var failure = new InvalidOperationException("Lookup failed.");
        var service = new GetTestRunService(new LookupRepository((_, _) => Task.FromException<TestRun?>(failure)));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(Guid.NewGuid())));
    }

    private sealed class LookupRepository(Func<Guid, CancellationToken, Task<TestRun?>> lookup) : ITestRunRepository
    {
        /// <inheritdoc />
        public async Task<TResult?> MutateAsync<TResult>(
            Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
            where TResult : class
        {
            var run = await lookup(id, cancellationToken);
            return run is null ? null : mutation(run);
        }

        /// <inheritdoc />
        public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
