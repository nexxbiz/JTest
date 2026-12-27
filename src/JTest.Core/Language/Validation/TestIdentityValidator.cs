using System.Text.Json;
using JTest.Core.Variables;

namespace JTest.Core.Language.Validation;

/// <summary>
/// The rules around a test's <c>id</c> and the built-in <c>$.test</c> object that a JSON Schema
/// cannot express. They are checked on the raw document, so both <c>jtest validate</c> and the load
/// step of <c>jtest run</c> apply exactly the same rules and report the same located diagnostics:
///
/// <list type="bullet">
/// <item>A test's <c>id</c>, when present, is a string with at least one non-blank character.</item>
/// <item>Within one suite no two tests share the same literal <c>id</c>. An id that contains
/// <c>{{...}}</c> tokens is resolved per data-set row at run time and is not compared here.</item>
/// <item>Nothing in a test writes to <c>$.test</c>: no <c>save</c> target under it, no step with the
/// id <c>test</c>, no template argument and no loop variable of that name.</item>
/// </list>
///
/// Uniqueness is per suite only. Across suites there is deliberately no check: suites are validated
/// and run one file at a time, and a team is free to scope ids by suite.
/// </summary>
public static class TestIdentityValidator
{
    public static IReadOnlyList<LanguageDiagnostic> Validate(JsonElement root)
    {
        var diagnostics = new List<LanguageDiagnostic>();

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("tests", out var tests) ||
            tests.ValueKind != JsonValueKind.Array)
        {
            return diagnostics;
        }

        var firstUse = new Dictionary<string, (int Index, string Name)>(StringComparer.Ordinal);
        var index = 0;

        foreach (var test in tests.EnumerateArray())
        {
            var pointer = $"/tests/{index}";

            if (test.ValueKind == JsonValueKind.Object)
            {
                CheckId(test, index, pointer, firstUse, diagnostics);

                if (test.TryGetProperty("steps", out var steps))
                    CheckSteps(steps, $"{pointer}/steps", diagnostics);
            }

            index++;
        }

        return diagnostics;
    }

    private static void CheckId(
        JsonElement test,
        int index,
        string pointer,
        Dictionary<string, (int Index, string Name)> firstUse,
        List<LanguageDiagnostic> diagnostics)
    {
        if (!test.TryGetProperty("id", out var id)) return;

        if (id.ValueKind != JsonValueKind.String)
        {
            diagnostics.Add(new LanguageDiagnostic($"{pointer}/id",
                $"A test 'id' must be a non-empty string, but is {Describe(id.ValueKind)}."));
            return;
        }

        var value = id.GetString()!;
        if (string.IsNullOrWhiteSpace(value))
        {
            diagnostics.Add(new LanguageDiagnostic($"{pointer}/id",
                "A test 'id' must be a non-empty string. Remove the field if the test has no id."));
            return;
        }

        // An id with tokens is a per-row pattern, not a literal: two tests may legitimately share one.
        if (value.Contains("{{", StringComparison.Ordinal)) return;

        var name = NameOf(test);
        if (firstUse.TryGetValue(value, out var first))
        {
            diagnostics.Add(new LanguageDiagnostic($"{pointer}/id",
                $"Duplicate test id '{value}': test '{name}' has the same id as test '{first.Name}' " +
                $"(/tests/{first.Index}). A test id must be unique within its suite."));
            return;
        }

        firstUse[value] = (index, name);
    }

    /// <summary>
    /// Walks the step tree (through loop bodies only — never into request bodies or other data,
    /// where a key named <c>save</c> or <c>id</c> is just payload).
    /// </summary>
    private static void CheckSteps(JsonElement steps, string pointer, List<LanguageDiagnostic> diagnostics)
    {
        if (steps.ValueKind != JsonValueKind.Array) return;

        var index = 0;
        foreach (var step in steps.EnumerateArray())
        {
            var stepPointer = $"{pointer}/{index++}";
            if (step.ValueKind != JsonValueKind.Object) continue;

            if (IsString(step, "id", out var id) && TestVariables.IsReservedRoot(id))
            {
                diagnostics.Add(new LanguageDiagnostic($"{stepPointer}/id",
                    TestVariables.ReadOnlyMessage($"Cannot use '{TestVariables.Root}' as a step id")));
            }

            if (step.TryGetProperty("save", out var save) && save.ValueKind == JsonValueKind.Object)
            {
                foreach (var target in save.EnumerateObject())
                {
                    if (!TestVariables.IsReservedRoot(TestVariables.RootOfTarget(target.Name))) continue;

                    diagnostics.Add(new LanguageDiagnostic($"{stepPointer}/save/{Escape(target.Name)}",
                        TestVariables.ReadOnlyMessage($"Cannot save to '{target.Name}'")));
                }
            }

            if (step.TryGetProperty("with", out var with) && with.ValueKind == JsonValueKind.Object &&
                with.TryGetProperty(TestVariables.Root, out _))
            {
                diagnostics.Add(new LanguageDiagnostic($"{stepPointer}/with/{TestVariables.Root}",
                    TestVariables.ReadOnlyMessage($"Cannot pass a template argument named '{TestVariables.Root}'")));
            }

            foreach (var key in new[] { "currentItemKey", "currentIndexKey" })
            {
                if (IsString(step, key, out var variable) && TestVariables.IsReservedRoot(variable))
                {
                    diagnostics.Add(new LanguageDiagnostic($"{stepPointer}/{key}",
                        TestVariables.ReadOnlyMessage($"Cannot use '{TestVariables.Root}' as the loop's item or index variable")));
                }
            }

            if (step.TryGetProperty("steps", out var inner))
                CheckSteps(inner, $"{stepPointer}/steps", diagnostics);
        }
    }

    private static bool IsString(JsonElement element, string property, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(property, out var found) || found.ValueKind != JsonValueKind.String) return false;

        value = found.GetString();
        return true;
    }

    private static string NameOf(JsonElement test) =>
        IsString(test, "name", out var name) && !string.IsNullOrEmpty(name) ? name! : "(unnamed)";

    private static string Describe(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Number => "a number",
        JsonValueKind.True or JsonValueKind.False => "a boolean",
        JsonValueKind.Null => "null",
        JsonValueKind.Object => "an object",
        JsonValueKind.Array => "an array",
        _ => kind.ToString()
    };

    /// <summary>RFC 6901 escaping for a JSON Pointer segment.</summary>
    private static string Escape(string segment) => segment.Replace("~", "~0").Replace("/", "~1");
}
