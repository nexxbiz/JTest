# Implementation Plan: Native test id

**Spec**: [spec.md](spec.md) · **Version**: 2.1.0 (new language feature, additive outputs)

## Design decisions

### `$.test` is ordinary context data, stored like `$.case`

`$.case` is a dictionary under `Variables["case"]`, set by the case executor per data-set row and
copied into a template's isolated context by the `use` step. `$.test` follows the same convention:
`Variables["test"] = { name, id?, description?, dataset? }`, set in `JTestCaseExecutor` right after
the case data, and copied by `UseStep` next to `case`.

Rejected: serving it from `BuiltInVariables` (the home of `$.now`/`$.random`). Those are computed
per reference and deliberately lose to real context data; `$.test` is neither. Because the fields
are plain data, "no id" needs no special case: the path matches nothing and every existing
unresolved-token rule (FR-049/FR-061) applies unchanged.

### Data sets: one id per row, resolved from the row

The executor already produces one case result per row, each with the test's name and the row as its
dataset, so a row is already "an executed case" in every output. The id follows that:

- it is resolved once per row, against a context holding `$.case` and the rest of `$.test`;
- `$.test.dataset` (the row's name) is added so the natural discriminator is available without
  repeating it inside the row's `case` data;
- a literal id is the same for each row, and the outputs add the row's zero-based `index` next to
  the existing `label`, making (testId, index) unique without requiring unique row names.

Rejected: appending the row name or index to the id automatically. It would make the id in the
outputs differ from what the author wrote, and take the choice away from them.

### The name `test` is reserved

Silent shadowing would hide mistakes: a step that saves `$.test.id` would change the identity of
every later request in the test. So every way a suite can write a root variable named `test` is an
error — `save` targets, a step `id`, template arguments and parameters, loop item/index variables.
Literal occurrences are reported by validation; the run-time guards cover names built from tokens
and templates. No documented example, fixture or test in the repository used the name. This is the
one behaviour change of the feature and is called out in the changelog.

### Validation lives in one place and runs in both commands

`TestIdentityValidator` checks the raw JSON document. `SchemaValidator` calls it after the schema
passes (`jtest validate`), and `RunCommand` calls it before deserializing a suite (`jtest run` does
not apply the schema), so a duplicate id can never reach execution. Only literal ids are compared;
an id with tokens is a per-row pattern.

### Outputs: add, never rename

The trace's case node already has `id` (its execution path), so the test's id is `testId`. The
contract schema becomes 1.2.0. A trace declares the lowest version that defines what it contains
(the existing rule for the 1.1.0 `merge` block), so traces of suites that use none of this are
byte-identical to before; a merge declares the highest version among its inputs.

## Constitution check

| Principle | How this change complies |
|-----------|--------------------------|
| I. Evidence is canonical | `testId`, `description`, dataset `index` are added to the trace; HTML and Markdown only project them. |
| II. No false-green | An absent id is an unresolved path (step fails). An unresolvable id fails the case with no steps run. A suite with duplicate ids is an errored suite (exit 2). |
| III. Complete history | Node ids/paths untouched; each row remains its own case node and gains its index. |
| IV. Secure by default | Id and description pass through the redactor into the trace and through the escaping pipeline in both reports; tests cover hostile values. |
| V. Formal language contract | `id` is in the language schema; rules a schema cannot express are real, located diagnostics. Trace contract versioned to 1.2.0. |
| VI. Pipeline-first | No new I/O or nondeterminism; the id is resolved once per row before the first step. |
| VII. Test-backed | Unit tests for interpolation, validation, data sets, templates, protection, each output; an end-to-end test against a real local HTTP listener; a CI fixture suite. |
| VIII. Honest releases | Version single-sourced in `Directory.Build.props` (2.1.0); changelog entry. |

No violations; nothing to record under Complexity Tracking.

## Files

- Model: `Models/JTestCase.cs`, `Models/JTestCaseResult.cs`
- Variables: `Variables/TestVariables.cs` (new)
- Execution: `Execution/JTestCaseExecutor.cs`, `Steps/UseStep.cs`, `Steps/StepProcessor.cs`,
  `Steps/ForLoopStep.cs`
- Validation: `Language/Validation/TestIdentityValidator.cs` (new), `SchemaValidator.cs`,
  `Language/Schema/jtest-language-1.0.0.schema.json`, `JTest.Cli/Commands/RunCommand.cs`
- Outputs: `Tracing/TraceNodes.cs`, `Execution/ExecutionTraceAssembler.cs`, `Tracing/TraceMerger.cs`,
  `Reporting/Html/report.js`, `Reporting/Markdown/MarkdownReportGenerator.cs`,
  `specs/001-jtest2-pipeline-reporting/contracts/execution-trace.schema.json`
- Docs: `docs/language-reference.md`, `docs/reporting.md`, `docs/cli-and-exit-codes.md`,
  `README.md`, `CHANGELOG.md`
- Tests: `tests/JTest.UnitTests/**/TestIdentity*Tests.cs`, `Variables/TestVariablesTests.cs`,
  `TestHelpers/SuiteRunHarness.cs`, `tests/fixtures/test-identity.suite.json`
