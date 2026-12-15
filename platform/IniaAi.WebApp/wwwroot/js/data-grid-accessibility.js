// MudBlazor 9.12 names the sort and column-options buttons in a data grid's column header "Sort" and
// "Column options" in every column. A screen-reader user who lists a grid's buttons hears each name
// once per column and cannot tell the columns apart, so each button takes its column's title into its
// name, as in "Sort by Name" and "Column options for Name".
(function () {
    const COLUMN_HEADER = '.column-header';
    const OPTIONS = '.column-options';
    const NAMES = [
        { button: 'button.sort-direction-icon', name: (title) => `Sort by ${title}` },
        { button: '.mud-menu button', name: (title) => `Column options for ${title}` },
    ];

    const titleOf = (columnHeader) => {
        const copy = columnHeader.cloneNode(true);
        copy.querySelectorAll(OPTIONS).forEach((options) => options.remove());
        return copy.textContent.trim();
    };

    const describe = (columnHeader) => {
        const title = titleOf(columnHeader);
        const options = columnHeader.querySelector(`:scope > ${OPTIONS}`);
        if (!title || !options) {
            return;
        }
        NAMES.forEach(({ button, name }) => {
            const label = name(title);
            options.querySelectorAll(button).forEach((control) => {
                if (control.getAttribute('aria-label') !== label) {
                    control.setAttribute('aria-label', label);
                }
            });
        });
    };

    const pending = new Set();
    let frame = 0;
    const describePending = () => {
        frame = 0;
        const headers = [...pending];
        pending.clear();
        headers.forEach((columnHeader) => {
            if (columnHeader.isConnected) {
                describe(columnHeader);
            }
        });
    };
    const queue = (columnHeader) => {
        pending.add(columnHeader);
        if (!frame) {
            frame = requestAnimationFrame(describePending);
        }
    };
    const queueEnclosing = (node) => {
        const columnHeader = node instanceof Element ? node.closest(COLUMN_HEADER) : node?.parentElement?.closest(COLUMN_HEADER);
        if (columnHeader) {
            queue(columnHeader);
        }
    };
    const queueAdded = (node) => {
        if (node instanceof Element) {
            node.querySelectorAll(COLUMN_HEADER).forEach(queue);
        }
        queueEnclosing(node);
    };

    // A header re-renders its buttons when its column is sorted, so a change inside a column header,
    // or a name MudBlazor writes back, names its buttons again.
    new MutationObserver((records) => {
        for (const record of records) {
            if (record.type === 'childList') {
                record.addedNodes.forEach(queueAdded);
            }
            queueEnclosing(record.target);
        }
    }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['aria-label'] });
    document.querySelectorAll(COLUMN_HEADER).forEach(queue);
})();
