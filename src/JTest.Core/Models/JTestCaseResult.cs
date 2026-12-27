using JTest.Core.Steps;

namespace JTest.Core.Models;

/// <summary>
/// Represents the result of executing a test case with an optional dataset
/// </summary>
public class JTestCaseResult
{
    private readonly List<string> errors = [];
    private readonly List<StepProcessedResult> stepResults = [];

    /// <summary>
    /// Gets or sets the test case name
    /// </summary>
    public string TestCaseName { get; init; } = string.Empty;

    /// <summary>
    /// The test's <c>id</c> as resolved for this execution (the value steps saw as <c>$.test.id</c>).
    /// Null when the test declares no id, or when the id could not be resolved.
    /// </summary>
    public string? TestId { get; set; }

    /// <summary>The test's free-text <c>description</c>, when declared.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets or sets the dataset reference (if executed with dataset)
    /// </summary>
    public JTestDataset? Dataset { get; init; }

    /// <summary>
    /// Zero-based position of <see cref="Dataset"/> in the test's <c>datasets</c>. Null when the test
    /// is not data-driven. Together with <see cref="TestId"/> it identifies one executed case even
    /// when every row shares the same id.
    /// </summary>
    public int? DatasetIndex { get; init; }

    /// <summary>
    /// Gets or sets whether the test case execution was successful
    /// </summary>
    public bool Success => errors.Count == 0 && StepResults.All(x => x.Success);

    /// <summary>
    /// Gets or sets the execution duration in milliseconds
    /// </summary>
    public long DurationMs { get; set; }

    /// <summary>
    /// Gets or sets the step results from the test execution
    /// </summary>
    public IEnumerable<StepProcessedResult> StepResults => stepResults;

    /// <summary>
    /// Gets or sets any error message if execution failed
    /// </summary>
    public string? ErrorMessage => errors.Count > 0
                                    ? string.Join("; ", errors)
                                    : null;

    public void AddStepResult(StepProcessedResult stepProcessedResult)
    {
        stepResults.Add(stepProcessedResult);
    }

    public void AddError(string? error)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            errors.Add(error);
        }
    }
}