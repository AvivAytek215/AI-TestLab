# PostgreSQL persistence for AI-TestLab

**Proposed for review.** The API still uses the singleton `InMemoryTestRunRepository`. This design changes no runtime behavior. The first durable implementation should preserve all four HTTP contracts and the existing Application use cases.

## Storage boundary

Implement `PostgresTestRunRepository : ITestRunRepository` in Infrastructure. Keep the EF Core context, row types, Fluent API configuration, migrations and PostgreSQL-specific SQL there. The API selects a provider at startup. Application owns the repository contract and Domain owns validation. Neither layer needs EF Core or Npgsql.

Use a fresh `AiTestLabDbContext` per repository operation from `IDbContextFactory<AiTestLabDbContext>`. Dispose it after the operation, including on failure. This keeps transactions local to one call and prevents an earlier read in the same request from supplying stale tracked rows. Use untracked queries and explicitly add new rows.

## Relational model

All columns are required. Configure identifiers and positions as application-supplied values with no database generation.

| Table | Columns | Constraints |
| --- | --- | --- |
| `test_runs` | `id uuid`, `device_id text`, `started_at_utc_ticks bigint`, `started_at_offset_minutes smallint` | Primary key `id`. Check offset from -840 to +840 minutes and require both UTC and reconstructed local ticks to fit the .NET date range. |
| `measurements` | `test_run_id uuid`, `id uuid`, `position integer`, `type text`, `unit text`, `value double precision`, `allowed_min double precision`, `allowed_max double precision` | Primary key `(test_run_id, id)`. Foreign key to `test_runs.id` with restricted deletion. Unique `(test_run_id, position)` and nonnegative position. |

The same measurement may belong to different runs. Duplicate IDs within one run are invalid, while repeated values with distinct IDs are valid. Store zero-based positions in append order. The unique position index also supports ordered reads. Always specify `ORDER BY position`. Concurrent appends follow the order writers acquire access, which can differ from request arrival order.

