---
type: explanation
status: current
description: "Documents the Inia workspace of the Vue app's report page: when the Inia button shows, how the button, Cmd K or Ctrl K, a text selection or a source page open it, the address parameter that keeps it open, the bar, outline, report and panel layout with its width handle, the place chip, focus and Escape, and the conversation: the example questions, sending, the live steps and timer, Stop, where the thread scrolls, the reply with its reveal, tables and page citations, and every refusal and failure. Read when you change the Inia button, the workspace layout, the selection popup, the page preview's Ask Inia about this or the conversation in the panel."
---

# Inia Workspace (UI)

**On this page:** When the Inia button shows · Opening the workspace · The place chip · Layout · The conversation · Focus, Escape and the address · Related

The Inia workspace is a state of the report page, `WorkflowDetails.vue`, in the Vue app. One corner button labelled **Inia** turns a finished report into a workspace: a slim bar, the section outline, the report and the Inia panel on one surface. The panel holds the report's one conversation with Inia, which everyone who may read the report shares, and a box to send a message. `useIniaWorkspace.ts` holds the workspace's state, its keyboard handling and its address parameter, and `src/lib/iniaWorkspace.ts` holds the pure helpers and the injection key.

## When the Inia button shows

The report page shows the Inia button only when both of these hold:

- The run is **Ready to review** (`Draft`) or **Processed** (`Confirmed`). A queued, processing, running, failed or cancelled run has no button and no shortcut.
- The organization's capability list holds `inia`. `useHasInia()` in `useCapabilities.ts` reads the list on every deployment, through the same tenants query as `useCanAskAi()` and `useListedCapabilities()`, so the button does not depend on a module saying capabilities vary. Without a list the organization holds only the built-in capabilities, and `inia` is not one of them ([Capabilities](../../features/user-management/authorization.md#capabilities)).

`IniaButton.vue` is fixed to the bottom right corner. It reads **Inia** with the Inia mark (`IniaMark.vue`, drawn on `--presence` with the `--presence-ink` token) and one shortcut hint: **⌘K** on Apple platforms, **Ctrl K** elsewhere. The hint is hidden from screen readers, and the button's `aria-keyshortcuts` names the same one key, `Meta+K` or `Control+K`. The button and the workspace's bottom padding sit `--corner-overlay-height` higher than the corner, a CSS variable that is unset in the open build.


## Opening the workspace

Four ways open the workspace, and each moves focus into the panel's box:

