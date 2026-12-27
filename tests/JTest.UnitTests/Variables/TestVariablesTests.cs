using JTest.Core.Exceptions;
using JTest.Core.Execution;
using JTest.Core.Steps;
using JTest.Core.Steps.Configuration;
using JTest.Core.Utilities;
using JTest.Core.Variables;

namespace JTest.UnitTests.Variables;

/// <summary>
/// The built-in <c>$.test</c> object as expressions see it: its fields resolve like any other
/// context data, and a field the test does not have is an unresolved path — never an empty string.
/// </summary>
public class TestVariablesTests
{
    private static TestExecutionContext ContextFor(string name, string? id = null, string? description = null, string? dataset = null)
    {
        var context = new TestExecutionContext();
        context.Variables[TestVariables.Root] = TestVariables.Build(name, id, description, dataset);
        return context;
    }

    [Theory]
    [InlineData("{{$.test.id}}")]
    [InlineData("{{ $.test.id }}")]
    public void TestId_Resolves_WithOrWithoutSpacesInTheToken(string token)
    {
        var context = ContextFor("creates an order", id: "orders/create/happy-path");

        var resolved = VariableInterpolator.ResolveVariableTokens(token, context, out var unresolved);

        Assert.Equal("orders/create/happy-path", resolved);
        Assert.Empty(unresolved);
    }

    [Fact]
    public void TestName_Description_AndDataset_Resolve()
    {
        var context = ContextFor("creates an order", "orders/create", "Places one order.", "gold customer");

        Assert.Equal("creates an order", VariableInterpolator.ResolveVariableTokens("{{ $.test.name }}", context));
        Assert.Equal("Places one order.", VariableInterpolator.ResolveVariableTokens("{{$.test.description}}", context));
        Assert.Equal("gold customer", VariableInterpolator.ResolveVariableTokens("{{$.test.dataset}}", context));
    }

    [Fact]
    public void TestId_EmbeddedInALargerString_Interpolates()
    {
        var context = ContextFor("t", id: "orders/create");

        var resolved = VariableInterpolator.ResolveVariableTokens("sim-{{$.test.id}}-{{$.test.name}}", context);

        Assert.Equal("sim-orders/create-t", resolved);
    }

    [Theory]
    [InlineData("{{$.test.id}}", "$.test.id")]
    [InlineData("{{$.test.description}}", "$.test.description")]
    [InlineData("{{$.test.dataset}}", "$.test.dataset")]
    public void AbsentField_IsAnUnresolvedPath_NotAnEmptyString(string token, string path)
    {
        // A test without an id, description or data set simply has no such field.
        var context = ContextFor("no id here");

        VariableInterpolator.ResolveVariableTokens(token, context, out var unresolved);

        Assert.Equal([path], unresolved);
    }

    [Fact]
    public void TestName_AlwaysResolves_EvenWithoutAnId()
    {
        var context = ContextFor("no id here");

        var resolved = VariableInterpolator.ResolveVariableTokens("{{$.test.name}}", context, out var unresolved);

        Assert.Equal("no id here", resolved);
        Assert.Empty(unresolved);
    }

    [Fact]
    public async Task HttpHeader_UsingAMissingTestId_FailsTheStep_LikeAnyUnresolvedToken()
    {
        var context = ContextFor("no id here");
        var step = new HttpStep(new HttpClient(), new HttpStepConfiguration("GET", "https://api.test/orders",
            Headers: [new HttpStepRequestHeaderConfiguration("X-Simulation-Test", "{{ $.test.id }}")]));

        var ex = await Assert.ThrowsAsync<UnresolvedTokenException>(() => step.ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("$.test.id", ex.Message);
    }

    [Theory]
    [InlineData("$.test", "test")]
    [InlineData("$.test.id", "test")]
    [InlineData("$.test[]", "test")]
    [InlineData("$.test['id']", "test")]
    [InlineData("test", "test")]
    [InlineData("$.testId", "testId")]
    [InlineData("$.ctx.test", "ctx")]
    [InlineData("$.Test.id", "Test")]
    public void RootOfTarget_NamesTheVariableASaveWritesTo(string target, string expectedRoot)
    {
        Assert.Equal(expectedRoot, TestVariables.RootOfTarget(target));
    }

    [Fact]
    public void ReservedRoot_IsCaseSensitive_LikeEveryJsonPathName()
    {
        Assert.True(TestVariables.IsReservedRoot("test"));
        Assert.False(TestVariables.IsReservedRoot("Test"));
        Assert.False(TestVariables.IsReservedRoot("testId"));
        Assert.False(TestVariables.IsReservedRoot(null));
    }
}