**Time.** Persist `StartedAt.UtcTicks` and the original signed offset in whole minutes. Recreate the UTC `DateTimeOffset` and apply `ToOffset` with the saved offset. Verify with `EqualsExact`. This keeps 100 ns precision, including the seventh fractional digit. A single PostgreSQL `timestamptz` loses the supplied offset and has microsecond precision. Tick storage makes SQL calendar queries less convenient, but preserves exact ordering by instant. See [Npgsql date and time mapping](https://www.npgsql.org/doc/types/datetime.html).

**Validation.** Flatten the immutable `MeasurementRange` into its measurement row. Check `allowed_min <= allowed_max`, allowing equal limits and readings outside them. For each floating column require `x > '-Infinity'::float8 AND x < 'Infinity'::float8`. This excludes both infinities and [PostgreSQL NaN](https://www.postgresql.org/docs/17/datatype-numeric.html). Reject empty trimmed text in the database and retain the Domain's full whitespace and normalization rules. Derive status, counts, percentages and deviations on demand.

## Restoring the aggregate

Map internal `TestRunRow` and `MeasurementRow` types with an explicit one-to-many relationship. This costs a small amount of conversion code but keeps the read-only properties and private collection independent of EF materialization.

The current constructors generate fresh GUIDs. Before implementing reads, add narrowly scoped, persistence-agnostic `Restore` factories on `TestRun` and `Measurement` that accept existing IDs. Share private validating constructors with the normal creation paths, which continue to generate IDs. Keep identifiers get-only. Rebuild each range through its constructor and replay ordered readings through `TestRun.AddMeasurement`. Fail the whole read on invalid stored data or broken position sequences. Avoid reflection and public setters. This is the only planned Domain change and needs review before implementation.

## Repository operations

**AddAsync.** Check cancellation and null input. Copy the run and any already attached readings to rows with their original IDs and positions. The caller must keep the run stable during this copy. Insert the complete graph in one transactional `SaveChangesAsync` call. A failed child insert leaves no parent. Translate only the named duplicate run key violation (SQLSTATE `23505`) to the existing `InvalidOperationException`. Never overwrite an existing run. Preserve unrelated failures.

**GetByIdAsync.** Execute a single untracked, ordered left join by run ID, including runs with no readings. One statement at Read Committed sees one committed snapshot. Return `null` for no parent, otherwise restore a fresh detached aggregate. No explicit multi-statement transaction is needed. If this becomes a split query, use a consistent transaction snapshot across both reads.

**MutateAsync<TResult>.** Keep the current signature. Use the following steps on one connection and context per call.

1. Validate the callback and cancellation token. Begin an explicit Read Committed transaction.
2. Lock the parent with a parameterized `SELECT * FROM test_runs WHERE id = @id FOR UPDATE`. If missing, end the transaction and return `null` without invoking the callback.
3. **After acquiring the lock**, issue a separate ordered query for that run's measurements. A competing writer may have committed while this call waited. A fresh [Read Committed statement snapshot](https://www.postgresql.org/docs/17/transaction-iso.html) sees those appends. A child query issued before the wait could miss them.
4. Restore the run, remember its original count and check cancellation. Invoke the synchronous callback once. Keep its non-null result private until commit.
5. The aggregate currently permits appends only. Map just the new suffix to added measurement rows, starting at the original count. Save once if anything was added. A snapshot callback needs no inserts or save.
6. Commit, then return the result. Dispose the transaction and context on every exit. PostgreSQL releases [row locks](https://www.postgresql.org/docs/17/explicit-locking.html) when the transaction ends.

Every writer, including a future importer, must lock the same existing parent before choosing positions. This serializes cooperating API instances sharing the database while leaving other runs independent. The unique constraints catch conflicting writes outside that protocol. A process-local semaphore cannot coordinate different hosts.

## Contract, failures and tradeoffs

- **Keep the synchronous callback.** All I/O happens around it. Document that it must finish inline, return a non-null result, avoid nested repository calls and external side effects, and never leak the working aggregate. Disable automatic transaction replay for this path. Replaying arbitrary callbacks can duplicate effects or generate different IDs.
- **Start with the existing read path.** `GetTestRunService` copies the ordered immutable readings and status under `MutateAsync`. Both GET routes therefore take a writer lock, even for reads. Analysis runs after release. If contention warrants it, add a dedicated snapshot read to the contract, using a single query in PostgreSQL and the existing semaphore in memory. The repository cannot infer callback intent from `TResult`. Switching both providers to plain `GetByIdAsync` would expose live collections in memory.
- **Clarify ownership.** In memory, supplied and retrieved references remain live and direct mutation bypasses synchronization. PostgreSQL stores copies. Mutating a returned object cannot persist changes. Only repository writes are portable. Keep reference-identity assertions specific to the in-memory provider.
- **Cancellation and rollback.** Forward cancellation to context creation, transaction start, lock waits, reads and saves. Check again after the callback and before commit. Cancellation cannot preempt synchronous work. On callback, validation, save or cancellation failure before commit, roll back with an independent cleanup token, discard the context and propagate the original error. In-memory callbacks can leave earlier changes visible. Document this difference in the contract.
- **Commit uncertainty.** Once commit starts, finish it independently of request cancellation and report confirmed success. If connectivity fails during commit, the outcome may be unknown. Surface the failure, record correlation and entity IDs safely, and reconcile against storage before retrying. A repeated HTTP POST can create a different ID. There is no exactly-once guarantee.
- **Scale risk.** Loading a full run for each append costs memory and holds the lock during reconstruction. Repeated duplicate checks in `AddMeasurement` make restoration quadratic. Measure realistic run sizes and lock waits before considering a validated bulk restore or dedicated append operation.

## Configuration and credentials

Keep the parameterless `AddTestRunServices()` registration for the existing in-memory tests. Give the API host a configuration-aware overload that shares the scoped use case registrations and selects exactly one repository.

| Proposed `Storage:Provider` | Registration |
| --- | --- |
| `InMemory` | Existing singleton for tests and explicitly temporary local runs. |
| `PostgreSql` | Scoped PostgreSQL repository and a context factory configured with `UseNpgsql`. Require `ConnectionStrings:AiTestLab`. |

Require an explicit host selection at rollout. Reject unknown or missing providers and missing PostgreSQL settings at startup. Fail readiness for an unreachable or incompatible database. Never fall back silently to memory.

Use [ASP.NET Core User Secrets](https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets?view=aspnetcore-10.0) for local API development only. They are outside the checkout but unencrypted. Supply Docker's local password via a protected secret file outside the repository. Bind local PostgreSQL to loopback and use a named volume. Keep credentials out of tracked configuration, Compose files, command history, migration artifacts and logs.

In deployment, inject the connection string from a managed secret store, rotate credentials and require [Npgsql VerifyFull](https://www.npgsql.org/doc/security.html) with a trusted CA and matching host name. Use a separate migration role. Grant the runtime role schema usage, table reads and inserts, plus the minimum parent update privilege required for `FOR UPDATE`. Keep EF sensitive data logging off.

## Implementation sequence

1. **Tooling and context.** Target the existing `net10.0` projects. Choose compatible, patched [EF Core 10](https://learn.microsoft.com/en-us/ef/core/what-is-new/ef-core-10.0/whatsnew) and [Npgsql.EntityFrameworkCore.PostgreSQL 10.x](https://www.nuget.org/packages/Npgsql.EntityFrameworkCore.PostgreSQL/10.0.0) releases. Pin exact versions after checking provider dependencies. Add runtime packages to Infrastructure, EF Core Design as a private tooling dependency in the migrations startup project, and a local `dotnet-ef` 10.x tool matching EF Core. Use Infrastructure as the migrations target and the API as startup project. Provide design-time context creation independent of the active storage mode.
2. **Mapping.** Review restoration factories, configure both row types and constraints, and test validation and ID preservation.
3. **Local database and migrations.** Use the official PostgreSQL 17 Docker image pinned to a reviewed patch or digest matching the deployment major. Generate the initial EF migration in Infrastructure. Inspect the SQL and apply it to an empty local database. Verify constraints, indexes and restart durability.
4. **Repository.** Implement the three operations, cancellation and failure handling. Keep the in-memory implementation available.
5. **DI and integration tests.** Add provider selection and exercise both configurations. Run the existing suite and a separate real PostgreSQL suite against isolated migrated databases. Verify exact offset and tick round trips, duplicate IDs within and across runs, order, empty and failed runs, finite extremes, both GET responses and both POST routes. Use independent contexts and connections with coordinated writers to verify same-run serialization, different-run progress, cancellation while waiting, rollback after append and recovery. Confirm a fresh host reads committed data.
6. **Cutover.** Rehearse a reviewed [migration script](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying) in staging and verify backup restoration. Apply once with the migration role before enabling PostgreSQL. Drain writes across all API instances before switching them together. Memory has no durable history or enumeration contract. Start empty only after confirming temporary data may be discarded. If retention is required, plan an explicit export from each live process before shutdown, reconcile IDs and verify imported counts and ordering. Smoke-test all routes and restart. After durable writes begin, roll back to a compatible database-backed build or pause writes for recovery. Switching to memory would split the data.
