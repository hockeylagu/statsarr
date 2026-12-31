const dialog = document.getElementById("components-reconnect-modal");
const seconds = document.getElementById("reconnect-seconds");
// About 30 seconds of them. Most breaks are over by then, so until then it only spins.
const quietAttempts = 8;
let lost = false;
let triedAt = 0;

dialog.addEventListener("components-reconnect-state-changed", event => {
    switch (event.detail.state) {
        case "show":
            lost = true;
            showTrying();
            dialog.showModal();
            reloadWhenStuck();
            break;
        // Every second while it waits for the next attempt, and with 0 when that starts.
        case "retrying":
            if (event.detail.secondsToNextAttempt === 0 || event.detail.currentAttempt <= quietAttempts) showTrying();
            // An attempt can fail at once, and would only be a flash.
            else if (Date.now() - triedAt > 800) showWaiting(event.detail.secondsToNextAttempt);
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

function showTrying() {
    triedAt = Date.now();
    dialog.classList.remove("waiting");
}

function showWaiting(left) {
    seconds.textContent = left;
    dialog.classList.add("waiting");
}

// Nothing on the page works until it is back, so Escape doesn't hide this. Not every browser knows closedby.
dialog.addEventListener("close", () => {
    if (lost) dialog.showModal();
});

// Rejoining can get stuck while the server is fine. Then a new page is all that helps.
let watching = false;
async function reloadWhenStuck() {
    if (watching) return;
    watching = true;
    let answers = 0;
    while (lost && answers < 8) {
        await new Promise(done => setTimeout(done, 2000));
        const answered = document.visibilityState === "visible"
            && await fetch("favicon.png", { method: "HEAD", cache: "no-store", signal: AbortSignal.timeout(2000) }).then(r => r.ok, () => false);
        answers = answered ? answers + 1 : 0;
    }
    watching = false;
    if (lost) location.reload();
}
