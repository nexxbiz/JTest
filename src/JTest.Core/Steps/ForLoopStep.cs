using JTest.Core.Exceptions;
using JTest.Core.Execution;
using JTest.Core.Steps.Configuration;
using JTest.Core.TypeDescriptors;
using JTest.Core.Utilities;
using JTest.Core.Variables;
using System.Text.Json;

namespace JTest.Core.Steps;

[TypeIdentifier("for")]
public sealed class ForLoopStep(IStepProcessor stepProcessor, ForLoopStepConfiguration configuration) : BaseStep<ForLoopStepConfiguration>(configuration)
{
    protected override void Validate(IExecutionContext context, IList<string> validationErrors)
    {
        try
        {
            // An empty item list is valid: the loop runs zero iterations. "Clean up whatever is left
            // over" is a normal shape, and its zero-items case must not be an error.
            _ = ResolveItems(context, out _);
        }
        catch (Exception e)
        {
            validationErrors.Add(e.Message);
        }

        foreach (var key in new[] { Configuration.CurrentItemKey, Configuration.CurrentIndexKey })
        {
            if (TestVariables.IsReservedRoot(key))
            {
                validationErrors.Add(TestVariables.ReadOnlyMessage(
                    $"Cannot use '{TestVariables.Root}' as the loop's item or index variable"));
            }
        }

        if (!Configuration.Steps.Any())
        {
            validationErrors.Add($"At least 1 step must be specified");
        }
    }


    public override async Task<StepExecutionResult> ExecuteAsync(IExecutionContext context, CancellationToken cancellationToken)
    {
        if (!Validate(context, out var errors))
        {
            throw new InvalidOperationException(string.Join("; ", errors));
        }

        var items = ResolveItems(context, out var warnings);

        var stepsToIterate = Configuration.Steps.ToArray();
        var iterations = new List<StepIteration>();
        var allInner = new List<StepProcessedResult>();
        var allStepsSuccess = true;
        var completedIterationCount = 0;

        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            context.Variables[Configuration.CurrentIndexKey] = index;
            context.Variables[Configuration.CurrentItemKey] = item;

            var iterationSteps = new List<StepProcessedResult>();
            var iterationSuccess = true;

            for (var i = 0; i < stepsToIterate.Length; i++)
            {
                var step = stepsToIterate[i];
                var stepProcessedResult = await ExecuteStep(step, context, cancellationToken);
                iterationSteps.Add(stepProcessedResult);
                allInner.Add(stepProcessedResult);

                if(!stepProcessedResult.Success)
                {
                    iterationSuccess = false;
                    allStepsSuccess = false;
                    break;
                }
            }

            // Every iteration is retained with its own steps — no overwrite (FR-013).
            iterations.Add(new StepIteration(index, iterationSuccess, iterationSteps));

            if (!allStepsSuccess)
            {
                break;
            }

            completedIterationCount++;
        }

        var data = new Dictionary<string, object?>
        {
            ["items"] = items,
            ["completedItems"] = items.Take(completedIterationCount).ToArray(),
            ["allIterationsSucceeded"] = allStepsSuccess,
            ["completedIterationCount"] = completedIterationCount
        };

        return new(data, allInner, iterations, warnings: warnings);
    }

    /// <summary>
    /// Resolves <c>items</c>. A <c>{{...}}</c> expression is read as a JSONPath node list, so a filter
    /// such as <c>$.body.items[?(@.v == '1')]</c> iterates once per match whatever the match count:
    /// a value that is not an array (a single match) is iterated once as a one-item list, and a path
    /// that matched nothing runs zero iterations and records a warning instead of failing the step.
    /// This applies to <c>items</c> only; other fields still resolve a single match to the value.
    /// </summary>
    private object[] ResolveItems(IExecutionContext context, out IReadOnlyList<string> warnings)
    {
        warnings = [];

        var expression = Configuration.Items switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null
        };

        // A literal without tokens (e.g. "abc") is not a JSONPath result and stays an error.
        if (expression is null || !expression.Contains("{{", StringComparison.Ordinal))
        {
            return Configuration.Items.ConvertToArray(context).ToArray();
        }

        expression = ResolveInnerTokens(expression, context);

        var resolved = VariableInterpolator.ResolveVariableTokens(expression, context, out var unresolvedPaths);
        if (unresolvedPaths.Count > 0)
        {
            if (resolved is not null)
            {
                // Part of a larger string matched nothing: same rule as any other step field (FR-061).
                throw new UnresolvedTokenException(expression, unresolvedPaths);
            }

            warnings = [.. unresolvedPaths.Select(path => $"items: {VariableInterpolator.DescribeUnresolvedPath(path)} The loop ran zero iterations.")];
            return [];
        }

        return resolved switch
        {
            IEnumerable<object> list => list.ToArray(),
            _ => [resolved!]
        };
    }

    /// <summary>
    /// For an expression that is one enclosing token with tokens nested inside it, e.g.
    /// <c>{{ $.items[?(@.v == '{{ $.v }}')] }}</c>, resolves the inner tokens first so the outer
    /// path is then evaluated as a single token (a node list). Without this the interpolator
    /// treats the input as a multi-token string and the matches are flattened to text. A nested
    /// token that matched nothing fails the step, as in any other step field (FR-061).
    /// </summary>
    private static string ResolveInnerTokens(string expression, IExecutionContext context)
    {
        var trimmed = expression.Trim();
        if (!trimmed.StartsWith("{{", StringComparison.Ordinal) || !trimmed.EndsWith("}}", StringComparison.Ordinal))
        {
            return expression;
        }

        var inner = trimmed[2..^2];
        if (!inner.Contains("{{", StringComparison.Ordinal) || !EnclosesWholeExpression(trimmed))
        {
            return expression;
        }

        var resolvedInner = VariableInterpolator.ResolveVariableTokens(inner, context, out var unresolvedPaths);
        if (unresolvedPaths.Count > 0)
        {
            throw new UnresolvedTokenException(expression, unresolvedPaths);
        }

        return $"{{{{{resolvedInner}}}}}";
    }

    /// <summary>True when the opening <c>{{</c> of <paramref name="token"/> is closed by its final <c>}}</c>.</summary>
    private static bool EnclosesWholeExpression(string token)
    {
        var depth = 0;
        for (var i = 0; i < token.Length - 1; i++)
        {
            if (token[i] == '{' && token[i + 1] == '{') { depth++; i++; }
            else if (token[i] == '}' && token[i + 1] == '}')
            {
                depth--; i++;
                if (depth == 0) return i == token.Length - 1;
            }
        }

        return false;
    }

    async Task<StepProcessedResult> ExecuteStep(IStep step, IExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await stepProcessor.ProcessStep(step, context, cancellationToken);
        }
        catch (Exception e)
        {
            return new StepProcessedResult(context.StepNumber)
            {
                Step = step,
                Success = false,
                ErrorMessage = e.Message
            };
        }
    }
}
