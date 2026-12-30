using AiTestLab.Api;
using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Verifies the test run service lifetimes configured by the API.</summary>
public class TestRunServiceRegistrationTests
{
    /// <summary>Each scope gets its own service and can retrieve runs saved by earlier scopes.</summary>
    [Fact]
    public async Task AddTestRunServices_ScopesCreationAndSharesStorage()
    {
        using var provider = new ServiceCollection()
            .AddTestRunServices()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        CreateTestRunService firstService;
        ITestRunRepository firstRepository;
        Guid runId;
        using (var first = provider.CreateScope())
        {
            firstService = first.ServiceProvider.GetRequiredService<CreateTestRunService>();
            Assert.Same(firstService, first.ServiceProvider.GetRequiredService<CreateTestRunService>());
            firstRepository = first.ServiceProvider.GetRequiredService<ITestRunRepository>();
            Assert.IsType<InMemoryTestRunRepository>(firstRepository);

            var run = await firstService.ExecuteAsync("Device A", DateTimeOffset.UnixEpoch);
            runId = run.Id;
        }

        using var second = provider.CreateScope();
        Assert.NotSame(firstService, second.ServiceProvider.GetRequiredService<CreateTestRunService>());
        var repository = second.ServiceProvider.GetRequiredService<ITestRunRepository>();
        Assert.Same(firstRepository, repository);
        Assert.Equal(runId, (await repository.GetByIdAsync(runId))?.Id);
    }
}
