using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AiTestLab.Api;
using AiTestLab.Api.Contracts;
using AiTestLab.Api.Controllers;
using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Exercises test run creation through MVC and at the repository boundary.</summary>
public class TestRunsControllerTests
{
    private const string Route = "/api/testruns";
    private static readonly CreateTestRunRequest Request = new()
    {
        DeviceId = "  Sensor A  ",
        StartedAt = new DateTimeOffset(2026, 1, 5, 9, 30, 0, TimeSpan.FromHours(2))
    };

    private static async Task<WebApplication> StartApiAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddTestRunServices();
        builder.Services.AddControllers().AddApplicationPart(typeof(TestRunsController).Assembly);
        var app = builder.Build();
        app.MapControllers();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        return app;
    }

    /// <summary>The response identifies the stored run without exposing domain state.</summary>
    [Fact]
    public async Task Post_ReturnsOnlyCreatedRunDetails()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.PostAsJsonAsync(Route, Request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "deviceId", "id", "startedAt" }, body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var id = body.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("Sensor A", body.GetProperty("deviceId").GetString());
        Assert.True(Request.StartedAt.EqualsExact(body.GetProperty("startedAt").GetDateTimeOffset()));

        var saved = await app.Services.GetRequiredService<ITestRunRepository>().GetByIdAsync(id);
        Assert.NotNull(saved);
        Assert.Equal("Sensor A", saved.DeviceId);
        Assert.True(Request.StartedAt.EqualsExact(saved.StartedAt));
    }

    /// <summary>Binding failures and domain validation errors use the same problem format.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("""{"deviceId":"A"}""")]
    [InlineData("""{"deviceId":"A","startedAt":null}""")]
    [InlineData("""{"deviceId":"A","startedAt":"invalid"}""")]
    [InlineData("""{"startedAt":"2026-01-05T09:30:00Z"}""")]
    [InlineData("""{"deviceId":null,"startedAt":"2026-01-05T09:30:00Z"}""")]
    [InlineData("""{"deviceId":42,"startedAt":"2026-01-05T09:30:00Z"}""")]
    [InlineData("""{"deviceId":"","startedAt":"2026-01-05T09:30:00Z"}""")]
    [InlineData("""{"deviceId":"  ","startedAt":"2026-01-05T09:30:00Z"}""")]
    public async Task Post_InvalidInputReturnsValidationProblem(string json)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Route, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.NotEmpty(problem.Errors);
    }

    /// <summary>Request cancellation reaches the repository and propagates to the caller.</summary>
    [Fact]
    public async Task Create_ForwardsRequestAborted()
    {
        var token = new CancellationToken(canceled: true);
        var controller = CreateController(token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.Create(Request));
        Assert.Equal(token, error.CancellationToken);
    }

    /// <summary>Storage errors are never reported as device validation failures.</summary>
    [Fact]
    public async Task Create_PropagatesUnrelatedArgumentErrors()
    {
        var controller = CreateController(default);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => controller.Create(Request));
        Assert.Equal("testRun", error.ParamName);
    }

    private static TestRunsController CreateController(CancellationToken token) =>
        new(new CreateTestRunService(new FailingRepository()))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestAborted = token }
            }
        };

    private sealed class FailingRepository : ITestRunRepository
    {
        /// <inheritdoc />
        public Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException(new ArgumentException("Storage rejected the run.", nameof(testRun)));
        }

        /// <inheritdoc />
        public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
