using System.ComponentModel.DataAnnotations;
using AiTestLab.Api.Contracts;
using AiTestLab.Application.Abstractions;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace AiTestLab.Api.Controllers;

/// <summary>Handles HTTP requests to create, retrieve and analyze runs and record measurements.</summary>
[ApiController]
[Route("api/testruns")]
public sealed class TestRunsController : ControllerBase
{
    private readonly CreateTestRunService _createService;
    private readonly GetTestRunService _getService;
    private readonly AddMeasurementService _measurementService;
    private readonly TestRunAnalysisService _analysisService;
    private readonly MeasurementDeviationAnalysisService _deviationService;

    /// <summary>Initializes the controller with the test run services.</summary>
    /// <param name="service">The service that creates and stores test runs.</param>
    /// <param name="getService">The service that retrieves stored runs.</param>
    /// <param name="measurementService">The service that records measurements.</param>
    /// <param name="analysisService">Summarizes the captured run.</param>
    /// <param name="deviationService">Evaluates each reading against its limits.</param>
    public TestRunsController(
        CreateTestRunService service, GetTestRunService getService, AddMeasurementService measurementService,
        TestRunAnalysisService analysisService, MeasurementDeviationAnalysisService deviationService)
    {
        _createService = service;
        _getService = getService;
        _measurementService = measurementService;
        _analysisService = analysisService;
        _deviationService = deviationService;
    }

