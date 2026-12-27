using JTest.Core.Exceptions;
using JTest.Core.Models;
using JTest.Core.Steps;
using JTest.Core.Utilities;
using JTest.Core.Variables;
using System.Globalization;

namespace JTest.Core.Execution;

public sealed class JTestCaseExecutor(IStepProcessor stepProcessor) : IJTestCaseExecutor
{
    /// <summary>
    /// Executes a test case, running it once if no datasets are provided,
    /// or multiple times (once per dataset) if datasets are available
    /// </summary>
    /// <param name="testCase">The test case to execute</param>
    /// <param name="baseContext">The base execution context with environment and global variables</param>
    /// <param name="testNumber">The test number for debug logging</param>
    /// <returns>List of test case results (one per dataset, or one if no datasets)</returns>
    public async Task<IEnumerable<JTestCaseResult>> ExecuteAsync(JTestCase testCase, TestExecutionContext baseContext, int testNumber, CancellationToken cancellationToken = default)
    {
        if (testCase.Datasets is not null && testCase.Datasets.Count > 0)
        {
            // Execute test case multiple times with datasets
            return await RunTestWithDatasetsAsync(testCase, baseContext, testNumber, cancellationToken);
        }

        // Execute test case once without dataset - use cloned context for isolation
        var executionContext = CloneContext(baseContext);
        executionContext.TestNumber = testNumber;
        var result = await ExecuteTestCaseAsync(testCase, executionContext, null, null, cancellationToken);

        return [result];
    }

    /// <summary>
    /// Runs the test case multiple times with each dataset
    /// </summary>
    private async Task<List<JTestCaseResult>> RunTestWithDatasetsAsync(JTestCase testCase, TestExecutionContext baseContext, int testNumber, CancellationToken cancellationToken)
    {
        var results = new List<JTestCaseResult>();

        // Capture original variable state for proper cleanup between iterations
        var originalVariables = CaptureOriginalVariables(baseContext);

        // Track globals across iterations (shared state)
        Dictionary<string, object?>? sharedGlobals = null;

        for (var datasetIndex = 0; datasetIndex < testCase.Datasets!.Count; datasetIndex++)
        {
            var dataset = testCase.Datasets[datasetIndex];

            // Prepare context for this iteration with proper variable scoping
            var iterationContext = PrepareIterationContext(baseContext, originalVariables, sharedGlobals);
            iterationContext.TestNumber = testNumber;

            var result = await ExecuteTestCaseAsync(testCase, iterationContext, dataset, datasetIndex, cancellationToken);
            results.Add(result);

            // Capture updated globals for next iteration
            if (iterationContext.Variables.TryGetValue("globals", out object? value))
            {
                sharedGlobals = value as Dictionary<string, object?>;
            }
        }

        return results;
    }

