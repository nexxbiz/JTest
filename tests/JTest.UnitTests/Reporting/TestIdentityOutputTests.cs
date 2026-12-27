using System.Text.Json;
using Jint;
using Json.Schema;
using JTest.Core.Execution;
using JTest.Core.Models;
using JTest.Core.Reporting.Html;
using JTest.Core.Reporting.Markdown;
using JTest.Core.Steps;
using JTest.Core.Tracing;
using JTest.UnitTests.Tracing;

namespace JTest.UnitTests.Reporting;

/// <summary>
/// A test's id and description in every output JTest writes: the canonical trace, and the HTML and
/// Markdown reports projected from it. Fields are added; nothing an existing consumer reads moves.
/// </summary>
public class TestIdentityOutputTests
{
    private static JTestCaseResult CaseResult(
        string name, string? testId = null, string? description = null, string? dataset = null, int? datasetIndex = null)
    {
        var result = new JTestCaseResult
        {
            TestCaseName = name,
            TestId = testId,
            Description = description,
            Dataset = dataset is null ? null : new JTestDataset { Name = dataset },
            DatasetIndex = datasetIndex
        };
        result.AddStepResult(new StepProcessedResult(1) { Step = new WaitStep(new(Ms: 1)), Success = true });
        return result;
    }

    private static ExecutionTrace Assemble(params JTestCaseResult[] cases) =>
        ExecutionTraceAssembler.Assemble(
            [new JTestSuiteExecutionResult("orders.json", "orders", null, cases)],
            "2.1.0", 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private static void AssertValidAgainstContract(ExecutionTrace trace)
    {
        var json = TraceJson.Serialize(trace);
        using var document = JsonDocument.Parse(json);
        var results = TraceSchemaFixture.Schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.True(results.IsValid, json);
    }

    // ---- canonical trace --------------------------------------------------------------------------

    [Fact]
    public void Trace_CarriesTestIdAndDescription_NextToTheUnchangedNameAndPath()
    {
        var trace = Assemble(CaseResult("creates an order", "orders/create", "Creates one order."));
        var @case = trace.Suites[0].Cases[0];

        Assert.Equal("orders/create", @case.TestId);
        Assert.Equal("Creates one order.", @case.Description);
        // What existing consumers read is exactly what it was.
        Assert.Equal("creates an order", @case.Name);
        Assert.Equal("suite[0]/case[0]", @case.Id);
        Assert.Equal("suite[0]/case[0]", @case.Path);

        using var document = JsonDocument.Parse(TraceJson.Serialize(trace));
        var json = document.RootElement.GetProperty("suites")[0].GetProperty("cases")[0];
        Assert.Equal("orders/create", json.GetProperty("testId").GetString());
        Assert.Equal("Creates one order.", json.GetProperty("description").GetString());
        Assert.Equal("suite[0]/case[0]", json.GetProperty("id").GetString());

        AssertValidAgainstContract(trace);
    }

    [Fact]
    public void Trace_ForRowsSharingOneId_TellsThemApartByDatasetIndexAndLabel()
    {
        var trace = Assemble(
            CaseResult("prices an order", "orders/price", dataset: "gold", datasetIndex: 0),
            CaseResult("prices an order", "orders/price", dataset: "silver", datasetIndex: 1));

        var keys = trace.Suites[0].Cases
            .Select(c => (c.TestId, c.Datasets[0].Index, c.Datasets[0].Label))
            .ToList();

        Assert.Equal([("orders/price", 0, "gold"), ("orders/price", 1, "silver")], keys);
        Assert.Equal(2, keys.Distinct().Count());
        AssertValidAgainstContract(trace);
    }

    [Fact]
    public void Trace_WithoutIdDescriptionOrDatasets_IsByteForByteWhatItWasBefore()
    {
        var trace = Assemble(CaseResult("plain"));
        var json = TraceJson.Serialize(trace);

        Assert.Equal(TraceSchemaVersions.Base, trace.TraceSchemaVersion);
        Assert.DoesNotContain("testId", json);
        Assert.DoesNotContain("\"description\"", json);
        Assert.DoesNotContain("\"index\"", json);
        AssertValidAgainstContract(trace);
    }

    [Fact]
    public void Trace_ThatUsesTheNewFields_DeclaresTheSchemaVersionThatDefinesThem()
    {
        Assert.Equal("1.2.0", Assemble(CaseResult("a", testId: "x/a")).TraceSchemaVersion);
        Assert.Equal("1.2.0", Assemble(CaseResult("a", description: "text")).TraceSchemaVersion);
        Assert.Equal("1.2.0", Assemble(CaseResult("a", dataset: "row", datasetIndex: 0)).TraceSchemaVersion);
    }

    [Fact]
    public void MergedTrace_KeepsTestIds_AndDeclaresTheHighestInputVersion()
    {
        var first = Assemble(CaseResult("a", "x/a"));
        var second = Assemble(CaseResult("plain"));

        var merged = TraceMerger.Merge([new TraceMergeInput("one.json", first), new TraceMergeInput("two.json", second)]);

        Assert.Equal("1.2.0", merged.TraceSchemaVersion);
        Assert.Equal("x/a", merged.Suites[0].Cases[0].TestId);
        Assert.Equal("input[0]/suite[0]/case[0]", merged.Suites[0].Cases[0].Id);   // node ids are re-rooted, testId is not
        AssertValidAgainstContract(merged);
    }

    [Fact]
    public void MergedTrace_OfOlderInputs_StillDeclaresTheMergeVersion()
    {
        var merged = TraceMerger.Merge(
            [new TraceMergeInput("one.json", Assemble(CaseResult("a"))), new TraceMergeInput("two.json", Assemble(CaseResult("b")))]);

        Assert.Equal("1.1.0", merged.TraceSchemaVersion);
    }

    [Fact]
    public void Trace_RoundTrips_TheNewFields()
    {
        var trace = Assemble(CaseResult("a", "x/a", "text", "row", 3));

        var back = TraceJson.Deserialize(TraceJson.Serialize(trace))!;

        Assert.Equal("x/a", back.Suites[0].Cases[0].TestId);
        Assert.Equal("text", back.Suites[0].Cases[0].Description);
        Assert.Equal(3, back.Suites[0].Cases[0].Datasets[0].Index);
    }

    // ---- Markdown report --------------------------------------------------------------------------

    [Fact]
    public void Markdown_ShowsTheIdTheDescriptionAndTheRow()
    {
        var markdown = new MarkdownReportGenerator().Generate(Assemble(
            CaseResult("prices an order", "orders/price", "Prices one order.", "gold", 0),
            CaseResult("plain")));

        Assert.Contains("- **prices an order** · id `orders/price` · dataset 0 `gold` — Passed", markdown);
        Assert.Contains("  - _Prices one order._", markdown);
        Assert.Contains("- **plain** — Passed", markdown);   // a test without an id reads as before
    }

    [Fact]
    public void Markdown_EscapesTheIdAndDescription()
    {
        var markdown = new MarkdownReportGenerator().Generate(
            Assemble(CaseResult("t", "<script>alert(1)</script>|x", "<img src=x onerror=alert(1)>")));

        Assert.DoesNotContain("<script>", markdown);
        Assert.DoesNotContain("<img", markdown);
    }

    // ---- HTML report ------------------------------------------------------------------------------

    [Fact]
    public void Html_EmbedsTheIdAndDescription_AndTheScriptRendersThem()
    {
        var html = new HtmlReportGenerator().Generate(Assemble(CaseResult("creates an order", "orders/create", "Creates one order.")));

        var embedded = TraceJson.Deserialize(TraceFixtures.ExtractEmbeddedTrace(html))!;
        Assert.Equal("orders/create", embedded.Suites[0].Cases[0].TestId);
        Assert.Equal("Creates one order.", embedded.Suites[0].Cases[0].Description);

        // The shipped script reads both fields (it is the only thing that turns the trace into DOM).
        Assert.Contains("c.testId", html);
        Assert.Contains("c.description", html);
    }

    [Fact]
    public void Html_KeepsAHostileIdInert()
    {
        var html = new HtmlReportGenerator().Generate(Assemble(CaseResult("t", "</script><script>alert(1)</script>")));

        Assert.DoesNotContain("<script>alert(1)</script>", html);
    }

    [Fact]
    public void ReportScript_ListsIdAndDescriptionForACase_AndMakesThemSearchable()
    {
        var engine = LoadReportScript();

        var withId = engine.Evaluate(
            "JSON.stringify(JTestReport.caseMeta({ path: 'suite[0]/case[0]', testId: 'Orders/Create', description: 'Creates one order.' }))")
            .AsString();
        var without = engine.Evaluate("JSON.stringify(JTestReport.caseMeta({ path: 'suite[0]/case[1]' }))").AsString();

        using var meta = JsonDocument.Parse(withId);
        var rows = meta.RootElement.GetProperty("rows").EnumerateArray()
            .Select(r => (r[0].GetString(), r[1].GetString())).ToList();
        Assert.Equal([("id", "Orders/Create"), ("description", "Creates one order.")], rows);

        var search = meta.RootElement.GetProperty("search").GetString()!;
        Assert.Contains("orders/create", search);           // lower-cased, like every search key
        Assert.Contains("creates one order.", search);
        Assert.Contains("suite[0]/case[0]", search);

        using var plain = JsonDocument.Parse(without);
        Assert.Equal(0, plain.RootElement.GetProperty("rows").GetArrayLength());
    }

    /// <summary>Loads the report.js that is embedded in the shipped assembly — not a copy.</summary>
    private static Engine LoadReportScript()
    {
        var assembly = typeof(HtmlReportGenerator).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("report.js", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);

        var engine = new Engine();
        engine.Execute(reader.ReadToEnd());
        return engine;
    }
}
