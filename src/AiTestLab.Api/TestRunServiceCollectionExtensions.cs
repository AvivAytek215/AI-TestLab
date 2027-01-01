using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Infrastructure.Persistence;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiTestLab.Api;

/// <summary>Configures the API's test run dependencies.</summary>
public static class TestRunServiceCollectionExtensions
{
    /// <summary>Shares in-memory storage across requests and scopes test run services to each request.</summary>
    /// <param name="services">The service collection for the API host.</param>
    /// <returns>The same collection for further configuration.</returns>
    public static IServiceCollection AddTestRunServices(this IServiceCollection services)
    {
        services.AddSingleton<InMemoryTestRunRepository>();
        services.AddSingleton<ITestRunRepository>(provider => provider.GetRequiredService<InMemoryTestRunRepository>());
        services.AddSingleton<ITestRunHistoryReader, InMemoryTestRunHistoryReader>();
        services.AddSingleton<ITestRunAnalyticsReader, InMemoryTestRunAnalyticsReader>();
        services.AddSingleton<ITestRunTrendsReader, InMemoryTestRunTrendsReader>();
        return services.AddUseCases();
    }

    /// <summary>Selects exactly one storage provider and registers its dependencies.</summary>
    /// <exception cref="InvalidOperationException">The provider or connection settings are invalid.</exception>
    public static IServiceCollection AddTestRunServices(this IServiceCollection services, IConfiguration configuration)
    {
        switch (configuration["Storage:Provider"])
        {
            case "InMemory":
                return services.AddTestRunServices();
            case "PostgreSql":
                var connection = configuration.GetConnectionString("AiTestLab");
                if (string.IsNullOrWhiteSpace(connection))
                    throw new InvalidOperationException("PostgreSql requires ConnectionStrings:AiTestLab.");

                try
                {
                    _ = new NpgsqlConnectionStringBuilder(connection);
                }
                catch (ArgumentException)
                {
                    throw new InvalidOperationException("Invalid ConnectionStrings:AiTestLab configuration.");
                }

                services.AddDbContextFactory<AiTestLabDbContext>(options => options.UseNpgsql(connection));
                services.AddScoped<ITestRunRepository, PostgresTestRunRepository>();
                services.AddScoped<ITestRunHistoryReader, PostgresTestRunHistoryReader>();
                services.AddScoped<ITestRunAnalyticsReader, PostgresTestRunAnalyticsReader>();
                services.AddScoped<ITestRunTrendsReader, PostgresTestRunTrendsReader>();
                return services.AddUseCases();
            default:
                throw new InvalidOperationException("Storage:Provider must be InMemory or PostgreSql.");
        }
    }

    private static IServiceCollection AddUseCases(this IServiceCollection services)
    {
        services.AddScoped<CreateTestRunService>();
        services.AddScoped<GetTestRunService>();
        services.AddScoped<GetTestRunHistoryService>();
        services.AddScoped<GetTestRunAnalyticsService>();
        services.AddScoped<GetTestRunTrendsService>();
        services.AddScoped<AddMeasurementService>();
        services.AddScoped<TestRunAnalysisService>();
        services.AddScoped<MeasurementDeviationAnalysisService>();
        return services;
    }
}
