# Domain architecture

`AiTestLab.Domain` is a .NET 10 class library for the business concepts and rules of industrial test analysis.

## Test runs

`TestRun` is the aggregate root for a single test of a device. The public constructor generates an identifier, trims the required device identifier, and preserves the supplied start time and offset.

Callers add observations through `AddMeasurement`. The run exposes a live, read-only view in insertion order. Each measurement ID may appear only once per run. Separate observations with identical values are valid.

An empty run is unsuccessful. Each `Measurement` evaluates its reading against its own `MeasurementRange`. The run succeeds only when every recorded measurement passes and at least one exists. Adding a failed reading makes the run unsuccessful, even if later readings pass.

## Measurements

Each `Measurement` represents one observation. The public constructor generates a new identifier even when another observation has identical data. Its properties are read-only. The type and unit are trimmed and must contain text. The reading must be finite.

Each measurement requires a `MeasurementRange` expressed in the same unit. This immutable value object defines finite, inclusive bounds. Equal bounds accept a single value.

A reading outside the limits is valid diagnostic data. For example, a 5.2 V reading with limits of 4.9 V and 5.1 V retains its original value. The entity computes `IsWithinRange` through `AllowedRange.Contains(Value)`, which returns `false` for this reading.

## Restoring existing entities

`TestRun.Restore` and `Measurement.Restore` preserve the supplied identifiers and reject `Guid.Empty`. They share validation and normalization with the public constructors. Restoration preserves the exact start time and offset, and identifiers remain read-only.

A restored run starts empty. Rebuild each `MeasurementRange`, restore the reading and call `TestRun.AddMeasurement` in original position order. This preserves duplicate ID checks and out-of-range readings. The run derives its status from the replayed measurements.

## Responsibilities

The Domain layer validates measurements and enforces test run rules. These rules should apply consistently whether data comes from a CSV import or an API request.

Parsing a CSV row, returning an HTTP response, and saving the result belong outside it.

## Dependency rules

- Use the .NET base class library. Domain has no project or package references.
- Other projects may reference Domain. Domain must remain independent of the API and infrastructure projects.
- Keep ASP.NET Core types, database configuration, EF Core mappings, and AI provider SDKs outside Domain.
- Pass domain values into business rules so they can run without a web server, database, or external service.

## Documentation conventions

Use XML documentation for public classes, interfaces, and methods. Describe their purpose and any constraints callers need to know. Use inline comments only to explain non-obvious decisions or business rules.
