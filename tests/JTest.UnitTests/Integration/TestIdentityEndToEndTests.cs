using JTest.Cli.Commands;
using JTest.Cli.Services;
using JTest.Cli.Settings;
using JTest.Core.Execution;
using JTest.Core.Templates;
using JTest.Core.Tracing;
using JTest.Core.Utilities;
using JTest.Core.Variables;
using JTest.UnitTests.TestHelpers;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Spectre.Console;
using Spectre.Console.Cli;

namespace JTest.UnitTests.Integration;

/// <summary>
/// The use case the test id exists for, end to end: a suite sends <c>{{ $.test.id }}</c> as a header
/// on every request — directly, through a template, and per data-set row — and a real HTTP listener
/// receives exactly those values. Nothing between the suite file and the socket is substituted.
/// </summary>
public class TestIdentityEndToEndTests : IDisposable
{
    private const string Header = "X-Simulation-Test";

    private readonly SuiteRunHarness _harness = new();
    private readonly string _originalDirectory = Directory.GetCurrentDirectory();

    public void Dispose()
    {
        Directory.SetCurrentDirectory(_originalDirectory);
        _harness.Dispose();
        GC.SuppressFinalize(this);
    }

    private const string Templates = """
        {
          "version": "1.0",
          "components": { "templates": [
            { "name": "create-order",
              "params": { "baseUrl": { "type": "string", "required": true } },
              "steps": [
                { "type": "http", "method": "POST", "url": "{{$.baseUrl}}/orders",
                  "headers": { "X-Simulation-Test": "{{ $.test.id }}" }, "body": { "sku": "A-1" } },
                { "type": "use", "template": "read-order", "with": { "baseUrl": "{{$.baseUrl}}" } } ] },
            { "name": "read-order",
              "params": { "baseUrl": { "type": "string", "required": true } },
              "steps": [
                { "type": "http", "method": "GET", "url": "{{$.baseUrl}}/orders/1",
                  "headers": { "X-Simulation-Test": "{{ $.test.id }}" } } ] } ] }
        }
        """;

    private const string Suite = """
        {
          "version": "1.0",
          "info": { "name": "orders" },
          "using": [ "templates/orders.templates.json" ],
          "env": { "baseUrl": "{{BASE}}" },
          "tests": [
            { "name": "lists orders", "id": "orders/list/happy-path", "description": "Lists the orders of one customer.",
              "steps": [
                { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/orders",
                  "headers": { "X-Simulation-Test": "{{ $.test.id }}" } },
                { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/orders/count",
                  "headers": [ { "name": "X-Simulation-Test", "value": "{{$.test.id}}" } ] } ] },
            { "name": "creates an order", "id": "orders/create/via-template",
              "steps": [ { "type": "use", "template": "create-order", "with": { "baseUrl": "{{$.env.baseUrl}}" } } ] },
            { "name": "prices an order", "id": "orders/price/{{$.test.dataset}}",
              "steps": [
                { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/price/{{$.case.tier}}",
                  "headers": { "X-Simulation-Test": "{{ $.test.id }}" } } ],
              "datasets": [
                { "name": "gold", "case": { "tier": "gold" } },
                { "name": "silver", "case": { "tier": "silver" } } ] },
            { "name": "cancels an order", "id": "orders/cancel",
              "steps": [
                { "type": "http", "method": "DELETE", "url": "{{$.env.baseUrl}}/orders/{{$.case.n}}",
                  "headers": { "X-Simulation-Test": "{{ $.test.id }}" } } ],
              "datasets": [ { "name": "first", "case": { "n": 1 } }, { "name": "second", "case": { "n": 2 } } ] }
          ]
        }
        """;

    private IEnumerable<(string Request, string? Id)> Received() =>
        _harness.Requests.Select(r => ($"{r.Method} {r.Path}", r.Header(Header)));

    [Fact]
    public async Task EveryRequest_CarriesItsOwnTestsId_DirectlyThroughTemplatesAndPerDatasetRow()
    {
        _harness.WriteFile("templates/orders.templates.json", Templates);

        var result = await _harness.RunSuiteAsync(Suite);

        Assert.Null(result.ExecutionError);
        Assert.All(result.TestCaseResults, c => Assert.True(c.Success, c.ErrorMessage));

        Assert.Equal(
        [
            ("GET /orders", "orders/list/happy-path"),
            ("GET /orders/count", "orders/list/happy-path"),
            ("POST /orders", "orders/create/via-template"),          // sent by a template
            ("GET /orders/1", "orders/create/via-template"),         // sent by a template called from a template
            ("GET /price/gold", "orders/price/gold"),                // id resolved per data-set row
            ("GET /price/silver", "orders/price/silver"),
            ("DELETE /orders/1", "orders/cancel"),                   // literal id: the same for every row
            ("DELETE /orders/2", "orders/cancel")
        ], Received());

        // The same values identify the cases in the results.
        Assert.Equal(
            ["orders/list/happy-path", "orders/create/via-template", "orders/price/gold", "orders/price/silver", "orders/cancel", "orders/cancel"],
            result.TestCaseResults.Select(c => c.TestId));
        Assert.Equal([null, null, 0, 1, 0, 1], result.TestCaseResults.Select(c => c.DatasetIndex));
    }

