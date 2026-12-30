// A phone lets the connection of a page in the background die, and Blazor only notices after 15 seconds.
// Until then nothing on the page answers. So check it when someone comes back, and rejoin at once.
(() => {
    let connection;
    let checking = false;

    Blazor.start({
        circuit: {
            configureSignalR(builder) {
                // The server says every 5 seconds that it is there.
                builder.withServerTimeout(15000);
                // An attempt that a phone froze halfway would hold up the next ones for 100 seconds.
                builder.withUrl(builder.url, { timeout: 5000 });
                const build = builder.build;
                builder.build = () => connection = build.call(builder);
            },
            // Never give up: at once a few times, then every 5 seconds.
            reconnectionOptions: {
                maxRetries: Number.MAX_SAFE_INTEGER,
                retryIntervalMilliseconds: attempt => attempt < 3 ? attempt * 500 : 5000
            }
        }
    });

    const wait = ms => new Promise(done => setTimeout(done, ms));

    document.addEventListener("visibilitychange", async () => {
        if (document.visibilityState !== "visible" || checking || !connection) return;
        // Blazor is already rejoining, and a check now would break that off.
        if (document.getElementById("components-reconnect-modal")?.open) return;
        checking = true;
        // Still open when the server could not finish closing the menu of the link that was followed.
        const link = document.querySelector(".mud-popover-open .mud-menu-item[target=_blank]");
        try {
            if (connection.state === "Connected") {
                const answer = DotNet.invokeMethodAsync("Statsarr", "IsConnected").catch(() => false);
                // Blazor rejoins by itself once it knows, and the page stays as it is.
                if (!await Promise.race([answer, wait(2000)])) await connection.stop();
            }
            for (let i = 0; i < 20 && connection.state !== "Connected"; i++) await wait(250);
            if (link?.isConnected) document.querySelector(".mud-overlay")?.click();
        } finally {
            checking = false;
        }
    });
})();