- The **Inia** button.
- **Cmd K** on Apple platforms, **Ctrl K** elsewhere, anywhere on the report page; the other platform's key does nothing. The page listens on the window in the capture phase, only while the button would show and while no dialog, menu or listbox is open. With words selected in a paragraph of the report, the shortcut opens with that place; words selected elsewhere, such as in the outline or the panel, open it without one.
- The selection popup. Words selected in a paragraph show a popup: where the workspace can open it offers **Inia** and **Feedback**; where Inia is off it offers **Explore** and **Feedback** as before ([Source Chain & Citations](source-chain-and-citations.md#explore-provenance-questions-in-the-ai-panel)). `WorkflowContent.vue` reaches the page through the `OPEN_INIA_KEY` injection, which carries whether the workspace can open and the function that opens it. A selection outside the report body shows no popup.
- **Ask Inia about this** in the page preview. A citation's popover opens the source page in `PagePreviewDialog.vue`. When the fact sits inside a report body marked `data-inia-ready`, which the report page sets only while the workspace can open, and the citation names the page's document, the dialog offers **Ask Inia about this** under its title, and focus still opens on **Close**. Choosing it closes the dialog and, once its focus handling ends, sends the cancelable window event `inia:ask` with the fact element and the source page: the document's id and name, and the page of the file (`filePageNumber`, or `pageNumber` when the citation knows no file page). The report page takes the hand-over by cancelling the event, opens the workspace with that figure and page as the place, and hides the fact popover. When nothing takes it, the dialog gives focus back to the control that opened it.

## The place chip

A place is the quoted words, the paragraph they sit in and, from a page preview, the source page. The panel shows it as a chip above the box, for example "“$421.6m” in Capital Adequacy · Net capital". `placeWhere()` names the paragraph by its section title and its subheading (`subtitle`), never by a paragraph number; a paragraph without a subheading is named by its section alone. A quote longer than 48 characters is cut with an ellipsis. A place from a page preview ends with the page of the file, as in "“$421.6m” in Capital Adequacy · Net capital, from page 14 of FOCUS report.pdf".

`placeRequest()` turns a place into the `place` a message to Inia carries ([Reports API](../../reference/api/reports.md#inia)): a source page as its `documentId`, its `page` and the `quote`; a selection as its `paragraphId` and the `quote`. The `page` is the page of the file, or the run's page number when the citation knows no file page, the same fallback the API uses when it checks the page against the document's pages.

While a place is set, the box reads "Ask, or say what to change here" and the named paragraph is outlined in `--presence`. The chip's remove button, named "Ask about the whole report instead", clears the place and puts focus back in the box, which then reads "Ask, or tell Inia what to change".

## Layout

With the workspace open the page view takes the class `inia-workspace`:

- The header (title row, Actions, notices and the documents panel) is replaced by `IniaWorkspaceBar.vue`: a **Report** button that closes the workspace, the report's title as the page's one `h1`, and "{report type} · working with Inia", or "Working with Inia" when the report's title is its type's name.
- The outline, the report and the panel share one card that fills the page, and each column scrolls on its own. The main area of the layout stops scrolling while the workspace is open.
- `IniaPanel.vue` is a `section` labelled by its heading "Inia", not a dialog. Its header names the report under the heading (cut with an ellipsis, the full title in its tooltip) beside a close button; then come the conversation, or the empty state before the first message, and the box.
- A handle between the report and the panel sets the panel's width: drag it, or focus it with Tab and press the left arrow to widen the panel and the right arrow to narrow it, by 24 pixels a press, and Home and End for the narrowest and widest. It is a focusable `separator` named "Resize Inia's panel" with `aria-valuenow`, `aria-valuemin` and `aria-valuemax`, and it shows a focus ring. The width stays between 320 and 760 pixels and never takes the last 320 pixels of the report: the handle's range, `aria-valuemax` and **End** stop at the room the report leaves, measured from the card's width less the outline when it shows, so what the handle reports is what is drawn. `useIniaPanelWidth.ts` keeps it in the browser's `localStorage` under `inia-panel-width`, and a browser that blocks storage gets the default of 400 pixels each time.
- Below 1100 pixels wide the outline hides, and the report and the panel share the card. Below 768 pixels the panel covers the report and has no handle, and the report column is `inert` while it does, so its controls take no Tab stop.
- Opening with a place scrolls its paragraph to the middle of the report column; opening without one keeps the paragraph the reader was at in view. Closing puts the main area back at the scroll position it had when the workspace opened.
- **Feedback** chosen from the selection popup while the workspace is open closes the workspace first, without moving focus, so the Feedback panel opens in the report's normal layout and gives focus back to **Actions** when it closes.

## The conversation

`useReportConversation.ts` reads the conversation through the `reportConversation` API module ([Reports API](../../reference/api/reports.md#inia)) and polls it while a message waits or runs ([Real-time Updates & Polling](realtime-and-polling.md#the-inia-conversation)). `IniaTurn.vue` shows one message and its answer. The thread lists the messages oldest first. Each question shows "You", or the name of the person who sent it, and the time it was sent; each answer shows "Inia" and the time it ended.

Where the thread scrolls:

- When it opens with an answered message last, it shows the start of that answer; with a message still working, it shows the bottom.
- A new message, and each new step of the working message, keeps the thread at the bottom while the reader is within 48 pixels of it.
- When the answer arrives, the thread scrolls so the start of the answer is at the top of the panel, not the bottom of the answer.
- A reader who has scrolled up is never moved, except by sending a message themselves.

Before the first message the panel shows "Ask Inia about this report", what Inia does, and three example questions under "Example questions". Choosing one puts its words in the box and focus there; it never sends.

### Sending

Enter sends the box's text with the place; Shift+Enter starts a new line. A row under the box says so, "Enter to send, Shift+Enter for a new line", and is in the box's `aria-describedby`; the **Send** button sits at the right end of that row, inside the box's edge, 32 pixels square. The message shows once, at once, with its place above it and the line "Sending"; the box empties, the place chip clears and focus stays in the box. When the API accepts the message, the panel puts it in the thread from the API's answer and reads the conversation again, so the message shows even when that read fails, and polling starts. A message that has already ended by then is announced like one the poll finds. The box's text, the place and the panel's alert live in the workspace (`useIniaWorkspace`), so closing the panel, or opening **Feedback**, while a message is sent loses none of them. The place above a message is a button: a paragraph place switches to the paragraph's section and scrolls to it (below 768 pixels it closes the workspace first), and a page place opens that page of the document in the page preview, or says "Page 14 of FOCUS Part II.pdf did not open. Open it from the report's sources instead." when the page cannot be found.

While a message of this report waits or runs, the round **Send** button, named "Send", is disabled, and the line "Inia is still working on the last message on this report. Send yours when its answer arrives." shows under the box and is in the button's `aria-describedby`. Enter then sends nothing and the text stays.

### While Inia works

The message's Inia mark breathes (`inia-mark--busy`, a ring in `--presence`), and beside it a timer counts the time since the message was sent ("Working for 14s", "Working for 1m 5s"), with **Stop**. Under it the steps the API returns (`steps`) list as they happen, oldest first: each finished step with a tick, the newest with a pulsing dot and a shimmer, such as "Reading FOCUS Part II.pdf, page 2". Before the first step the one line reads "Waiting to start" while the message waits for a slot, then "Starting". The list is an `ol` named "What Inia did". Two steps read the same in every report: "Took another look" for a tool call that failed and was tried again, and "Composed the final answer". There is no spinner. With reduced motion the mark, the dot and the shimmer keep still. The panel holds one `role="status"` region for its whole life that repeats the line, from "Sending" on, so the first step after sending is read, and "Inia answered." when the answer arrives. When a poll finds that the message failed or stopped, its reason is also put in a `role="alert"` region. A reload, or opening the workspace again, reads the running message and goes on polling it.

**Stop** sits beside the timer for the message's sender and for an Admin or SuperAdmin, and stops the message through the cancel route. While the stop is sent, **Stop** is disabled and "Stopping the message." beside it is in its `aria-describedby`. Focus then goes back to the box, and the line becomes the platform's reason for a stopped message.

### The reply

When the answer arrives, the steps fold into a button such as "8 steps · 20s" beside Inia's name, which shows them again (`aria-expanded`, `aria-controls`). The answer appears block by block in about one second, each paragraph, list or table rising into place a little after the one before; an answer that had already arrived when the panel opened, and every answer under reduced motion, shows at once.

A completed message shows Inia's answer through its own renderer, `renderAnswer` in `renderContent.ts`. It first shows any tag it does not know as text, so a model's `<Net capital>` keeps its words; marked then turns the Markdown into HTML, and DOMPurify keeps only the tags Markdown writes (`p`, `br`, `strong`, `em`, `code`, `pre`, `ul`, `ol`, `li`, `blockquote`, `h1` to `h6`, `table`, `thead`, `tbody`, `tr`, `th`, `td`, `hr`) and two attributes, `start`, so a numbered list keeps its numbers, and `align`, so a table's number columns stay right-aligned; no `data-` or `aria-` attribute survives. Every other tag is removed and its text kept: a link, an image, a bare web address or an email address never becomes a link or a picture, and a `fact`, `fact_source` or `cited-text` tag, a page button, a class, a style or a `data-` attribute never reaches the page, so nothing in an answer can open a fact popover, the page preview, the source chain or an overlay. This is the web's second lock behind the API's sanitiser.

The answer's citations come from the API's citations list, never from the text. `renderIniaAnswer` in `src/lib/iniaAnswer.ts` finds each citation's `text` in the answer before it is rendered and puts the report's own citation marker in its place: the quoted words in a `fact` with the `[i]` mark, and the answer's element carries the resolved pages as `data-citations`, so `useFactTooltip` opens the same source popover as a report paragraph, and its page button opens the page preview with **Ask Inia about this**. The file name, its backticks and the page in brackets after the quote go. A citation that did not resolve keeps its quote and the place as Inia wrote it, without backticks or bold, such as "(FOCUS Part II.pdf, pages 2-3)" or "(page 14)", with no marker; the panel never rebuilds a file name or a page range. A table sits in its own region that scrolls sideways, named after its message, such as "Table 1 in Inia's answer to message 3", and reached with Tab. A file name Inia writes in backticks reads in the answer's own type, not as code.

### Refusals and failures

| What happened | What the panel shows |
|---|---|
| The API refuses the message: another message of this report waits or runs (`409`), the run has not completed (`409`), the place is no longer in the report (`400`), Inia is off or the report's content is hidden (`403`) | The API's message as written, a `403`'s detail first, in the `role="alert"` region above the box. The message goes back in the box, in front of anything the analyst typed meanwhile and separated from it by a blank line; the place comes back unless the analyst chose a new one. Focus returns to the box, and the conversation is read again. |
| The message did not reach the API | "Your message did not reach Inia. Check your connection, then send it again." in the same region, the text kept. |
| The API failed with no message | "Inia could not take your message. Send it again." |
| The message failed, for example because the agent runtime could not be reached | The platform's reason ("Inia could not finish this answer. Send your message again."). The analyst's own newest failed message offers **Try again**, named "Try again: {message}", which sends the same text and place again and never changes the box or the place; a refusal shows in the alert region. While a message of this report works, **Try again** is disabled with the busy line in its `aria-describedby`. |
| The message stopped at the spending limit or the time limit for one message | The platform's reason for that limit. |
| The message was stopped | The platform's reason for a stopped message. |
| The conversation cannot be read | The API's reason, or "The conversation with Inia did not load. Select Try again to load it." **Try again** shows only after a server error or a lost connection; after a `4xx` the reason stands alone, and focus goes to the box. Focus also goes to the box once the conversation loads. The report stays usable. |
| A poll fails while a message runs | The last step line stays and the poll retries; when a read says the message ended, its outcome replaces the line. A poll refused with a `4xx`, such as for a report deleted meanwhile or access removed, stops polling and shows the refusal in place of the thread, so no working line stays and **Send** is no longer held. |

Who stopped a message, what Inia finished before a limit, and a model refusal that points at **Edit paragraph** are not shown: the API does not return them yet, and a follow-up ticket adds them.

## Focus, Escape and the address

**Report**, the panel's close button and Escape close the workspace and give focus back to the Inia button. Escape closes the innermost layer first: while a dialog, menu, listbox, the fact popover or the page preview is open (any element with one of those roles that has a layout box, `getClientRects()`, is not `visibility: hidden`, as the closed fact popover is, and is not inside an `inert` element), Escape leaves the workspace open.

The open workspace lives in the address as the query parameter `inia=open`, so a reload or a shared link opens it again. The parameter never carries a quote, a place or message text; a reload opens the workspace without a place. Opening and closing change only the query, so they send no extra page view to analytics: `src/main.ts` measures a page only when the path changes (`isNewPage()` in `src/lib/analytics/page.ts`).

## Related

- [Reading a Report](../../guides/workflows/reading-a-report.md#asking-inia-about-the-report): the workspace from the reader's side.
- [Report Feedback](../../features/report-feedback.md#where-it-happens): **Feedback** beside **Inia** in the selection popup.
- [Source Chain & Citations](source-chain-and-citations.md): the fact popover and the page preview.
- [Components & Design System](components-and-design-system.md): the colour tokens.
