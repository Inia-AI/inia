---
type: reference
status: current
description: "Documents the Workflow Reports API: listing executions, reading one with its documents, reading, editing, deleting and exporting a report's section/paragraph tree, reading the JSON data outputs a run returns beside its report, a run's cost, and the feedback readers leave on a report. Read when you read a run's result, its report or its JSON data from code, export a report to Word or Markdown, or handle report feedback."
---

# Workflow Reports API

**On this page:** Base URL · Authentication · Report Generation Flow · Endpoints · Report Feedback · Inia · Report Model · Export Format · Report vs Workflow Execution Data · Error Handling · Related pages

The Workflow Reports API provides access to workflow execution reports — the business-facing presentation of a completed workflow execution. A report is stored as a tree of `WorkflowReport` → `ReportSection` → `ReportParagraph` nodes (UserData schema) and is keyed by the workflow **execution ID**. The endpoints let you read the execution and its report tree, edit the editable fields of sections and paragraphs, delete sections/paragraphs or the whole report, and export the report as a Word or Markdown file.

## Base URL

```
/api/v{version}/workflow-reports
```

## Authentication

All endpoints require authentication via Bearer token with appropriate tenant context. The controller inherits `ApiController`; organization and user identity are resolved by the tenant middleware from the request context, so every request is scoped to the caller's organization.

## Report Generation Flow

```mermaid
sequenceDiagram
    participant User
    participant WorkflowExecution as Workflow Execution
    participant WorkflowHandler as Workflow Handler
    participant OutputService as Output Service
    participant ReportsController as Reports Controller
    participant Sender as ISender
    participant QueryHandler as ListReportSectionsQueryHandler
    participant Database

    User->>WorkflowExecution: Start workflow
    WorkflowExecution->>WorkflowHandler: Execute blocks
    WorkflowHandler->>OutputService: Generate outputs
    OutputService->>Database: Store WorkflowReport → ReportSection → ReportParagraph tree
    Database-->>OutputService: Confirmation
    OutputService-->>WorkflowExecution: Report ready

    User->>ReportsController: GET /workflow-reports/{executionId}/elements
    ReportsController->>Sender: Send(ListReportSectionsQuery)
    Sender->>QueryHandler: Handle(ListReportSectionsQuery)
    QueryHandler->>Database: Load WorkflowReport → ReportSection → ReportParagraph tree
    Database-->>QueryHandler: Report tree
    QueryHandler-->>Sender: Ordered ReportSectionDto list
    Sender-->>ReportsController: Sections
    ReportsController-->>User: ListResponse of sections

    Note over User,Database: Reports contain charts, tables,<br/>and formatted content for<br/>business consumption
```

## Endpoints

### List Reports

Retrieves the organization's workflow executions, narrowed to the workflow types the calling user has a [visibility selection](../../features/user-management/workflow-type-visibility.md) for — with no selection (the default), the organization's full set. Paged and filterable via OData; returns `WorkflowExecutionSummaryDto` items wrapped in an `ODataPaginatedResponse`.

The narrowing is a display filter, not access control: it can only hide rows, two users in one organization may therefore see different lists, and `GET /workflow-reports/{id}` is **not** filtered — any execution in the organization remains readable by id. A filtered list is not a full inventory of the organization's executions; enumerate with an account that has no selection.

```http
GET /api/v{version}/workflow-reports
```

**Query Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `$filter` | string | OData filter expression (e.g. `workflowState eq 'Draft'`) |
| `$orderby` | string | OData ordering expression (e.g. `createdAt desc`) |
| `$top` | integer | Maximum number of results |
| `$skip` | integer | Number of results to skip |
| `$count` | boolean | Include total count in the response |

**Response**

- **200 OK**: Executions retrieved successfully
- **400 Bad Request**: An OData clause the parser rejects
- **401 Unauthorized**: Authentication required
- **500 Internal Server Error**: Any other failure, with no detail

**Response Body**
```json
{
  "value": [
    {
      "id": "exec-456",
      "workflowId": "wf-123",
      "createdAt": "2025-03-25T10:00:00Z",
      "workflowState": "Draft",
      "failureKind": null,
      "failureDetail": null,
      "warningKind": null,
      "warningDetail": null,
      "workflowTypeId": "type-789",
      "counterpartyId": "cp-12345",
      "counterpartyName": "Acme Corporation",
      "analystName": "Jane Analyst",
      "reviewDate": null,
      "userId": "user-123",
      "title": "Portfolio Analysis",
      "jobId": "job-001",
      "isBaseline": false,
      "baselineVerified": null,
      "freezeSourceExecutionId": null,
      "freezeReplayedCount": null,
      "freezeEligibleCount": null,
      "startedAt": "2025-03-25T10:00:05Z",
      "completedAt": "2025-03-25T10:02:20Z",
      "duration": "00:02:15"
    }
  ],
  "@odata.count": 1,
  "@odata.skip": 0,
  "@odata.top": 20
}
```