    /// <summary>
    /// Executes a single test case iteration with an optional dataset
    /// </summary>
    private async Task<JTestCaseResult> ExecuteTestCaseAsync(JTestCase testCase, TestExecutionContext executionContext, JTestDataset? dataset, int? datasetIndex, CancellationToken cancellationToken)
    {
        var startTime = DateTime.UtcNow;
        var result = new JTestCaseResult
        {
            TestCaseName = testCase.Name,
            Description = testCase.Description,
            Dataset = dataset,
            DatasetIndex = datasetIndex
        };

        try
        {
            // Set the test case name in the execution context
            executionContext.TestCaseName = testCase.Name;

            // Set case data if dataset is provided
            if (dataset != null)
            {
                executionContext.SetCase(dataset.Case);
            }
            else
            {
                executionContext.ClearCase();
            }

            // The built-in $.test object. Set after the case data so the id can use the row's values.
            // A test whose id cannot be resolved runs no steps: every request it sent would carry the
            // wrong identity (or none), which is exactly what the id exists to prevent.
            if (!TrySetTestVariables(testCase, dataset, executionContext, out var testId, out var idError))
            {
                result.AddError(idError);
                return result;
            }

            result.TestId = testId;

            // Execute the test steps
            int stepNumber = 1;
            foreach (var step in testCase.Steps)
            {
                try
                {
                    // Set current step number
                    executionContext.StepNumber = stepNumber;

                    // Create step instance from configuration
                    var stepResult = await stepProcessor.ProcessStep(
                        step,
                        executionContext,
                        cancellationToken
                    );

                    if (!stepResult.Success)
                    {
                        result.AddError(stepResult.ErrorMessage);
                    }

                    result.AddStepResult(stepResult);
                    stepNumber++;
                }
                catch (StepConfigurationValidationException ex)
                {
                    result.AddStepResult(StepProcessedResult.CreateFailure(stepNumber, step, [], ex.Message, (long)(DateTime.UtcNow - startTime).TotalMilliseconds));
                    result.AddError(ex.Message);
                }
                catch (Exception ex)
                {
                    result.AddStepResult(StepProcessedResult.CreateFailure(stepNumber, step, [], ex.Message, (long)(DateTime.UtcNow - startTime).TotalMilliseconds));
                    result.AddError($"Unexpected exception thrown: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            result.AddError($"Unexpected exception thrown during execution of steps: {ex.Message}");
        }
        finally
        {
            result.DurationMs = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
        }

        return result;
    }

    /// <summary>
    /// Publishes <c>$.test</c> for this execution. The id is resolved here, once per data-set row,
    /// against a context that already holds <c>$.case</c> and the rest of <c>$.test</c> (name,
    /// description, dataset), so <c>"orders/{{$.test.dataset}}"</c> or <c>"orders/{{$.case.key}}"</c>
    /// yields a distinct id per row. Returns false with an error when the id is unusable.
    /// </summary>
    private static bool TrySetTestVariables(
        JTestCase testCase,
        JTestDataset? dataset,
        TestExecutionContext executionContext,
        out string? testId,
        out string? error)
    {
        testId = null;
        error = null;

        executionContext.Variables[TestVariables.Root] =
            TestVariables.Build(testCase.Name, null, testCase.Description, dataset?.Name);

        if (testCase.Id is null) return true;

        if (string.IsNullOrWhiteSpace(testCase.Id))
        {
            error = "Test 'id' must be a non-empty string.";
            return false;
        }

        object? resolved;
        IReadOnlyList<string> unresolvedPaths;
        try
        {
            resolved = VariableInterpolator.ResolveVariableTokens(testCase.Id, executionContext, out unresolvedPaths);
        }
        catch (Exception ex)
        {
            error = $"Test id '{testCase.Id}' could not be resolved: {ex.Message}";
            return false;
        }

        if (unresolvedPaths.Count > 0)
        {
            var details = string.Join(" ", unresolvedPaths.Select(VariableInterpolator.DescribeUnresolvedPath));
            error = $"Test id '{testCase.Id}' could not be resolved. {details} " +
                    "(The id is resolved before the first step runs, so it can use $.env, $.globals, $.run, " +
                    "$.case, $.test.name and $.test.dataset, but not values saved by the test's own steps.)";
            return false;
        }

        var text = resolved switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"Test id '{testCase.Id}' did not resolve to a non-empty text value.";
            return false;
        }

        testId = text;
        executionContext.Variables[TestVariables.Root] =
            TestVariables.Build(testCase.Name, text, testCase.Description, dataset?.Name);

        return true;
    }

    /// <summary>
    /// Creates a copy of the base context for test execution
    /// </summary>
    private static TestExecutionContext CloneContext(TestExecutionContext baseContext)
    {
        var clonedContext = new TestExecutionContext();

        // Copy all variables from base context
        foreach (var kvp in baseContext.Variables)
        {
            clonedContext.Variables[kvp.Key] = kvp.Value;
        }

        return clonedContext;
    }

    /// <summary>
    /// Captures the original state of variables before dataset iterations
    /// This allows proper cleanup between iterations
    /// </summary>
    private static Dictionary<string, object?> CaptureOriginalVariables(TestExecutionContext baseContext)
    {
        var originalVariables = new Dictionary<string, object?>();

        foreach (var kvp in baseContext.Variables)
        {
            // Deep clone the values to preserve original state
            originalVariables[kvp.Key] = DeepCloneVariable(kvp.Value);
        }

        return originalVariables;
    }

    /// <summary>
    /// Prepares execution context for a dataset iteration with proper variable scoping:
    /// - env: immutable, preserved from original (no cloning needed)
    /// - globals: shared across iterations (persisted from previous iteration)
    /// - other variables (ctx, etc.): reset to original values for each iteration
    /// </summary>
    private static TestExecutionContext PrepareIterationContext(
        TestExecutionContext baseContext,
        Dictionary<string, object?> originalVariables,
        Dictionary<string, object?>? sharedGlobals)
    {
        var iterationContext = new TestExecutionContext();

        // Set up variables with proper scoping rules
        foreach (var kvp in originalVariables)
        {
            iterationContext.Variables[kvp.Key] = kvp.Key.ToLowerInvariant() switch
            {
                "env" => kvp.Value,// env is immutable - use original reference (no cloning needed)
                "globals" => sharedGlobals ?? kvp.Value,// globals are shared across iterations - use updated value if available
                _ => DeepCloneVariable(kvp.Value),// all other variables (ctx, this, named variables) - reset to original
            };
        }

        // Ensure globals exists even if not in original variables
        if (!iterationContext.Variables.ContainsKey("globals"))
        {
            iterationContext.Variables["globals"] = sharedGlobals ?? [];
        }

        return iterationContext;
    }

    /// <summary>
    /// Creates a deep clone of a variable value to prevent reference sharing
    /// </summary>
    private static object? DeepCloneVariable(object? value)
    {
        if (value == null) return null!;

        // For simple types, return as-is
        if (value.GetType().IsValueType || value is string)
        {
            return value;
        }

        // For dictionaries, create a new dictionary with cloned values
        if (value is Dictionary<string, object?> dict)
        {
            var clonedDict = new Dictionary<string, object?>();
            foreach (var kvp in dict)
            {
                clonedDict[kvp.Key] = DeepCloneVariable(kvp.Value);
            }
            return clonedDict;
        }

        // For anonymous types and other reference types, use JSON serialization for deep cloning
        // This is a simple approach that works for most serializable objects
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(value);
            // For env variables and other immutable objects, we want to preserve the original type
            // rather than deserializing to JsonElement, so we return the original value
            // This is safe for immutable objects like env
            return value;
        }
        catch (Exception e)
        {
            throw new InvalidProgramException($"Cloning variable value '{value}' failed: could not be serialized to a JsonElement. Error: {e.Message}");
        }
    }
}
