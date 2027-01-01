# Application architecture

## Current implementation

`AiTestLab.Application` is a .NET 10 class library. It references only `AiTestLab.Domain` and has no external package dependencies. The API registers the creation, retrieval, history, measurement recording and analysis services as scoped, so each HTTP request gets its own instance when needed.

### Create a test run

The API accepts `POST /api/testruns` with required JSON fields `deviceId` and `startedAt` (an ISO 8601 timestamp with an offset). It forwards request cancellation to the service. Success returns HTTP 201 with only `id`, `deviceId`, and `startedAt`. The POST response omits the `Location` header. Missing fields, malformed JSON, invalid timestamps, and blank device identifiers produce HTTP 400 validation problem details.

`CreateTestRunService` receives an `ITestRunRepository` through its constructor. Each call to `ExecuteAsync(deviceId, startedAt, cancellationToken)` creates an empty `TestRun` and awaits `AddAsync` with the supplied token. The service returns that same run only after the save succeeds. Repository failures and cancellation propagate to the caller.

The service passes the device identifier and start time directly to the domain constructor. The constructor generates the run ID, trims the device identifier, and preserves the supplied start time and offset. A null device identifier raises `ArgumentNullException`. An empty or whitespace-only identifier raises `ArgumentException`. Both exceptions reach the caller unchanged.

### Retrieve a test run

The API uses the scoped `GetTestRunService` for `GET /api/testruns/{id}`. The service forwards request cancellation to `MutateAsync` and uses its synchronous callback for a read. It captures the Domain properties `HasMeasurements` and `IsSuccessful` and copies the ordered list of immutable measurements before releasing access. The API maps this snapshot to `TestRunDetailsResponse` outside the callback. HTTP 200 includes the creation fields plus `hasMeasurements`, `isSuccessful` and `measurements` in insertion order using the measurement POST response shape. Empty runs have two false flags and an empty array. An unknown GUID returns 404. The controller parses the route value with `Guid.TryParse`. A malformed identifier returns HTTP 400 with a validation error under `id` before the service is called.

### Add a measurement

`AddMeasurementService.ExecuteAsync` submits a synchronous callback to `MutateAsync`. Missing runs return `null` before measurement validation. For an existing run the callback constructs the range and measurement, checks cancellation, calls `TestRun.AddMeasurement` and returns the appended measurement. Domain validation and duplicate ID errors propagate. An out-of-range reading is recorded and makes the run unsuccessful.

`POST /api/testruns/{id}/measurements` requires `type`, `value`, `unit`, `allowedMin` and `allowedMax`. MVC returns HTTP 400 validation problems for malformed GUIDs, missing fields, blank names or units, non-finite numbers and reversed limits before calling the service. The controller forwards request cancellation and lets storage failures propagate. A missing run returns 404. Success returns 201 with the measurement ID, normalized type and unit, value, `allowedRange` (min and max) and `isWithinRange`, without a Location header. The response uses the returned measurement and never enumerates the live run.

### Analyze a test run

`TestRunAnalysisService.Execute` summarizes an existing `TestRunSnapshot` without changing it or accessing storage. The immutable `TestRunAnalysisResult` includes the run ID, total, passed and failed counts based on `Measurement.IsWithinRange`, and the unrounded pass percentage (zero for an empty run). The service preserves `HasMeasurements` and `IsSuccessful` from the snapshot.

### Analyze measurement deviations

`MeasurementDeviationAnalysisService.Execute` reads a snapshot in insertion order. Readings that pass `Measurement.IsWithinRange` have direction `None` and both deviations are zero, including an exact match to a zero-width range. For `BelowMinimum` or `AboveMaximum`, the absolute deviation is the distance to the violated limit in the original unit. The unrounded percentage is `100 * distance / (max - min)`.

Outside the range, zero width makes the percentage undefined (`null`). Each metric independently returns `null` on overflow or underflow to zero. Rescaling can preserve a finite percentage even if the distance or width overflows. Results never contain NaN or infinity.

### Retrieve run analysis

`GET /api/testruns/{id}/analysis` forwards request cancellation to `GetTestRunService` and passes the same snapshot to both analysis services. HTTP 200 includes the summary and ordered `deviations`. The response maps directions to strings (`None`, `BelowMinimum`, `AboveMaximum`) and preserves null metrics. A malformed GUID returns a 400 validation problem under `id`. A missing run returns 404.

### Test run history

`GetTestRunHistoryService` validates a one-based page (default size 25, maximum 100) and delegates to `ITestRunHistoryReader`. This separate read contract lets storage project summaries without loading aggregates through `ITestRunRepository`.

`GET /api/testruns` accepts optional `deviceId`, `startedAtFrom`, `startedAtTo`, `pageNumber` (default 1) and `pageSize` (default 25). Use ISO 8601 timestamps and encode a positive offset's plus sign as `%2B`. For example, `GET /api/testruns?deviceId=Sensor%20A&startedAtFrom=2026-01-01T00:00:00Z&pageSize=10`. Blank supplied filters, malformed dates, reversed bounds and invalid pagination return HTTP 400 validation problem details. The controller forwards request cancellation.

HTTP 200 returns `items`, `pageNumber`, `pageSize` and `totalCount`. Each item contains only `id`, `deviceId`, `startedAt`, `hasMeasurements` and `isSuccessful`.

