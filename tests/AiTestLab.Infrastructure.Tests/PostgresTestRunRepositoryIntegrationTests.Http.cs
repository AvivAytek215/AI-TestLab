using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AiTestLab.Api;
using AiTestLab.Api.Contracts;
using AiTestLab.Api.Controllers;
using AiTestLab.Application.Abstractions;
using AiTestLab.Domain.Entities;
using AiTestLab.Domain.ValueObjects;
using AiTestLab.Infrastructure.Repositories;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

public sealed partial class PostgresTestRunRepositoryIntegrationTests
{
    private const string Route = "/api/testruns";

    // Count diagnostics without retaining provider messages or connection metadata.
    private sealed class LogCounter : ILoggerProvider, ILogger
    {
        private int _count;
        internal int Count => Volatile.Read(ref _count);
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Interlocked.Increment(ref _count);
    }

    private static async Task<WebApplication> BuildHostAsync(LogCounter? diagnostics = null)
    {
        var settings = await LocalSettingsAsync();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        if (diagnostics is not null)
            builder.Logging.AddProvider(diagnostics)
                .AddFilter<LogCounter>((category, _) => category?.StartsWith("Microsoft.EntityFrameworkCore",
                    StringComparison.Ordinal) == true);
        builder.Configuration["Storage:Provider"] = "PostgreSql";
        builder.Configuration["ConnectionStrings:AiTestLab"] = settings.ConnectionString;
        builder.Services.AddTestRunServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(TestRunsController).Assembly);
        var app = builder.Build();
        app.MapControllers();
        app.Urls.Add("http://127.0.0.1:0");
        return app;
    }

    private static async Task<HttpClient> StartClientAsync(WebApplication app)
    {
        Assert.Null(await app.Services.CheckStorageAsync());
        await app.StartAsync();
        return new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
    }

    private async Task CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(Route, new { _run.DeviceId, _run.StartedAt });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<CreateTestRunResponse>();
        Assert.NotNull(created);
        _run = TestRun.Restore(created.Id, _run.DeviceId, _run.StartedAt);
        Assert.Equal(_run.DeviceId, created.DeviceId);
        Assert.True(_run.StartedAt.EqualsExact(created.StartedAt));
    }

    private async Task<AddMeasurementResponse> AppendAsync(HttpClient client, double value)
    {
        using var response = await client.PostAsJsonAsync($"{Route}/{_run.Id}/measurements",
            new { type = "Voltage", value, unit = "V", allowedMin = 4, allowedMax = 6 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var reading = await response.Content.ReadFromJsonAsync<AddMeasurementResponse>();
        Assert.NotNull(reading);
        // Record server-generated fixture IDs for the existing restricted cleanup.
        lock (_run)
            _run.AddMeasurement(Measurement.Restore(reading.Id, "Voltage", value, "V", new MeasurementRange(4, 6)));
        Assert.Equal(new AddMeasurementResponse(reading.Id, "Voltage", value, "V", new(4, 6), value <= 6), reading);
        return reading;
    }

    /// <summary>Both GET contracts retain ordered results across independent host lifetimes.</summary>
    [LocalPostgresFact]
    public async Task Http_FreshHostReadsCommittedDetailsAndAnalysis()
    {
        AddMeasurementResponse passing, failing;
        await using (var first = await BuildHostAsync())
        {
            using var writer = await StartClientAsync(first);
            await CreateAsync(writer);
            passing = await AppendAsync(writer, 5);
            failing = await AppendAsync(writer, 7);
        }

        var diagnostics = new LogCounter();
        await using var second = await BuildHostAsync(diagnostics);
        using var client = await StartClientAsync(second);
        Assert.Equal(0, diagnostics.Count);
        var path = $"{Route}/{_run.Id}";
        using var detailsResponse = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, detailsResponse.StatusCode);
        Assert.True(diagnostics.Count > 0, "Request-time EF logging should remain active.");
        var details = await detailsResponse.Content.ReadFromJsonAsync<TestRunDetailsResponse>();
        Assert.NotNull(details);
        Assert.Equal(_run.Id, details.Id);
        Assert.Equal(_run.DeviceId, details.DeviceId);
        Assert.True(_run.StartedAt.EqualsExact(details.StartedAt));
        Assert.True(details.HasMeasurements);
        Assert.False(details.IsSuccessful);
        Assert.Equal(new[] { passing, failing }, details.Measurements);

        using var response = await client.GetAsync(path + "/analysis");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var analysis = await response.Content.ReadFromJsonAsync<TestRunAnalysisResponse>();
        Assert.NotNull(analysis);
        Assert.Equal(_run.Id, analysis.TestRunId);
        Assert.True(analysis.HasMeasurements);
        Assert.False(analysis.IsSuccessful);
        Assert.Equal((2, 1, 1, 50d), (analysis.TotalMeasurements, analysis.PassedMeasurements,
            analysis.FailedMeasurements, analysis.PassRatePercentage));
        Assert.Equal(new[]
        {
            new MeasurementDeviationResponse(passing.Id, "Voltage", "V", true, "None", 0, 0),
            new MeasurementDeviationResponse(failing.Id, "Voltage", "V", false, "AboveMaximum", 1, 50)
        }, analysis.Deviations);
    }

    /// <summary>A fresh API host returns the same persisted history as the direct PostgreSQL reader.</summary>
    [LocalPostgresFact]
    public async Task Http_HistoryMatchesReaderAcrossHosts()
    {
        await using (var first = await BuildHostAsync())
        {
            using var writer = await StartClientAsync(first);
            await CreateAsync(writer);
            await AppendAsync(writer, 5);
            await AppendAsync(writer, 7);
        }

        var reader = new PostgresTestRunHistoryReader(new Factory(_connection));
        var expected = await reader.ReadAsync(new(_run.DeviceId, _run.StartedAt, _run.StartedAt, PageSize: 1));
        var stored = Assert.Single(expected.Items);
        await using var second = await BuildHostAsync();
        using var client = await StartClientAsync(second);
        var instant = Uri.EscapeDataString(_run.StartedAt.ToString("O"));
        var path = $"{Route}?deviceId={Uri.EscapeDataString(_run.DeviceId)}&startedAtFrom={instant}" +
            $"&startedAtTo={instant}&pageSize=1";
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await response.Content.ReadFromJsonAsync<TestRunHistoryResponse>();
        Assert.NotNull(page);
        Assert.Equal((expected.PageNumber, expected.PageSize, expected.TotalCount),
            (page.PageNumber, page.PageSize, page.TotalCount));
        var item = Assert.Single(page.Items);
        Assert.Equal(new TestRunHistoryItemResponse(stored.Id, stored.DeviceId, stored.StartedAt,
            stored.HasMeasurements, stored.IsSuccessful), item);
        Assert.True(_run.StartedAt.EqualsExact(item.StartedAt));
        var beyond = await client.GetFromJsonAsync<TestRunHistoryResponse>(path + "&pageNumber=2");
        Assert.NotNull(beyond);
        Assert.True(beyond.Items.IsEmpty);
        Assert.Equal(expected.TotalCount, beyond.TotalCount);
    }

    /// <summary>Committed API writes produce the same analytics in a fresh host and the direct reader.</summary>
    [LocalPostgresFact]
    public async Task Http_AnalyticsMatchesReaderAcrossHosts()
    {
        var path = $"{Route}/analytics?deviceId={Uri.EscapeDataString(_run.DeviceId)}";
        await using (var first = await BuildHostAsync())
        {
            using var writer = await StartClientAsync(first);
            Assert.Equal(new TestRunAnalyticsResponse(0, 0, 0, 0, 0, null),
                await writer.GetFromJsonAsync<TestRunAnalyticsResponse>(path));
            await CreateAsync(writer);
            await AppendAsync(writer, 5);
            Assert.Equal(new TestRunAnalyticsResponse(1, 1, 0, 0, 1, 100d),
                await writer.GetFromJsonAsync<TestRunAnalyticsResponse>(path));
            await AppendAsync(writer, 7);
        }

        var reader = new PostgresTestRunAnalyticsReader(new Factory(_connection));
        var expected = await reader.ReadAsync(new(_run.DeviceId, _run.StartedAt, _run.StartedAt));
        Assert.Equal(1L, expected.FailedRuns);
        await using var second = await BuildHostAsync();
        using var client = await StartClientAsync(second);
        var instant = Uri.EscapeDataString(_run.StartedAt.ToString("O"));
        using var response = await client.GetAsync($"{path}&startedAtFrom={instant}&startedAtTo={instant}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var actual = await response.Content.ReadFromJsonAsync<TestRunAnalyticsResponse>();
        Assert.Equal(new TestRunAnalyticsResponse(expected.TotalRuns, expected.SuccessfulRuns, expected.FailedRuns,
            expected.RunsWithoutMeasurements, expected.RunsWithMeasurements, expected.PassRatePercentage), actual);

        using var invalid = await client.GetAsync(path + "&startedAtFrom=invalid");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("startedAtFrom", out _));
    }

    /// <summary>Committed HTTP writes straddling UTC midnight agree with storage in a fresh host.</summary>
    [LocalPostgresFact]
    public async Task Http_TrendsMatchReaderAcrossHosts()
    {
        var path = $"{Route}/trends?deviceId={Uri.EscapeDataString(_run.DeviceId)}";
        var boundary = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await using (var first = await BuildHostAsync())
        {
            using var writer = await StartClientAsync(first);
            _run = new TestRun(_run.DeviceId, boundary.AddTicks(-1).ToOffset(TimeSpan.FromHours(2)));
            await CreateAsync(writer);
            await AppendAsync(writer, 5);
            _additionalRuns.Add(_run);
            _run = new TestRun(_run.DeviceId, boundary.ToOffset(TimeSpan.FromHours(-4)));
            await CreateAsync(writer);
            await AppendAsync(writer, 7);
            var daily = await writer.GetFromJsonAsync<TestRunTrendsResponse>(path);
            Assert.NotNull(daily);
            Assert.Equal(2, daily.Buckets.Length);
        }

        await using var second = await BuildHostAsync();
        using var client = await StartClientAsync(second);
        var reader = new PostgresTestRunTrendsReader(new Factory(_connection));
        foreach (var period in Enum.GetValues<TestRunTrendGranularity>())
        {
            var expected = await reader.ReadAsync(new(_run.DeviceId, Granularity: period));
            var actual = await client.GetFromJsonAsync<TestRunTrendsResponse>($"{path}&granularity={period}");
            Assert.NotNull(actual);
            Assert.Equal(period.ToString(), actual.Granularity);
            Assert.Equal(2, actual.Buckets.Length);
            Assert.Equal(1L, actual.Buckets[0].SuccessfulRuns);
            Assert.Equal(1L, actual.Buckets[1].FailedRuns);
            Assert.True(boundary.EqualsExact(actual.Buckets[1].BucketStartUtc));
            Assert.Equal(expected.Buckets.Select(b => new TestRunTrendBucketResponse(b.BucketStartUtc,
                b.TotalRuns, b.SuccessfulRuns, b.FailedRuns, b.RunsWithoutMeasurements,
                b.RunsWithMeasurements, b.PassRatePercentage)), actual.Buckets);
        }

        foreach (var filter in new[] { "granularity=1", "startedAtTo=invalid" })
        {
            using var invalid = await client.GetAsync($"{path}&{filter}");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(problem.GetProperty("errors").TryGetProperty(filter.Split('=')[0], out _));
        }
    }

    /// <summary>Overlapping requests to one parent persist both generated measurement IDs.</summary>
    [LocalPostgresFact]
    public async Task Http_ConcurrentAppendsArePreserved()
    {
        await using var app = await BuildHostAsync();
        using var client = await StartClientAsync(app);
        await CreateAsync(client);
        var results = await Task.WhenAll(AppendAsync(client, 5), AppendAsync(client, 7));
        var details = await client.GetFromJsonAsync<TestRunDetailsResponse>($"{Route}/{_run.Id}");
        Assert.NotNull(details);
        Assert.Equal(results.OrderBy(m => m.Id), details.Measurements.OrderBy(m => m.Id));
    }

    /// <summary>Invalid and unknown IDs retain their HTTP validation and lookup behavior.</summary>
    [LocalPostgresFact]
    public async Task Http_InvalidAndMissingIds()
    {
        await using var app = await BuildHostAsync();
        using var client = await StartClientAsync(app);
        foreach (var suffix in new[] { "", "/analysis", "/measurements" })
        {
            Task<HttpResponseMessage> Send(string id) => suffix == "/measurements"
                ? client.PostAsJsonAsync($"{Route}/{id}{suffix}",
                    new { type = "Voltage", value = 5, unit = "V", allowedMin = 4, allowedMax = 6 })
                : client.GetAsync($"{Route}/{id}{suffix}");
            using var invalid = await Send("bad-id");
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(problem.GetProperty("errors").TryGetProperty("id", out _));
            using var missing = await Send(_run.Id.ToString());
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    /// <summary>A session without visible migrations cannot start serving requests.</summary>
    [LocalPostgresFact]
    public async Task Http_UninitializedSearchPathFailsStartup()
    {
        var settings = await LocalSettingsAsync();
        settings.SearchPath = "pg_catalog";
        await StorageRegistrationTests.AssertStartupFailureAsync(settings.ConnectionString,
            "PostgreSQL startup failed: incompatible schema or migration history.");
    }

    /// <summary>A nonexistent local login cannot start the host or expose authentication diagnostics.</summary>
    [LocalPostgresFact]
    public async Task Http_InvalidLoginFailsStartup()
    {
        var settings = await LocalSettingsAsync();
        settings.Username = $"synthetic_{Guid.NewGuid():N}";
        settings.Password = Guid.NewGuid().ToString("N");
        await StorageRegistrationTests.AssertStartupFailureAsync(settings.ConnectionString,
            "PostgreSQL startup failed: authentication rejected.");
    }
}
