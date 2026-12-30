using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Infrastructure.Repositories;

namespace AiTestLab.Api;

/// <summary>Configures the API's test run dependencies.</summary>
public static class TestRunServiceCollectionExtensions
{
    /// <summary>Shares in-memory storage across requests and scopes test run services to each request.</summary>
    /// <param name="services">The service collection for the API host.</param>
    /// <returns>The same collection for further configuration.</returns>
    public static IServiceCollection AddTestRunServices(this IServiceCollection services)
    {
        services.AddSingleton<ITestRunRepository, InMemoryTestRunRepository>();
        services.AddScoped<CreateTestRunService>();
        services.AddScoped<GetTestRunService>();
        services.AddScoped<AddMeasurementService>();
        services.AddScoped<TestRunAnalysisService>();
        services.AddScoped<MeasurementDeviationAnalysisService>();
        return services;
    }
}