Null filters are unrestricted. Trim a supplied device ID, reject blanks and match exactly with case preserved. Both date bounds are inclusive UTC instants. Return the original start offset. Storage counts all matches before paging and orders by start instant descending, then run ID ascending. A page beyond the end remains empty with the full count. Compute offsets using 64-bit arithmetic.

A run succeeds only when it has measurements and none are outside their inclusive limits. The PostgreSQL reader pages parents first and uses `EXISTS` for readings and `NOT EXISTS` for violations without materializing measurements. It uses one read-only Repeatable Read transaction for the count and page so both see the same snapshot. Separate page requests can still shift under writes.

### Test run analytics

`GetTestRunAnalyticsService` delegates one unpaginated query to `ITestRunAnalyticsReader`. The reader aggregates all matching runs in storage. Application never fetches history pages or recalculates the result. Null filters are unrestricted. A supplied device ID must be nonblank and matches exactly using ordinal, case-sensitive comparison after trimming. Both start bounds are inclusive UTC instants. Equal instants are valid even with different offsets.

Each run counts once. A measured run succeeds when every reading is within its inclusive limits and fails when any reading is outside. Empty runs neither pass nor fail. All counts are 64-bit integers.

- `TotalRuns = SuccessfulRuns + FailedRuns + RunsWithoutMeasurements`
- `RunsWithMeasurements = SuccessfulRuns + FailedRuns`
- `PassRatePercentage` is null when no run has measurements, including when nothing matches. Otherwise readers compute `(double)SuccessfulRuns / RunsWithMeasurements * 100d` in that order. This follows the existing double-precision analysis convention. Apply no explicit rounding until display.

`GET /api/testruns/analytics` returns HTTP 200 for all matching runs without pagination. It accepts the same optional `deviceId`, `startedAtFrom` and `startedAtTo` filters as history. Blank supplied filters, malformed dates and reversed intervals return HTTP 400 validation problem details. The literal route takes precedence over `GET /api/testruns/{id}`. Use `GET /api/testruns/{id}/analysis` for a single run.

The controller forwards request cancellation to the scoped service and maps its result to `TestRunAnalyticsResponse`. The JSON fields are `totalRuns`, `successfulRuns`, `failedRuns`, `runsWithoutMeasurements`, `runsWithMeasurements` and `passRatePercentage`. The last field is present as JSON null when the denominator is zero.

### Test run trends

`GetTestRunTrendsService` validates the calendar period (day by default), trims a nonblank device ID for exact ordinal, case-sensitive matching and converts inclusive start bounds to UTC. Equal instants are valid. Reversed bounds and undefined periods are rejected. Omitted filters impose no restriction or default time window.

`ITestRunTrendsReader` filters in storage before grouping each run by its UTC start instant. Buckets begin at midnight UTC daily, on Mondays or on the first of each month. Each ends just before the next begins. Even a partial period retains its calendar start with zero offset. Readers return populated buckets only, oldest first, or an empty immutable array for no matches.

Each bucket follows the analytics rules above. Measured runs pass if all readings are within inclusive limits and fail if any reading is outside. Empty runs neither pass nor fail. `RunsWithMeasurements = SuccessfulRuns + FailedRuns` and `TotalRuns = RunsWithMeasurements + RunsWithoutMeasurements`. The rate is null without measured runs, otherwise `(double)SuccessfulRuns / RunsWithMeasurements * 100d` without rounding.

Application forwards the series without loading aggregates or history pages. Snapshot consistency depends on the future storage reader. Per-run synchronization alone cannot ensure a single snapshot across runs. Results are unpaginated, so a future API may need explicit range limits for large series.

`GET /api/testruns/trends` accepts the analytics filters (`deviceId`, `startedAtFrom`, `startedAtTo`) and optional `granularity`. Only the names Day, Week and Month are accepted, ignoring case. Omission selects Day. Blank, numeric or unknown periods and invalid filters return HTTP 400 validation problem details. The controller forwards request cancellation to the scoped service.

HTTP 200 returns `granularity` as the canonical string `Day`, `Week` or `Month` and a `buckets` array, empty when nothing matches. Each bucket contains `bucketStartUtc` at zero offset and the six analytics fields with the same nullable pass rate.

### Test run repository contract

`ITestRunRepository` accepts an optional cancellation token on each operation. `AddAsync` stores a new run. `GetByIdAsync` returns the matching run or `null`. `MutateAsync<TResult>` serializes callbacks for the same run and returns the callback's non-null reference result. A missing ID skips the callback and returns `null`.

Keep callbacks short and synchronous. Nested mutations can deadlock, and asynchronous work can outlive exclusive access. Cancellation is checked before lookup, while waiting and immediately before callback invocation. Once started, the callback controls any further cancellation checks. Exceptions propagate without a rollback guarantee.

Storage durability depends on the injected repository. The [in-memory implementation](infrastructure-architecture.md) retains runs only for the lifetime of that repository instance. A successful save does not guarantee that data survives a process restart.

## Responsibilities and dependencies

The Application layer coordinates the steps of a use case. The [Domain layer](domain-architecture.md) owns the business rules that determine whether a measurement is valid and whether a test run succeeds.

- Application may reference Domain. Domain must remain independent of Application.
- The API references Application. Application remains independent of controllers, HTTP types, and API configuration.
- Keep storage and external service implementations outside Application. If a use case needs external data, Application can define an interface for that operation.

## Documentation

Use English XML documentation for future public types and members. Explain the intended outcome, inputs, and failure conditions. Reserve inline comments for decisions that are difficult to infer from the code.
