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
using AiTestLab.Domain.ValueObjects;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Exercises test run creation, retrieval and measurement recording through MVC and at the repository boundary.</summary>
public class TestRunsControllerTests
{
    private const string Route = "/api/testruns";
    private static readonly CreateTestRunRequest Request = new()
    {
        DeviceId = "  Sensor A  ",
        StartedAt = new DateTimeOffset(2026, 1, 5, 9, 30, 0, TimeSpan.FromHours(2))
    };

    private static readonly AddMeasurementRequest Reading = new()
    {
        Type = " Voltage ", Value = 5, Unit = " V ", AllowedMin = 4, AllowedMax = 6
    };

    private static async Task<WebApplication> StartApiAsync(ITestRunRepository? repository = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddTestRunServices();
        if (repository is not null)
            builder.Services.AddSingleton(repository);
        if (repository is ITestRunHistoryReader history)
            builder.Services.AddSingleton(history);
        if (repository is ITestRunAnalyticsReader analytics)
            builder.Services.AddSingleton(analytics);
        if (repository is ITestRunTrendsReader trends)
            builder.Services.AddSingleton(trends);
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

    /// <summary>An empty run retains its creation fields and has no successful result.</summary>
    [Fact]
    public async Task Get_AfterPostReturnsStoredDetails()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var created = await client.PostAsJsonAsync(Route, Request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Null(created.Headers.Location);
        var saved = await created.Content.ReadFromJsonAsync<JsonElement>();

        using var response = await client.GetAsync($"{Route}/{saved.GetProperty("id").GetGuid()}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var details = await response.Content.ReadFromJsonAsync<JsonElement>();
        var expected = JsonSerializer.SerializeToElement(new
        {
            id = saved.GetProperty("id"),
            deviceId = saved.GetProperty("deviceId"),
            startedAt = saved.GetProperty("startedAt"),
            hasMeasurements = false,
            isSuccessful = false,
            measurements = Array.Empty<object>()
        });
        Assert.True(JsonElement.DeepEquals(expected, details));
    }

    /// <summary>GET preserves insertion order and reflects both passing and mixed results.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task Get_ReturnsOrderedMeasurementsAndEvaluation(double secondValue, bool successful)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var created = await client.PostAsJsonAsync(Route, Request);
        var run = await created.Content.ReadFromJsonAsync<CreateTestRunResponse>();
        Assert.NotNull(run);
        var path = $"{Route}/{run.Id}";
        using var first = await client.PostAsJsonAsync($"{path}/measurements", Reading);
        using var second = await client.PostAsJsonAsync($"{path}/measurements",
            new { type = "Current", value = secondValue, unit = "A", allowedMin = 0, allowedMax = 2 });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var voltage = await first.Content.ReadFromJsonAsync<JsonElement>();
        var current = await second.Content.ReadFromJsonAsync<JsonElement>();

        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var details = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(details.GetProperty("hasMeasurements").GetBoolean());
        Assert.Equal(successful, details.GetProperty("isSuccessful").GetBoolean());
        var measurements = details.GetProperty("measurements");
        Assert.Equal(2, measurements.GetArrayLength());
        Assert.True(JsonElement.DeepEquals(voltage, measurements[0]));
        Assert.True(JsonElement.DeepEquals(current, measurements[1]));
        Assert.Equal(successful, measurements[1].GetProperty("isWithinRange").GetBoolean());
        Assert.Equal(new[] { "allowedRange", "id", "isWithinRange", "type", "unit", "value" },
            measurements[1].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(0, measurements[1].GetProperty("allowedRange").GetProperty("min").GetDouble());
        Assert.Equal(2, measurements[1].GetProperty("allowedRange").GetProperty("max").GetDouble());
    }

    /// <summary>An empty run returns the complete summary with an empty deviation array.</summary>
    [Fact]
    public async Task GetAnalysis_EmptyRunReturnsZeroSummary()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var created = await client.PostAsJsonAsync(Route, Request);
        var run = await created.Content.ReadFromJsonAsync<CreateTestRunResponse>();
        Assert.NotNull(run);

        using var response = await client.GetAsync($"{Route}/{run.Id}/analysis");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = JsonSerializer.SerializeToElement(new
        {
            testRunId = run.Id, totalMeasurements = 0, passedMeasurements = 0, failedMeasurements = 0,
            passRatePercentage = 0, hasMeasurements = false, isSuccessful = false, deviations = Array.Empty<object>()
        });
        Assert.True(JsonElement.DeepEquals(expected, await response.Content.ReadFromJsonAsync<JsonElement>()));
    }

    /// <summary>Passing and mixed runs expose the exact summary and deviation fields in insertion order.</summary>
    [Theory]
    [InlineData(4, true, "None", 0, 0)]
    [InlineData(3, false, "BelowMinimum", 1, 50)]
    [InlineData(8, false, "AboveMaximum", 2, 100)]
    public async Task GetAnalysis_ReturnsOrderedDeviations(
        double value, bool passed, string direction, double distance, double percentage)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
        var first = new Measurement("Voltage", 5, "V", new MeasurementRange(4, 6));
        var second = new Measurement("Current", value, "A", new MeasurementRange(4, 6));
        run.AddMeasurement(first);
        run.AddMeasurement(second);
        await app.Services.GetRequiredService<ITestRunRepository>().AddAsync(run);

        using var response = await client.GetAsync($"{Route}/{run.Id}/analysis");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expected = JsonSerializer.SerializeToElement(new
        {
            testRunId = run.Id, totalMeasurements = 2, passedMeasurements = passed ? 2 : 1,
            failedMeasurements = passed ? 0 : 1, passRatePercentage = passed ? 100 : 50,
            hasMeasurements = true, isSuccessful = passed,
            deviations = new[]
            {
                new
                {
                    measurementId = first.Id, type = "Voltage", unit = "V", isWithinRange = true,
                    direction = "None", absoluteDeviation = 0d, deviationPercentage = 0d
                },
                new
                {
                    measurementId = second.Id, type = "Current", unit = "A", isWithinRange = passed,
                    direction, absoluteDeviation = distance, deviationPercentage = percentage
                }
            }
        });
        Assert.True(JsonElement.DeepEquals(expected, await response.Content.ReadFromJsonAsync<JsonElement>()));
    }

