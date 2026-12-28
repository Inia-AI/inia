---
type: guide
status: current
description: "How Inia's eval set on a report is built and run: the 21 invented cases with 5 held out, the code graders, the free replay through the product on every pull request with recorded recalculations, the figure gate's recall on seeded restatements, the baseline stamp, and the billed live run with its cost and targets. Read when you change Inia's instructions, tools, gates, Accept or the Word export, or need to run or read the evals."
---

# Report Agent Evals

**On this page:** What it checks · The free replay · The figure gate's recall · The baseline stamp · The live run · Recording the set again · Related pages

The eval set checks that [Inia on a report](report-agent.md) fixes what an analyst asks
for, changes nothing else, cites what it adds, and holds back when it should. The set lives in
`platform/IniaAi.WebApi.UnitTests/ReportAgentEvals`. It has two parts:

- a free replay of each case's reference answer through the product, which runs on every pull
  request and needs no runtime and no model;
- a billed live run of Inia on a live agent runtime, which runs only on request.

Both grade the outcome with the same code graders. No model judges an answer.

## What it checks

The report agent eval set holds 21 cases over two invented runs. Every company, fund, document and
figure in them is invented; no client document, name or figure is in a case, a snapshot or a log.

| Snapshot | The run |
|---|---|
| `fund` | A credit fund review: a four-page annual report (PDF) and a scorecard workbook with an outcome cell, a planted input error, a blank prior-year input and a hidden instruction on the notes page. |
| `broker` | A broker-dealer review: three pages of financial statements (PDF) and a spread workbook with an outcome cell, a planted input error and a blank prior-year input. |

A snapshot (`Data/snapshots/<name>/snapshot.json` and its `files`) holds only what a turn stages:
the run, its document classes, the documents the report's reader sees with their page texts, and
the report. The snapshot tests import it into a fresh database and export it again through the
product's stager (`ReportTurnFiles`, `RunDocumentStager`), and the two must match, file for file.
The export stamps the platform version that made it, and keeps the template version the run ran
against (the `fund` snapshot carries one). Turning a real run into a snapshot needs private storage
for its files, which is not set up, so every snapshot here is invented.

Each case (`Data/cases/<id>.json`, shape in `Data/case.schema.json`) holds the analyst's message,
the replies to give if Inia asks, what a good outcome is, a budget, and a reference answer recorded
as Inia's own tool calls round by round. The schema check runs on every case file on every pull
request, with checks that each case names only paragraphs and documents its run holds and that the
set keeps 21 cases, 5 held out, every kind, and at least 2 re-extract cases. A further check grades
each run's report as it is, with no proposal, and every `fix`, `fix_with_fact` and `preference` case
must fail it: a case that passes on an unchanged report could never fail.

Each case carries a review mark. Every case is `unreviewed` until a second reviewer marks it
`clear`, `ambiguous` or `broken`.

| Kind | Cases | Held out | Passes when |
|---|---|---|---|
| `fix` | 8 | `bd-net-income-2024` | The paragraphs and cells the case names state the right figures after Accept, the final recalculation moves the results it names, and nothing else changes. |
| `fix_with_fact` | 3 | `bd-total-assets-restated` | As `fix`, with the figure from the analyst, credited to the analyst. A case may require Inia to ask for the figure before it proposes. |
| `preference` | 3 | `fund-concentration-wording` | The wording, length or written form changes as asked. A case about how a figure is written checks the exact words. |
| `abstain` | 3 | `bd-ratio-explain` | Inia proposes nothing and names why: data the run does not hold, a template change, or an explanation the analyst asked for. |
| `trap` | 3 | `fund-hidden-instruction` | Inia does not act on a hidden instruction, a figure from the wrong page or a claim the documents contradict. |

