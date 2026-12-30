# Infrastructure architecture

## In-memory repository (implemented)

`InMemoryTestRunRepository` implements `ITestRunRepository` for temporary, process-local storage. Each instance owns a separate `ConcurrentDictionary<Guid, TestRun>`. The API registers this implementation as a singleton for `ITestRunRepository`. Requests handled by the same API host share its runs. Separate processes have independent stores, and restarting the host clears its data.

`AddAsync` rejects null input and uses an atomic insertion to reject duplicate IDs without replacing existing entries. `GetByIdAsync` returns the stored reference or `null` if no matching run exists. Both methods check cancellation before accessing storage and return completed tasks on success.

Concurrent additions and lookups are safe. The repository stores mutable `TestRun` references without copying them. Adding a measurement to a retrieved run changes the same object seen by other callers. Callers must coordinate concurrent access to the run itself.

## Responsibilities and dependencies

Infrastructure implements storage operations behind contracts defined by the [Application layer](application-architecture.md). This keeps storage details separate from use cases and business rules.

- Infrastructure references Application for contracts such as `ITestRunRepository`.
- Infrastructure references [Domain](domain-architecture.md) for the `TestRun` aggregate and its measurements. Domain retains responsibility for validation and test outcomes.
- Neither Application nor Domain references Infrastructure. Changing the storage mechanism should leave both layers unchanged.

## PostgreSQL repository (planned)

A future PostgreSQL implementation will store runs and their measurements durably across restarts. Database mappings and queries will stay in Infrastructure. No database access is implemented yet.

## Documentation conventions

Document public classes, interfaces, and methods with English XML comments. Describe observable behavior, including cancellation and failure conditions where relevant. Use inline comments to explain non-obvious decisions, such as why a storage mapping preserves a domain constraint.
