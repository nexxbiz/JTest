using System.Text.Json;
using JTest.Core.Execution;
using JTest.Core.Models;
using JTest.Core.Steps;
using JTest.Core.Templates;
using JTest.UnitTests.TestHelpers;
using NSubstitute;

namespace JTest.UnitTests.Execution;

/// <summary>
/// How a test's <c>id</c> becomes <c>$.test</c> at run time: once per executed case, resolved per
/// data-set row, visible in templates, and protected from being overwritten.
/// </summary>
public class TestIdentityExecutionTests
{
    private static readonly JTestCaseExecutor Executor = new(StepProcessor.Default);

    private static JTestCase Case(string json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize<JTestCase>(json, options ?? JsonSerializerHelper.Options)!;

    private static async Task<List<JTestCaseResult>> Run(JTestCase testCase, Action<TestExecutionContext>? setup = null)
    {
        var context = new TestExecutionContext();
        context.Variables["env"] = new Dictionary<string, object?> { ["area"] = "billing" };
        context.Variables["globals"] = new Dictionary<string, object?>();
        context.Variables["ctx"] = new Dictionary<string, object?>();
        setup?.Invoke(context);

        return [.. await Executor.ExecuteAsync(testCase, context, 1)];
    }

    /// <summary>An assert step: passes only when the expression resolves to the expected text.</summary>
    private static string Expect(string expression, string expected) =>
        $$"""{ "type": "assert", "assert": [ { "op": "equals", "actualValue": "{{expression}}", "expectedValue": "{{expected}}" } ] }""";

    // ---- the id on the model ---------------------------------------------------------------------

    [Fact]
    public void Id_AndDescription_AreReadFromTheTestDefinition()
    {
        var testCase = Case("""{ "name": "t", "id": "orders/create", "description": "Creates one order.", "steps": [] }""");

        Assert.Equal("orders/create", testCase.Id);
        Assert.Equal("Creates one order.", testCase.Description);
    }

    [Fact]
    public void Id_IsOptional()
    {
        Assert.Null(Case("""{ "name": "t", "steps": [] }""").Id);
    }

    // ---- $.test inside the test's own steps ------------------------------------------------------

    [Fact]
    public async Task Steps_SeeTheTestIdNameAndDescription()
    {
        var testCase = Case($$"""
            { "name": "creates an order", "id": "orders/create/happy-path", "description": "Creates one order.",
              "steps": [
                {{Expect("{{ $.test.id }}", "orders/create/happy-path")}},
                {{Expect("{{ $.test.name }}", "creates an order")}},
                {{Expect("{{$.test.description}}", "Creates one order.")}},
                { "type": "for", "items": [1, 2], "steps": [ {{Expect("{{$.test.id}}", "orders/create/happy-path")}} ] }
              ] }
            """);

        var result = Assert.Single(await Run(testCase));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("orders/create/happy-path", result.TestId);
        Assert.Equal("Creates one order.", result.Description);
        Assert.Null(result.DatasetIndex);
    }

    [Fact]
    public async Task TestWithoutId_HasAName_ButUsingItsIdFailsThatStep()
    {
        var testCase = Case($$"""
            { "name": "anonymous", "steps": [
                {{Expect("{{$.test.name}}", "anonymous")}},
                {{Expect("{{$.test.id}}", "")}}
              ] }
            """);

        var result = Assert.Single(await Run(testCase));
        var steps = result.StepResults.ToList();

        Assert.Null(result.TestId);
        Assert.True(steps[0].Success);
        // Comparing against "" must NOT pass: an absent id is an unresolved path, not an empty string.
        Assert.False(steps[1].Success);
        Assert.Contains("$.test.id", steps[1].ErrorMessage);
        Assert.Contains("matched nothing", steps[1].ErrorMessage);
    }

    [Fact]
    public async Task TestId_DoesNotLeakIntoTheNextTest()
    {
        var withId = Case($$"""{ "name": "first", "id": "a/first", "steps": [ {{Expect("{{$.test.id}}", "a/first")}} ] }""");
        var withoutId = Case($$"""{ "name": "second", "steps": [ {{Expect("{{$.test.name}}", "second")}}, {{Expect("{{$.test.id}}", "a/first")}} ] }""");

        // One shared base context, as a suite run uses for consecutive tests.
        var context = new TestExecutionContext();
        var first = Assert.Single(await Executor.ExecuteAsync(withId, context, 1));
        var second = Assert.Single(await Executor.ExecuteAsync(withoutId, context, 2));

        Assert.True(first.Success, first.ErrorMessage);
        Assert.Null(second.TestId);
        Assert.True(second.StepResults.First().Success);
        Assert.False(second.StepResults.Last().Success);
    }

    // ---- data sets --------------------------------------------------------------------------------

    [Fact]
    public async Task LiteralId_IsTheSameForEveryRow_AndTheRowIndexTellsThemApart()
    {
        var testCase = Case($$"""
            { "name": "prices an order", "id": "orders/price",
              "steps": [ {{Expect("{{$.test.id}}", "orders/price")}} ],
              "datasets": [
                { "name": "gold", "case": { "tier": "gold" } },
                { "name": "silver", "case": { "tier": "silver" } } ] }
            """);

        var results = await Run(testCase);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.Success, r.ErrorMessage));
        Assert.Equal(["orders/price", "orders/price"], results.Select(r => r.TestId));
        Assert.Equal([0, 1], results.Select(r => r.DatasetIndex));
        Assert.Equal(["gold", "silver"], results.Select(r => r.Dataset!.Name));
    }

    [Fact]
    public async Task IdWithTokens_IsResolvedPerRow_FromTheDatasetNameOrTheRowsData()
    {
        var byName = Case($$$"""
            { "name": "prices an order", "id": "orders/price/{{$.test.dataset}}",
              "steps": [ {{{Expect("{{$.test.id}}", "orders/price/{{$.test.dataset}}")}}} ],
              "datasets": [ { "name": "gold", "case": {} }, { "name": "silver", "case": {} } ] }
            """);
        var byData = Case("""
            { "name": "prices an order", "id": "{{$.env.area}}/price/{{ $.case.tier }}",
              "steps": [ { "type": "wait", "ms": 1 } ],
              "datasets": [ { "name": "a", "case": { "tier": "gold" } }, { "name": "b", "case": { "tier": "silver" } } ] }
            """);

        var named = await Run(byName);
        var data = await Run(byData);

        Assert.All(named, r => Assert.True(r.Success, r.ErrorMessage));
        Assert.Equal(["orders/price/gold", "orders/price/silver"], named.Select(r => r.TestId));
        Assert.Equal(["billing/price/gold", "billing/price/silver"], data.Select(r => r.TestId));
    }

    [Fact]
    public async Task DatasetName_IsAvailableAsTestDataset_OnlyForADataDrivenTest()
    {
        var driven = Case($$"""
            { "name": "t", "steps": [ {{Expect("{{$.test.dataset}}", "gold")}} ], "datasets": [ { "name": "gold", "case": {} } ] }
            """);
        var plain = Case($$"""{ "name": "t", "steps": [ {{Expect("{{$.test.dataset}}", "")}} ] }""");

        Assert.True(Assert.Single(await Run(driven)).Success);
        Assert.False(Assert.Single(await Run(plain)).Success);
    }

    [Fact]
    public async Task IdThatCannotBeResolved_FailsTheCase_BeforeAnyStepRuns()
    {
        var testCase = Case("""
            { "name": "t", "id": "orders/{{$.case.missing}}", "steps": [ { "type": "wait", "ms": 1 } ],
              "datasets": [ { "name": "row", "case": { "present": 1 } } ] }
            """);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Empty(result.StepResults);
        Assert.Null(result.TestId);
        Assert.Contains("Test id 'orders/{{$.case.missing}}' could not be resolved", result.ErrorMessage);
        Assert.Contains("$.case.missing", result.ErrorMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankId_FailsTheCase(string id)
    {
        var testCase = new JTestCase { Name = "t", Id = id, Steps = [new WaitStep(new(1))] };

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Empty(result.StepResults);
        Assert.Contains("non-empty string", result.ErrorMessage);
    }

    [Fact]
    public async Task IdThatRefersToItself_CannotBeResolved()
    {
        var testCase = Case("""{ "name": "t", "id": "x/{{$.test.id}}", "steps": [ { "type": "wait", "ms": 1 } ] }""");

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Contains("$.test.id", result.ErrorMessage);
    }

    // ---- templates --------------------------------------------------------------------------------

    private static JsonSerializerOptions OptionsWithTemplates(params string[] templates)
    {
        var templateContext = Substitute.For<ITemplateContext>();
        var options = JsonSerializerHelper.GetSerializerOptions(templateContext: templateContext);

        foreach (var json in templates)
        {
            var template = JsonSerializer.Deserialize<Template>(json, options)!;
            templateContext.GetTemplate(Arg.Is(template.Name)).Returns(template);
        }

        return options;
    }

    [Fact]
    public async Task Template_SeesTheCallersTest_AndSoDoesATemplateItCalls()
    {
        var options = OptionsWithTemplates(
            $$"""
            { "name": "outer", "steps": [
                {{Expect("{{ $.test.id }}", "orders/create")}},
                {{Expect("{{$.test.name}}", "creates an order")}},
                { "type": "use", "template": "inner" } ] }
            """,
            $$"""{ "name": "inner", "steps": [ {{Expect("{{$.test.id}}", "orders/create")}} ] }""");

        var testCase = Case("""
            { "name": "creates an order", "id": "orders/create", "steps": [ { "type": "use", "template": "outer" } ] }
            """, options);

        var result = Assert.Single(await Run(testCase));

        Assert.True(result.Success, result.ErrorMessage);
        // outer ran its two asserts and the nested template, whose own assert passed too.
        var outer = Assert.Single(result.StepResults);
        Assert.Equal(3, outer.InnerResults.Count());
        Assert.All(outer.InnerResults, inner => Assert.True(inner.Success, inner.ErrorMessage));
    }

    [Fact]
    public async Task Template_CalledFromATestWithoutId_FailsWhereItUsesTheId()
    {
        var options = OptionsWithTemplates($$"""{ "name": "stamp", "steps": [ {{Expect("{{$.test.id}}", "")}} ] }""");
        var testCase = Case("""{ "name": "t", "steps": [ { "type": "use", "template": "stamp" } ] }""", options);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task TemplateArgumentNamedTest_IsRefused_AndDoesNotReplaceTheBuiltIn()
    {
        var options = OptionsWithTemplates("""{ "name": "stamp", "steps": [ { "type": "wait", "ms": 1 } ] }""");
        var testCase = Case("""
            { "name": "t", "id": "a/b", "steps": [ { "type": "use", "template": "stamp", "with": { "test": { "id": "forged" } } } ] }
            """, options);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Contains("template argument named 'test'", result.ErrorMessage);
        Assert.Contains("read-only", result.ErrorMessage);
    }

    [Fact]
    public async Task TemplateParameterNamedTest_IsRefused()
    {
        var options = OptionsWithTemplates(
            """{ "name": "stamp", "params": { "test": { "type": "string", "default": "x" } }, "steps": [ { "type": "wait", "ms": 1 } ] }""");
        var testCase = Case("""{ "name": "t", "steps": [ { "type": "use", "template": "stamp" } ] }""", options);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Contains("declares a parameter named 'test'", result.ErrorMessage);
    }

    // ---- $.test is read-only ----------------------------------------------------------------------

    [Theory]
    [InlineData("$.test")]
    [InlineData("$.test.id")]
    [InlineData("$.test.custom")]
    [InlineData("$.test[]")]
    [InlineData("test")]
    public async Task SavingToTest_FailsTheStep_AndLeavesTheBuiltInIntact(string target)
    {
        var testCase = Case($$"""
            { "name": "t", "id": "a/b", "steps": [
                { "type": "wait", "ms": 1, "save": { "{{target}}": "forged" } },
                {{Expect("{{$.test.id}}", "a/b")}} ] }
            """);

        var result = Assert.Single(await Run(testCase));
        var steps = result.StepResults.ToList();

        Assert.False(result.Success);
        Assert.Contains($"Cannot save to '{target}'", result.ErrorMessage);
        Assert.Contains("read-only", result.ErrorMessage);
        Assert.True(steps[^1].Success, steps[^1].ErrorMessage);   // the id is still the test's own
    }

    [Fact]
    public async Task SaveTargetBuiltFromATokenThatResolvesToTest_IsRefusedToo()
    {
        var testCase = Case("""
            { "name": "t", "id": "a/b", "steps": [ { "type": "wait", "ms": 1, "save": { "$.{{$.env.root}}.id": "forged" } } ] }
            """);

        var result = Assert.Single(await Run(testCase,
            context => context.Variables["env"] = new Dictionary<string, object?> { ["root"] = "test" }));

        Assert.False(result.Success);
        Assert.Contains("read-only", result.ErrorMessage);
    }

    [Fact]
    public async Task StepWithIdTest_IsRefused()
    {
        var testCase = Case($$"""
            { "name": "t", "id": "a/b", "steps": [ { "type": "wait", "ms": 1, "id": "test" }, {{Expect("{{$.test.id}}", "a/b")}} ] }
            """);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Contains("Cannot use 'test' as a step id", result.ErrorMessage);
        Assert.True(result.StepResults.Last().Success);
    }

    [Theory]
    [InlineData("currentItemKey")]
    [InlineData("currentIndexKey")]
    public async Task LoopVariableNamedTest_IsRefused(string key)
    {
        var testCase = Case($$"""
            { "name": "t", "id": "a/b", "steps": [
                { "type": "for", "items": [1], "{{key}}": "test", "steps": [ { "type": "wait", "ms": 1 } ] } ] }
            """);

        var result = Assert.Single(await Run(testCase));

        Assert.False(result.Success);
        Assert.Contains("loop's item or index variable", result.ErrorMessage);
    }

    [Theory]
    [InlineData("$.testId")]
    [InlineData("$.ctx.test")]
    [InlineData("$.globals.test")]
    public async Task NamesThatOnlyResembleTest_StayFree(string target)
    {
        var testCase = Case($$"""
            { "name": "t", "steps": [ { "type": "wait", "ms": 1, "save": { "{{target}}": "mine" } }, {{Expect("{{" + target + "}}", "mine")}} ] }
            """);

        var result = Assert.Single(await Run(testCase));

        Assert.True(result.Success, result.ErrorMessage);
    }
}
