# Infrastructure architecture

## Current implementation

`AiTestLab.Infrastructure` is an empty .NET 10 class library with no external packages. It contains no repository implementations, database access, service registrations, or AI integrations. The API remains independent.

## Responsibilities and dependencies

Infrastructure will implement storage operations behind contracts defined by the [Application layer](application-architecture.md). This keeps storage details separate from use cases and business rules.

- Infrastructure references Application for contracts such as `ITestRunRepository`.
- Infrastructure references [Domain](domain-architecture.md) for the `TestRun` aggregate and its measurements. Domain retains responsibility for validation and test outcomes.
- Neither Application nor Domain references Infrastructure. Changing the storage mechanism should leave both layers unchanged.

## Planned repositories (not yet implemented)

Both implementations will support adding a test run and looking it up by ID. Both operations will accept a cancellation token. A lookup will return `null` when no matching run exists.

- **In-memory repository** will keep runs in process memory for local development and testing. Data will be lost when the process exits.
- **PostgreSQL repository** will store runs and their measurements durably so they can be retrieved after a restart. Database mappings and queries will stay in Infrastructure.

## Documentation conventions

Document public classes, interfaces, and methods with English XML comments. Describe observable behavior, including cancellation and failure conditions where relevant. Use inline comments to explain non-obvious decisions, such as why a storage mapping preserves a domain constraint.
