# Infrastructure architecture

## In-memory repository (implemented)

`InMemoryTestRunRepository` implements `ITestRunRepository` for temporary, process-local storage. Each instance owns a separate concurrent dictionary keyed by run ID. With `Storage:Provider=InMemory`, the API registers this implementation as a singleton for `ITestRunRepository`. Requests handled by the same API host share its runs. Separate processes have independent stores, and restarting the host clears its data.

`AddAsync` rejects null input and uses an atomic insertion to reject duplicate IDs without replacing existing entries. `GetByIdAsync` returns the stored reference or `null` if no matching run exists. Both methods check cancellation before accessing storage and return completed tasks on success.

### Serialized mutations and snapshot reads

Each stored entry pairs the original run with a `SemaphoreSlim(1, 1)`. `MutateAsync` looks up an existing entry before waiting asynchronously on its semaphore. Unknown IDs allocate no semaphore. Different runs can proceed independently. After acquisition, the repository checks cancellation and executes the callback inside a `try` block. The `finally` block releases access even on failure or cancellation. A canceled wait never releases another writer's permit. Changes made before a callback throws remain visible.

Entries are never removed or replaced. The semaphore lives with its entry and becomes eligible for garbage collection with it. The repository never requests a native wait handle. This avoids a separate lock registry and disposal races with waiting writers. Future eviction would require coordinating active and waiting callers before replacing an entry.

Only callers using `MutateAsync` on the same repository instance cooperate. Dictionary lookups are safe, but original and retrieved references allow direct writes and unsynchronized reads of live measurements. The test run GET captures both status flags and a copy of the measurement list under the same per-run semaphore as measurement writers. Later appends cannot change that snapshot. Direct mutations through live references can still race with the copy. Locking a lookup alone cannot protect later access. Preventing bypass would require changing ownership of added runs and returning snapshots from reads.

### In-memory test run history

`InMemoryTestRunHistoryReader` requires the same concrete repository instance used for writes. The singleton reader and the `ITestRunRepository` registration resolve the same concrete singleton, including through the parameterless registration used by tests. It scans immutable metadata once, matches normalized device IDs ordinally and applies inclusive instant bounds. It counts matches before pagination and sorts by descending start instant, then ascending GUID. It preserves the recorded offset.

Only runs on the selected page require status evaluation. The reader uses `MutateAsync` one run at a time to copy both Domain flags into immutable summaries. Cooperating appends cannot interleave with that copy. Direct writes through live references still bypass synchronization. Count and page membership use the same scan, but concurrent additions may or may not appear and statuses can reflect different instants. There is no global snapshot.

### In-memory test run analytics

`InMemoryTestRunAnalyticsReader` is a singleton that uses the same repository instance as history and writes. Each request scans immutable metadata once, applying ordinal device equality and inclusive instant bounds without pagination. For each match, `MutateAsync` captures both Domain flags under one gate and releases it before counting the run. Checked 64-bit counts distinguish successful, failed and empty runs. Only measured runs contribute to the unrounded pass rate, which is null when none have measurements.

Each classification is consistent with cooperating writes. The aggregate spans multiple instants, and concurrent additions may or may not appear. Direct changes through live references bypass the gate. Cancellation interrupts gate waits and is checked between runs.

### In-memory test run trends

`InMemoryTestRunTrendsReader` filters immutable metadata in the shared repository by exact ordinal device ID and inclusive start instants. It converts each match to UTC midnight and moves back to Monday for weeks or the first day for months. The minimum date is a Monday and no next-period boundary is needed at the maximum date.

Each read keeps checked 64-bit counters only for populated periods and returns immutable buckets in ascending order. Empty runs neither pass nor fail. The unrounded percentage uses successful runs divided by measured runs times 100, or null without measured runs.

`MutateAsync` captures both status flags under one run gate at a time. Cooperating writes serialize with that read, but the series has no global snapshot. Concurrent additions may be included or missed, and direct changes through live references bypass synchronization.

## Responsibilities and dependencies

Infrastructure implements storage operations behind contracts defined by the [Application layer](application-architecture.md). This keeps storage details separate from use cases and business rules.

