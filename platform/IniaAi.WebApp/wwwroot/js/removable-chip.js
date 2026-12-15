// A chip's remove button removes the chip, and the focus would fall back to the page. Once the chip
// has left the page, the focus moves to the next chip's remove button in the same row, or, after the
// row's last chip, to the control the page names.
(function () {
    const CONTAINER = '.mud-chip-container';
    const REMOVE = '.removable-chip__remove';
    const WAIT_MS = 1000;

    const nextRemoveButton = (button) => {
        for (let sibling = button.closest(CONTAINER)?.nextElementSibling; sibling; sibling = sibling.nextElementSibling) {
            const next = sibling.matches(REMOVE) ? sibling : sibling.querySelector(REMOVE);
            if (next) {
                return next;
            }
        }
        return null;
    };

    window.removableChip = {
        focusAfterRemoval(buttonId, fallbackSelector) {
            const button = document.getElementById(buttonId);
            if (!button) {
                return;
            }

            const next = nextRemoveButton(button);
            let timer = 0;
            const observer = new MutationObserver(() => {
                if (button.isConnected) {
                    return;
                }
                observer.disconnect();
                clearTimeout(timer);
                const target = next?.isConnected ? next : (fallbackSelector ? document.querySelector(fallbackSelector) : null);
                target?.focus();
            });
            observer.observe(document.body, { childList: true, subtree: true });
            timer = setTimeout(() => observer.disconnect(), WAIT_MS);
        },
    };
})();
