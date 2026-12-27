using JTest.Core.Language.Validation;

namespace JTest.UnitTests.Language;

/// <summary>
/// The suite-level rules around a test's <c>id</c> and the built-in <c>$.test</c>, as
/// <c>jtest validate</c> reports them (the same checks gate the load step of <c>jtest run</c>).
/// </summary>
public class TestIdentityValidationTests
{
    private static readonly SchemaValidator Validator = new();

    private static LanguageValidationResult Validate(string tests) =>
        Validator.Validate($$"""{ "version": "1.0", "tests": [ {{tests}} ] }""");

    private static string Describe(LanguageValidationResult result) =>
        string.Join("; ", result.Diagnostics.Select(d => $"{d.Location}:{d.Message}"));

    private const string Wait = """[ { "type": "wait", "ms": 1 } ]""";

    [Fact]
    public void TestsWithDistinctIds_AndTestsWithoutIds_AreValid()
    {
        var result = Validate($$"""
            { "name": "a", "id": "orders/create", "description": "Creates one order.", "steps": {{Wait}} },
            { "name": "b", "id": "orders/cancel", "steps": {{Wait}} },
            { "name": "c", "steps": {{Wait}} },
            { "name": "d", "steps": {{Wait}} }
            """);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public void DuplicateLiteralId_IsRejected_NamingBothTests()
    {
        var result = Validate($$"""
            { "name": "first", "id": "orders/create", "steps": {{Wait}} },
            { "name": "other", "id": "orders/cancel", "steps": {{Wait}} },
            { "name": "second", "id": "orders/create", "steps": {{Wait}} }
            """);

        Assert.False(result.IsValid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("/tests/2/id", diagnostic.Location);
        Assert.Contains("Duplicate test id 'orders/create'", diagnostic.Message);
        Assert.Contains("'second'", diagnostic.Message);
        Assert.Contains("'first'", diagnostic.Message);
        Assert.Contains("/tests/0", diagnostic.Message);
    }

    [Fact]
    public void IdsDifferingOnlyInCase_AreDifferentIds()
    {
        var result = Validate($$"""
            { "name": "a", "id": "Orders/Create", "steps": {{Wait}} },
            { "name": "b", "id": "orders/create", "steps": {{Wait}} }
            """);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public void SameTokenizedId_InTwoTests_IsNotADuplicate()
    {
        // A pattern is resolved per data-set row at run time; only literal ids are compared.
        var result = Validate($$$"""
            { "name": "a", "id": "orders/{{$.test.dataset}}", "steps": {{{Wait}}}, "datasets": [ { "name": "x", "case": {} } ] },
            { "name": "b", "id": "orders/{{$.test.dataset}}", "steps": {{{Wait}}}, "datasets": [ { "name": "y", "case": {} } ] }
            """);

        Assert.True(result.IsValid, Describe(result));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{ \"value\": \"x\" }")]
    [InlineData("[\"x\"]")]
    public void IdThatIsEmptyOrNotAString_IsRejected_AtItsLocation(string id)
    {
        var result = Validate($$"""{ "name": "a", "id": {{id}}, "steps": {{Wait}} }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Location == "/tests/0/id");
    }

    [Theory]
    [InlineData("\"\"", "non-empty string")]
    [InlineData("\"  \"", "non-empty string")]
    [InlineData("42", "a number")]
    [InlineData("null", "null")]
    public void IdentityRules_AloneAlsoRejectAnUnusableId(string id, string expectedInMessage)
    {
        // `jtest run` does not apply the schema, only these rules — they must stand on their own.
        using var document = System.Text.Json.JsonDocument.Parse(
            $$"""{ "version": "1.0", "tests": [ { "name": "a", "id": {{id}}, "steps": [] } ] }""");

        var diagnostic = Assert.Single(TestIdentityValidator.Validate(document.RootElement));

        Assert.Equal("/tests/0/id", diagnostic.Location);
        Assert.Contains(expectedInMessage, diagnostic.Message);
    }

    [Theory]
    [InlineData("$.test")]
    [InlineData("$.test.id")]
    [InlineData("$.test.anything")]
    [InlineData("$.test[]")]
    [InlineData("test")]
    public void SaveTargetUnderTest_IsRejected(string target)
    {
        var result = Validate($$"""
            { "name": "a", "steps": [ { "type": "wait", "ms": 1, "save": { "{{target}}": "x" } } ] }
            """);

        Assert.False(result.IsValid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.StartsWith("/tests/0/steps/0/save/", diagnostic.Location);
        Assert.Contains("read-only", diagnostic.Message);
        Assert.Contains(target, diagnostic.Message);
    }

    [Theory]
    [InlineData("$.testId")]
    [InlineData("$.ctx.test")]
    [InlineData("$.globals.test")]
    [InlineData("$.Test")]
    public void SaveTargetThatOnlyResemblesTest_IsAllowed(string target)
    {
        var result = Validate($$"""
            { "name": "a", "steps": [ { "type": "wait", "ms": 1, "save": { "{{target}}": "x" } } ] }
            """);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public void StepWithIdTest_IsRejected_AlsoInsideALoop()
    {
        var result = Validate("""
            { "name": "a", "steps": [
              { "type": "for", "items": [1], "steps": [ { "type": "wait", "ms": 1, "id": "test" } ] } ] }
            """);

        Assert.False(result.IsValid);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("/tests/0/steps/0/steps/0/id", diagnostic.Location);
        Assert.Contains("step id", diagnostic.Message);
    }

    [Fact]
    public void TemplateArgument_AndLoopVariable_NamedTest_AreRejected()
    {
        var result = Validate("""
            { "name": "a", "steps": [
              { "type": "use", "template": "t", "with": { "test": "x" } },
              { "type": "for", "items": [1], "currentItemKey": "test", "steps": [ { "type": "wait", "ms": 1 } ] } ] }
            """);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Location == "/tests/0/steps/0/with/test");
        Assert.Contains(result.Diagnostics, d => d.Location == "/tests/0/steps/1/currentItemKey");
    }

    [Fact]
    public void RequestBody_ThatHappensToContainTheseKeys_IsPayload_NotAViolation()
    {
        var result = Validate("""
            { "name": "a", "steps": [ { "type": "http", "method": "POST", "url": "https://api.test/x",
              "body": { "id": "test", "save": { "$.test": 1 }, "with": { "test": 1 }, "steps": [ { "id": "test" } ] } } ] }
            """);

        Assert.True(result.IsValid, Describe(result));
    }
}
