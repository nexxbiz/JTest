# Language reference

The JTest test-definition language is defined by an authoritative JSON Schema
(`jtest-language-1.0.0.schema.json`, shipped with the tool) and enforced by `jtest validate`. This
page describes that language. Field names are case-sensitive.

## Document

The top level of a suite file:

| Field | Required | Description |
|-------|----------|-------------|
| `version` | yes | Language version the file targets. |
| `tests` | yes | Array of test **cases**. |
| `info` | no | Metadata, e.g. `{ "name": "..." }`. |
| `using` | no | Array of template file paths to include. |
| `env` | no | Environment variables available as `$.env`. |
| `globals` | no | Global variables available as `$.globals`. |

## Case

Each item of `tests`:

| Field | Required | Description |
|-------|----------|-------------|
| `name` | yes | Case name. Shown in the reports; available to the case's steps as `{{$.test.name}}`. |
| `steps` | yes | Array of **steps**, run in order. |
| `id` | no | A stable identifier for the case, unique within the suite. Available to the case's steps and the templates they call as `{{$.test.id}}`, and written to the trace and reports as `testId`. See [Identifying a test](#identifying-a-test). |
| `description` | no | Free text. Written to the trace and shown in the reports; available as `{{$.test.description}}`. |
| `datasets` | no | Array of data rows; the case runs once per row (see below). |

## Steps

