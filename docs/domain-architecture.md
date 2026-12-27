# Domain architecture

`AiTestLab.Domain` is a .NET 10 class library for the business concepts and rules of industrial test analysis. It currently contains no domain types. The `Entities/` directory is reserved for future entities.

## Responsibilities

The Domain layer will define what makes a test run or measurement valid and which changes are allowed. These rules should apply consistently whether data comes from a CSV import or an API request.

For example, a rule about whether a completed test run can accept more measurements belongs in Domain. Parsing a CSV row, returning an HTTP response, and saving the result belong outside it.

## Dependency rules

- Use the .NET base class library. Domain has no project or package references.
- Other projects may reference Domain. Domain must remain independent of the API and infrastructure projects.
- Keep ASP.NET Core types, database configuration, EF Core mappings, and AI provider SDKs outside Domain.
- Pass domain values into business rules so they can run without a web server, database, or external service.

## Documentation conventions

Use XML documentation for public classes, interfaces, and methods. Describe their purpose and any constraints callers need to know. Use inline comments only to explain non-obvious decisions or business rules.