`failureKind` and `failureDetail` describe an execution that ended `Failed`: the kind is one of the failure kinds the [UserData reference](../database/user-data-database.md#workflowexecutions) lists, and the detail is the human-readable explanation naming the block and its error, or the unfilled document class, truncated to 2000 characters when written. Both are null on a run that did not fail, and the kind is null on a failure the engine could not classify. Filter for failures with `$filter=workflowState eq 'Failed'`, then read the kind to triage without opening the database.


`warningKind` and `warningDetail` describe a run that completed normally but with something the analyst should see. Both are null on a run with nothing to disclose. Only the full edition sets them: in the open build both are always null.



`baselineVerified` is null in the open build, where no execution is a baseline (`isBaseline` is always `false`).


`freezeSourceExecutionId` is set only on a frozen execution — one started with the [freeze option](workflow-executions.md#freezing-external-fetches), which replayed another execution's external fetches. Filter with `$filter=freezeSourceExecutionId ne null` to list only those. `freezeReplayedCount` and `freezeEligibleCount` are written when any replay run ends — a frozen execution, or in the full edition a regression rerun — and stay null on a non-replay execution.

### Get Report (Execution)

Retrieves a single workflow execution by its execution ID. The response is a `WorkflowExecutionDto` describing the execution itself (state, failure, type, counterparty, variables, documents, timing). The report tree of sections and paragraphs is fetched separately via the `/elements` endpoint below.

```http
GET /api/v{version}/workflow-reports/{id}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |

**Response**

- **200 OK**: Execution retrieved successfully
- **400 Bad Request**: Invalid request format
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: The `X-Tenant-Id` header is missing or names an organization the token does not carry
- **404 Not Found**: No execution with this ID in the caller's organization (`Workflow Execution not found.`); an execution of another organization answers the same way
- **500 Internal Server Error**: Server error

**Response Body**
```json
{
  "id": "exec-456",
  "workflowId": "wf-123",
  "createdAt": "2025-03-25T10:00:00Z",
  "workflowState": "Draft",
  "failureKind": null,
  "failureDetail": null,
  "workflowTypeId": "type-789",
  "workflowTypeName": "Financial Analysis",
  "counterpartyId": "cp-12345",
  "counterpartyName": "Acme Corporation",
  "analystName": "Jane Analyst",
  "reviewDate": null,
  "userId": "user-123",
  "title": "Portfolio Analysis",
  "variables": {},
  "jobId": "job-001",
  "workflowExecutionDocuments": [],
  "excludedDocuments": [
    {
      "fileId": "doc-889",
      "name": "holiday-photo",
      "extension": "jpg",
      "excludedAt": "2025-03-25T10:00:09Z",
      "exclusionReason": "NotExpectedDocument"
    }
  ],
  "variableValues": [],
  "isBaseline": false,
  "baselineVerified": null,
  "freezeSourceExecutionId": null,
  "freezeSourceCaseId": null,
  "freezeReplayedCount": null,
  "freezeEligibleCount": null,
  "startedAt": "2025-03-25T10:00:05Z",
  "completedAt": "2025-03-25T10:02:20Z",
  "duration": "00:02:15",
  "intakeSkippedFiles": null,
  "agentActivity": null,
  "workflowActivity": null,
  "nextWorkflows": []
}
```

`failureKind` and `failureDetail` are the same values the list carries, so a caller polling one execution learns why it failed without listing. A run refused before its first block has no report tree; these two fields are the whole answer.

Fields only this endpoint fills (`WorkflowExecutionDto`):

- `agentActivity` is the live activity of the execution's Agent blocks, one entry per run the process's live feed holds; null once no entry is held. A settled block's record is the [agent-activity digest](workflow-executions.md#run-evidence).
- `workflowActivity` is the plain-language activity of a running classic workflow, from its version's cached activity script; null unless the execution is running and its template version carries a script.
- `nextWorkflows` lists the workflows a finished run leads to: the current workflow of each workflow type that has an input [made by](../../guides/workflows/document-classes.md) this run's workflow type and that the organization can run. A user who chose which report types to see gets only those. Each entry has `workflowId` (the workflow a new run names), `workflowTypeId`, `workflowTypeName`, `creditCost` (null in the open build) and `documents`: the run's documents to attach by id, each with `fileId`, `name`, `extension` and `documentClass`, the class of the next workflow it goes to. The documents are the run's output that the input names, only the workbook where the run made the output as a workbook and in another format too, then the run's inputs whose class key the next workflow also has as an input. A deleted document, a document a stage took out of the run and an earlier version of an output workbook (with its Word copy) are left out, so a workbook Inia changed goes on as its current version only ([List a Workbook's Versions](#list-a-workbooks-versions)), and a workflow whose output is gone from the run is not listed. The list is empty when the run leads nowhere, and null for a run that is not `Draft` or `Confirmed`.
- `intakeSkippedFiles` is filled only on the [submit](submit-workflow-execution.md) response; here it is null, and the durable record is the `Skipped` rows of the execution's logs.


`workflowExecutionDocuments` is the run's input. An entry with `isDeleted: true` is a document deleted after the run read it: the entry keeps the document's name, the file can no longer be opened or downloaded, and the entry leaves the list when the deleted record is purged ([After a delete](documents.md#after-a-delete)). `excludedDocuments` holds the documents the caller sent that a stage took out of the run before processing them; the open build has no such stage, so the list stays empty. Each entry carries `excludedAt` and `exclusionReason`, one of `Unreadable`, `NotExpectedDocument` or `NotNeeded`; a document appears in exactly one of the two lists, so a caller can tell a document that was never sent from one that was sent and dropped. The one exception is an earlier version of an output workbook and its Word copy, which an accepted set of Inia's, an Undo or a restore replaced: it is in neither list, and the workbook's versions read lists it. An output workbook carries `workbookVersion`, the number of its current version, and `workbookVersions`, every version oldest first, each with `number` and `fileId`; both are null for any other document. The same drop is a `Skipped` row in the execution's logs, under the section `Document intake`, with the document id in `replacementTag`. Both document fields are populated on this endpoint only.


> [!WARNING]
> **`variables` keys are re-cased by the serializer**
>
> `variables` is the raw tag → value dictionary the execution ran with, but the API's global `DictionaryKeyPolicy = JsonNamingPolicy.CamelCase` (`ControllerConfiguration.cs`) re-cases its **keys** on serialization — `NetLeverage` comes back as `netLeverage`, `EBITDA2` as `ebitdA2` — so they do not reliably equal the workflow definition's `replacementTag`s. `variableValues` entries (`replacementTag`, `displayName`, `description`, `type`, `displayValue`, `isConfidential`, `isHidden`, `isRequired`) are DTO property **values**, which the policy leaves untouched: `variableValues[].replacementTag` always carries the definition's original casing. Consumers matching `variables` back to variable definitions — e.g. the SPA's "Edit & Re-run" prefill (`restoreDefinitionCasedVariableKeys` in `frontend:src/lib/workflowReRun.ts`) — must recover key casing from it.
>
> A hidden variable's value is left out of both `variables` and `variableValues`, as a confidential variable's value is left out of `variables` and masked in `variableValues`.

### Get Report Sections

Retrieves the report tree for an execution: the ordered `ReportSection` nodes, each containing its ordered `ReportParagraph` leaves. The response is a `ListResponse<ReportSectionDto>` (an OData-style `value` array). This endpoint takes no query parameters.

```http
GET /api/v{version}/workflow-reports/{id}/elements
```

This read, `.../data` and `.../export/{format}` read a report's content, so each answers `403` with the title `Report not available` when the deployment hides it (`IReportContentRule`). A file the report produced is refused the same way by [`GET /api/v1/files/{id}`](files.md#download-errors). The platform's default, `EveryReportContent`, hides no report. The execution read above still answers with its state. The report page shows "Report not available" with the response's `detail`, not its not-found message.


**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |

**Response**

- **200 OK**: Sections retrieved successfully. An execution with no report, or one of another organization, answers `200` with an empty `value` array, not `404` (`ListReportSectionsQueryHandler`)
- **401 Unauthorized**: Authentication required
- **500 Internal Server Error**: Server error

**Response Body**
```json
{
  "value": [
    {
      "id": "section-1",
      "order": 0,
      "title": "Executive Summary",
      "layout": null,
      "excludeFromWordExport": false,
      "paragraphs": [
        {
          "id": "para-1",
          "kind": "Paragraph",
          "order": 0,
          "title": "Overview",
          "subtitle": null,
          "confidence": 0.92,
          "content": "The portfolio demonstrates strong diversification, with net revenue of <fact id=\"c1\">$4.2B in FY2024</fact> and no single holding above <fact id=\"c2\">8.5%</fact> of assets.",
          "baseSha256": "3f1c0b6e0d2a4c8e9b7f5a1d2c3e4f5061728394a5b6c7d8e9f0a1b2c3d4e5f6",
          "replacementTag": "{{summary}}",
          "chartPayload": null,
          "tablePayload": null,
          "sources": ["Annual Report 2024"],
          "citations": [
            {
              "id": "c1",
              "isNumerical": true,
              "sources": [
                {
                  "type": "Document",
                  "citedText": "Net revenue rose to $4.2B in FY2024.",
                  "pageId": "page-18-id",
                  "pageNumber": 18,
                  "documentName": "Annual Report 2024.pdf"
                }
              ]
            },
            {
              "id": "c2",
              "isNumerical": true,
              "sources": [
                {
                  "type": "Block",
                  "citedText": "Largest holding: 8.5% of NAV.",
                  "blockId": "block-holdings-table",
                  "blockTitle": "Top Holdings",
                  "upstreamSources": [
                    {
                      "type": "Document",
                      "citedText": "AAPL 8.5%",
                      "pageId": "page-3-id",
                      "pageNumber": 3,
                      "documentName": "Fund Factsheet.pdf"
                    }
                  ]
                }
              ]
            }
          ]
        }
      ]
    }
  ]
}
```

### Get Report Data Outputs

Retrieves the JSON data outputs of an execution: the JSON that each block marked **Send as data** in the [workflow editor](../../guides/workflows/editor-guide.md#7-configure-blocks) produced, returned beside the report rather than inside it. A run returns its report and its data outputs together; the response is a `ListResponse<ReportDataOutputDto>` ordered by name. This endpoint takes no query parameters.

```http
GET /api/v{version}/workflow-reports/{id}/data
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |

**Response**

- **200 OK**: Data outputs retrieved. An execution with no data outputs, with no report, or of another organization, answers `200` with an empty `value` array, not `404` (`ListReportDataOutputsQueryHandler`)
- **401 Unauthorized**: Authentication required
- **500 Internal Server Error**: Server error

**Response Body**

`data` is the block's JSON as a JSON value, not a string, exactly as the block produced it: no `<fact>` markers are written into it. Each entry of `citations` names the value that holds a cited figure by its JSON Pointer ([RFC 6901](https://www.rfc-editor.org/rfc/rfc6901)) in `path`, and the figure as that value writes it in `value`. A text value can hold several cited figures, and one citation `id` can back values on several paths.

```json
{
  "value": [
    {
      "name": "facilities",
      "data": {
        "currency": "NIS",
        "facilities": [
          { "bank": "Example Bank", "limit": 250000, "note": "Overdraft of 250,000 renewed" }
        ]
      },
      "citations": [
        {
          "id": "c0",
          "path": "/facilities/0/limit",
          "value": "250000",
          "isNumerical": true,
          "sources": [
            {
              "type": "Document",
              "citedText": "Overdraft limit 250,000",
              "pageId": "page-4-id",
              "pageNumber": 4,
              "documentName": "Approval letter.pdf"
            }
          ]
        },
        {
          "id": "c0",
          "path": "/facilities/0/note",
          "value": "250,000",
          "isNumerical": true,
          "sources": [ /* the same sources as above */ ]
        }
      ],
      "citedSourcesByBlock": []
    }
  ]
}
```

Data outputs are never edited: an analyst's edits change the report only. The Word and Markdown exports leave them out. How the platform finds the citations is on [Citations Architecture](../../architecture/citations/index.md#citations-in-a-data-output).

### Update Report Section

Updates the editable fields of a report section. Only the section title is editable.

```http
PUT /api/v{version}/workflow-reports/{id}/sections/{sectionId}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |
| `sectionId` | string | The report section ID to update |

**Request Body**
```json
{
  "title": "Updated Executive Summary"
}
```

**Response**

- **204 No Content**: Section updated successfully
- **400 Bad Request**: Invalid update data
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Only from the [tenant checks](index.md#tenant-access-control); these endpoints carry no role gate
- **404 Not Found**: Report section not found
- **500 Internal Server Error**: Server error

### Update Report Paragraph

Updates the editable fields of a report paragraph. A field left out or `null` stays as it is.

Every paragraph write, this one, the paragraph delete, the section delete, Inia's Accept and Undo, and a restore from History, goes through one writer (`ReportParagraphWriter`):

- **Base check.** Inside one transaction the writer locks the paragraph's row, reads it again and compares the hash of its `content` with `baseSha256`. When they differ, someone changed the paragraph after the client read it: the write is refused with `409` and writes nothing. A second writer that read the same text waits for the first, then reads the first's text and is refused. Without `baseSha256` the write goes ahead, so an older client still works. The base covers `content` only, so a heading edit sends the same base as a body edit.
- **Removed.** A write to a paragraph that was removed answers `404` with the code `ReportParagraph.Removed`; for an edit its `title` reads "This paragraph was removed, so your edit was not saved. Copy your text before you close the editor." A paragraph whose section or report was removed is not found.
- **HTML check.** `title`, `subtitle` and `content` are stored as the web app's report viewer shows them, so no visible character is lost (`ReportHtml.Clean`, after the length and nesting checks and before the row is locked). Every tag outside the report allowlist is escaped and stored as text, as the viewer already shows it: `<sup>`, `<Company name>`, an autolink `<https://...>`, and `<script>`, `<iframe>` or `<select>` too. So is a `<` left open at the end, as in `"rated <BBB- were excluded"`. HtmlSanitizer then drops what the viewer drops: comments, event attributes and `srcset`, a style that names a resource, an image address that is neither relative to the app nor an inline `data:image/` picture, and a link address other than http, https, mailto, tel or a relative path. When it drops nothing, the text is stored as sent, with only those tags escaped, so Markdown keeps its form. Nesting counts the allowlisted tags a browser keeps open, so text nested more than 512 deep answers `400`.
- **Citations.** A numerical citation whose `<fact id>` marker is no longer in `content` is dropped; broad citations stay. The revision records each citation it dropped, so an Undo or a restore whose text brings the marker back brings the citation back too.
- **Revision.** Each write appends one `ReportParagraphRevision` with the title, subtitle and content before and after, in the same transaction ([UserData database](../database/user-data-database.md)).

```http
PUT /api/v{version}/workflow-reports/{id}/paragraphs/{paragraphId}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |
| `paragraphId` | string | The report paragraph ID to update |

**Request Body**
```json
{
  "title": "Overview",
  "subtitle": "Q1 2025",
  "confidence": 0.95,
  "content": "Revised paragraph body.",
  "baseSha256": "3f1c0b6e0d2a4c8e9b7f5a1d2c3e4f5061728394a5b6c7d8e9f0a1b2c3d4e5f6"
}
```

**Response**

- **204 No Content**: Paragraph updated successfully
- **400 Bad Request**: Invalid update data, a field longer than 2,000,000 characters (`ReportParagraph.TooLong`), or tags nested more than 512 deep (`ReportParagraph.TooDeep`)
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Only from the [tenant checks](index.md#tenant-access-control); these endpoints carry no role gate
- **404 Not Found**: Report paragraph not found ("This paragraph was not found in the report. Open the report again to see its paragraphs."), or removed (`ReportParagraph.Removed`)
- **409 Conflict**: The paragraph changed after the base the request names; nothing was written. The body's `code` is `ReportParagraph.Changed` and its `title` reads "This paragraph changed after you opened it, so your edit was not saved. Save again to replace the newer text, or cancel to read it first." The body also carries `baseSha256`, the paragraph's current base, so a client that chooses to replace the newer text can send it.
- **500 Internal Server Error**: Server error

### Delete Report Section

Removes a section and all of its paragraphs from the report, through the paragraph writer and under its row locks. Each paragraph gets a delete revision before it is deleted softly.

```http
DELETE /api/v{version}/workflow-reports/{id}/sections/{sectionId}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |
| `sectionId` | string | The report section ID to delete |

**Response**

- **204 No Content**: Section deleted successfully
- **400 Bad Request**: Invalid request
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Only from the [tenant checks](index.md#tenant-access-control); these endpoints carry no role gate
- **404 Not Found**: Report section not found
- **500 Internal Server Error**: Server error

### Delete Report Paragraph

Removes a single paragraph from the report. The writer records a delete revision with the paragraph's last title, subtitle and content, then deletes the paragraph softly. The revisions stay after the soft-delete cleanup removes the paragraph, and go with the report.

```http
DELETE /api/v{version}/workflow-reports/{id}/paragraphs/{paragraphId}?baseSha256={base}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |
| `paragraphId` | string | The report paragraph ID to delete |
| `baseSha256` | string? (query) | The paragraph's base from the report read. When set, the delete is refused if the content changed since |

**Response**

- **204 No Content**: Paragraph deleted successfully
- **400 Bad Request**: Invalid request
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Only from the [tenant checks](index.md#tenant-access-control); these endpoints carry no role gate
- **404 Not Found**: Report paragraph not found, or already removed (`ReportParagraph.Removed`, "This paragraph was already removed. Open the report again to see its paragraphs.")
- **409 Conflict**: The paragraph changed after the base the request names; nothing was deleted. The `title` reads "This paragraph changed after you opened it, so it was not removed. Read the newer text, then remove it again if you still want to."
- **500 Internal Server Error**: Server error

### List a Paragraph's Versions

```http
GET /api/v{version}/workflow-reports/{id}/paragraphs/{paragraphId}/versions
```

The paragraph's **History**: every version of its text, newest first. Version 1 is the text before
the first recorded write, and each write that changed the text adds the next version: a hand edit, an accepted set of
Inia's, the Undo of one, or a restore from History. A heading edit and a delete change no text and
add no version. Revisions are only ever appended, so a version keeps its number.

| Field | Description |
|---|---|
| `number` | The version's number |
| `kind` | `original` or `earliest` for version 1, then `hand`, `accept`, `undo` or `restore` |
| `by` | The name of the user who made it; `null` for version 1 or a user no longer found |
| `at` | When it was made (UTC); for version 1, when the run wrote the paragraph |
| `content` | The paragraph's text in this version |
| `request` | For `accept`, the analyst's request to Inia that led to the set |
| `restoredVersion` | For `restore`, the number of the version it made current |
| `figureNotice` | For `restore`, one sentence naming the places that still show a figure the restore replaced; `null` when none does or for any other kind |
| `current` | `true` for the newest version, the paragraph's current text |

Version 1 is `original`, the run's text, only when the paragraph was written after its
organization's first revision: every write since then is recorded. A paragraph written before that
may hold a hand edit made before revisions were kept, so its version 1 is `earliest`, the earliest
text kept, shown as "Earliest kept text".

**Response**: **200** with the list; **403** when the report's content is hidden; **404** when the
paragraph is not in this report and run of the caller's organization.

### Restore a Paragraph Version

```http
POST /api/v{version}/workflow-reports/{id}/paragraphs/{paragraphId}/versions/{number}/restore
```

```json
{ "baseSha256": "3f1c0b6e0d2a4c8e9b7f5a1d2c3e4f5061728394a5b6c7d8e9f0a1b2c3d4e5f6" }
```

The body is optional: an empty body, or `{}`, restores without the base check.

Makes version `number` the paragraph's text through the paragraph writer, with a revision of
origin restore that names the version, and answers **204**. The text goes back exactly as that
version had it, a numerical citation whose marker it brings back comes back, and the restore
becomes the newest version, so nothing is lost. An open set of Inia's that changes the paragraph
goes stale with `staleReason` `restore`. Restoring the text the paragraph already has writes nothing
and answers 204. `baseSha256` is optional and works as for [Update Report Paragraph](#update-report-paragraph).
Who may call it is as for a hand edit: any analyst of the organization.

| Status | Code | When |
|---|---|---|
| 400 | | `number` is below 1 ("There is no version 0 of a paragraph. Open History again and choose a version from its list.") |
| 403 | | The report's content is hidden |
| 404 | | The paragraph is not in this report and run of the caller's organization |
| 404 | `ReportParagraph.Removed` | The paragraph was removed ("This paragraph was removed, so nothing was restored. Open the report again to see its paragraphs.") |
| 404 | `ReportParagraph.VersionNotFound` | No such version ("This version is not in the paragraph's history. Open History again to see its versions.") |
| 409 | `ReportParagraph.Changed` | The text changed after the base sent ("This paragraph changed after you opened its history, so nothing was restored. Read the newest version, then restore again if you still want to."); the body carries the current `baseSha256` |

### List a Workbook's Versions

```http
GET /api/v{version}/workflow-reports/{id}/workbooks/{fileId}/versions
```

Every version of an output workbook of the run, newest first. `fileId` names the workbook by any of
its versions' files. Version 1 is the workbook the run made, and each accepted set of Inia's that
changed it, each Undo of one and each restore adds the next version
([Workbook versions](../../features/report-agent.md#workbook-versions)). No version is ever deleted. The
newest is the current version: the only one the run's documents, the report's document lists and
`nextWorkflows` hold.

| Field | Description |
|---|---|
| `number` | The version's number |
| `kind` | `original` for version 1, then `accept`, `undo` or `restore` |
| `by` | The name of the user who made it; `null` for version 1 or a user no longer found |
| `at` | When it was made (UTC); for version 1, when the run stored the workbook |
| `fileId` | The version's file, which `GET /api/v1/files/{fileId}` downloads |
| `wordFileId` | The version's Word copy, which the same route downloads; `null` when the run made none |
| `request` | For `accept`, the analyst's request to Inia that led to the set |
| `explanation` | For `accept`, Inia's explanation of the workbook change |
| `restoredVersion` | For `restore`, the number of the version it made current |
| `cells[]` | The input cells this version changed from the version before: `cell`, `oldValue`, `oldFormula`, `newValue`, `newFormula`, and, null for a version made before the platform kept them, `oldShown` and `newShown` (the values as the cell shows them, such as `2%`), `row` (the label of its row) and `column` (the heading of its column); empty for version 1 |
| `current` | `true` for the newest version |

**Response**: **200** with the list; **403** when the report's content is hidden; **404**
(`ReportWorkbook.NotFound`) when the file is not an output workbook of this run of the caller's
organization.

### Preview a Workbook Change

```http
GET /api/v{version}/workflow-reports/{id}/workbooks/{fileId}/preview?changedFileId={changedFileId}
```

What differs between two files of an output workbook, as its sheets show it. `fileId` is the file
before: a version of the workbook. `changedFileId` is the file after: the file Inia proposed for
that version (`pendingDocumentId`), or another version of the same workbook. The answer is a
read-only window of each sheet that differs, with the values as the cells of the later file show
them. The files are read on each call, and nothing is stored.

| Field | Description |
|---|---|
| `sheets[]` | Every worksheet in the workbook's order: `name`, `hidden`, `rightToLeft`, `edited` and `moved` (how many input cells differ and how many formula results the change moved, on the whole sheet), `unknown` (how many formula results may have moved or not, because the earlier file stores no result for them and no check lists every result that moved), `frozenRows` and `frozenColumns` (how many of the window's first rows and columns the workbook freezes), `columns[]`, `rows[]`, `merges[]` (such as `A1:D1`), `rowGaps[]` and `columnGaps[]`. A sheet with no difference has no rows, unless the draft lists a cell on it as one of its `keptCells` |
| `sheets[].columns[]` | `index` (1 is column A), `width` in characters, and `hidden` |
| `sheets[].rows[]` | `index`, `hidden`, and `cells[]`, the cells that hold something or have a look of their own |
| `sheets[].rows[].cells[]` | `column`, `shown` (the value as the cell shows it; absent for an empty cell and for a formula with no stored result), `formula` without its equals sign, `mark` (`edited` for an input that differs, `moved` for the same formula with another result: see [below](#which-results-are-marked)), `wasShown` and, on an edited cell, `wasFormula` (the value and the formula before), `isNumber`, and `style`, the place of its look in `styles` |
| `sheets[].rowGaps[]`, `sheets[].columnGaps[]` | The rows or columns left out: `first`, `last`, `edited` and `moved` (what differs on them), and `hidden` when the workbook itself hides all of them |
| `styles[]` | `bold`, `fill` (`#RRGGBB`), `align`, `wrap`, `indent`, `lineAbove`, `lineBelow`. Conditional formats are not read |

A cell or a style leaves out each property that has no value. The window holds the changed cells
first, then the results the draft lists as `keyResults` and the first ten cells it lists as
`keptCells`, with the rows and columns beside them, the headings and the row labels. It is bounded:
80 rows and 30 columns a sheet, hidden ones included, 10 sheets with rows, 1,000 characters in a cell,
and 1,000,000 characters of values and formulas in all, the earlier ones included. A sheet that reaches
the last bound ends there, and `rowGaps[]` counts what the rest holds. A sheet past a bound has no rows,
and still carries its counts.

#### Which Results Are Marked

The check of the draft that proposed `changedFileId` from `fileId` decides, before the draft is accepted
and after. When the platform recalculated that file and the check lists every result that moved, only
those results are `moved`. A result that the two files store differently for another reason, such as the
days since today's date, has no mark. When the check did not recalculate the file or listed only part of
the results, every result the two files store differently is `moved`. The same holds for two versions
that no single draft leads between, such as the first and the third, or a version and the one an Undo
made.

`wasShown` is the value before that the check gives, which is the one the draft lists in `cells[]` and
`movedResults[]`, and not an out-of-date result the earlier file stores. For a cell the check does not
list it is the stored value. A result the earlier file stores no value for, and that the check does not
list, has no mark. `unknown` counts such results when the check does not list every result that moved. When
it does, they did not move, or the recalculation could not calculate them and the draft names them in
`keptCells`, and `unknown` is 0.

A preview reads both files in full, so one container prepares
`PlatformSettings:ReportAgent:MaxWorkbookPreviewsAtOnce` of them at once, 2 unless set otherwise. A
request over that waits up to 15 seconds, then gets the 503 below. The platform keeps no preview: the web
app keeps each answer while its page is open.

| Status | Code | When |
|---|---|---|
| 400 | validation | `changedFileId` is missing or is the same file as `fileId` ("A preview compares two files of one workbook. Name another file than the first.") |
| 403 | | The report's content is hidden |
| 404 | `ReportWorkbook.NotFound` | `fileId` is not an output workbook of this run of the caller's organization, or `changedFileId` is neither a version of it nor a file proposed for it ("This workbook is not an output of the report. Open the report again to see its workbooks.") |
| 409 | `ReportWorkbook.NoPreview` | A file cannot be read as a workbook ("The platform could not read the workbook to show a preview of it. Download the workbook and open it in Excel.") |
| 503 | `ReportWorkbook.PreviewBusy` | Other previews took every place for 15 seconds ("The platform is preparing as many workbook previews as it can at once. Try again in a few seconds."). `Retry-After` is 5 |

### Restore a Workbook Version

```http
POST /api/v{version}/workflow-reports/{id}/workbooks/{fileId}/versions/{number}/restore
```

```json
{ "currentVersion": 3 }
```

The body is optional: an empty body, or `{}`, restores without the check.

Makes version `number` the workbook's next version and answers **204**. In one transaction the
current version and its Word copy leave the run's documents with the reason `ReplacedByEdit`, and
the restored version's own file and Word copy come back, so the next workflows take only the
restored file. No file is copied and nothing is deleted. An open set of Inia's that changes the
workbook goes stale with `staleReason` `restore`. Restoring the current version writes nothing and
answers 204. `currentVersion`, the version the analyst saw as current, refuses the restore when the
workbook got a newer version since. Who may call it: any analyst of the organization.

| Status | Code | When |
|---|---|---|
| 400 | validation | `number` is below 1 ("There is no version 0 of a workbook. Open its versions again and choose a version from the list.") |
| 403 | | The report's content is hidden |
| 404 | `ReportWorkbook.NotFound` | The file is not an output workbook of this run of the caller's organization ("This workbook is not an output of the report. Open the report again to see its workbooks.") |
| 404 | `ReportWorkbook.VersionNotFound` | No such version ("This version is not among the workbook's versions. Open its versions again to see them.") |
| 409 | `ReportWorkbook.Changed` | The workbook got a newer version than `currentVersion` ("The workbook changed after you opened its versions, so nothing was restored. Open its versions again, then restore if you still want to."), or the version's file was deleted ("This version of the workbook can no longer be opened, so nothing was restored. Choose another version.") |

### Export Report

Exports a report as one file. The export is **synchronous** — the file is generated and streamed directly in the response body with a `Content-Disposition` attachment header. The route accepts the `ExportFormat` enum (`Word`, `Pdf`, `Markdown`, in any letter case). A format exports when the build registers a writer for it. Both builds register `Word` (`.docx`) and `Markdown` (`.md`): the open build writes Word with Open XML SDK, the paid build with Aspose. Any other format, such as `Pdf`, returns 400 with `There is no Pdf export.` There are no export query parameters.

```http
GET /api/v{version}/workflow-reports/{id}/export/{format}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |
| `format` | string | Export format — `Word` (`.docx`) or `Markdown` (`.md`) |

**Response**

- **200 OK**: Export successful (the `.docx` or `.md` file is streamed)
- **400 Bad Request**: A `format` that is not an `ExportFormat` name, or one the build has no writer for (`There is no Pdf export.`)
- **401 Unauthorized**: Authentication required
- **404 Not Found**: No execution with this ID, or it belongs to another organization (`Workflow execution not found.`)
- **500 Internal Server Error**: `Error exporting workflow output: <the exception's message>` when the writer fails (the `ExportService.ExportByIdAsync` catch), or `An error occurred while exporting the workflow execution.` for any other failure in the handler

A successful export is served as `application/vnd.openxmlformats-officedocument.wordprocessingml.document` for Word or `text/markdown; charset=utf-8` for Markdown, with a `Content-Disposition: attachment` header that names the file, for example `Portfolio Analysis - Acme Corporation - 2025-03-25.docx`.

The file name joins the execution's title (else its workflow type's name, else `Report`), the counterparty's name when the run has one, and the export date in UTC, with ` - ` between them, and ends with the format's extension once (`ExportWorkflowExecutionCommandHandler.GenerateFileNameAsync`).

### Delete Report

Deletes the report for an execution, including all of its sections and paragraphs.

```http
DELETE /api/v{version}/workflow-reports/{id}
```

**Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `id` | string | The workflow execution ID |

**Response**

- **204 No Content**: Report deleted successfully
- **400 Bad Request**: Invalid request
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Only from the [tenant checks](index.md#tenant-access-control); these endpoints carry no role gate
- **404 Not Found**: `Workflow Report not found.`
- **500 Internal Server Error**: Server error

### Get Report Cost

#### `GET /api/v1/workflow-reports/{id}/cost`

What one run cost, read from its stored usage rows. A row belongs to the run when it carries the
execution id, or when it belongs to a block of the run's executed workflow (a row whose execution
stamp is missing still counts for its block). Rows of another organization never count.

Access is decided in the handler, not by a role attribute: a `SuperAdmin` reads any report in the
organization, and the organization's service user reads a report it started, so a scripted test
run can report its own cost. Every other caller, `Operator` and `Admin` included, gets 403. A
report in another organization answers 404.

Response (`ExecutionCostDto`):

| Field | Meaning |
|---|---|
| `executionId` | The execution the figures are for |
| `totalCost` | Sum of every row, in US dollars |
| `usageRecordCount` | Rows the figures come from |
| `unpricedRecordCount` | Rows that recorded $0 because no price matched; agent rows never count here |
| `blocks[]` | One line per block, most expensive first: `blockId`, `name`, `replacementTag`, `blockType`, `models[]`, `calls`, `inputTokens`, `outputTokens` (reasoning included), `cacheReadTokens`, `cacheWriteTokens`, `cost` |
| `other[]` | One line per usage type for rows that belong to no block, such as OCR transcription or page overviews, most expensive first; `name` is the usage type |

An Agent block's line sums its token rows, which carry the tokens at list price, and its spend row,
which carries only what no pricing row covered (a run from an earlier release carries its whole cost on
the spend row and zero on the token rows). Agent rows never count toward `unpricedRecordCount`. The report page shows this behind **Run cost** in the
Actions menu, to super admins only.

## Report Feedback

A reader leaves feedback on a report; the item is kept with the execution and belongs to the report as a whole, with no link to an output element, a block or a `StableBlockId`. The feature and its rules are on the [Report Feedback](../../features/report-feedback.md) page; this section is the wire contract. Every item is a `ReportFeedbackDto`:

| Field | Type | Description |
|-------|------|-------------|
| `id` | string | Item identifier |
| `workflowExecutionId` | string | The report (execution) the item belongs to |
| `workflowTypeId` | string? | The workflow type the execution ran |
| `quotedText` | string? | The text the reader had selected in the report, when any |
| `category` | enum | `WrongFigure`, `MissingInformation`, `WrongClassification`, `WordingOrStyle`, `NotRelevant` |
| `comment` | string | The reader's comment |
| `authorUserId` | string | Who recorded the item |
| `authorDisplayName` | string | The author's display name; the user id when no user row matches |
| `status` | enum | `Open`, `Addressed`, `Dismissed` |
| `dismissReason` | string? | Present only while `status` is `Dismissed` |
| `statusChangedByUserId` | string? | The editor who last set `status`; null while the item is as the reader left it |
| `addressedInVersionId` | string? | The workflow version whose save carried the [editor agent](../../features/editor-agent.md#saving)'s fix; null unless that save marked the item `Addressed` |
| `createdAt` | datetime | UTC |
| `updatedAt` | datetime? | UTC |
| `organizationId` | string? | Populated only on the cross-organization read below; null on the per-report reads |

### Leave Feedback

Any authenticated reader of the report. `quotedText` is the reader's own selection and is stored as plain text; nothing is validated against the report's content. `comment` is required and both texts hold at most 4000 characters (`ReportFeedbackItem`). A body without `category` deserializes to `WrongFigure`, the enum's first member; only an unknown category name is refused.

```http
POST /api/v{version}/workflow-reports/{reportId}/feedback
```

**Request Body**
```json
{
  "quotedText": "$4.2B in FY2024",
  "category": "WrongFigure",
  "comment": "The filing says $4.5B."
}
```

**Response**

- **201 Created**: The item, as a `ReportFeedbackDto`
- **400 Bad Request**: Unknown category, empty comment, or a field over its length limit
- **401 Unauthorized**: Authentication required
- **404 Not Found**: Execution not found in the caller's organization
- **500 Internal Server Error**: Server error

### List a Report's Feedback

Org-scoped: returns the caller's organization's items on the report, oldest first, as a `ListResponse<ReportFeedbackDto>` (`value` array). `organizationId` is null on every item.

```http
GET /api/v{version}/workflow-reports/{reportId}/feedback
```

**Response**

- **200 OK**: Items retrieved
- **400 Bad Request**: Invalid request
- **401 Unauthorized**: Authentication required
- **500 Internal Server Error**: Server error

### Set a Feedback Item's Status

`WorkflowEditor` or `SuperAdmin` only (`Roles.EDITOR_ROLES`). `dismissReason` (at most 500 characters) is required when `status` is `Dismissed` and ignored otherwise; moving an item out of `Dismissed` clears the stored reason. The item must belong to the named report in the caller's organization.

```http
PATCH /api/v{version}/workflow-reports/{reportId}/feedback/{feedbackId}/status
```

**Request Body**
```json
{
  "status": "Dismissed",
  "dismissReason": "Figure matches the filing."
}
```

**Response**

- **200 OK**: The updated item
- **400 Bad Request**: Unknown status, or a dismissal without a reason
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Caller does not hold an editor role
- **404 Not Found**: Item not found in the caller's organization
- **500 Internal Server Error**: Server error

### Delete a Feedback Item

Any authenticated reader of the report, whatever the item's status. The delete is permanent: the row is removed, not soft-deleted. It is org-scoped like the list: the item must belong to the named report in the caller's organization, so another organization's item answers 404 and stays. A SuperAdmin is scoped the same way here; the cross-organization read below has no delete beside it.

```http
DELETE /api/v{version}/workflow-reports/{reportId}/feedback/{feedbackId}
```

**Response**

- **204 No Content**: Item deleted
- **400 Bad Request**: Invalid request
- **401 Unauthorized**: Authentication required
- **404 Not Found**: Item not found on the report in the caller's organization
- **500 Internal Server Error**: Server error

### List a Workflow Type's Feedback Across Organizations

`SuperAdmin` only, checked twice: the controller carries `Roles.SUPER_ADMIN`, and `ListWorkflowTypeFeedbackQueryHandler` answers 403 unless the controller marked the caller as a SuperAdmin. `WorkflowEditor` is excluded because an organization Admin can grant it within its own organization. This is the one feedback read that crosses the tenant boundary, by design (see the [multi-tenant page](../../architecture/multi-tenant/index.md#shared-vs-tenant-isolated-data)): it returns every organization's items on the workflow type, newest first, and each item carries its `organizationId`. Paged by keyset cursor: pass the previous page's `nextCursor` back as `cursor`; a cursor the endpoint did not issue is refused.

```http
GET /api/v{version}/workflow-types/{workflowTypeId}/feedback
```

**Query Parameters**

| Parameter | Type | Description |
|-----------|------|-------------|
| `status` | string | Optional filter: `Open`, `Addressed` or `Dismissed` |
| `take` | integer | Page size, default 50, at most 200 |
| `cursor` | string | The previous page's `nextCursor`; omit for the first page |

**Response**

- **200 OK**: `{ "items": [ReportFeedbackDto], "hasMore": bool, "nextCursor": string? }`
- **400 Bad Request**: Invalid `take`, `status` or `cursor`
- **401 Unauthorized**: Authentication required
- **403 Forbidden**: Caller is not a SuperAdmin
- **500 Internal Server Error**: Server error

## Inia

Inia answers questions about a completed report and proposes changes to its paragraphs: the
feature, what a message stages and what Inia never sees are on [Inia on a Report](../../features/report-agent.md).
These seven routes are its API. Each
carries the report-content gate of the other report routes, answers 404 for a report of another
organization, and carries no role gate: anyone who may read the report may ask. Every conversation
is its analyst's own, and an analyst may hold several about one report and continue any of them:
each route acts only on the caller's conversations about the report, and another user's
conversation or message answers 404, an admin's request included. A route logs the organization,
user, run and conversation ids, never a message or an answer.

### List the Caller's Conversations

#### `GET /api/v1/workflow-reports/{id}/conversations`

The caller's conversations about the report, newest first, each as
`ReportAgentConversationSummaryDto`: `id`, `firstMessage` (its first 200 characters; null before its first message),
`messageCount`, `startedAt`, and `answering`, whether a message of it waits or runs. Empty before
the caller's first conversation.

### Start a New Conversation

#### `POST /api/v1/workflow-reports/{id}/conversations`

Opens a new, empty conversation for the caller and answers **201** with its summary. When their
newest conversation has no message yet, it answers with that one instead. Every conversation the
caller already holds stays, and they can go back to it and continue it. A message of any of the
caller's conversations about the report that waits or runs refuses it with 409
(`AgentConversation.StillAnswering`): wait for the answer or stop it first.

### Send a Message

#### `POST /api/v1/workflow-reports/{id}/conversations/{conversationId}/messages`

Records the message as the next turn of the named conversation, one of the caller's about the
report, and answers **202 Accepted** with the message as `ReportAgentTurnDto` (below). The answer
arrives on the conversation route. Sending to an older conversation continues it.

```json
{
  "message": "Where does the net capital figure come from?",
  "place": { "paragraphId": "6f1c...", "quote": "$421.6m" },
  "proposalSetId": null
}
```

| Field | Meaning |
|---|---|
| `message` | Required, at most 8,000 characters |
| `place` | Optional: the place the message points at. Either `paragraphId`, a paragraph of this report, or `documentId` with `page`, a page of one of this run's documents, numbered as the file numbers it (the page a citation names); and `quote`, the words or figure selected there, at most 2,000 characters |
| `proposalSetId` | Optional: the conversation's open draft of Inia's changes. A message joins the open draft whether or not it names it; a named set that is not the open draft is refused. The web app does not send it |

Refusals, as problem details with the code:

| Status | Code | When |
|---|---|---|
| 400 | validation | The message is empty or too long, or the place names both or neither of a paragraph and a document, a document without a page, or no selected text |
| 400 | `ReportAgent.ParagraphNotFound`, `ReportAgent.DocumentNotFound`, `ReportAgent.PageNotFound` | The place is not this report's paragraph, not this run's document (or one hidden from the report's outputs), or not a page of the document |
| 400 | `ReportAgent.ProposalSetNotOpen` | `proposalSetId` is not the conversation's open draft: it was accepted, discarded or went stale, or it belongs to another conversation |
| 403 | `ReportAgent.Off` | Inia is not switched on (`ReportAgent:Enabled` and `AgentRuntime:Enabled`) |
| 404 | `ReportAgent.ReportNotFound` | No report of this run in the caller's organization |
| 404 | `AgentConversation.NotFound` | The conversation is not one of the caller's about this report |
| 409 | `ReportAgent.RunNotCompleted` | The run has not completed (`Draft` or `Confirmed`) |
| 409 | `AgentConversation.AlreadyRunning` | A message of any of the caller's conversations about this report waits or runs: one analyst runs one message at a time on a report, also across servers. The message reads "Inia is still answering your message in this or another of your conversations on this report. Wait for its answer or stop it, then send this one." Another analyst's message on the same report does not block it |
| 409 | `ReportAgent.DailySpendCapReached`, `ReportAgent.MonthlySpendCapReached` | The organization's Inia spend today or this month, counting each waiting or running message at its ceiling, leaves no room for one more; the message says when the cap resets ([spending caps](../../features/report-agent.md#spending-caps)) |

A message over the deployment's running cap is accepted and waits; it is never refused for it.

### Get the Conversation

#### `GET /api/v1/workflow-reports/{id}/conversations/{conversationId}`

One of the caller's conversations about the report (`ReportAgentConversationDto`): `id`,
`executionId`, `enabled` (whether Inia takes messages on the deployment) and `turns`, every message
oldest first; empty before its first message. Another user's conversation, or one about another
report, answers 404 (`AgentConversation.NotFound`). The conversation can be read while Inia is off.

Each message (`ReportAgentTurnDto`):

| Field | Meaning |
|---|---|
| `id`, `number` | The message and its place in the conversation, counting from one |
| `message`, `place` | What was asked, and the place it pointed at, named as the analyst sees it (`section` and `subheading`, or `document` and `page`) with the `quote` |
| `status` | `waiting` (for a slot), `running`, `completed`, `failed`, `cancelled`, `stoppedAtCap` (stopped at its spending or time limit, which `reason` names), or `refused` (the model declined the message; `reason` names the pencil beside the paragraph when the message pointed at one) |
| `reason` | Why it did not complete, in plain words with the next step; null when it completed or is in flight |
| `answer` | Inia's answer as Markdown, with no link, image or HTML; null until it completes |
| `citations[]` | Each citation the answer prints: `text` as printed, `quote`, `document` (without the backticks, brackets or bold Inia may put around it; empty for a citation that named only a page and did not resolve), `page`, and the `documentId`, `pageId` and `pageNumber` it resolved to, null when the quoted line is on no page of the run |
| `step` | What Inia is doing now, or did last, in plain words, such as "Reading FOCUS Part II.pdf, page 14"; the last of `steps` |
| `steps[]` | What Inia did, oldest first, in the same plain words: the steps so far while the message runs, all of them once it ends, empty before Inia starts. A step names a document and page, or says "Reading the report" or "Searching the documents"; "Took another look" marks a tool call that failed and was tried again, and "Composed the final answer" the answer's writing. A step never holds a path, a command or what Inia read. While a message runs the steps are refreshed every `PlatformSettings:ReportAgent:LiveStepsIntervalMilliseconds`, one second by default |
| `createdAt`, `completedAt` | When it was sent and when it ended |
| `proposalSet` | The conversation's draft of Inia's changes that this message opened or joined (the one it opened when its joined draft closed while it ran); null while the message waits or runs, and when no draft was open and Inia proposed nothing |

A set (`ReportProposalSetDto`):

| Field | Meaning |
|---|---|
| `id` | The set, for Accept, Discard and Undo |
| `state` | `open`, `accepted`, `discarded`, `stale` or `restored` |
| `staleReason` | Why a stale set can no longer be accepted: `handEdit` (a hand edit or removal of one of its paragraphs), `restore`, `otherSet` (another set that changed one of its paragraphs was accepted), or `paragraphChanged` (an Accept found one of its paragraphs moved from the text the draft first changed); null unless stale |
| `version` | Send it with Accept |
| `summary` | What the set changes in a few words, such as `1 paragraph` |
| `headlineWarning` | A warning Accept must confirm: a moved outcome cell, an outcome cell that could not be confirmed, a moved cell that no changed cell feeds, or a workbook that could not be recalculated ([Headline warnings](../../features/report-agent.md#headline-warnings)); null when there is none |
| `incomplete` | True when a message that wrote one of the changes failed or was stopped, so Accept refuses the set until a later message proposes those changes again |
| `figureNotice` | A short plain text for the analyst: how many places of the report and cells of other workbooks still show a figure the set replaces after Inia's extra rounds, with one old figure, what to do next, and up to three places by name. It stays after Accept. The places where Inia left a long replaced number on purpose follow in a sentence of their own, then a workbook that could not be read. After Undo, the places that still show a figure the Undo replaced. While the set is open or accepted, one more sentence for each workbook that stores figures the [final recalculation](../../features/report-agent.md#the-final-recalculation) could not confirm, with their count and the first cells. Null when there is neither ([Figures a change replaces](../../features/report-agent.md#figures-a-change-replaces)) |
| `items[]` | Each change in report order: `id`, `kind` (`paragraph` or `workbook`), `paragraphId`, `section`, `subheading`, `oldText` (the text when Inia proposed it), `newText`, `explanation`, `sources[]`, one per figure the change adds: `figure`, `fromYou` (the analyst gave it in the conversation), or `document` and `page`, and `workbook`. A workbook change, after the paragraph changes, has an empty `paragraphId`, a null `oldText`, an empty `newText`, and no sources |
| `items[].workbook` | Null on a paragraph change. On a workbook change ([Workbook changes](../../features/report-agent.md#workbook-changes)): `documentId` and `name` (the output workbook), `paragraphIds` (the paragraphs Inia named as quoting it), `checked` (the platform checked Inia's file at the end of a round), `passed`, `recalculated` (the [final recalculation](../../features/report-agent.md#the-final-recalculation) gave a result; false when it was unavailable), `pendingDocumentId` (the checked file, which downloads through `GET /api/v1/files/{pendingDocumentId}`; null until a file passes), `cells[]` (each changed cell: `cell`, `oldValue`, `newValue`, `oldFormula`, `newFormula`, `oldShown` and `newShown`, the values as the cell shows them, such as `18.4%`, null for an empty cell, before a check, and for a change checked before the platform kept them; `row`, the label of the cell's row, such as `Revenue`: the leftmost text before the cell in its row, or the readable text after it when that is an internal key, null when the row has none; and `column`, the heading of its column, such as `FY2026`, null when the sheet gives no clear one; until a check, the cells Inia listed with no values; empty after a check that could not compare the file) `movedResults[]` (the first 200 other formula cells whose result changed, in the same shape, its formula in both formula fields) `movedResultCount` (how many results moved in all; more than the length of `movedResults` when some are not listed), `keyResults[]` (the moved results to read first, in the same shape: the outcome cells the template marks, then the rows whose label names a credit measure, such as debt service cover, a covenant, leverage or a rating, without a cell that shows only a symbol such as an arrow; they are read past the limit of `movedResults`, so one can be in both lists or only here), `beside[]` (up to three filled cells before each empty cell Inia filled, in its row: `cell`, `shown` and `column`) and `keptCells[]` (each cell the recalculation cannot calculate, which keeps the result it stores: `cell`, `value` as the cell shows it, and `calculated`, such as `#NAME?`) and `headline[]` (each line this workbook puts in the set's `headlineWarning`, one warning each, in the same words; empty when it puts none) |

The gate's findings on a set join this model with the check gate.

### Accept a Set

#### `POST /api/v1/workflow-reports/{id}/proposal-sets/{setId}/accept`

```json
{ "version": "f2323578...", "confirmed": false }
```

Only the analyst who sent the request that made the set may accept it; anyone else in the
organization gets 404, as for a set that does not exist. Writes every change of the set, or none,
and answers **204**. In one transaction it locks the set's
paragraphs and then the set, and checks that the set is still open at `version`, that no message that adds to it still waits or runs, that every message that
wrote one of its changes completed, that a headline warning is
confirmed, and that every paragraph still has the text the change was proposed against and the new
text still passes the proposal check. It then writes each paragraph through the paragraph writer.
A workbook change makes the file the platform checked the workbook's next version
([Workbook versions](../../features/report-agent.md#workbook-versions)): the change must have passed its
check, and the workbook must still be at the version the change was proposed against. The checked
file becomes a run document with the replaced version's name, class and **Hide from report
outputs** setting; the replaced version and its Word copy leave the run's documents with the
reason `ReplacedByEdit`; and when the run made a Word copy of the workbook, a new one is made from
the new version, with the organization's footer. The next workflows then take only the new file.
Each write records a revision with the request of the message that last proposed that paragraph,
Inia's explanation, a hash of the set as shown, and each figure's source (an analyst's figure with
that message). When a paragraph no longer has the text the draft first changed, the set goes stale
with `staleReason` `paragraphChanged` as Accept refuses it. Another open set that changes one of the same paragraphs goes
stale. The report, its Word download and its Markdown download hold the new text at once. Accepting
the same version again writes nothing and answers 204. `confirmed` is needed only when the set has a
`headlineWarning`. Every write of a set (a change added, Accept, Discard, Undo, going stale) gives it a new
`version`.

| Status | Code | When |
|---|---|---|
| 400 | validation | No `version` |
| 400 | `ReportProposalSet.NeedsConfirmation` | The set has a headline warning, or a workbook change's own check carries one, and `confirmed` is false |
| 404 | `ReportProposalSet.NotFound` | No such set on this report in the caller's organization, or another analyst sent the request that made it |
| 409 | `ReportProposalSet.Changed` | "The report changed since this was proposed": a paragraph changed (the message names it by section and subheading, and the set goes stale) or was removed, or the set went stale; nothing is written |
| 409 | `ReportProposalSet.Revised` | The set is open but Inia added to it after the analyst opened it (a later message joined the draft): open the conversation again, review, then accept |
| 409 | `ReportProposalSet.Incomplete` | A message that wrote one of the set's changes failed or was stopped: the set stays open, to be discarded or asked again. A later message that proposes the same change again takes it over and clears the block |
| 409 | `ReportProposalSet.InProgress` | A message that adds to the set still waits or runs |
| 409 | `ReportProposalSet.WorkbookNotChecked` | A workbook change did not pass the platform's check, or its checked file is gone: discard the set, or ask Inia again |
| 409 | `ReportWorkbook.Busy` | The set or a workbook changed at the same moment as the Accept, between reading the checked file and the transaction: accept again |
| 500 | | A workbook change's checked file could not be read from the file store: accept again in a moment |
| 500 | `ReportWorkbook.WordCopyFailed` | The Word copy of a changed workbook could not be made from the new version |
| 409 | `ReportProposalSet.Discarded` | The set was discarded |

### Discard a Set

#### `POST /api/v1/workflow-reports/{id}/proposal-sets/{setId}/discard`

Closes an open or stale set without writing the report and answers **204**. Only the analyst who
sent the request that made the set may discard it; anyone else gets 404; discarding it again also
answers 204. A set already accepted answers 409 (`ReportProposalSet.Accepted`); another
organization's set answers 404.

### Undo an Accepted Set

#### `POST /api/v1/workflow-reports/{id}/proposal-sets/{setId}/restore`

Undoes an accepted set and answers **204**. This is **Undo** in the workspace. In one transaction
it locks the set's paragraphs and then the set, checks that every paragraph still holds the text the
Accept wrote, and writes back each paragraph's text from before the Accept through the paragraph
writer, with a revision of origin undo. No revision is deleted. Another open set that changes one
of the same paragraphs goes stale with `staleReason` `restore`. The set moves to `restored`, and the
report and its Word and Markdown downloads hold the old text at once. Only the analyst who sent the
request that made the set may undo it; anyone else gets 404. Undoing a restored set again writes
nothing and answers 204. When another place still states a figure the Undo replaced, the set's
`figureNotice` names it. A numerical citation whose marker the accepted text removed comes back with
the old text. A workbook the set changed gets its version from before the Accept back as its next
version, with that version's own file and Word copy.

| Status | Code | When |
|---|---|---|
| 404 | `ReportProposalSet.NotFound` | No such set on this report in the caller's organization, or another analyst sent the request that made it |
| 409 | `ReportProposalSet.NotAccepted` | The set is open, stale or discarded, so there is nothing to undo |
| 409 | `ReportProposalSet.ChangedAfterAccept` | A paragraph changed after the Accept, or was removed ("was removed after these changes were accepted, so nothing was undone"); the message names it by section and subheading, and nothing is written. Also when a workbook the set changed got a newer version after the Accept, named by its file name |

### Stop a Message

#### `POST /api/v1/workflow-reports/{id}/conversations/{conversationId}/messages/{messageId}/cancel`

Stops one of the caller's own messages that waits or runs, in the named conversation about the
report, and answers **204**. What the message spent so far is recorded. A message that already
ended is left as it is (204). A message that is not one of the caller's in that conversation about
this report answers 404 (`AgentConversation.NotFound`), an admin's request included. One still
starting on another server is stopped by that server as soon as its run has started (204). A server
without an agent runtime answers 409 (`AgentConversation.StartingElsewhere`) for a message that runs
on another server.

## Report Model

A report is a two-level tree. A `WorkflowReport` owns ordered **sections** (`ReportSectionDto`); each section owns ordered **paragraphs** (`ReportParagraphDto`). A paragraph carries a `kind` discriminator that selects which optional payload (chart or table) is populated.

### Report Section (`ReportSectionDto`)

| Field | Type | Description |
|-------|------|-------------|
| `id` | string | Section identifier |
| `order` | integer | Ordinal position within the report |
| `title` | string? | Section title (editable) |
| `layout` | object? | Optional grid layout (`GridLayoutOutputDto`) for the section's paragraphs |
| `excludeFromWordExport` | boolean | `true` when the Word and Markdown exports leave this section out; the app report still shows it. See [Leave out of exports](../../guides/workflows/editor-guide.md#5-configure-sections) |
| `paragraphs` | array | Ordered `ReportParagraphDto` leaves |

### Report Paragraph (`ReportParagraphDto`)

| Field | Type | Description |
|-------|------|-------------|
| `id` | string | Paragraph identifier |
| `kind` | enum | `Paragraph`, `DynamicChart`, `Divider`, or `Table` |
| `order` | integer | Ordinal position within the section |
| `title` | string? | Title (editable) |
| `subtitle` | string? | Subtitle (editable) |
| `confidence` | number? | Confidence score (editable) |
| `content` | string? | Body text (editable) |
| `baseSha256` | string | The paragraph's base: the SHA-256 of `content` in UTF-8, as lowercase hex (of the empty string when `content` is null). Send it back with an edit or a delete |
| `replacementTag` | string? | Tag linking the paragraph back to its source block |
| `chartPayload` | object? | `ChartOutputDto`, populated when `kind` is `DynamicChart` |
| `tablePayload` | object? | `TableOutputDto`, populated when `kind` is `Table` |
| `sources` | array | Plain source labels (strings) shown for the paragraph |
| `citations` | array | Structured `CitationDto` entries linking facts to their provenance |

### `sources` vs `citations`

These two fields answer different questions and are **not** duplicates:

- **`sources`** is a flat list of human-readable strings (e.g. `"Annual Report 2024"`). It is a quick, display-oriented list of where the paragraph drew from, with no structure or link back into the text.
- **`citations`** is the structured provenance model. Each `CitationDto` is keyed by an `id` that matches a `<fact id="...">cited text</fact>` marker inside the paragraph's `content`, and carries one or more typed sources (document page, URL, or upstream block). Only **numerical** facts produce inline `<fact>` markers; broad (non-numerical) citations are still listed in the array but are not linked to a marker in the content.

For the full model — how citations are produced, deduplicated, and traced through block-to-block provenance — see [Citations Architecture](../../architecture/citations/index.md).

### Citation (`CitationDto`)

A single citation links a fact marker in `content` to the sources that support it.

| Field | Type | Description |
|-------|------|-------------|
| `id` | string | Citation identifier; matches the `id` of a `<fact id="...">` marker in `content`. |
| `sources` | array | One or more `CitationSourceDto` entries (see below). |
| `isNumerical` | boolean | `true` when the citation backs a numerical fact (and therefore is linked to an inline `<fact>` marker); `false` for broad citations that appear in the array but are not linked into the content. |

### Citation source (`CitationSourceDto`)

`CitationSourceDto` is polymorphic — the `type` discriminator selects the shape. All variants carry `citedText` (the exact quoted text).

| `type` | Additional fields | Description |
|--------|-------------------|-------------|
| `Document` | `documentId`, `pageId`, `pageNumber`, `filePageNumber`, `documentName?`, `unverified` | A page of an uploaded document. `filePageNumber` is the page of the file, 0 when unknown; a message to Inia points at this page with `documentId` and that page (`pageNumber` when it is 0). |
| `Url` | `url` | A web source. |
| `Block` | `blockId`, `blockTitle?`, `upstreamSources[]` | A previous workflow block; `upstreamSources` carries the full provenance chain back to the original document/URL sources. |

```json
{
  "id": "c1",
  "isNumerical": true,
  "sources": [
    {
      "type": "Document",
      "citedText": "Net revenue rose to $4.2B in FY2024.",
      "documentId": "document-id",
      "pageId": "page-18-id",
      "pageNumber": 18,
      "filePageNumber": 18,
      "documentName": "Annual Report 2024.pdf",
      "unverified": false
    }
  ]
}
```

### Chart payload (`ChartOutputDto`)

Populated on paragraphs whose `kind` is `DynamicChart`.

```json
{
  "outputType": "Chart",
  "chartData": [ /* ChartDataPointDto[] */ ],
  "chartConfig": { /* type, axes, series, display options */ }
}
```

### Table payload (`TableOutputDto`)

Populated on paragraphs whose `kind` is `Table`.

```json
{
  "outputType": "Table",
  "tableName": "Top Holdings",
  "tableConfig": [ /* TableConfigDto[]: column headers, types, formatting */ ],
  "tableData": [
    ["AAPL", "8.5%", "$1.2M"],
    ["MSFT", "7.2%", "$1.0M"]
  ]
}
```

### Data output (`ReportDataOutputDto`)

Returned by [Get Report Data Outputs](#get-report-data-outputs).

| Field | Type | Description |
|-------|------|-------------|
| `name` | string | The name the workflow gives the output, set on the block in the editor. A reading system keys on it |
| `data` | JSON value | The block's JSON as it produced it |
| `citations` | array | `DataOutputCitationDto` entries: the `CitationDto` fields (`id`, `sources`, `isNumerical`) plus `path`, the JSON Pointer of the value that holds the figure, and `value`, the figure as written there |
| `citedSourcesByBlock` | array | For each block a block citation reaches, every page and link that block or its upstream blocks cited, as on a report paragraph |

### Grid layout (`GridLayoutOutputDto`)

A section's optional `layout` arranges its paragraphs in a CSS-grid or sequential layout.

```json
{
  "outputType": "GridLayout",
  "mode": "grid",
  "columns": 2,
  "elements": [
    { "blockOrder": 0, "row": 1, "column": 1, "rowSpan": 1, "columnSpan": 1 },
    { "blockOrder": 1, "row": 1, "column": 2, "rowSpan": 1, "columnSpan": 1 }
  ]
}
```

`blockOrder` matches a paragraph's `order`. `elements` holds the positions of the paragraphs the section shows, so a position whose block put nothing in the report, or whose paragraph an analyst deleted, is not there. A paragraph or chart that shares no row with another shown element gets column 1 and the full width, also when the workflow placed it alone. Two elements share a row when their rows overlap, counting `rowSpan`. The Word export places the section by the same layout, and the stored layout keeps the positions the workflow defined.

## Export Format

Both exports read the same element tree, `WorkflowDocumentAdapter.ToDocumentElement`, so they carry the same sections in the same order, and both remove citation markup with `FactTags.Strip` and keep the cited figures.

### Word Export (`.docx`)

- Generated synchronously by `ExportService.ExportByIdAsync` with the Word writer and streamed directly in the response.
- Renders the report's sections and paragraphs, including chart and table payloads, with Word document formatting.
- Skips every section whose `excludeFromWordExport` is `true`: no heading, no paragraphs, no table-of-contents entry.
- Keeps a link whose address opens on its own: `http`, `https` or `mailto`. A link that could run code, and a relative link such as `/reports/42`, show only their text. A downloaded file has no page of the platform to resolve a relative link against. The Markdown export keeps a relative link.
- Shows Markdown strikethrough (`~~text~~`) as struck-through text.
- Written by `OpenXmlWordReportWriter` in the open build and `AsposeWordReportWriter` in the paid build. `WordReportWriterContract` holds both to the same sections, values, look and schema; each draws a chart as the picture the chart renderer gives, and the open writer draws a table of the chart's data when there is none.


### Markdown Export (`.md`)

- The report's sections in order as Markdown: the report title, a heading per section, and each paragraph's text, lists, links and tables. A table keeps every cell value.
- Each chart as a table of its data (`ChartDataTable`), the table the Word export draws when it cannot draw the chart.
- No pictures and no citations.
- A section left out of exports (`excludeFromWordExport`) is left out.
- Written by the open [Markdown report writer](../../architecture/document-processing/index.md#the-markdown-report-writer).

### The notice at the foot of an export

Before it writes a file, the export asks the open seam `IReportNotice` for the run's organization: a line the file carries at its foot, or none. The platform's default, `NoReportNotice`, gives none, so the file is the one described above.


The seam gives one line of plain text, and the writers carry it through `ReportFileOptions.FooterNotice`:

- **Word**: in the page footer of every page, on its own line above "Page X of Y". The body does not change.
- **Markdown**: at the end, below a `---` rule.

The organization is the run's, which the handler has already checked against the caller's, so a report stored without its organization still gets the line.



Other files a run generates carry no notice: a workbook and a filled Word template are the template author's files, which a later block may read and whose cells, sheets and footers the author owns. A spreadsheet's print footer would show only when it is printed, so it is left out too.

## Report vs Workflow Execution Data

| Aspect | Report (`WorkflowReport` → `ReportSection` → `ReportParagraph`) | Workflow Execution (UserData.Workflow) |
|--------|-------------------------------|----------------------------------------|
| **Purpose** | Business presentation | Technical execution data |
| **Content** | Sections, paragraphs, charts, tables, formatted text | Raw block responses, execution states |
| **Audience** | Business users | Developers, system admins |
| **Format** | Structured section/paragraph tree | Raw JSON data |
| **Storage** | `WorkflowReports` / `ReportSections` / `ReportParagraphs` tables (UserData schema) | Workflows table |
| **API** | Reports API | Workflow Executions API |

## Error Handling

Errors are returned as RFC 7807 problem details via the controller's `Problem()` helper, in the shape every API uses ([Error Handling](index.md#error-handling)). For example, an export of an execution that does not exist:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Workflow execution not found.",
  "status": 404,
  "code": "General.NotFound",
  "traceId": "00-..."
}
```

`GET /workflow-reports` pages through results with the OData `$top`/`$skip` parameters ([OData list conventions](index.md#odata-list-conventions)); there is no separate rate-limiting or response-caching layer on these endpoints.

## Related pages

- [Workflow Executions](workflow-executions.md) — the execution that produces a report; lifecycle and logs.
- [Citations Architecture](../../architecture/citations/index.md) — how `citations[]` provenance is built, deduplicated, and traced across blocks.
- [Submit Workflow Execution](submit-workflow-execution.md) — start an execution that yields a report.
- [Key Terms](../glossary.md) — workflow execution, report, section, and block definitions.