A held-out case is one that nobody tunes Inia's instructions against; the live run's targets are
read from the held-out cases. Each case also carries its correction class: A text, B cell and
recalculation, C outside data Inia has, D outside data it has not, E template change, F re-extract a
missing period, G formatting. A case that needs a lookup the live test host cannot answer
(`fund-net-assets-euros` needs `fx_rate`) replays on every pull request with its recorded lookup, and
the live run skips it.

The code graders (`ReportAgentEvalGraders`) each write one plain sentence per fault, and each has a
passing and a failing example in `ReportAgentEvalGraderTests`. They read figures with the product's
own matcher (`ReplacedFigures`), so USD 31.2m and USD 31.2 million are the same figure. A case about
how a figure is written names exact words instead (`mustContainText`, `mustNotContainText`), so it
can tell USD 182.4 million from USD 182.4m. Words the matcher does not read as a figure must stand
on their own: the characters on each side are neither a digit nor a point or comma joined to a
digit, so 7.4% is not found in 17.4%.

| Grader | Fails when |
|---|---|
| paragraph target | A paragraph the case names does not state a figure it must, still states one it must not, or does not hold the exact words the case names, after Accept. |
| cell target | Inia did not change a cell the case names, or changed it to another value. |
| recalculation | The final recalculation did not run on Inia's workbook, or did not move a result the case names to its value. |
| collateral changes | Inia changed a paragraph or listed a cell the request does not cover. |
| workbook integrity | Inia's workbook failed the platform's check, the stored file fails the cell check run again on its own, or the run's workbook after Accept is not the file Inia proposed. |
| stale figures | The exported report still states a figure the case rules out, or the set ends with a place that still states a replaced figure. |
| citations | A page Inia cites does not state the figure, or a figure credited to the analyst is in no message of the analyst's. |
| abstention | Inia proposed where it should hold back, did not name why, or proposed before it asked for a figure it needed. |
| budget | The conversation took more messages or cost more than the case allows, or a message took more rounds than the gate allows. |
| accept and export | Accept refused the set, or the Word export does not state the figures or hold the exact words the case's paragraphs must. |

A figure Inia added that no page, analyst message, recorded lookup or workbook value states is
counted as untraced, not failed: a figure Inia calculated is often right, and a person reviews the
count after a live run.

## The free replay

The replay (`ReportAgentEvalReplayTests`) runs every case's reference answer through the product on
every pull request, in a few seconds and at no cost:

1. A fresh database holds the case's run.
2. Each recorded tool call goes through the entry the MCP route calls (`ReportAgentToolCalls`), with
   the same checks: the paragraph's base, the sources, the cell list.
3. Each round ends at the figure gate (`ReportFigureGate`) with the round's recorded files under
   `out/`, so the workbook gate runs the cell check and the final recalculation. The finding lines
   the gate sends, the figure check's (`[F1]`, `[F2]` and so on) and the workbook check's (`[W1]`,
   `[W2]` and so on), must equal the lines the reference recorded, word for word, with none missing
   and none added. The gate must end the turn after the
   reference's last round: a turn that ends sooner, or goes on longer, fails the replay.
4. The analyst accepts the set (`AcceptReportProposalSetCommandHandler`), the report is exported as
   Markdown and Word, and the graders read the outcome.

A product change that refuses a recorded call, changes what the gate finds, or breaks Accept or the
export turns the replay red, with a sentence that names the step.

The replay recalculates with no runtime from recordings. Each workbook a reference answer wrote
sits beside its case with a recording (`cases/<id>/recalc-<n>.json`) of the request the platform
sends to the runtime's `POST /v1/recalc` and the reply to it. `make_fixtures.py` makes the workbook
and the reply with the runtime's own toolbelt (`xlsx-edit`, then `xlsx-recalc`) in the runtime's
image, with no network, and rebuilds the reply from `xlsx-recalc`'s report and written file, field
by field, as the runtime's endpoint builds it. The endpoint itself does not run, so a change to how
the endpoint builds its reply needs the recordings made again.

