export function initialize(list) {
    const scrollPane = list.querySelector("[data-thread-scroll]");
    const details = list.querySelector("#thread-details");
    if (typeof details.showPopover !== "function") {
        return;
    }

    details.hidden = false;
    const title = details.querySelector('[data-detail="title"]');
    const created = details.querySelector('[data-detail="created"]');
    const modified = details.querySelector('[data-detail="modified"]');
    const id = details.querySelector('[data-detail="id"]');
    let activeRow;
    let closeTimer;

    function show(row) {
        clearTimeout(closeTimer);
        if (activeRow === row && details.matches(":popover-open")) {
            return;
        }

        clearActiveRow();
        activeRow = row;
        row.setAttribute("aria-expanded", "true");
        title.textContent = row.textContent.trim();
        created.textContent = row.dataset.createdOn;
        modified.textContent = row.dataset.modifiedOn;
        id.textContent = row.dataset.threadId;
        row.setAttribute("aria-describedby", details.id);
        if (!details.matches(":popover-open")) {
            details.showPopover();
        }

        const rowBox = row.getBoundingClientRect();
        const panel = details.getBoundingClientRect();
        const { clientWidth, clientHeight } = document.documentElement;
        const gap = 8;
        const fitsOnRight = rowBox.right + panel.width + gap * 2 <= clientWidth;
        const fitsBelow = rowBox.bottom + panel.height + gap * 2 <= clientHeight;
        const left = fitsOnRight ? rowBox.right + gap : rowBox.left;
        let top = rowBox.top;
        if (!fitsOnRight) {
            top = fitsBelow ? rowBox.bottom + gap : rowBox.top - panel.height - gap;
        }
        details.style.left = `${Math.max(gap, Math.min(left, clientWidth - panel.width - gap))}px`;
        details.style.top = `${Math.max(gap, Math.min(top, clientHeight - panel.height - gap))}px`;
    }

    function hide() {
        clearTimeout(closeTimer);
        if (details.matches(":popover-open")) {
            details.hidePopover();
        }
    }

    function clearActiveRow() {
        activeRow?.setAttribute("aria-expanded", "false");
        activeRow?.removeAttribute("aria-describedby");
        activeRow = undefined;
    }

    function hideUnlessInside(event) {
        if (details.contains(event.relatedTarget) || activeRow?.contains(event.relatedTarget)) {
            return;
        }
        closeTimer = setTimeout(hide, 180);
    }

    for (const eventName of ["pointerover", "focusin", "click"]) {
        scrollPane.addEventListener(eventName, event => {
            const row = event.target.closest("[data-thread-id]");
            if (row && (eventName !== "pointerover" || event.pointerType !== "touch")) {
                show(row);
            }
        });
    }
    scrollPane.addEventListener("pointerout", hideUnlessInside);
    scrollPane.addEventListener("focusout", hideUnlessInside);
    scrollPane.addEventListener("scroll", hide);
    details.addEventListener("pointerenter", () => clearTimeout(closeTimer));
    details.addEventListener("pointerleave", hideUnlessInside);
    details.addEventListener("toggle", event => {
        if (event.newState === "closed") {
            clearActiveRow();
        }
    });
}
