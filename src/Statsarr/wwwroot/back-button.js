// While a panel lies over the page, Back closes it instead of leaving the page.
// An open panel has its own entry in the history, with the address of the page under it.
window.backButton = (() => {
    const open = new Set();
    let page; // The address under the open panel.
    let leaving = false; // The entry of a closed panel is being removed.
    let cameFrom;

    const onPanel = () => history.state?.panel === true;

    function add() {
        page = location.href;
        history.pushState({ ...history.state, panel: true }, "");
    }

    function settle() {
        if (leaving) return;
        if (open.size > 0 && !onPanel()) add();
        else if (open.size === 0 && onPanel()) {
            leaving = true;
            history.back();
        }
    }

    // Back does what Escape does, so a dialog over the panel goes first.
    function closeTop() {
        const dialog = document.querySelector(".mud-dialog");
        const top = dialog ?? document.querySelector(".details-panel") ?? document.getElementById("menu");
        top?.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", code: "Escape", bubbles: true }));
        if (dialog) add();
    }

    window.navigation?.addEventListener("currententrychange", e => cameFrom = e.from.index);

    // Captured, so that Blazor only hears of the steps that change the page.
    window.addEventListener("popstate", e => {
        if (onPanel()) {
            if (open.size > 0) return;
            // The panel of this entry is gone, so skip it in the same direction.
            e.stopImmediatePropagation();
            const forward = window.navigation?.canGoForward && navigation.currentEntry.index > cameFrom;
            history.go(forward ? 1 : -1);
        } else if (leaving) {
            leaving = false;
            e.stopImmediatePropagation();
            settle();
        } else if (open.size > 0 && location.href === page) {
            e.stopImmediatePropagation();
            closeTop();
        }
    }, true);

    // The page was reloaded with a panel open.
    if (onPanel()) {
        leaving = true;
        history.back();
    }

    return {
        set(name, isOpen) {
            if (isOpen) open.add(name);
            else open.delete(name);
            // One panel can open while another closes. They share the entry.
            setTimeout(settle, isOpen ? 0 : 100);
        }
    };
})();
