using AiTestLab.Api.Contracts;
using AiTestLab.Application.UseCases;
using Microsoft.AspNetCore.Mvc;

namespace AiTestLab.Api.Controllers;

/// <summary>Handles HTTP requests to create and retrieve test runs.</summary>
[ApiController]
[Route("api/testruns")]
public sealed class TestRunsController : ControllerBase
{
    private readonly CreateTestRunService _createService;
    private readonly GetTestRunService _getService;

    /// <summary>Initializes the controller with the test run services.</summary>
    /// <param name="service">The service that creates and stores test runs.</param>
    /// <param name="getService">The service that retrieves stored runs.</param>
    public TestRunsController(CreateTestRunService service, GetTestRunService getService)
    {
        _createService = service;
        _getService = getService;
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

    /// <summary>Retrieves a stored test run by its identifier.</summary>
    /// <param name="id">The test run GUID supplied in the route.</param>
    /// <returns>The run details, or a problem response if the lookup fails.</returns>
    /// <response code="200">The run was found.</response>
    /// <response code="400">The identifier is not a GUID.</response>
    /// <response code="404">No run has this identifier.</response>
    [HttpGet("{id}")]
    [ProducesResponseType<CreateTestRunResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CreateTestRunResponse>> GetById(string id)
    {
        if (!Guid.TryParse(id, out var runId))
        {
            ModelState.AddModelError(nameof(id), "The test run identifier must be a valid GUID.");
            return ValidationProblem(ModelState);
        }

        var run = await _getService.ExecuteAsync(runId, HttpContext.RequestAborted);
        if (run is null)
            return NotFound();

        return Ok(new CreateTestRunResponse(run.Id, run.DeviceId, run.StartedAt));
    }
}
