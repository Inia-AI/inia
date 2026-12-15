---
type: guide
status: current
description: "How to find, read, and export a finished report in IniaAi.Web: the report list and its status labels, the report's sections, tracing a citation to its source page, asking Inia about a report, checking the JSON data a run sends to other systems, and the Actions menu. Read when you open a run's report, wonder what its status means, check a run's data output, or need to export or re-run it."
---

# Reading a Report

**On this page:** Where reports open · Run-status labels · Reading the finished report · Following a citation to its source · Checking the data a run sends to other systems · Downloading and exporting the result · Asking Inia about the report · Done when · Related pages

**For:** anyone who runs a workflow and needs to read the result — a prompt engineer checking their own run, or an analyst working through a finished report. You are not writing code; this page is about the **finished report**: where it opens, how to tell a run is done, how to follow a citation back to the page it came from, and how to download the result.

Reports live in **IniaAi.Web** — the web application your team works in day to day, served at your deployment's web address (`http://localhost:8080` on the [one-command Docker stack](../../getting-started/docker-stack.md#the-stack)). The workflow editor only *authors* the template; every run and its report appears here.

> [!TIP]
> **A few terms used on this page**
>
> - **[Execution](../../reference/glossary.md#workflow-type-vs-workflow-vs-execution)** — one *run* of a workflow against specific documents. A report is what an execution produces; the two words are often used interchangeably here.
> - **[Citation](../../reference/glossary.md#citation)** — a marker in the report text that ties a fact back to its source: a specific document page, a web link, or an earlier step's output.

## Where reports open

Open IniaAi.Web and go to the **Reports** list at `/workflow-reports`. Every run your team has started appears here as a row — unless an administrator has narrowed which report types you see (below) — newest first, with its **report type**, the **company** it is about, who started it, when, and its current **status**. You can filter the list by report type, company, or user.

**Not seeing a report a colleague ran?** An administrator can give each person a shortlist of report types, so your list stays free of report types you never work with. It is a decluttering setting, not a permission — a report outside your shortlist still opens normally from a direct link, and the shortlist never adds anything you couldn't already see. Ask an administrator to adjust yours in [workflow type visibility](../../features/user-management/workflow-type-visibility.md).

The list refreshes itself every few seconds, so a run you just started will move through its statuses without you reloading the page.

**Click any row to open that report** — including a failed one, because the detail page is where you see what went wrong.

## Run-status labels

The status on each row (and the pill at the top of the open report) tells you where the run is. You will see one of these:

| Status | What it means |
|--------|---------------|
| **Queued** | Submitted and waiting for a worker to pick it up. |
| **Processing documents** | Reading and parsing the documents you uploaded. |
| **Processing** | Generating the report — running the blocks and asking the model. |
| **Ready to review** | Finished. The output is ready for you to read and check. |
| **Processed** | A reviewer has marked the report as final. |
| **Failed** | The run hit an error. Open it and check **View Logs** for the reason. |
| **Cancelled** | Someone stopped the run before it finished. |

**Queued**, **Processing documents**, and **Processing** are in-flight — wait for them to settle. **Ready to review** is the one you are usually waiting for: the report is complete and readable. **Processed** is the same report after a reviewer has confirmed it.

## Reading the finished report

Open a **Ready to review** report and you get a structured brief, not a wall of text. It is organised into the **sections** and titled **paragraphs** the workflow author defined — for example "Investment Strategy", "Key Figures", "Risks" — each written from the documents you uploaded. A side navigation lets you jump between sections. Tables and charts a workflow produces render inline.

The header of the open report shows the run's status, the report type, and the **documents** that went into it — both the files you uploaded and any files the run produced. You can preview or download each of those source documents from there.

## Following a citation to its source

This is the part that makes the report auditable: most facts in the text are **clickable citation markers**. A cited phrase is highlighted inline — click it.

- **Click a fact** and a small popover lists its sources. A document source reads as **"Document name – page 4"**; a web source shows the link.
- **Click a document source** in that popover and a **page preview** opens, showing the *actual page of the actual document* the fact was drawn from. That is the proof the number or claim is grounded in your source, not invented.
- **Click a web source** and it opens in a new browser tab.

Some facts are *synthesized* from earlier steps rather than taken directly from a page. Their popover shows **Drawn from**: the pages and web links that the earlier steps cited, with any source that states the fact in bold at the top. A long list shows its first few; **Show all** opens the rest. Click one to open its page preview or link, as above. Under the list, the name of the earlier step and a **Trace sources** action open a slide-over **source-chain panel**, where you walk back through the chain of earlier outputs step by step. Reports created before this list existed show only the step's name and the trace action.

A fact with no traceable source is shown plainly and is not clickable — there is nothing to open.

> [!TIP]
> **If a citation points at the wrong page**
>
> That is a retrieval-tuning problem, not a broken report — the workflow author can adjust which pages the relevant block reads. Walk it back with [Debug a retrieval problem](../end-to-end/debug-retrieval.md).

## Checking the data a run sends to other systems

Some workflows also send **data** to other systems beside the report: a JSON that another system reads through the API ([Get Report Data Outputs](../../reference/api/reports.md#get-report-data-outputs)). Such a report shows a **Data** entry at the end of the section list, with one entry per output under it. Open one to see the JSON itself, indented, as the other system receives it. The browser reads it first, so a number written `250000.00` shows as `250000`, and keys that are whole numbers, such as years, list in ascending order; the API itself returns the JSON unchanged.

- Each cited figure in the JSON is a citation marker, as in the report text: click it to see its sources and open the page preview.
- **Copy JSON** puts the JSON on the clipboard; **Download** saves it as `<name>.json`.
- The data is what the run produced. Editing the report does not change it, and the Word and Markdown exports leave it out.

## Downloading and exporting the result

Open the report and use the **Actions** menu at the top right:

- **Export as DOCX** — downloads the report as a Word document, named for the report, that you can share, edit, or attach. This is the export most people want.
- **Export as Markdown** — downloads the same report as one Markdown (`.md`) file, named the same way: plain text that another tool can read or convert. Each chart becomes a table of its data, and the file holds no pictures and no citation markers ([what the file holds](../../reference/api/reports.md#markdown-export-md)).
- **View Logs** — opens the per-step execution log; the first place to look when a run **Failed** or behaved unexpectedly.
- **Edit & Re-run** — runs the same workflow again, useful after the template or a document changed. When the workflow changed since the original run, it asks you to fill in any new fields first.

A section labelled **Not in exports** beside its heading shows in the app but is left out of both exported files: its author kept it for reading on screen only. If an export fails, the page says so in a message and downloads nothing.

The menu also holds **Cancel run** while the run is still in flight, **Feedback** for [report feedback](../../features/report-feedback.md), and **Delete** once the run has settled.

To save the **source files** themselves rather than the report, use the preview/download controls next to each document in the report header.

## Asking Inia about the report

On a deployment that has Inia switched on, a completed report can be asked about: where a figure comes from, whether a sentence is right, what a document says. Inia answers with page citations from the run's documents and changes nothing. You ask from the report page's Inia workspace; the same questions can also reach Inia through the [API](../../reference/api/reports.md#inia). What Inia reads, what it never sees and how long the conversation is kept are on [Inia on a Report](../../features/report-agent.md).

Where your organization has Inia on, a **Ready to review** or **Processed** report shows a button labelled **Inia** in the bottom right corner. Press it, or **⌘K** (**Ctrl K** on Windows and Linux), and the report becomes a workspace: a slim bar with a **Report** button and the title, the section list, the report and the Inia panel side by side. The panel's box reads "Ask, or tell Inia what to change". Nothing in the report changes until you accept a change.

To ask about one place, select words in the report first and choose **Inia** in the popup that appears beside **Feedback**, or press **⌘K** with the words selected. The panel then shows the place above the box, such as "“$421.6m” in Capital Adequacy · Net capital", and outlines that paragraph. From a citation's source page, **Ask Inia about this** does the same with the figure and the page. Press **Ask about the whole report instead** on the place to drop it.

Type your question in the box and press **Enter** or the round **Send** button at its right (**Shift+Enter** starts a new line). A place you selected shows inside the box above your text, with a button to remove it. Your question shows at once with its place above it. Under it, Inia's steps list as they happen, such as "Reading FOCUS Part II.pdf, page 2", with a timer. While Inia works on your question, **Send** turns into **Stop** in the same spot, and the line above the box says why your next question waits: you ask one question at a time on a report. When the reply arrives the panel shows its start, and the steps fold into a line you can open again. The reply marks each quoted figure with the report's own **[i]** marker: choose it, then the page, to open that page. Before your first question the panel offers example questions; choosing one puts it in the box for you to send. Drag the edge between the report and the panel, or focus it and use the arrow keys, to make the panel wider or narrower. Your conversations with Inia are your own: nobody else sees them, an administrator included, and a colleague can ask about the same report at the same time. **New conversation** at the top of the panel starts afresh, so Inia does not read your other conversations; **Conversations** lists your conversations on this report, and opening one lets you continue it. The panel reopens the conversation you last had open on the report. When Inia cannot take or finish a question, the panel says why and what to do: a refused question goes back in the box, and your newest question that failed offers **Try again**.

### Reviewing changes Inia proposes

When Inia proposes changes for your request, they show in the report itself. Each changed paragraph has a bar on its left: removed words are struck through and added words are underlined. With the workspace closed, the corner button reads "Inia · 3 to review", or "Inia · change 2 of 3 to review" once you have gone to a change; with it open, the bar shows "Change 1 of 3 in the text" with **Previous change** and **Next change**, which step through every change in report order and switch section for you. Each step brings the first changed words of the paragraph to the middle of the screen and outlines them for a moment. When an answer that changes the report arrives, the report goes to the first paragraph that answer changed in the same way, and an answer that changes nothing leaves the report where it is. On a narrow screen, where the panel covers the report, press **Review** to go there. **Edit paragraph** still edits the paragraph's current text.

Everything Inia proposes in a conversation goes into one draft. A later request adds to it, and a new proposal for a paragraph already in it replaces the earlier one. While the draft is open, a bar above the message box reads "Changes to 3 paragraphs" with **Review**, which takes you to the first change in the report, **Accept all** and **Discard**. **Details** in the bar lists each changed paragraph: where it is in the report, which you can press to go there, the figures it changes (the old one struck through, the new one in bold), Inia's reason in its own words, and where each new figure comes from, such as "$412.6m from page 14 of Annual report.pdf" or "4% from you, in this conversation". A paragraph where no figure changes reads "Reworded, no figures changed", and a paragraph that has no heading is named "A paragraph without a heading". When a figure changes, the report's data download keeps the figures from the original run.

After **Review**, the bar above the message box also shows "Change 1 of 3 in the text" with its own **Previous change** and **Next change**, so you can step through every change without leaving the panel; the count at the top of the workspace follows. On a narrow screen each step closes the panel to show you the change, the corner button says which change you are on, and pressing it opens the panel again at the same change. Opening another conversation, or a new draft, starts again at the first change.

**Accept all** writes every change at once, as one version of each paragraph in History: the report and its Word download show the new text, and the newest answer says "Accepted 3 changes." with **Undo**, which puts the earlier text back in one click. **Discard** leaves the report as it was, and Inia knows from then on that you discarded those changes. When a paragraph changes after Inia proposed the set, for example because you edited it by hand, the paragraph shows its current text with "Changed since Inia proposed this." and the reason, the bar goes, and the newest answer offers **Ask Inia to redo** (a new question, which Inia answers at its usual cost) and **Discard** instead of Accept. When Inia stopped before it finished a change, the bar says so and offers **Discard**.

### A paragraph's History

Every text paragraph keeps its earlier versions. Hover over the paragraph, or move to it with the keyboard, and choose **History** in the strip of buttons beside it (it is named for the paragraph, such as "History of Capital Adequacy · Net capital"). The dialog "History of Capital Adequacy · Net capital" says "Every accepted change, hand edit, undo and restore is kept. Restoring adds a new version, so nothing is lost." and lists the versions newest first. Each shows its number and what made it (**Original text**, or **Earliest kept text** on a report older than History, **Edited by hand**, **Accepted from Inia** with your request, **Inia's changes undone**, or **Version 2 restored**), when and who, and its text with the words removed and added since the version before. The newest is marked **Current**.

To go back to an earlier version, press **Restore** on it. The dialog asks "Make version 1 the current text?"; press **Yes, restore version 1** to do it, or **Cancel**. The report shows that text at once and the restore is added on top as the newest version, so the text you had stays in History. A citation the earlier text had comes back with it. Changes Inia proposed for the paragraph and you had not yet accepted can no longer be accepted after a restore. Closing the dialog takes you back to **History**.

**Report**, the panel's close button or **Escape** return you to the report as it was. The workspace stays in the page's address, so a reload or a link you share opens it again. The button does not show while a run is still in flight or after it failed or was cancelled. How the workspace is built: [Inia Workspace](../../architecture/frontend/inia-workspace.md).

> [!NOTE]
> **"Download workflow" is a developer tool**
>
> If you see a **Download workflow** item in the Actions menu, that downloads the raw executed-workflow data for debugging and only appears for operators (`Operator` or `SuperAdmin`). It is not the report — for a shareable result use **Export as DOCX** or **Export as Markdown**.

## Done when

You opened a **Ready to review** report, read the paragraphs under their sub-titles, clicked a fact to confirm it traces back to a real source page, and exported the result as a DOCX or a Markdown file.

## Related pages

- [Build your first workflow](../end-to-end/build-your-first-workflow.md) — produce the report you are now reading.
- [Debug a retrieval problem](../end-to-end/debug-retrieval.md) — when a citation points at the wrong page.
- [Frontend (Vue SPA)](../../architecture/frontend/index.md) — what IniaAi.Web is, for the technically curious.
- [Source Chain, Citations & Tracer (UI)](../../architecture/frontend/source-chain-and-citations.md) — how citations render under the hood.
- [Inia on a Report](../../features/report-agent.md) — asking Inia about a completed report.

