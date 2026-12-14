The platform checked the report against the changes you proposed. These places still state a figure that your changes replace:

{places}

For each paragraph, read it in report.json and decide whether its figure is the one you changed. If it is, propose the paragraph's new text with `propose_paragraph_edit`, with its `id` and its `sha256` as the base. If the figure there means something else, leave the paragraph as it is and write `KEEP` and its number, such as `KEEP F1`, on a line of its own in your answer. Never remove a sentence only to remove a figure. A table cannot be changed: if a table still states the figure you changed, say so in your answer; if its figure means something else, write `KEEP` and its number. The analyst does not see the KEEP lines. Then answer again in full: your new answer replaces the previous one.