    /// <summary>Undefined percentages and overflowing distances remain explicit JSON nulls.</summary>
    [Fact]
    public async Task GetAnalysis_PreservesNullMetrics()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
        run.AddMeasurement(new Measurement("Voltage", 3, "V", new MeasurementRange(5, 5)));
        run.AddMeasurement(new Measurement("Voltage", double.MaxValue, "V",
            new MeasurementRange(-double.MaxValue, -double.MaxValue / 2)));
        await app.Services.GetRequiredService<ITestRunRepository>().AddAsync(run);

        using var response = await client.GetAsync($"{Route}/{run.Id}/analysis");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var deviations = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deviations");
        Assert.Equal(2, deviations[0].GetProperty("absoluteDeviation").GetDouble());
        Assert.Equal(JsonValueKind.Null, deviations[0].GetProperty("deviationPercentage").ValueKind);
        Assert.Equal(JsonValueKind.Null, deviations[1].GetProperty("absoluteDeviation").ValueKind);
        Assert.Equal(300, deviations[1].GetProperty("deviationPercentage").GetDouble(), 10);
    }

    /// <summary>Missing runs and unrelated nested paths keep their 404 status.</summary>
    [Theory]
    [InlineData("a5a5f49e-47f8-4ca4-b9d5-4f7263368520")]
    [InlineData("a5a5f49e-47f8-4ca4-b9d5-4f7263368520/analysis")]
    [InlineData("unrelated/path")]
    public async Task Get_ReturnsNotFound(string path)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync($"{Route}/{path}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>The controller reports malformed identifiers under the id field.</summary>
    [Theory]
    [InlineData("not-a-guid/analysis")]
    [InlineData("not-a-guid")]
    [InlineData("123/")]
    public async Task Get_InvalidGuidReturnsValidationProblem(string path)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync($"{Route}/{path}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(400, problem.Status);
        Assert.NotEmpty(problem.Errors["id"]);
    }

    /// <summary>The response describes the persisted reading, including failed readings.</summary>
    [Theory]
    [InlineData(4, true)]
    [InlineData(7, false)]
    public async Task PostMeasurement_ReturnsStoredReading(double value, bool withinRange)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var created = await client.PostAsJsonAsync(Route, Request);
        var run = await created.Content.ReadFromJsonAsync<CreateTestRunResponse>();
        Assert.NotNull(run);

        using var response = await client.PostAsJsonAsync($"{Route}/{run.Id}/measurements",
            new { Reading.Type, value, Reading.Unit, Reading.AllowedMin, Reading.AllowedMax });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await response.Content.ReadFromJsonAsync<AddMeasurementResponse>();
        Assert.NotNull(body);
        var stored = await app.Services.GetRequiredService<ITestRunRepository>().GetByIdAsync(run.Id);
        Assert.NotNull(stored);
        var reading = Assert.Single(stored.Measurements);
        Assert.NotEqual(Guid.Empty, reading.Id);
        Assert.Equal(value, reading.Value);
        Assert.Equal(new AddMeasurementResponse(reading.Id, "Voltage", value, "V",
            new MeasurementRangeResponse(4, 6), withinRange), body);
    }

    /// <summary>Invalid requests cannot append a measurement or silently substitute zero.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("""{"value":0,"unit":"V","allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","unit":"V","allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":"V","allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":"V","allowedMin":0}""")]
    [InlineData("""{"type":" ","value":0,"unit":"V","allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":" ","allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":"V","allowedMin":1,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":1e400,"unit":"V","allowedMin":0,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":"V","allowedMin":-1e400,"allowedMax":0}""")]
    [InlineData("""{"type":"A","value":0,"unit":"V","allowedMin":0,"allowedMax":1e400}""")]
    [InlineData("""{"type":"A","value":"NaN","unit":"V","allowedMin":0,"allowedMax":0}""")]
    public async Task PostMeasurement_InvalidInputReturnsValidationProblem(string json)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var run = new TestRun("Sensor", DateTimeOffset.UnixEpoch);
        await app.Services.GetRequiredService<ITestRunRepository>().AddAsync(run);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync($"{Route}/{run.Id}/measurements", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors);
        Assert.Empty(run.Measurements);
    }

    /// <summary>Malformed identifiers and unknown runs produce distinct client errors.</summary>
    [Fact]
    public async Task PostMeasurement_DistinguishesInvalidAndMissingRuns()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var invalid = await client.PostAsJsonAsync($"{Route}/invalid/measurements", Reading);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors["id"]);

        using var missing = await client.PostAsJsonAsync($"{Route}/{Guid.NewGuid()}/measurements", Reading);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>A repository argument error reaches the HTTP host even when its parameter matches a field.</summary>
    [Fact]
    public async Task PostMeasurement_PropagatesRepositoryFailure()
    {
        await using var app = await StartApiAsync(new FailingRepository());
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.PostAsJsonAsync($"{Route}/{Guid.NewGuid()}/measurements", Reading);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    /// <summary>Aborting a lookup or measurement request cancels the repository operation.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("/analysis")]
    [InlineData("/measurements")]
    public async Task ClientCancellationReachesRepository(string suffix)
    {
        var repository = new PendingOperation();
        await using var app = await StartApiAsync(repository);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var source = new CancellationTokenSource();
        var timeout = TimeSpan.FromSeconds(10);
        var path = $"{Route}/{Guid.NewGuid()}{suffix}";
        var pending = suffix == "/measurements"
            ? client.PostAsJsonAsync(path, Reading, source.Token)
            : client.GetAsync(path, source.Token);
        var token = await repository.Started.Task.WaitAsync(timeout);
        Assert.True(token.CanBeCanceled);
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await repository.Canceled.Task.WaitAsync(timeout);
        Assert.True(token.IsCancellationRequested);
    }

    /// <summary>Collection queries forward client disconnects to the selected reader.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("/analytics")]
    [InlineData("/trends")]
    public async Task CollectionQueries_ClientCancellationReachesReader(string suffix)
    {
        var pending = new PendingOperation();
        await using var app = await StartApiAsync(pending);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var source = new CancellationTokenSource();
        var request = client.GetAsync(Route + suffix, source.Token);
        var timeout = TimeSpan.FromSeconds(10);
        await pending.Started.Task.WaitAsync(timeout);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(timeout));
        await pending.Canceled.Task.WaitAsync(timeout);
    }

    /// <summary>History exposes only ordered summaries, with inclusive filters and exact original offsets.</summary>
    [Fact]
    public async Task History_FiltersAndPagesSharedRuns()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var empty = await client.GetFromJsonAsync<TestRunHistoryResponse>(Route);
        Assert.NotNull(empty);
        Assert.True(empty.Items.IsEmpty);
        Assert.Equal((1, 25, 0L), (empty.PageNumber, empty.PageSize, empty.TotalCount));

        async Task<Guid> CreateRun(string deviceId, DateTimeOffset startedAt)
        {
            using var response = await client.PostAsJsonAsync(Route, new { deviceId, startedAt });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var run = await response.Content.ReadFromJsonAsync<CreateTestRunResponse>();
            Assert.NotNull(run);
            return run.Id;
        }

        var start = Request.StartedAt.AddTicks(7);
        var end = start.AddTicks(1).ToOffset(TimeSpan.FromHours(-4));
        var first = await CreateRun("Sensor A", start);
        var second = await CreateRun("Sensor A", start);
        var latest = await CreateRun("Sensor A", end);
        await CreateRun("sensor a", end);
        await CreateRun("Sensor A2", start);
        await CreateRun("Sensor A", start.AddTicks(-1));
        await CreateRun("Sensor A", end.AddTicks(1));
        using var pass = await client.PostAsJsonAsync($"{Route}/{first}/measurements", Reading);
        using var fail = await client.PostAsJsonAsync($"{Route}/{latest}/measurements",
            new { type = "Voltage", value = 7, unit = "V", allowedMin = 4, allowedMax = 6 });
        Assert.Equal(HttpStatusCode.Created, pass.StatusCode);
        Assert.Equal(HttpStatusCode.Created, fail.StatusCode);

        var path = $"{Route}?deviceId=%20Sensor%20A%20&startedAtFrom={Uri.EscapeDataString(start.ToString("O"))}" +
            $"&startedAtTo={end.UtcDateTime:O}&pageSize=2";
        using var result = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var json = await result.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "items", "pageNumber", "pageSize", "totalCount" },
            json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "deviceId", "hasMeasurements", "id", "isSuccessful", "startedAt" },
            json.GetProperty("items")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var page = json.Deserialize<TestRunHistoryResponse>(JsonSerializerOptions.Web);
        Assert.NotNull(page);
        Assert.Equal((1, 2, 3L), (page.PageNumber, page.PageSize, page.TotalCount));
        Assert.Equal(2, page.Items.Length);
        var next = await client.GetFromJsonAsync<TestRunHistoryResponse>(path + "&pageNumber=2");
        Assert.NotNull(next);
        Assert.Equal((2, 2, 3L), (next.PageNumber, next.PageSize, next.TotalCount));
        var items = page.Items.Add(Assert.Single(next.Items));
        Assert.Equal(new[] { latest }.Concat(new[] { first, second }.Order()), items.Select(item => item.Id));
        Assert.All(items, item =>
        {
            Assert.Equal("Sensor A", item.DeviceId);
            Assert.True((item.Id == latest ? end : start).EqualsExact(item.StartedAt));
            Assert.Equal(item.Id != second, item.HasMeasurements);
            Assert.Equal(item.Id == first, item.IsSuccessful);
        });
        var beyond = await client.GetFromJsonAsync<TestRunHistoryResponse>(path + "&pageNumber=3");
        Assert.NotNull(beyond);
        Assert.True(beyond.Items.IsEmpty);
        Assert.Equal(3L, beyond.TotalCount);
    }

    /// <summary>Invalid or blank supplied filters and pagination produce field-specific problems.</summary>
    [Theory]
    [InlineData("pageNumber=0")]
    [InlineData("pageNumber=abc")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=")]
    [InlineData("deviceId=")]
    [InlineData("deviceId=%20%09")]
    [InlineData("startedAtFrom=")]
    [InlineData("startedAtTo=%20")]
    [InlineData("startedAtFrom=invalid")]
    [InlineData("startedAtTo=2026-02-30T00:00:00Z")]
    [InlineData("startedAtFrom=2026-03-01T12:00:00Z&startedAtTo=2026-03-01T11:00:00Z")]
    public async Task History_InvalidQueryReturnsValidationProblem(string query)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync($"{Route}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors[query.Split('=')[0]]);
    }

    /// <summary>Analytics shares the history store and counts all matching runs regardless of page size.</summary>
    [Fact]
    public async Task Analytics_ReturnsAllOutcomesAndFiltersByInstant()
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string path = Route + "/analytics";
        var empty = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(new[] { "failedRuns", "passRatePercentage", "runsWithMeasurements",
            "runsWithoutMeasurements", "successfulRuns", "totalRuns" },
            empty.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("passRatePercentage").ValueKind);
        Assert.Equal(0L, empty.GetProperty("totalRuns").GetInt64());

        async Task AddRun(string deviceId, DateTimeOffset startedAt, double? value)
        {
            using var created = await client.PostAsJsonAsync(Route, new { deviceId, startedAt });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            if (value is null)
                return;
            var run = await created.Content.ReadFromJsonAsync<CreateTestRunResponse>();
            Assert.NotNull(run);
            using var added = await client.PostAsJsonAsync($"{Route}/{run.Id}/measurements",
                new { type = "Voltage", value, unit = "V", allowedMin = 4, allowedMax = 6 });
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }

        var start = Request.StartedAt.AddTicks(7);
        var end = start.AddTicks(2).ToOffset(TimeSpan.FromHours(-4));
        await AddRun("Sensor", start, 4);
        await AddRun("Sensor", start.AddTicks(1), 3);
        await AddRun("Sensor", end, 7);
        await AddRun("Sensor", end, null);
        await AddRun("sensor", start, null);
        await AddRun("Sensor", start.AddTicks(-1), null);
        await AddRun("Sensor", end.AddTicks(1), null);

        var all = await client.GetFromJsonAsync<TestRunAnalyticsResponse>(path);
        Assert.NotNull(all);
        Assert.Equal(new TestRunAnalyticsResponse(7, 1, 2, 4, 3, 1d / 3 * 100d), all);
        var history = await client.GetFromJsonAsync<TestRunHistoryResponse>(Route + "?pageSize=1");
        Assert.NotNull(history);
        Assert.Single(history.Items);
        Assert.Equal(all.TotalRuns, history.TotalCount);
        var filters = $"?deviceId=%20Sensor%20&startedAtFrom={Uri.EscapeDataString(start.ToString("O"))}" +
            $"&startedAtTo={Uri.EscapeDataString(end.ToString("O"))}";
        using var response = await client.GetAsync(path + filters);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var filtered = await response.Content.ReadFromJsonAsync<TestRunAnalyticsResponse>();
        Assert.Equal(new TestRunAnalyticsResponse(4, 1, 2, 1, 3, 1d / 3 * 100d), filtered);

        var trends = await client.GetFromJsonAsync<TestRunTrendsResponse>(Route + "/trends" + filters);
        Assert.NotNull(trends);
        Assert.Equal("Day", trends.Granularity);
        Assert.Equal(new TestRunTrendBucketResponse(new DateTimeOffset(2026, 1, 5, 0, 0, 0, TimeSpan.Zero),
            4, 1, 2, 1, 3, 1d / 3 * 100d), Assert.Single(trends.Buckets));

        var unmeasured = await client.GetFromJsonAsync<TestRunAnalyticsResponse>(path + "?deviceId=sensor");
        Assert.Equal(new TestRunAnalyticsResponse(1, 0, 0, 1, 0, null), unmeasured);
    }

    /// <summary>Invalid analytics filters produce field-specific validation problems.</summary>
    [Theory]
    [InlineData("deviceId=")]
    [InlineData("deviceId=%20%09")]
    [InlineData("startedAtFrom=")]
    [InlineData("startedAtTo=%20")]
    [InlineData("startedAtFrom=invalid")]
    [InlineData("startedAtTo=2026-02-30T00:00:00Z")]
    [InlineData("startedAtFrom=2026-01-01T10:00:00-03:00&startedAtTo=2026-01-01T11:00:00Z")]
    public async Task Analytics_InvalidQueryReturnsValidationProblem(string query)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync($"{Route}/analytics?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors[query.Split('=')[0]]);
    }

    /// <summary>Named periods ignore case and return canonical names with sparse UTC buckets.</summary>
    [Theory]
    [InlineData("day", "Day", 7, 7)]
    [InlineData("WeEk", "Week", 5, 6)]
    [InlineData("MONTH", "Month", 1, 1)]
    public async Task Trends_ReturnsNamedUtcPeriods(string input, string name, int januaryDay, int aprilDay)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var path = $"{Route}/trends?granularity={input}";
        var empty = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(name, empty.GetProperty("granularity").GetString());
        Assert.Equal(0, empty.GetProperty("buckets").GetArrayLength());

        foreach (var month in new[] { 4, 1 })
        {
            var startedAt = new DateTimeOffset(2026, month, 8, 1, 0, 0, TimeSpan.FromHours(2));
            using var created = await client.PostAsJsonAsync(Route, new { deviceId = "A", startedAt });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var buckets = json.GetProperty("buckets");
        Assert.Equal(2, buckets.GetArrayLength());
        for (var i = 0; i < 2; i++)
        {
            var start = new DateTimeOffset(2026, 1 + i * 3, i == 0 ? januaryDay : aprilDay, 0, 0, 0, TimeSpan.Zero);
            Assert.True(start.EqualsExact(buckets[i].GetProperty("bucketStartUtc").GetDateTimeOffset()));
            Assert.Equal(1L, buckets[i].GetProperty("runsWithoutMeasurements").GetInt64());
            Assert.Equal(JsonValueKind.Null, buckets[i].GetProperty("passRatePercentage").ValueKind);
        }
    }

    /// <summary>Supplied invalid filters and unnamed periods produce field-specific validation problems.</summary>
    [Theory]
    [InlineData("granularity=")]
    [InlineData("granularity=%20")]
    [InlineData("granularity=Year")]
    [InlineData("granularity=0")]
    [InlineData("granularity=1")]
    [InlineData("granularity=2")]
    [InlineData("granularity=99")]
    [InlineData("granularity=Day,Week")]
    [InlineData("deviceId=%20")]
    [InlineData("startedAtFrom=")]
    [InlineData("startedAtTo=invalid")]
    [InlineData("startedAtFrom=2026-01-01T10:00:00-03:00&startedAtTo=2026-01-01T11:00:00Z")]
    public async Task Trends_InvalidQueryReturnsValidationProblem(string query)
    {
        await using var app = await StartApiAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync($"{Route}/trends?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.NotEmpty(problem.Errors[query.Split('=')[0]]);
    }

    private sealed class PendingOperation : ITestRunRepository, ITestRunHistoryReader, ITestRunAnalyticsReader, ITestRunTrendsReader
    {
        /// <inheritdoc />
        public Task<TResult?> MutateAsync<TResult>(
            Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
            where TResult : class => WaitAsync<TResult>(cancellationToken);

        /// <inheritdoc />
        public async Task<TestRunHistoryPage> ReadAsync(TestRunHistoryQuery query, CancellationToken cancellationToken) =>
            await WaitAsync<TestRunHistoryPage>(cancellationToken) ?? throw new TimeoutException();

        /// <inheritdoc />
        public async Task<TestRunAnalyticsResult> ReadAsync(TestRunAnalyticsQuery query, CancellationToken cancellationToken) =>
            await WaitAsync<TestRunAnalyticsResult>(cancellationToken) ?? throw new TimeoutException();

        public async Task<TestRunTrendsResult> ReadAsync(TestRunTrendsQuery query, CancellationToken cancellationToken) =>
            await WaitAsync<TestRunTrendsResult>(cancellationToken) ?? throw new TimeoutException();

        internal TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public Task<TestRun?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            WaitAsync<TestRun>(cancellationToken);

        private async Task<TResult?> WaitAsync<TResult>(CancellationToken cancellationToken) where TResult : class
        {
            Started.SetResult(cancellationToken);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Canceled.TrySetResult();
                throw;
            }
        }

        /// <inheritdoc />
        public Task AddAsync(TestRun testRun, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static TestRunsController CreateController(CancellationToken token) =>
        new(new CreateTestRunService(new FailingRepository()), new GetTestRunService(new FailingRepository()),
            new AddMeasurementService(new FailingRepository()), new TestRunAnalysisService(),
            new MeasurementDeviationAnalysisService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestAborted = token }
            }
        };

    private sealed class FailingRepository : ITestRunRepository
    {
        /// <inheritdoc />
        public Task<TResult?> MutateAsync<TResult>(
            Guid id, Func<TestRun, TResult> mutation, CancellationToken cancellationToken = default)
            where TResult : class => throw new ArgumentException("Storage rejected the change.", "value");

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