- Infrastructure references Application for contracts such as `ITestRunRepository`.
- Infrastructure references [Domain](domain-architecture.md) for the `TestRun` aggregate and its measurements. Domain retains responsibility for validation and test outcomes.
- Neither Application nor Domain references Infrastructure. Changing the storage mechanism should leave both layers unchanged.

## EF Core foundation

`AiTestLabDbContext` maps internal `TestRunRow` and `MeasurementRow` types with EF Core 10 and Npgsql. IDs and positions are application-assigned. Measurement IDs and positions are unique within a run. Deletion is restricted while readings exist. Future queries must use `ORDER BY position` because navigation collections do not guarantee ordering.

Checks cover nonblank text, finite readings and limits, ordered bounds, nonnegative positions and valid UTC ticks, offset minutes and local ticks. The local tick expression widens operands to `numeric` before arithmetic. PostgreSQL character classes depend on collation, so Domain whitespace validation remains authoritative.

The initial migration and model snapshot live in `Persistence/Migrations`. A design-time factory selects Npgsql without a connection string or API service registration. The API never applies migrations at startup.

Model tests inspect metadata and generated SQL offline. The [local PostgreSQL 17 guide](local-postgresql.md) covers applying the migration to a fresh Compose volume and running separate, rollback-only constraint checks against PostgreSQL.

### Mapping and restoration

`TestRunPersistenceMapper` copies a stable run into rows with zero-based positions, UTC ticks and the original signed offset in minutes. On reads the caller must supply every measurement. The mapper sorts by position, checks contiguous positions and parent IDs, then restores the exact timestamp and replays validated readings through `TestRun.AddMeasurement`. Invalid data, including labels that would change during normalization, fails the entire read with `InvalidDataException`. The mapper requires no EF tracking. A missing final row or unloaded collection cannot be detected from positions alone.

## API storage selection

The host requires exactly `InMemory` (explicitly selected in appsettings.json) or `PostgreSql` for `Storage:Provider`. The parameterless test registration uses memory. Only PostgreSQL requires `ConnectionStrings:AiTestLab`, a singleton EF context factory and a scoped repository. Both paths register the same scoped use cases, including `GetTestRunHistoryService` for `GET /api/testruns` and `GetTestRunAnalyticsService` for `GET /api/testruns/analytics`.

Before accepting requests, the PostgreSQL host opens a connection, compares applied migration IDs with the complete expected sequence and checks required column names, PostgreSQL types and nullability. Failures abort startup without changing the schema or falling back to memory. These checks do not audit constraints, indexes or write privileges. See [local setup](local-postgresql.md) for secure configuration and separate schema checks.

The API runs this check before starting the HTTP server. Only the validation context uses a silent EF logger because connection diagnostics can include server and database names before an exception reaches the caller. Expected failures write one fixed diagnostic to standard error and return exit code 1. Request-time EF logging is unchanged.

The scoped `GetTestRunTrendsService` serves `GET /api/testruns/trends`. The singleton in-memory trends reader shares the repository used for writes, history and analytics. The scoped PostgreSQL trends reader uses the existing singleton context factory.

## PostgreSQL repository

`PostgresTestRunRepository` uses a fresh factory-created context per call. `AddAsync` copies the stable aggregate and saves the entire graph in one transactional EF save. Only a PostgreSQL unique violation on `test_runs.PK_test_runs` becomes a duplicate-run error. `GetByIdAsync` explicitly loads every measurement ordered by position in one untracked query. Missing runs return null. Invalid rows fail restoration. Changes to a detached result are never saved automatically.

PostgreSQL `MutateAsync` starts a Read Committed transaction and locks the parent with a parameterized `SELECT ... FOR UPDATE`. A missing parent skips the callback and returns null. A separate ordered measurement query after lock acquisition sees the previous writer's committed appends. Cooperating instances serialize on that run alone. The unique run/position index also rejects collisions, but direct writers must follow the same locking protocol.

The synchronous callback runs once on a detached aggregate. Keep it short, avoid external effects and never retain or return the working run. The repository checks the original immutable measurement IDs in order and inserts only the suffix, starting at the original count. Snapshot callbacks take the same lock and skip saving. Results are returned only after commit.

Cancellation is observed during lock waits and database work, before and after the callback and immediately before commit. It cannot interrupt synchronous code. Disposal rolls back uncommitted changes on cancellation or failure, unlike the live in-memory aggregate where earlier changes can survive an exception. Commit ignores request cancellation once initiated. Connection loss during commit can leave the outcome uncertain. The repository never replays callbacks.

