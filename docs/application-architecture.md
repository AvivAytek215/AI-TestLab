# Application architecture

## Current implementation

`AiTestLab.Application` is an empty .NET 10 class library. Its only project reference is `AiTestLab.Domain`, and it has no external package dependencies. The API does not yet call this layer. No use cases, services, data contracts, or persistence code are implemented.

## Responsibilities and dependencies

The Application layer will coordinate the steps of a use case. The [Domain layer](domain-architecture.md) owns the business rules that determine whether a measurement is valid and whether a test run succeeds.

- Application may reference Domain. Domain must remain independent of Application.
- The API may call Application in the future. Application must remain independent of controllers, HTTP types, and API configuration.
- Keep storage and external service implementations outside Application. If a use case needs external data, Application can define an interface for that operation.

## Planned example: record a measurement

A future use case could obtain the target `TestRun`, construct a `MeasurementRange` and a `Measurement` from the supplied data, and call `TestRun.AddMeasurement`. The run would enforce measurement identity and calculate `IsSuccessful`. Application would report the outcome without duplicating those checks.

An out-of-range reading illustrates the distinction. The use case can record the observation successfully even when the reading causes the test run to fail.

## Documentation

Use English XML documentation for future public types and members. Explain the intended outcome, inputs, and failure conditions. Reserve inline comments for decisions that are difficult to infer from the code.
