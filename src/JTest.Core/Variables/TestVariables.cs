namespace JTest.Core.Variables;

/// <summary>
/// The built-in, read-only <c>$.test</c> object: the identity of the test that is running.
///
/// <list type="bullet">
/// <item><c>$.test.name</c> — the test's <c>name</c>; always present.</item>
/// <item><c>$.test.id</c> — the test's <c>id</c>, resolved for the current data-set row; present only
/// when the test declares an <c>id</c>.</item>
/// <item><c>$.test.description</c> — the test's <c>description</c>; present only when declared.</item>
/// <item><c>$.test.dataset</c> — the name of the current data-set row; present only when the test
/// runs from a named row.</item>
/// </list>
///
/// It is ordinary context data, stored like <c>$.case</c>, so an absent field resolves exactly like
/// any other path that matches nothing: the step that used it fails, it never becomes an empty
/// string. Unlike <c>$.case</c> it also travels into every template the test calls, and nothing in a
/// suite may write to it.
/// </summary>
public static class TestVariables
{
    public const string Root = "test";
    public const string NameField = "name";
    public const string IdField = "id";
    public const string DescriptionField = "description";
    public const string DatasetField = "dataset";

    /// <summary>Whether <paramref name="name"/> is the reserved root (case-sensitive, like every JSONPath name).</summary>
    public static bool IsReservedRoot(string? name) => string.Equals(name, Root, StringComparison.Ordinal);

    /// <summary>
    /// The root variable a save target writes to: <c>$.test.id</c>, <c>$.test</c>, <c>$.test[]</c>,
    /// <c>$.test['id']</c> and the bare name <c>test</c> all write to <c>test</c>.
    /// </summary>
    public static string RootOfTarget(string targetPath)
    {
        var path = targetPath.Trim();
        if (path.StartsWith("$.", StringComparison.Ordinal)) path = path[2..];

        var end = path.IndexOfAny(['.', '[']);
        return end < 0 ? path : path[..end];
    }

    /// <summary>The one message every refused write uses, so the cause reads the same everywhere.</summary>
    public static string ReadOnlyMessage(string attempt) =>
        $"{attempt}: '$.{Root}' is the built-in, read-only test context " +
        $"($.{Root}.{NameField}, $.{Root}.{IdField}, $.{Root}.{DescriptionField}, $.{Root}.{DatasetField}) " +
        "and cannot be written to. Use another name.";

    /// <summary>Builds the <c>$.test</c> object. Fields without a value are left out, not set to null.</summary>
    public static Dictionary<string, object?> Build(string name, string? id, string? description, string? datasetName)
    {
        var test = new Dictionary<string, object?> { [NameField] = name };

        if (!string.IsNullOrEmpty(id)) test[IdField] = id;
        if (!string.IsNullOrEmpty(description)) test[DescriptionField] = description;
        if (!string.IsNullOrEmpty(datasetName)) test[DatasetField] = datasetName;

        return test;
    }
}