    [Fact]
    public async Task TestWithoutId_SendsNothingWhereItUsesTheId_AndItsNameStillWorks()
    {
        var result = await _harness.RunSuiteAsync("""
            { "version": "1.0", "env": { "baseUrl": "{{BASE}}" }, "tests": [
              { "name": "first", "id": "a/first", "steps": [
                  { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/one", "headers": { "X-Simulation-Test": "{{$.test.id}}" } } ] },
              { "name": "second has no id", "steps": [
                  { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/two", "headers": { "X-Test-Name": "{{$.test.name}}" } },
                  { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/three", "headers": { "X-Simulation-Test": "{{$.test.id}}" } } ] } ] }
            """);

        var cases = result.TestCaseResults.ToList();
        Assert.True(cases[0].Success, cases[0].ErrorMessage);
        Assert.False(cases[1].Success);
        Assert.Contains("$.test.id", cases[1].ErrorMessage);

        // /three was never requested: not with an empty header, and not with the previous test's id.
        Assert.Equal(["GET /one", "GET /two"], _harness.Requests.Select(r => $"{r.Method} {r.Path}"));
        Assert.Equal("second has no id", _harness.Requests[1].Header("X-Test-Name"));
        Assert.Null(_harness.Requests[1].Header(Header));
    }

    [Fact]
    public async Task JTestRun_WritesTheIdsToTheTraceAndTheReports()
    {
        _harness.WriteFile("templates/orders.templates.json", Templates);
        _harness.WriteFile("orders.json", Suite);
        var output = Path.Combine(_harness.Directory, "artifacts");

        var exitCode = await RunCommandAsync(output);

        Assert.Equal(0, exitCode);
        Assert.Equal(8, _harness.Requests.Count);

        var trace = TraceJson.Deserialize(await File.ReadAllTextAsync(Path.Combine(output, "trace.json")))!;
        var cases = trace.Suites.Single().Cases;

        Assert.Equal("1.2.0", trace.TraceSchemaVersion);
        Assert.Equal(
            ["orders/list/happy-path", "orders/create/via-template", "orders/price/gold", "orders/price/silver", "orders/cancel", "orders/cancel"],
            cases.Select(c => c.TestId));
        Assert.Equal("Lists the orders of one customer.", cases[0].Description);
        Assert.Equal([null, null, 0, 1, 0, 1], cases.Select(c => c.Datasets[0].Index));
        Assert.Equal(["default", "default", "gold", "silver", "first", "second"], cases.Select(c => c.Datasets[0].Label));

        // The header each request carried is in the evidence too.
        var firstRequest = cases[0].Datasets[0].Steps[0].Http!;
        Assert.Equal("orders/list/happy-path", firstRequest.RequestHeaders!["x-simulation-test"]?.ToString());

        var html = await File.ReadAllTextAsync(Path.Combine(output, "report.html"));
        Assert.Contains("\"testId\": \"orders/create/via-template\"", html.Replace("\\u0022", "\""));
    }

    [Fact]
    public async Task JTestRun_RefusesASuiteWithDuplicateIds_BeforeSendingAnything()
    {
        _harness.WriteFile("duplicate.json", """
            { "version": "1.0", "env": { "baseUrl": "{{BASE}}" }, "tests": [
              { "name": "one", "id": "same/id", "steps": [ { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/one" } ] },
              { "name": "two", "id": "same/id", "steps": [ { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/two" } ] } ] }
            """);
        var output = Path.Combine(_harness.Directory, "artifacts");

        var exitCode = await RunCommandAsync(output);

        Assert.Equal((int)RunExitCode.ExecutionError, exitCode);
        Assert.Empty(_harness.Requests);

        var trace = TraceJson.Deserialize(await File.ReadAllTextAsync(Path.Combine(output, "trace.json")))!;
        var suite = trace.Suites.Single();
        Assert.Equal(Outcome.Errored, suite.Outcome);
        Assert.Contains("Duplicate test id 'same/id'", suite.Diagnostics!.Single().Message);
        Assert.Contains("/tests/1/id", suite.Diagnostics!.Single().Message);
    }

    /// <summary>Runs the real <c>jtest run</c> command over every suite in the harness folder.</summary>
    private async Task<int> RunCommandAsync(string outputDirectory)
    {
        var services = _harness.Services;
        var command = new RunCommand(
            services.GetRequiredService<IAnsiConsole>(),
            Substitute.For<IErrorHandlingService>(),
            Substitute.For<IJTestSuiteExecutionResultProcessor>(),
            services.GetRequiredService<IJTestSuiteExecutor>(),
            services.GetRequiredService<IVariablesContext>(),
            services.GetRequiredService<ITemplateContext>(),
            services.GetRequiredService<JsonSerializerOptionsAccessor>());

        // Suite discovery globs relative to the working directory; tests share one collection, so
        // they do not run concurrently and changing it is safe.
        Directory.SetCurrentDirectory(_harness.Directory);

        return await command.ExecuteAsync(
            new CommandContext(Array.Empty<string>(), Substitute.For<IRemainingArguments>(), "run", null),
            new RunCommandSettings { TestFilePatterns = ["*.json"], OutputDirectoryPath = outputDirectory },
            CancellationToken.None);
    }
}
