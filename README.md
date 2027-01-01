# AI TestLab — Intelligent Test Analysis & Diagnostics Platform

AI TestLab is a C# and .NET portfolio project for analyzing industrial test measurements. Its goal is to help engineers spot unusual readings, compare results across test runs, and investigate possible causes with AI-assisted explanations.

## Motivation

A failed test tells an engineer that a measurement fell outside an expected range. Understanding why often requires comparing that reading with earlier runs and related measurements. AI TestLab aims to bring those comparisons and the evidence behind each diagnostic suggestion into one place.

## Project status

**Work in Progress**

### Current implementation

- **AI Diagnostics Application Foundation** is implemented. The [diagnostic contracts and use case](docs/application-architecture.md#ai-assisted-diagnostics) are tested with a fake provider. External AI integration remains planned.
- **AiTestLab.Api** provides test run creation, measurement recording, history, single-run analysis, aggregate analytics and UTC trends. See the [API contracts](docs/application-architecture.md).
- **AiTestLab.Domain** is an independent .NET 10 class library with no project or package references. Domain entities and business rules are not yet implemented. See [Domain architecture](docs/domain-architecture.md) for dependency rules.

### Planned features (not yet implemented)

| Feature | Intended capability |
| --- | --- |
| CSV import | Load industrial test measurements from CSV files. |
| Test run management | Organize test runs and compare their results. |
| Measurement dashboard | Visualize readings and trends across runs. |
| Statistical anomaly detection | Flag measurements that deviate from expected patterns. |
| AI-assisted diagnosis | Explain flagged readings and suggest possible causes for engineers to investigate. |

## Technology stack

| Stage | Technologies |
| --- | --- |
| Current | C#, .NET 10, ASP.NET Core Web API with controllers, OpenAPI |
| Planned | React, TypeScript, PostgreSQL, Entity Framework Core (EF Core), AI integration |

## Run the API locally

Install the .NET 10 SDK and ensure port 5004 is available. The first build needs access to NuGet if the required packages are not already cached. The scaffold requires no database or AI credentials.

From the repository root, build the solution and start the API using the HTTP development profile.

```sh
dotnet build AI-TestLab.sln
dotnet run --project src/AiTestLab.Api/AiTestLab.Api.csproj --launch-profile http
```

Once the API is listening, try these URLs in a browser.

- [Test run trends](http://localhost:5004/api/testruns/trends) groups matching runs by UTC day, week or month. Use `granularity=Week` for Monday starts. Names ignore case and default to `Day` when omitted.
- [Test run analytics](http://localhost:5004/api/testruns/analytics) summarizes all matching runs. Optional filters are `deviceId`, `startedAtFrom` and `startedAtTo`. The pass rate is null when no matching runs have measurements.
- [Sample weather forecast](http://localhost:5004/weatherforecast) returns a JSON array of generated forecasts.
- [OpenAPI document](http://localhost:5004/openapi/v1.json) describes the API in JSON and is available in Development.

Press `Ctrl+C` in the terminal to stop the API.

## Planned architecture

A React and TypeScript dashboard will communicate with the ASP.NET Core API. The API will coordinate CSV imports and test run queries, with EF Core managing storage in PostgreSQL. A statistical analysis component will flag unusual measurements. An AI integration will use those findings and the relevant test data to suggest explanations for engineering review.
