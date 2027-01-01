using System.Collections.Immutable;

namespace AiTestLab.Application.Abstractions;

/// <summary>Reads test run summaries without loading complete aggregates into Application.</summary>
public interface ITestRunHistoryReader
{
    /// <summary>Filters, counts, orders and pages matching runs in storage.</summary>
    /// <param name="query">Validated filters and one-based pagination with a normalized device ID and UTC bounds.</param>
    /// <param name="cancellationToken">Cancels the storage operation.</param>
    /// <returns>
    /// Runs ordered by start instant descending, then by ID ascending using Guid.CompareTo order.
    /// An empty page retains the count of all matches, including those on other pages.
    /// </returns>
    Task<TestRunHistoryPage> ReadAsync(TestRunHistoryQuery query, CancellationToken cancellationToken = default);
}

/// <summary>Requests a page of run history. Null filters impose no restriction.</summary>
/// <param name="DeviceId">An exact, case-sensitive identifier after trimming surrounding whitespace.</param>
/// <param name="StartedAtFrom">Inclusive lower bound on the start instant.</param>
/// <param name="StartedAtTo">Inclusive upper bound on the start instant.</param>
/// <param name="PageNumber">The one-based page number.</param>
/// <param name="PageSize">The maximum number of runs to return, from 1 through 100.</param>
public sealed record TestRunHistoryQuery(
    string? DeviceId = null,
    DateTimeOffset? StartedAtFrom = null,
    DateTimeOffset? StartedAtTo = null,
    int PageNumber = 1,
    int PageSize = 25);

/// <summary>Summarizes a run at read time, preserving the original start offset.</summary>
/// <remarks>A run succeeds only if it has measurements and all are within their inclusive limits.</remarks>
public sealed record TestRunHistoryItem(
    Guid Id, string DeviceId, DateTimeOffset StartedAt, bool HasMeasurements, bool IsSuccessful);

/// <summary>Contains the ordered page and the total number of matches before pagination.</summary>
public sealed record TestRunHistoryPage(
    ImmutableArray<TestRunHistoryItem> Items, int PageNumber, int PageSize, long TotalCount);
