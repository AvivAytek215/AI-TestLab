using AiTestLab.Api.Contracts;
using AiTestLab.Application.UseCases;
using AiTestLab.Domain.Entities;
using Microsoft.AspNetCore.Mvc;

namespace AiTestLab.Api.Controllers;

/// <summary>Handles HTTP requests to create and retrieve test runs and record measurements.</summary>
[ApiController]
[Route("api/testruns")]
public sealed class TestRunsController : ControllerBase
{
    private readonly CreateTestRunService _createService;
    private readonly GetTestRunService _getService;
    private readonly AddMeasurementService _measurementService;

    /// <summary>Initializes the controller with the test run services.</summary>
    /// <param name="service">The service that creates and stores test runs.</param>
    /// <param name="getService">The service that retrieves stored runs.</param>
    /// <param name="measurementService">The service that records measurements.</param>
    public TestRunsController(
        CreateTestRunService service, GetTestRunService getService, AddMeasurementService measurementService)
    {
        _createService = service;
        _getService = getService;
        _measurementService = measurementService;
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

    private static AddMeasurementResponse ToResponse(Measurement measurement) =>
        new(measurement.Id, measurement.Type, measurement.Value, measurement.Unit,
            new MeasurementRangeResponse(measurement.AllowedRange.Min, measurement.AllowedRange.Max),
            measurement.IsWithinRange);
}
