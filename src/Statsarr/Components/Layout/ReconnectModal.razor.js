const dialog = document.getElementById("components-reconnect-modal");
let lost = false;

dialog.addEventListener("components-reconnect-state-changed", event => {
    switch (event.detail.state) {
        case "show":
            lost = true;
            dialog.showModal();
            break;
        case "hide":
            lost = false;
            dialog.close();
            break;
        // The server answers but no longer knows this page: it restarted, or the page was away too long.
        case "rejected":
        case "resume-failed":
            location.reload();
            break;
    }
});

// Nothing on the page works until it is back, so Escape doesn't hide this. Not every browser knows closedby.
dialog.addEventListener("close", () => {
    if (lost) dialog.showModal();
});