    /// <summary>Lists run summaries newest first, with ascending IDs for equal start instants.</summary>
    /// <param name="history">The scoped history use case.</param>
    /// <param name="deviceId">An optional exact, case-sensitive device identifier.</param>
    /// <param name="startedAtFrom">Inclusive lower bound on the start instant.</param>
    /// <param name="startedAtTo">Inclusive upper bound on the start instant.</param>
    /// <param name="pageNumber">The one-based page number.</param>
    /// <param name="pageSize">The number of runs per page, from 1 to 100.</param>
    /// <returns>A page with its unpaged count, or a validation problem.</returns>
    [HttpGet]
    [ProducesResponseType<TestRunHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TestRunHistoryResponse>> GetHistory(
        [FromServices] GetTestRunHistoryService history,
        [FromQuery] string? deviceId = null,
        [FromQuery] DateTimeOffset? startedAtFrom = null,
        [FromQuery] DateTimeOffset? startedAtTo = null,
        [FromQuery, Range(1, int.MaxValue)] int pageNumber = 1,
        [FromQuery, Range(1, 100)] int pageSize = 25)
    {
        ValidateRunFilters(deviceId, startedAtFrom, startedAtTo);
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var page = await history.ExecuteAsync(new(deviceId, startedAtFrom, startedAtTo, pageNumber, pageSize),
            HttpContext.RequestAborted);
        return Ok(new TestRunHistoryResponse(
            [.. page.Items.Select(item => new TestRunHistoryItemResponse(
                item.Id, item.DeviceId, item.StartedAt, item.HasMeasurements, item.IsSuccessful))],
            page.PageNumber, page.PageSize, page.TotalCount));
    }

    /// <summary>Summarizes all matching runs without pagination.</summary>
    /// <param name="analytics">The scoped analytics use case.</param>
    /// <param name="deviceId">An optional exact, case-sensitive device identifier.</param>
    /// <param name="startedAtFrom">Inclusive lower bound on the start instant.</param>
    /// <param name="startedAtTo">Inclusive upper bound on the start instant.</param>
    /// <returns>Run counts and the unrounded pass rate among measured runs, or a validation problem.</returns>
    [HttpGet("analytics")]
    [ProducesResponseType<TestRunAnalyticsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TestRunAnalyticsResponse>> GetAnalytics(
        [FromServices] GetTestRunAnalyticsService analytics,
        [FromQuery] string? deviceId = null,
        [FromQuery] DateTimeOffset? startedAtFrom = null,
        [FromQuery] DateTimeOffset? startedAtTo = null)
    {
        ValidateRunFilters(deviceId, startedAtFrom, startedAtTo);
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var result = await analytics.ExecuteAsync(new(deviceId, startedAtFrom, startedAtTo),
            HttpContext.RequestAborted);
        return Ok(new TestRunAnalyticsResponse(result.TotalRuns, result.SuccessfulRuns, result.FailedRuns,
            result.RunsWithoutMeasurements, result.RunsWithMeasurements, result.PassRatePercentage));
    }

    /// <summary>Returns populated UTC periods in chronological order for all matching runs.</summary>
    /// <param name="trends">The scoped trends use case.</param>
    /// <param name="deviceId">An optional exact, case-sensitive device identifier.</param>
    /// <param name="startedAtFrom">Inclusive lower bound on the start instant.</param>
    /// <param name="startedAtTo">Inclusive upper bound on the start instant.</param>
    /// <param name="granularity">Day (default), Week or Month, ignoring case. Numbers are invalid.</param>
    [HttpGet("trends")]
    [ProducesResponseType<TestRunTrendsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TestRunTrendsResponse>> GetTrends(
        [FromServices] GetTestRunTrendsService trends,
        [FromQuery] string? deviceId = null,
        [FromQuery] DateTimeOffset? startedAtFrom = null,
        [FromQuery] DateTimeOffset? startedAtTo = null,
        [FromQuery] string? granularity = null)
    {
        ValidateRunFilters(deviceId, startedAtFrom, startedAtTo);
        var period = TestRunTrendGranularity.Day;
        if (Request.Query.ContainsKey(nameof(granularity)) &&
            (!Enum.TryParse(granularity, ignoreCase: true, out period) ||
             !string.Equals(granularity, period.ToString(), StringComparison.OrdinalIgnoreCase) ||
             !Enum.IsDefined(period)))
            ModelState.AddModelError(nameof(granularity), "Specify Day, Week or Month.");

        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var result = await trends.ExecuteAsync(new(deviceId, startedAtFrom, startedAtTo, period),
            HttpContext.RequestAborted);
        return Ok(new TestRunTrendsResponse(result.Granularity.ToString(),
            [.. result.Buckets.Select(b => new TestRunTrendBucketResponse(b.BucketStartUtc, b.TotalRuns,
                b.SuccessfulRuns, b.FailedRuns, b.RunsWithoutMeasurements, b.RunsWithMeasurements,
                b.PassRatePercentage))]));
    }

    /// <summary>Creates a test run for the specified device and start time.</summary>
    /// <param name="request">The required device identifier and start time.</param>
    /// <returns>The saved run details or a validation problem.</returns>
    /// <response code="201">The repository accepted the new run.</response>
    /// <response code="400">The request is malformed or a required field is invalid.</response>
    [HttpPost]
    [ProducesResponseType<CreateTestRunResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreateTestRunResponse>> Create([FromBody] CreateTestRunRequest request)
    {
        try
        {
            var run = await _createService.ExecuteAsync(request.DeviceId, request.StartedAt, HttpContext.RequestAborted);
            var response = new CreateTestRunResponse(run.Id, run.DeviceId, run.StartedAt);
            return StatusCode(StatusCodes.Status201Created, response);
        }
        catch (ArgumentException error) when (error.ParamName == "deviceId" && string.IsNullOrWhiteSpace(request.DeviceId))
        {
            ModelState.AddModelError("deviceId", "A non-blank device identifier is required.");
            return ValidationProblem(ModelState);
        }
    }

    /// <summary>Records a reading on an existing run, including readings outside the allowed range.</summary>
    /// <param name="id">The test run identifier.</param>
    /// <param name="request">The reading, unit and inclusive limits.</param>
    /// <returns>The recorded measurement, a validation problem or a missing run response.</returns>
    [HttpPost("{id}/measurements")]
    [ProducesResponseType<AddMeasurementResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AddMeasurementResponse>> AddMeasurement(
        [FromRoute] Guid id, [FromBody] AddMeasurementRequest request)
    {
        var measurement = await _measurementService.ExecuteAsync(
            id, request.Type, request.Value, request.Unit, request.AllowedMin, request.AllowedMax,
            HttpContext.RequestAborted);
        if (measurement is null)
            return NotFound();

        return StatusCode(StatusCodes.Status201Created, ToResponse(measurement));
    }

    /// <summary>Retrieves the run details, aggregate evaluation and ordered measurements.</summary>
    /// <param name="id">The test run GUID supplied in the route.</param>
    /// <returns>The run details, or a problem response if the lookup fails.</returns>
    /// <response code="200">The run was found.</response>
    /// <response code="400">The identifier is not a GUID.</response>
    /// <response code="404">No run has this identifier.</response>
    [HttpGet("{id}")]
    [ProducesResponseType<TestRunDetailsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TestRunDetailsResponse>> GetById(string id)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            ModelState.AddModelError(nameof(id), "The test run identifier must be a valid GUID.");
            return ValidationProblem(ModelState);
        }

        var run = await _getService.ExecuteAsync(runId, HttpContext.RequestAborted);
        if (run is null)
            return NotFound();

        return Ok(new TestRunDetailsResponse(
            run.Id, run.DeviceId, run.StartedAt, run.HasMeasurements, run.IsSuccessful,
            run.Measurements.Select(ToResponse).ToArray()));
    }

    /// <summary>Retrieves the summary and ordered measurement deviations for one run snapshot.</summary>
    /// <param name="id">The test run GUID supplied in the route.</param>
    /// <returns>The analysis, a validation problem for an invalid GUID, or 404 for a missing run.</returns>
    [HttpGet("{id}/analysis")]
    [ProducesResponseType<TestRunAnalysisResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TestRunAnalysisResponse>> GetAnalysis(string id)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            ModelState.AddModelError(nameof(id), "The test run identifier must be a valid GUID.");
            return ValidationProblem(ModelState);
        }

        var snapshot = await _getService.ExecuteAsync(runId, HttpContext.RequestAborted);
        if (snapshot is null)
            return NotFound();

        var summary = _analysisService.Execute(snapshot);
        var deviations = _deviationService.Execute(snapshot)
            .Select(item => new MeasurementDeviationResponse(
                item.MeasurementId, item.Type, item.Unit, item.IsWithinRange,
                item.Direction.ToString(), item.AbsoluteDeviation, item.DeviationPercentage))
            .ToList().AsReadOnly();

        return Ok(new TestRunAnalysisResponse(
            summary.TestRunId, summary.TotalMeasurements, summary.PassedMeasurements,
            summary.FailedMeasurements, summary.PassRatePercentage, summary.HasMeasurements,
            summary.IsSuccessful, deviations));
    }

    private void ValidateRunFilters(string? deviceId, DateTimeOffset? startedAtFrom, DateTimeOffset? startedAtTo)
    {
        // MVC binds blank optional parameters to null. Only omitted filters are unrestricted.
        if (Request.Query.ContainsKey(nameof(deviceId)) && string.IsNullOrWhiteSpace(deviceId))
            ModelState.AddModelError(nameof(deviceId), "A non-blank device identifier is required.");
        if (Request.Query.ContainsKey(nameof(startedAtFrom)) && startedAtFrom is null)
            ModelState.AddModelError(nameof(startedAtFrom), "Supply a valid start timestamp.");
        if (Request.Query.ContainsKey(nameof(startedAtTo)) && startedAtTo is null)
            ModelState.AddModelError(nameof(startedAtTo), "Supply a valid end timestamp.");
        if (startedAtFrom > startedAtTo)
            ModelState.AddModelError(nameof(startedAtFrom), "The lower bound cannot follow the upper bound.");
    }

    private static AddMeasurementResponse ToResponse(Measurement measurement) =>
        new(measurement.Id, measurement.Type, measurement.Value, measurement.Unit,
            new MeasurementRangeResponse(measurement.AllowedRange.Min, measurement.AllowedRange.Max),
            measurement.IsWithinRange);
}
