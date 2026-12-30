using AiTestLab.Api.Contracts;
using AiTestLab.Application.UseCases;
using Microsoft.AspNetCore.Mvc;

namespace AiTestLab.Api.Controllers;

/// <summary>Handles HTTP requests to create test runs.</summary>
[ApiController]
[Route("api/testruns")]
public sealed class TestRunsController : ControllerBase
{
    private readonly CreateTestRunService _service;

    /// <summary>Initializes the controller with the test run creation service.</summary>
    /// <param name="service">The service that creates and stores test runs.</param>
    public TestRunsController(CreateTestRunService service)
    {
        _service = service;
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
            var run = await _service.ExecuteAsync(request.DeviceId, request.StartedAt, HttpContext.RequestAborted);
            var response = new CreateTestRunResponse(run.Id, run.DeviceId, run.StartedAt);
            return StatusCode(StatusCodes.Status201Created, response);
        }
        catch (ArgumentException error) when (error.ParamName == "deviceId" && string.IsNullOrWhiteSpace(request.DeviceId))
        {
            ModelState.AddModelError("deviceId", "A non-blank device identifier is required.");
            return ValidationProblem(ModelState);
        }
    }
}
