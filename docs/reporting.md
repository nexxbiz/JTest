# Reporting

JTest produces one canonical, machine-readable **execution trace** per run. Every human-facing
report is a read-only projection of that trace — it adds nothing the trace doesn't carry and hides
nothing except through an explicit view choice.

## The canonical trace (`--trace`)

`jtest run --trace trace.json` writes the versioned trace. It preserves the full ancestry of a run:

```
run → suite → case → dataset → step → (template children | loop iterations) → assertion
```

Every node carries a stable id/path, kind, ordinal, timings, an outcome
(`passed | failed | errored | cancelled | timedOut | skipped`), and its diagnostics. Loop iterations
are all retained. The trace is the source of truth for the exit code and for every report, and it is
redacted (declared secrets, cookies, and authorization values are masked).

### Matching results across runs

A node's `id`/`path` (`suite[0]/case[3]`) is its **position in this trace**: it changes when a test
is added, removed or reordered, and a `name` changes whenever someone rewords it. To follow one test
from run to run, give it an [`id`](language-reference.md#identifying-a-test) and match on that:

| Field | On | Meaning |
|-------|----|---------|
| `testId` | case | The test's own `id`, as resolved for this execution — the value its steps saw as `$.test.id`. Absent when the test declares no `id`. |
| `description` | case | The test's free-text `description`, when declared. |
| `label` | dataset | For a data-driven test, the name of the row this case ran from (`default` otherwise). |
| `index` | dataset | For a data-driven test, the zero-based position of that row. Absent otherwise. |

```json
{ "id": "suite[0]/case[3]", "path": "suite[0]/case[3]", "kind": "case",
  "name": "prices an order", "testId": "orders/price", "description": "Prices one order.",
  "datasets": [ { "id": "suite[0]/case[3]/dataset[0]", "kind": "dataset", "label": "silver", "index": 1 } ] }
```

Every row of a data-driven test is its own `case` node. Within a suite, `testId` is unique for
tests that are not data-driven; for a data-driven test whose rows share one literal id, `testId`
together with the dataset `index` is. `testId` is unique per suite, not per run — combine it with the
suite's `filePath` if your ids are not globally unique.

These fields were added in trace schema **1.2.0**. They are additions only: nothing was renamed or
removed, so a consumer that does not know them is unaffected. A trace declares the lowest schema
version that defines everything it contains — a run whose suites use no `id`, `description` or
`datasets` still declares 1.0.0 and is identical to what earlier versions wrote.

## The HTML report (`--report`)

`jtest run --report report.html` writes a single self-contained HTML file:

- **Self-contained** — all CSS/JS inlined, no external requests; opens offline.
- **Failure-first** — failed, errored, cancelled, and timed-out nodes are surfaced before passing
  detail.
- **Complete** — the full nested execution (templates, every loop iteration, assertions) is shown by
  default, not hidden behind a debug flag.
- **Searchable & keyboard-navigable** — filter by text or "failures only"; the tree is standard
  collapsible markup that meets WCAG 2.1 AA.
- **Identifiable** — a case that has an `id` shows it beside its name and in its detail, together with
  its `description`; both are searchable.
- **Safe** — all dynamic values are inert (no XSS), and secrets are redacted, so it is safe to attach
  as a pipeline artifact.

## Rendering a report from a saved trace

Because the report is a pure projection, you can keep the trace as the durable artifact and render a
report from it later with the same run's evidence.

## Other outputs

A console summary is always printed; it reports per suite file and totals and does not name
individual cases. A Markdown projection of the trace is also available via the `run` output options;
it shows a case's `id`, `description` and data-set row next to its name.

JTest does not write JUnit or TRX files. Tooling that needs per-test results reads the trace.
