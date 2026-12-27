# Feature Specification: Native test id

**Feature Branch**: `feature/native-test-id`
**Status**: Implemented (JTest 2.1.0)
**Input**: A user with about 450 suites and 2,500 tests needs every test to have a stable identifier
of its own: written once on the test, usable in that test's expressions (they send it as an HTTP
header on every request so the system under test can tie work to the test), and present in the
outputs so tooling can match results across runs without relying on the display name.

## The problem today (2.0.4)

- An `"id"` key on a test validates and is ignored.
- `$.case.id`, `$.test.name` and `$.testCaseName` do not resolve.
- A value saved in one test does not carry to the next, so the id cannot be set once per suite.
- The workaround is a dummy first step in every test that asserts `1 == 1` and saves a constant,
  after which `{{ $.testId }}` works. It costs one meaningless step per test in every report, and
  the outputs still identify a test only by its name and its position.

## User stories

### US1 — A test states its id once and its steps use it (P1)

As a suite author I write `"id": "orders/create/happy-path"` on a test and use `{{ $.test.id }}` in
its steps.

**Acceptance**

1. Given a test with an `id`, when a step sends `"X-Test": "{{ $.test.id }}"`, then the request
   carries that id.
2. Given the step is inside a `for`/`while` loop or inside a template the test calls (at any depth),
   then it resolves to the same id, without the id being passed as an argument.
3. Given a test without an `id`, when a step uses `{{ $.test.id }}`, then that step fails as any
   unresolved token does; it is never an empty string. `{{ $.test.name }}` always resolves.
4. Given two consecutive tests, then the second never sees the first one's id.

### US2 — Results are matched across runs by id (P1)

As a tooling author I read the id of every executed case from the trace.

**Acceptance**

1. Given a test with an `id` and a `description`, then its case node in the trace carries `testId`
   and `description`, and `name`, `id` and `path` are what they were.
2. The HTML and Markdown reports show the id and description with the case.
3. Given suites that use no `id`, `description` or `datasets`, then the trace is identical to what
   2.0.4 wrote.

### US3 — Data-driven tests (P2)

As a suite author I decide whether the rows of a data-driven test share one id.

**Acceptance**

1. Given a literal `id` and several rows, then every row has that id, and each executed case in the
   outputs carries the row's name and zero-based index, so id + index is unique.
2. Given an `id` containing tokens (`"orders/price/{{$.test.dataset}}"`, `"…/{{$.case.tier}}"`),
   then it is resolved per row and each row has its own id.
3. Given an `id` that cannot be resolved for a row, then that case fails without running its steps
   and names the unresolved path.

### US4 — Mistakes are caught (P2)

**Acceptance**

1. Two tests in one suite with the same literal `id` are a validation error naming both; `jtest run`
   refuses to load the suite. No check across suites.
2. An `id` that is empty, blank or not a string is an error.
3. Writing to `$.test` (a `save` target, a step id, a template argument or parameter, a loop
   variable named `test`) is an error with a message that says why.

## Requirements

- **FR-101** A test MAY declare `id` (string, at least one non-blank character) and `description`.
- **FR-102** `$.test` MUST expose `name` (always), and `id`, `description`, `dataset` when they
  exist; an absent field MUST behave as a path that matched nothing.
- **FR-103** `$.test` MUST be visible to every step of the test, including loop bodies and every
  template invoked directly or indirectly, and MUST NOT leak between tests.
- **FR-104** `id` MUST be resolved once per data-set row, after `$.case` is set and before the first
  step; an unresolvable id MUST fail the case without executing steps.
- **FR-105** The trace MUST carry `testId` and `description` on a case and `index` on the dataset of
  a data-driven case. Existing fields MUST NOT change. Reports MUST show them, escaped.
- **FR-106** A trace MUST declare schema 1.2.0 when it uses these fields and MUST otherwise be
  unchanged, including its declared version.
- **FR-107** Validation MUST reject duplicate literal ids within a suite and unusable ids, in
  `jtest validate` and at suite load in `jtest run`, with located diagnostics.
- **FR-108** `$.test` MUST be read-only: every way a suite can write a root variable named `test`
  MUST be refused with one consistent, explanatory message.
- **FR-109** A suite that uses neither `id` nor the name `test` MUST behave exactly as before.

## Out of scope

- Uniqueness across suites, or any registry of ids.
- JUnit/TRX output: JTest writes none. The trace is the machine-readable result.
- Naming individual cases in the console summary, which reports per suite file.
- Validating that data-set row names are unique.

## Success criteria

- The workaround step can be deleted from every test and replaced by one `id` field.
- A suite sending `{{ $.test.id }}` as a header — directly, through a template, and per data-set row
  — is observed by a real HTTP listener to send exactly those ids (automated end-to-end test).