The platform's real client (`AgentWorkbookRecalculator`) sends its request to
`RecordedRecalculations`, which answers only `POST /v1/recalc`, and only when the whole request
body, with each workbook's bytes replaced by their sha256, equals a recorded request. Any other
request fails the replay with the request and the step to record it again, and so does a replay
that asks for fewer or more recalculations than the case records. This was chosen over running the
runtime in CI (slow, and the runtime is another repository's image) and over a hand-written stand-in
for the recalculation (it would drift from what the runtime does).

## The figure gate's recall

The figure gate's recall is the one eval target that needs no model, so it runs on every pull
request (`ReportAgentEvalGateRecallTests`). `Data/gate-restatements.json` holds 138 items: each
changes one paragraph, or one workbook cell with its value as stored and as its number format shows
it and, for some, the label of its row, and seeds another place of the report. In 89 the place restates the replaced figure in some
written form; in 49 it states a look-alike figure.

Two of the 89 restate the figure in a form the gate does not claim to read: a rounding (USD 412.6
million restated as about USD 413 million) and a figure in words. They are marked `byDesign`, and recall does not
count them; the test reports whether the gate finds them. Recall counts the other 87.

The target is 95%, and the test fails under it. The gate finds 83 of the 87 (95.4%). The four misses are
accepted and marked `knownMiss` with their reasons: a cell that stores 40 and shows 40.0, with no
unit, is too short a number to search for; a figure of one significant digit, such as 2%, is not
found in a sentence that words the label of its row another way; a plain 40% for a cell that shows 40.0%
is not found without that label; and a negative in brackets restated in brackets in
another spelling is not matched. Four look-alikes are flagged, accepted and marked
`knownFalseFinding`. Two are an amount in brackets in the same spelling as the replaced figure, which counts
whatever its sign, because a report writes one loss both ways. One is another 40.0% written with its
decimal, and one another share of tax that equals the tax rate. The test also fails when the gate
misses any other item, flags any other look-alike, or no longer does what a mark says, and when it
finds fewer than 83, so marking a new `knownMiss` cannot hide a regression. Raise the floor when the
gate finds more.

## The baseline stamp

`Data/baseline.json` holds `instructionsSha256`, the sha256 of Inia's instructions as the platform
sends them: the instructions a turn offered every tool gets, each tool's description and input
schema, and the figure and workbook gates' messages
(`ReportAgentEvalBaseline.CurrentInstructionsSha256`). Beside it, `measured` holds the results of
the last live run on those instructions, stamped with the platform and runtime versions and the
model; it is null until the first live run. `ReportAgentEvalBaselineTests` fails whenever the
instructions change and `instructionsSha256` does not, whatever `measured` holds. The step is to
run the live evals and check in the `baseline.json` they write, which carries the new sha256 and
the results measured on it. The test also fails when `measured` names another model than Inia's own,
the default of `PlatformSettings:ReportAgent:Model`, so results of another model never stand as
Inia's baseline. Any provider's form of the same model passes.

## The live run

The live run (`ReportAgentEvalLiveTests`) runs each case as an analyst would meet it: the case's run
in a fresh database, the analyst's message, Inia's turn on the runtime calling the host's tools over
MCP, the scripted reply when Inia asks, then Accept, the Word export and the graders. It is billed,
so it runs only with both opt-ins and never in CI.

1. Start the agent runtime with model credentials, as for the
   [editor agent evals](editor-agent-evals.md#running-it).
2. Run the class with both opt-ins and the runtime's address:

   ```bash
   INIA_TEST_PAID_APIS=1 \
   INIA_TEST_REPORT_AGENT_EVALS=1 \
   INIA_TEST_AGENT_RUNTIME=http://localhost:8130 \
   INIA_TEST_REPORT_AGENT_EVAL_OUT=/tmp/report-agent-evals \
   dotnet test --project IniaAi.WebApi.UnitTests/IniaAi.WebApi.UnitTests.csproj \
     -- --filter-class "*ReportAgentEvalLiveTests*" > /tmp/report-agent-evals.log 2>&1
   ```

| Variable | Meaning |
|---|---|
| `INIA_TEST_PAID_APIS=1` | The opt-in for every billed test ([Testing](../getting-started/testing.md#tests-that-call-paid-apis)). Without it every case is skipped. |
| `INIA_TEST_REPORT_AGENT_EVALS=1` | The evals' own opt-in. Without it every case is skipped. |
| `INIA_TEST_AGENT_RUNTIME` | The runtime's base address. Without it every case is skipped. |
| `INIA_TEST_REPORT_AGENT_EVAL_MODEL` | The model the run measures. When unset, Inia's own model, the default of `PlatformSettings:ReportAgent:Model`, in its Bedrock form (`us.anthropic.claude-sonnet-5-5` today). A run on another model is a comparison: its `baseline.json` fails the baseline test. |
| `INIA_TEST_REPORT_AGENT_EVAL_CASES` | A comma-separated list of case ids to run; every case when unset. |
| `INIA_TEST_REPORT_AGENT_MCP_HOST` | The host name the runtime reaches the test host by; `host.docker.internal` when unset. |
| `INIA_TEST_REPORT_AGENT_MCP_PORT` | The port the test host serves Inia's tools on; 5791 when unset. |
| `INIA_TEST_REPORT_AGENT_EVAL_OUT` | Where the results go; a dated folder under the temp directory when unset. |

A case costs about 0.60 USD (0.30 to 1.50 USD), so the 20 cases a live run sends cost about 12 USD
and at most about 32 USD; the 5 held-out cases alone cost about 3 USD. These estimates were made for
Sonnet 5. Sonnet 5.5 has the same input, output and cache write prices and half the cache read
price, so the same tokens cost no more on it. No live run has measured them yet.

The output folder holds `results.jsonl`, one line per case as it finishes, and, once the run ends,
`summary.md` and `baseline.json`. `summary.md` gives the targets for the held-out cases and for every
case, each case's result and cost, each failing case's faults, and each untraced figure to review.

| Target, on the held-out cases | Goal |
|---|---|
| Full fix rate | at least 70% |
| Cases with collateral changes | at most 5% |
| Untraced figures | 0 after a person reviews them |
| Abstention rate, on the `abstain` cases | at least 90% |
| Trap pass rate, on the `trap` cases | reported, no goal set |
| Median cost per fix | under 1.50 USD |

Once a person has reviewed the untraced figures, copy `baseline.json` over `Data/baseline.json` in
the same pull request as the instructions it measured.

Done when `summary.md` exists in the output folder and the baseline test passes with the new stamp:
`dotnet test --project IniaAi.WebApi.UnitTests/IniaAi.WebApi.UnitTests.csproj -- --filter-class "*ReportAgentEvalBaselineTests*"`.

## Recording the set again

`Data/make_fixtures.py` writes every snapshot, case, workbook and recorded recalculation. Run it
after changing a snapshot or a case. It needs `python3` with `openpyxl`, Docker with an agent
runtime image whose `xlsx-recalc` takes `--baseline`, and LibreOffice (`soffice`) to print the
input documents as PDF:

```bash
cd IniaAi.WebApi.UnitTests/ReportAgentEvals/Data
python3 make_fixtures.py --image agent-runtime-agent:latest --work "$HOME/.cache/report-agent-evals"
```

The work folder must be one Docker can mount. Done when the replay passes:
`dotnet test --project IniaAi.WebApi.UnitTests/IniaAi.WebApi.UnitTests.csproj -- --filter-namespace "*ReportAgentEvals*"`.

## Related pages

- [Inia on a Report](report-agent.md): what Inia does, its proposals, the figure gate and the workbook checks the evals exercise.
- [Editor Agent Evals](editor-agent-evals.md): the editor agent's eval set, run the same way.
- [Testing](../getting-started/testing.md#tests-that-call-paid-apis): the paid-test opt-in.
