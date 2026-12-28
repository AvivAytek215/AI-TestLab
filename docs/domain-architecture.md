# Domain architecture

`AiTestLab.Domain` is a .NET 10 class library for the business concepts and rules of industrial test analysis.

## Measurements

Each `Measurement` represents one observation. It receives a new identifier even when another observation has identical data. Its properties are read-only. The type and unit are trimmed and must contain text. The reading must be finite.

Each measurement requires a `MeasurementRange` expressed in the same unit. This immutable value object defines finite, inclusive bounds. Equal bounds accept a single value.

A reading outside the limits is valid diagnostic data. For example, a 5.2 V reading with limits of 4.9 V and 5.1 V retains its original value. The entity computes `IsWithinRange` through `AllowedRange.Contains(Value)`, which returns `false` for this reading.

## Responsibilities

The Domain layer validates measurements. Future test run rules belong here as well. These rules should apply consistently whether data comes from a CSV import or an API request.

For example, a rule about whether a completed test run can accept more measurements belongs in Domain. Parsing a CSV row, returning an HTTP response, and saving the result belong outside it.

## Dependency rules

- Use the .NET base class library. Domain has no project or package references.
- Other projects may reference Domain. Domain must remain independent of the API and infrastructure projects.
- Keep ASP.NET Core types, database configuration, EF Core mappings, and AI provider SDKs outside Domain.
- Pass domain values into business rules so they can run without a web server, database, or external service.

## Documentation conventions

Use XML documentation for public classes, interfaces, and methods. Describe their purpose and any constraints callers need to know. Use inline comments only to explain non-obvious decisions or business rules.
