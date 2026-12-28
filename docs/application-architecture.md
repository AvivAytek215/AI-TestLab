# Application architecture

## Current implementation

`AiTestLab.Application` is a .NET 10 class library. It references only `AiTestLab.Domain` and has no external package dependencies. The API does not yet call this layer.

### Create a test run

`CreateTestRunService.Execute(deviceId, startedAt)` returns a new, empty `TestRun` in memory on every call. The service does not persist the run.

The service passes both arguments directly to the domain constructor. The constructor generates the run ID, trims the device identifier, and preserves the supplied start time and offset. A null device identifier raises `ArgumentNullException`. An empty or whitespace-only identifier raises `ArgumentException`. Both exceptions reach the caller unchanged.

### Test run repository contract

`ITestRunRepository` defines two asynchronous operations. `AddAsync` adds a test run, and `GetByIdAsync` returns the matching run or `null` when none exists. Both accept an optional cancellation token.

The repository has no implementation yet. `CreateTestRunService` does not use it, and test runs are not persisted.

## Responsibilities and dependencies

The Application layer coordinates the steps of a use case. The [Domain layer](domain-architecture.md) owns the business rules that determine whether a measurement is valid and whether a test run succeeds.

- Application may reference Domain. Domain must remain independent of Application.
- The API may call Application in the future. Application must remain independent of controllers, HTTP types, and API configuration.
- Keep storage and external service implementations outside Application. If a use case needs external data, Application can define an interface for that operation.

## Planned example: record a measurement

A future use case could obtain the target `TestRun`, construct a `MeasurementRange` and a `Measurement` from the supplied data, and call `TestRun.AddMeasurement`. The run would enforce measurement identity and calculate `IsSuccessful`. Application would report the outcome without duplicating those checks.

An out-of-range reading illustrates the distinction. The use case can record the observation successfully even when the reading causes the test run to fail.

## Documentation

Use English XML documentation for future public types and members. Explain the intended outcome, inputs, and failure conditions. Reserve inline comments for decisions that are difficult to infer from the code.
