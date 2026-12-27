using JTest.Core.Steps;
using System.Text.Json.Serialization;

namespace JTest.Core.Models;

/// <summary>
/// Represents a test case with its flow and optional datasets for data-driven testing
/// </summary>
public class JTestCase
{
    /// <summary>
    /// Gets or sets the name of the test case
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the optional, stable identifier of the test case. It is exposed to the test's
    /// steps (and the templates they call) as <c>$.test.id</c> and carried into the trace and reports
    /// as <c>testId</c>. It may contain <c>{{...}}</c> tokens, which are resolved once per data-set row.
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    /// <summary>
    /// Gets or sets the description of the test case
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>
    /// Gets or sets the test steps (sequence of steps to execute)
    /// </summary>
    [JsonPropertyName("steps")]
    public List<IStep> Steps { get; set; } = [];

    /// <summary>
    /// Gets or sets the datasets for data-driven testing
    /// </summary>
    [JsonPropertyName("datasets")]
    public List<JTestDataset>? Datasets { get; set; }
}