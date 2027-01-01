using System.Diagnostics;
using AiTestLab.Api;
using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Infrastructure.Persistence;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Checks explicit storage selection without opening any database connections.</summary>
public sealed class StorageRegistrationTests
{
    /// <summary>An unreachable server produces only a safe diagnostic and an ordinary failure exit.</summary>
    [Fact]
    public Task UnreachableServer_ExitsWithoutProviderDiagnostics() =>
        AssertStartupFailureAsync("Host=127.0.0.1;Port=1;Database=synthetic_db;Username=synthetic_user;Timeout=2",
            "PostgreSQL startup failed: check connectivity, configuration and permissions.");

    // Run the actual entry point with its normal log providers. Never echo captured diagnostics on failure.
    internal static async Task AssertStartupFailureAsync(string connection, string expected)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(TestRunServiceCollectionExtensions).Assembly.Location);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["Storage__Provider"] = "PostgreSql";
        start.Environment["ConnectionStrings__AiTestLab"] = connection;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(1, process.ExitCode);
            Assert.True((await stdout).Length == 0, "Unexpected startup output.");
            Assert.True((await stderr).Trim() == expected, "Unexpected startup diagnostic.");
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
        }
    }

    private static IConfiguration Settings(string? provider, string? connection = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Provider"] = provider,
            ["ConnectionStrings:AiTestLab"] = connection
        }).Build();

    /// <summary>Only the two documented provider names are accepted.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("postgres")]
    [InlineData("inmemory")]
    public void InvalidProvider_FailsRegistration(string? provider) =>
        Assert.Contains("Storage:Provider", Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddTestRunServices(Settings(provider))).Message);

    /// <summary>Missing or malformed PostgreSQL settings never select temporary storage.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("invalid")]
    public void InvalidConnection_FailsRegistration(string? connection) =>
        Assert.Contains("ConnectionStrings:AiTestLab", Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddTestRunServices(Settings("PostgreSql", connection))).Message);

    /// <summary>Both paths provide one repository and the same scoped use cases.</summary>
    [Theory]
    [InlineData("InMemory", typeof(InMemoryTestRunRepository), ServiceLifetime.Singleton)]
    [InlineData("PostgreSql", typeof(PostgresTestRunRepository), ServiceLifetime.Scoped)]
    public void Provider_RegistersExpectedServices(string provider, Type implementation, ServiceLifetime lifetime)
    {
        var services = new ServiceCollection();
        services.AddTestRunServices(Settings(provider, "Host=127.0.0.1;Database=unused"));
        var registration = Assert.Single(services, d => d.ServiceType == typeof(ITestRunRepository));
        Assert.Equal(lifetime, registration.Lifetime);
        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(ITestRunHistoryReader)).Lifetime);
        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(ITestRunAnalyticsReader)).Lifetime);
        Assert.Equal(lifetime, Assert.Single(services, d => d.ServiceType == typeof(ITestRunTrendsReader)).Lifetime);
        using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ITestRunRepository>();
        Assert.IsType(implementation, repository);
        var reader = scope.ServiceProvider.GetRequiredService<ITestRunHistoryReader>();
        var analytics = scope.ServiceProvider.GetRequiredService<ITestRunAnalyticsReader>();
        var trends = scope.ServiceProvider.GetRequiredService<ITestRunTrendsReader>();
        if (provider == "InMemory")
        {
            Assert.Same(root.GetRequiredService<InMemoryTestRunRepository>(), repository);
            Assert.IsType<InMemoryTestRunHistoryReader>(reader);
            Assert.IsType<InMemoryTestRunAnalyticsReader>(analytics);
            Assert.IsType<InMemoryTestRunTrendsReader>(trends);
        }
        else
        {
            Assert.IsType<PostgresTestRunHistoryReader>(reader);
            Assert.IsType<PostgresTestRunAnalyticsReader>(analytics);
            Assert.IsType<PostgresTestRunTrendsReader>(trends);
            Assert.Equal(ServiceLifetime.Singleton,
                Assert.Single(services, d => d.ServiceType == typeof(IDbContextFactory<AiTestLabDbContext>)).Lifetime);
        }
        Assert.Equal(provider == "PostgreSql", root.GetService<IDbContextFactory<AiTestLabDbContext>>() != null);
        foreach (var type in new[] { typeof(CreateTestRunService), typeof(GetTestRunService), typeof(GetTestRunHistoryService),
            typeof(GetTestRunAnalyticsService), typeof(GetTestRunTrendsService), typeof(AddMeasurementService), typeof(TestRunAnalysisService), typeof(MeasurementDeviationAnalysisService) })
        {
            Assert.Equal(ServiceLifetime.Scoped, Assert.Single(services, d => d.ServiceType == type).Lifetime);
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(type));
        }
    }
}