Every step has a `type`. Unknown types are rejected by validation. Common optional fields on any
step: `id`, `name`, `description`, `save` (see [Variables](#variables-and-jsonpath)), and `assert`.

### `http`

Performs an HTTP request. See [HTTP steps](http-steps.md) for the response contract.

Required: `method`, `url`. Optional: `headers`, `body`, `contentType`, `query`, `file`, `formFiles`.

```json
{ "type": "http", "method": "POST", "url": "https://api.example.com/login", "body": { "user": "a" } }
```

### `assert`

Checks one or more conditions. Required: `assert` (an array of operations). Each operation has an
`op` and the values it compares, e.g. `actualValue`/`expectedValue`.

```json
{ "type": "assert", "assert": [ { "op": "equals", "actualValue": "{{$.this.statusCode}}", "expectedValue": 200 } ] }
```

Every operation also accepts `description` (human label shown in the report) and `mask` (redact the
values). Operator names are matched case-insensitively, and `jtest validate` rejects an operator it
does not recognize, pointing at its location in the file.

#### Operators

| `op` | Checks | `expectedValue` |
|------|--------|-----------------|
| `equals` / `notequals` | Value equality. Numbers compare by value; everything else by text. | The value to compare against. |
| `exists` / `notexists` | The value is present and non-empty. | — |
| `in` | The actual value is **one of** the expected values. | An array, e.g. `[200, 201]`. |
| `contains` / `notcontains` | A string or collection contains the value. | The member/substring. |
| `startswith` / `endswith` | String prefix/suffix. | The substring. |
| `match` | The string matches a regular expression. | The pattern. |
| `greaterthan` / `greaterorequal` | Numeric comparison. | The bound. |
| `lessthan` / `lessorequal` | Numeric comparison. | The bound. |
| `between` | Numeric range, inclusive. | `[min, max]`. |
| `length` | The length of a string or collection. | The expected length. |
| `empty` / `notempty` | A string or collection is empty. | — |
| `type` | The value's type: `string`, `integer`, `number`, `boolean`, `array`, `object`, `null`. | The type name. |

#### How `equals` compares

Two **numbers** compare by value, so the same number written two ways is equal — `25` and `25.0`,
`25.50` and `25.5`, `1000` and `1e3`. This matters because the actual value comes from a JSON
response body and the expected from your suite file, and neither side controls how the other spells
a number.

Comparison is exact, not approximate:

- Integers that a `double` cannot tell apart stay distinct, so a difference in an id or a cent
  amount can never become a passing assertion.
- Values that genuinely differ in binary floating point stay distinct too: `0.1 + 0.2` does not
  equal `0.3`. If you are asserting on a computed float, assert a rounded value, or use `between`.

Anything that is not a number compares as **text**, so an id like `"007"` is not quietly turned into
`7`, and a boolean is never equal to `0` or `1`. A string and a number compare by their text, so
`"25"` equals `25` but not `25.0`. When a field's type matters, assert it with `type`.

`in` is the "one of these values" operator, and its actual value is a **scalar** — asserting a status
code that may legitimately vary is its central use:

```json
{ "type": "assert", "assert": [
  { "op": "in", "actualValue": "{{$.this.statusCode}}", "expectedValue": [200, 201] }
] }
```

Note the split: `in` takes a collection as its **expectedValue**, while `length`, `empty` and
`notempty` inspect the **actualValue** as a collection.

### `use`

Invokes a reusable template. Required: `template`. Optional: `with` (arguments).

```json
{ "type": "use", "template": "login", "with": { "user": "alice" } }
```

### `for`

Repeats its inner `steps` once per item. Required: `items`, `steps`. The current item/index are
available as `{{$.item}}` / `{{$.index}}` (configurable via `item`/`index`). Every iteration is
recorded in the trace and report.

An **empty `items` list runs zero iterations and succeeds** — it is not an error. This is what makes
a "clean up whatever is left over" loop expressible, where having nothing left to do is the normal
case. (`steps` must still be non-empty.)

A `{{...}}` **`items` expression is a JSONPath node list**: the loop runs once per matched node. A
filter that matches one node iterates once over that node (elsewhere a single match resolves to the
value itself), and an `items` path that matches nothing runs zero iterations and records a warning
on the step instead of failing it. A path to an array iterates the array's elements.

```json
{ "type": "for", "items": "{{$.this.body.items[?(@.artifactVersion == '1.0.0')]}}",
  "steps": [ { "type": "wait", "ms": 1, "save": { "$.ids[]": "{{$.item.id}}" } } ] }
```

```json
{ "type": "for", "items": ["a", "b", "c"], "steps": [ { "type": "wait", "ms": 10 } ] }
```

### `while`

Repeats its inner `steps` until a condition stops holding or a timeout is reached. Required:
`steps`, `condition`, `timeoutMs`. Optional: `delayMs`. A timeout is a distinct outcome (the run is
aborted, exit code 4).

```json
{ "type": "while", "timeoutMs": 5000, "delayMs": 100,
  "condition": { "op": "equals", "actualValue": "{{$.this.body.status}}", "expectedValue": "ready" },
  "steps": [ { "type": "http", "method": "GET", "url": "https://api.example.com/status" } ] }
```

### `wait`

Pauses. Required: `ms`.

```json
{ "type": "wait", "ms": 250 }
```

## Variables and JSONPath

Values may contain `{{ ... }}` tokens that resolve JSONPath expressions against the execution
context:

- `$.this` — the previous step's result (for `http`, the response — see [HTTP steps](http-steps.md)).
- `$.env`, `$.globals` — variables declared in the suite.
- `$.case` — the current dataset row.
- `$.ctx` — values you have `save`d.
- `$.run` — generated values unique to this run (see below).
- `$.test` — the test that is running: its `id`, `name`, `description` and data-set row (see below).

### `$.run` — unique values per run

A suite that creates a server-side resource with globally-unique identity (an HTTP route, a tenant
name, an account) otherwise passes once and then conflicts forever. `$.run` supplies a fresh value
each run so the suite stays re-runnable:

| Field | Value |
|-------|-------|
| `$.run.id` | Short token (8 hex chars), safe inside URLs, route names and identifiers. |
| `$.run.uuid` | Full v4 GUID. |
| `$.run.timestamp` | Run start, ISO-8601 UTC. |
| `$.run.epoch` / `$.run.epochMs` | Run start, Unix seconds / milliseconds. |

```json
{ "type": "http", "method": "POST", "url": "https://api.example.com/routes",
  "body": { "path": "/orders-{{$.run.id}}" } }
```

The values are **stable for the whole run**: every step and every suite in one `jtest run` sees the
same `$.run.id`, so a create step and a later fetch step agree without saving anything in between.
They are recorded in the trace under `run`, so a failed run remains reproducible.

### `$.test` — the running test

`$.test` describes the test case a step belongs to. It is built in and read-only.

| Field | Value | Present |
|-------|-------|---------|
| `$.test.name` | The case's `name`. | Always. |
| `$.test.id` | The case's `id`, resolved for the current data-set row. | Only when the case declares an `id`. |
| `$.test.description` | The case's `description`. | Only when the case declares one. |
| `$.test.dataset` | The `name` of the current data-set row. | Only when the case runs from a named row. |

```json
{ "type": "http", "method": "POST", "url": "{{$.env.baseUrl}}/orders",
  "headers": { "X-Test-Id": "{{ $.test.id }}" } }
```

- **Everywhere in the test.** Every step of the case sees it, including steps inside `for` and
  `while` loops, and **inside every template the case calls** (and the templates those call) — a
  template does not need the id passed in as an argument.
- **Per test.** Each case gets its own `$.test`; nothing carries over to the next case.
- **A field that is not there is not an empty string.** `{{$.test.id}}` in a case without an `id`
  is an [unresolved path](#unresolved-paths): the step that uses it fails, exactly like any other
  token that matched nothing. `$.test.name` always resolves.
- **Read-only.** The name `test` is reserved. A `save` to `$.test` or anything under it, a step
  with `"id": "test"`, a template argument or parameter named `test`, and a `for` loop whose item or
  index variable is `test` are all errors — reported by `jtest validate` where they are written
  literally, and failing the step at run time otherwise. Names that only resemble it are free:
  `$.testId`, `$.ctx.test`, `$.globals.test`.

### `$.now` and `$.random` — evaluated per reference

| Field | Value |
|-------|-------|
| `$.now.iso` | Current UTC time, ISO-8601. |
| `$.now.date` / `$.now.time` | `yyyy-MM-dd` / `HH:mm:ss`. |
| `$.now.epoch` / `$.now.epochMs` | Unix seconds / milliseconds. |
| `$.random.uuid` | A fresh v4 GUID. |
| `$.random.id` | A fresh short token (8 hex chars). |

These are evaluated **each time a token is read**, so two references produce two different values:

```json
{ "type": "http", "method": "POST", "url": "https://api.example.com/routes",
  "body": { "path": "/orders-{{$.random.id}}" } }
```

> **Use `$.run` when the value must match later.** With `$.random`, a create step and a later fetch
> step get *different* values. For minting a uniquely-named server-side resource that the suite then
> interacts with — the usual case — use `$.run.id`, or `save` a `$.random` value once and reuse it.

Real data wins: if your suite defines `$.now` or `$.random` itself (via `env`, `globals`, or `save`),
your value is used and the built-in is ignored. Referencing a field that does not exist (e.g.
`$.random.name`) is an error naming the available fields, not an empty string.

JSONPath follows **RFC 9535** (evaluated by JsonPath.Net). Filter selectors use `?@.expr`, and a
path that matches multiple nodes resolves to an array:

```json
{ "type": "assert", "assert": [
  { "op": "equals", "actualValue": "{{$.this.body.items[?@.active==true].id}}", "expectedValue": [1, 3] }
] }
```

### Unresolved paths

A path that matches nothing is reported as a distinct diagnostic (it is not silently treated as
`null`). JSONPath property matching is case-sensitive — `version.id` does not match `version.Id`.

Concretely:

- A **step field** (a URL, header, query value, body value, or template argument) whose token matched
  nothing **fails the step**. It is never filled in with an empty string. Silently substituting `""`
  changes what the step does — a route named `greet-{{...}}` would become the literal `greet-`, so
  every run targets the same resource and the suite can report success for a request it never
  actually made.
- An **assertion** whose `actualValue` or `expectedValue` contains such a path fails with that path
  named, rather than comparing a blank value and failing for what looks like a data problem.
- A **`save`** whose source matched nothing records a warning on the step.
- A **`for` `items`** path that matched nothing runs zero iterations and records a warning on the step.
- The `exists` and `notexists` operators are exempt — for them, matching nothing is the answer being
  tested.

JSONPath is **RFC 9535**, not JavaScript. The JavaScript-isms authors reach for most often do not
exist, and resolve to nothing:

| Instead of | Use |
|------------|-----|
| `{{$.this.body.length}}` | the `length` operator: `{ "op": "length", "actualValue": "{{$.this.body.items}}", "expectedValue": 3 }` |
| `{{$.this.body.items.count}}` | the `length` operator, as above. |
| `{{$.this.headers['Content-Type']}}` | lower-case header keys: `{{$.this.headers['content-type']}}` (see [HTTP steps](http-steps.md)). |

### `save`

The `save` object on a step copies resolved values into the context for later steps. Each entry maps
a **target path** to a **source expression**:

```json
{ "type": "http", "method": "POST", "url": "https://api.example.com/login",
  "save": { "$.ctx.token": "{{$.this.body.token}}" } }
```

Later steps can then use `{{$.ctx.token}}`.

**Target paths.** `$.name` saves a top-level variable; `$.scope.key` saves `key` inside the object
`scope` (created when absent). `{{...}}` tokens in a target are resolved first, so
`"$.state.{{$.item.name}}": "{{$.item.value}}"` inside a `for` builds a name-keyed object.

`$.test` is the one name a target may not use: it is the built-in, read-only
[test context](#test--the-running-test), and saving to it or under it is an error.

**Appending.** A target whose last segment ends in `[]` appends the value to the array at that path,
creating the array when absent. Saving `[]` initialises an empty array. Appending to a value that is
not an array fails the step.

**Structured values.** When the source is an object or array, every `{{...}}` token nested in it is
resolved at save time, in the current context, by the same rules as a plain string source. Together
with appending, this projects one list shape into another:

```json
{ "type": "for", "items": "{{$.this.body.items}}", "steps": [
  { "type": "wait", "ms": 1,
    "save": { "$.instances[]": { "id": "{{$.item.workflowExecutionId}}",
                                 "status": "{{$.statusMap['{{$.item.status}}']}}" } } } ] }
```

## Datasets

A case with `datasets` runs once per row; each row is available as `$.case`, and the row's `name` as
`$.test.dataset`. Each row is reported as its own executed case in the trace and report, with the
row's name as the dataset `label` and its zero-based position as the dataset `index`.

A case's `id` is resolved once per row, before the row's first step — see
[Identifying a test](#identifying-a-test) for what that means for data-driven cases.

## Identifying a test

Give a case an `id` when something outside JTest has to know which test it is looking at: the system
under test (to tie the work it does to the test that caused it), or tooling that compares results
across runs. A `name` is for people and tends to be reworded; an `id` is written once and kept.

```json
{
  "version": "1.0",
  "info": { "name": "Orders" },
  "env": { "baseUrl": "https://api.example.com" },
  "tests": [
    {
      "name": "creates an order",
      "id": "orders/create/happy-path",
      "description": "A customer with a valid basket can place an order.",
      "steps": [
        { "type": "http", "method": "POST", "url": "{{$.env.baseUrl}}/orders",
          "headers": { "X-Test-Id": "{{ $.test.id }}" },
          "body": { "sku": "A-1" } },
        { "type": "assert", "assert": [
          { "op": "equals", "actualValue": "{{$.this.statusCode}}", "expectedValue": 201 } ] }
      ]
    },
    {
      "name": "prices an order",
      "id": "orders/price/{{$.test.dataset}}",
      "steps": [
        { "type": "http", "method": "GET", "url": "{{$.env.baseUrl}}/price?tier={{$.case.tier}}",
          "headers": { "X-Test-Id": "{{ $.test.id }}" } }
      ],
      "datasets": [
        { "name": "gold", "case": { "tier": "gold" } },
        { "name": "silver", "case": { "tier": "silver" } }
      ]
    }
  ]
}
```

**Rules for `id`.**

- It is a non-empty string. Any text is allowed; a path-like value such as `area/suite/test` works
  well because it stays unique as suites grow.
- Within one suite, two cases may not have the same literal `id`. `jtest validate` reports the
  duplicate with both locations, and `jtest run` refuses to load the suite (it is reported as an
  errored suite, exit code 2) before any request is sent. Uniqueness is **not** checked across
  suites.
- A case without an `id` behaves exactly as before; nothing requires one.

**Using it.** Write `{{ $.test.id }}` wherever a value is accepted — a header, a URL, a body, an
assertion. It works unchanged inside templates, so a shared "call the API" template can stamp every
request without each caller passing the id along:

```json
{ "type": "http", "method": "GET", "url": "{{$.baseUrl}}/orders",
  "headers": { "X-Test-Id": "{{ $.test.id }}" } }
```

**Data-driven cases.** A case with `datasets` runs once per row, and you choose whether the rows
share an id:

- **A literal `id`** (`"orders/price"`) is the same for every row. Use this when the rows are one
  test to you. The outputs still tell the rows apart: each executed case carries the dataset `label`
  (the row's name) and `index` (its position, from 0), so `testId` + `index` is unique.
- **An `id` with tokens** (`"orders/price/{{$.test.dataset}}"`) is resolved separately for each row,
  giving every row its own id — `orders/price/gold`, `orders/price/silver`. Use the row's name
  (`$.test.dataset`) or any of its values (`$.case.tier`). Keeping the resolved ids distinct is then
  up to you: only literal ids are compared by validation.

The id is resolved before the row's first step, so it can use `$.env`, `$.globals`, `$.run`,
`$.case`, `$.test.name` and `$.test.dataset`, but not values the case's own steps save. An id that
cannot be resolved (a token that matches nothing, or an empty result) fails that case without
running its steps, with the unresolved path named.

**In the outputs.** The trace records the resolved id as `testId` on the case, next to the unchanged
`name` and node `id`/`path`; the HTML and Markdown reports show it beside the case name. See
[Reporting](reporting.md#matching-results-across-runs).

## A complete example

```json
{
  "version": "1.0",
  "info": { "name": "User API" },
  "tests": [
    {
      "name": "creates and reads a user",
      "steps": [
        { "type": "http", "method": "POST", "url": "https://api.example.com/users",
          "body": { "name": "alice" },
          "save": { "$.ctx.id": "{{$.this.body.id}}" } },
        { "type": "assert", "assert": [
          { "op": "equals", "actualValue": "{{$.this.statusCode}}", "expectedValue": 201 } ] },
        { "type": "http", "method": "GET", "url": "https://api.example.com/users/{{$.ctx.id}}" },
        { "type": "assert", "assert": [
          { "op": "equals", "actualValue": "{{$.this.statusCode}}", "expectedValue": 200 } ] }
      ]
    }
  ]
}
```