### PostgreSQL test run history

`PostgresTestRunHistoryReader` uses an operation-local context and a read-only Repeatable Read transaction. The count and page see the same committed snapshot without locking run rows. A new request gets a new snapshot, so concurrent inserts can shift page boundaries. The scoped history reader and scoped repository share the existing singleton context factory.

Both parameterized queries use exact `COLLATE "C"` device equality and inclusive UTC tick bounds. PostgreSQL orders newest first, then by native UUID ascending. Canonical UUID bytes sort like the unsigned fields in .NET `Guid.CompareTo`. Comparing little-endian `Guid.ToByteArray()` output would give a different order. The reader restores the original offset after paging.

SQL limits the parent rows before checking for measurements and out-of-range values with `EXISTS` and `NOT EXISTS`. Only untracked summaries cross the database boundary. The total and offset are 64-bit. Exact counts, sorting and deep offsets can still be expensive on large histories.

### PostgreSQL test run analytics

`PostgresTestRunAnalyticsReader` creates a context per call. One parameterized statement filters all matching runs using exact `COLLATE "C"` device equality and inclusive UTC tick bounds. Null filters are unrestricted. Two `EXISTS` checks identify runs with readings and runs with any value strictly below its minimum or above its maximum. Multiple violations still count as one failed run.

PostgreSQL returns one row of 64-bit counts, including zeros for an empty set. Successful runs equal measured runs minus failed runs. Empty runs equal total runs minus measured runs and neither pass nor fail. C# returns null for the pass rate when no runs have readings. Otherwise it computes `(double)successfulRuns / runsWithMeasurements * 100d` without rounding.

All counts share one statement snapshot without an explicit transaction or row locks. Later calls can see newer commits. Only counts cross the database boundary, but broad filters can scan many runs and proving that a run passed can require checking every reading. The scoped analytics reader uses the same singleton context factory as the PostgreSQL repository and history reader.

### PostgreSQL test run trends

`PostgresTestRunTrendsReader` applies exact device and inclusive UTC tick filters before grouping. Integer division by 864,000,000,000 gives whole days since Monday, 0001-01-01. Adding those days to a PostgreSQL date preserves the distinction between midnight and the preceding 100-nanosecond tick without time zone conversions. Subtracting the ISO weekday or day of month minus one finds Monday or the first of the month. Both extremes fit because the calculation never needs the following period. Each date becomes midnight at zero offset.

One parameterized statement uses the analytics reader's two existence checks to count measured and failed runs per period. Successful runs equal measured minus failed, and empty runs equal total minus measured. C# calculates the same unrounded pass rate, null without measured runs. Only populated periods are buffered, oldest first. All buckets share one statement snapshot without row locks. Later reads can observe newer commits. Unbounded queries may inspect many runs and readings and buffer many daily summaries.

### Opt-in PostgreSQL repository and HTTP tests

Use the [local development cluster](local-postgresql.md) with the initial migration applied. The normal suite skips these tests. From the solution root, verify Docker targets the local development instance and set `AITESTLAB_PG_PASSWORD_FILE` as in the guide. Run the following in a dedicated PowerShell session.

```powershell
$cluster = docker compose exec -T postgres psql -X -At -U aitestlab_local -d aitestlab_dev -c 'SELECT system_identifier FROM pg_control_system()'
if ($LASTEXITCODE -or $cluster -notmatch '^\d+$') { throw 'Cannot identify local PostgreSQL' }
$env:AITESTLAB_TEST_CLUSTER_ID = $cluster
try { dotnet test tests/AiTestLab.Infrastructure.Tests --filter Category=PostgreSQL }
finally { Remove-Item Env:AITESTLAB_TEST_CLUSTER_ID }
```

Tests check the cluster ID on the loopback connection before writing. They commit generated fixtures for cross-context reads and clean up only matching test IDs and device markers. Interrupting the process can leave fixture data behind.

## Documentation conventions

Document public classes, interfaces, and methods with English XML comments. Describe observable behavior, including cancellation and failure conditions where relevant. Use inline comments to explain non-obvious decisions, such as why a storage mapping preserves a domain constraint.
