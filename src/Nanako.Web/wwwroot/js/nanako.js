// Small page helpers invoked from Blazor via IJSRuntime.

// Copy text to the clipboard, returning whether it worked. navigator.clipboard
// only exists in secure contexts (HTTPS or localhost) — a LAN deployment like
// http://192.168.x.x:port doesn't qualify, so fall back to a hidden textarea
// with the legacy execCommand("copy") there.
window.nanakoCopyText = async function (text) {
    if (navigator.clipboard && window.isSecureContext) {
        try {
            await navigator.clipboard.writeText(text);
            return true;
        } catch {
            // Permission denied or focus lost — try the fallback below.
        }
    }

    const ta = document.createElement("textarea");
    ta.value = text;
    ta.setAttribute("readonly", "");
    ta.style.position = "fixed";
    ta.style.top = "0";
    ta.style.left = "0";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.focus();
    ta.select();

    let ok = false;
    try {
        ok = document.execCommand("copy");
    } catch {
        ok = false;
    }

    document.body.removeChild(ta);
    return ok;
};

// Scroll to the element named by the URL's #fragment (Help page section links).
window.nanakoScrollToHash = function () {
    const id = decodeURIComponent((location.hash || "").slice(1));

    if (!id) {
        return;
    }

    const el = document.getElementById(id);

    if (el) {
        el.scrollIntoView({ block: "start" });
    }
};

// ---------------------------------------------------------------------------
// Swipe gestures for the archive/delete filter (Components/Pages/Filter.razor).
// Handled here rather than through Blazor events so the card tracks the finger
// with no server round trip; only the finished decision goes to .NET.
// ---------------------------------------------------------------------------
window.nanakoSwipe = (function () {
    const FLY_MS = 140;

    function cardOf(stage) {
        return stage ? stage.querySelector(".flt-card") : null;
    }

    function setStamps(card, dx, dy, width, height) {
        const horizontal = Math.abs(dx) >= Math.abs(dy);
        const side = Math.min(1, Math.abs(dx) / (width * 0.2));
        const vertical = Math.min(1, Math.abs(dy) / (height * 0.16));

        card.style.setProperty("--archive", horizontal && dx > 0 ? side : 0);
        card.style.setProperty("--delete", horizontal && dx < 0 ? side : 0);
        card.style.setProperty("--skip", !horizontal && dy < 0 ? vertical : 0);
        card.style.setProperty("--undo", !horizontal && dy > 0 ? vertical : 0);
    }

    function reset(card, animate) {
        card.__flying = false;
        card.style.transition = animate ? "transform 160ms ease-out" : "none";
        card.style.transform = "";
        card.style.opacity = "";
        card.style.setProperty("--archive", 0);
        card.style.setProperty("--delete", 0);
        card.style.setProperty("--skip", 0);
        card.style.setProperty("--undo", 0);
    }

    function flyOut(card, action) {
        return new Promise(resolve => {
            if (!card) {
                resolve();
                return;
            }

            const x = action === "archive" ? "130vw" : action === "delete" ? "-130vw" : "0px";
            const y = action === "skip" ? "-120vh" : action === "undo" ? "120vh" : "0px";
            const rotate = action === "archive" ? 18 : action === "delete" ? -18 : 0;

            card.__flying = true;
            card.style.setProperty("--" + action, 1);
            card.style.transition = `transform ${FLY_MS}ms ease-in, opacity ${FLY_MS}ms ease-in`;
            card.style.transform = `translate(${x}, ${y}) rotate(${rotate}deg)`;
            card.style.opacity = "0.2";
            setTimeout(resolve, FLY_MS);
        });
    }

    return {
        attach(stage, dotnet) {
            if (!stage || stage.__nanakoSwipe) {
                return;
            }

            stage.__nanakoSwipe = true;
            let drag = null;

            stage.addEventListener("pointerdown", e => {
                if (e.button !== 0 || e.target.closest("button, a, input, select, textarea, .flt-info")) {
                    return;
                }

                const card = cardOf(stage);

                if (!card || card.__flying) {
                    return;
                }

                drag = { x: e.clientX, y: e.clientY, id: e.pointerId, card };
                card.style.transition = "none";

                try { stage.setPointerCapture(e.pointerId); } catch { }
            });

            stage.addEventListener("pointermove", e => {
                if (!drag || e.pointerId !== drag.id) {
                    return;
                }

                const dx = e.clientX - drag.x;
                const dy = e.clientY - drag.y;

                drag.card.style.transform = `translate(${dx}px, ${dy * 0.35}px) rotate(${dx / 22}deg)`;
                setStamps(drag.card, dx, dy, stage.clientWidth, stage.clientHeight);
            });

            const finish = async e => {
                if (!drag || e.pointerId !== drag.id) {
                    return;
                }

                const { card } = drag;
                const dx = e.clientX - drag.x;
                const dy = e.clientY - drag.y;
                const width = stage.clientWidth;
                const height = stage.clientHeight;
                drag = null;

                let action = null;

                if (e.type === "pointerup") {
                    if (Math.abs(dx) > Math.abs(dy) && Math.abs(dx) > Math.max(70, width * 0.2)) {
                        action = dx > 0 ? "archive" : "delete";
                    } else if (Math.abs(dy) > Math.max(70, height * 0.16) && Math.abs(dy) > Math.abs(dx)) {
                        action = dy < 0 ? "skip" : "undo";
                    }
                }

                if (!action) {
                    reset(card, true);
                    return;
                }

                await flyOut(card, action);

                let accepted = false;

                try {
                    accepted = await dotnet.invokeMethodAsync("OnSwipe", action);
                } catch {
                    accepted = false; // connection down — put the card back
                }

                if (!accepted) {
                    reset(card, true);
                }
            };

            stage.addEventListener("pointerup", finish);
            stage.addEventListener("pointercancel", finish);
        },

        // Button / keyboard decisions play the same fly-out before .NET swaps the card.
        fling(stage, action) {
            const card = cardOf(stage);

            if (!card || card.__flying) {
                return Promise.resolve();
            }

            return flyOut(card, action);
        },

        toggleMute(stage) {
            const video = stage ? stage.querySelector("video") : null;

            if (!video) {
                return true;
            }

            video.muted = !video.muted;

            if (!video.muted) {
                video.play().catch(() => { });
            }

            return video.muted;
        }
    };
})();

// ---------------------------------------------------------------------------
// Reconnection. A phone that locks its screen drops Blazor's live connection.
// Blazor toggles components-reconnect-* classes on #components-reconnect-modal
// (App.razor); when the server-side session can't be recovered, reload so the
// page comes back with the app's server-side state instead of a dead UI.
// ---------------------------------------------------------------------------
(function () {
    let reloading = false;

    function reload() {
        if (!reloading) {
            reloading = true;
            location.reload();
        }
    }

    async function recover() {
        if (document.visibilityState !== "visible") {
            return; // retried on visibilitychange
        }

        try {
            if (window.Blazor && typeof window.Blazor.reconnect === "function" && await window.Blazor.reconnect()) {
                return;
            }
        } catch {
            // fall through to a reload
        }

        reload();
    }

    function watch() {
        const modal = document.getElementById("components-reconnect-modal");

        if (!modal) {
            return;
        }

        const check = () => {
            if (modal.classList.contains("components-reconnect-rejected")) {
                reload();
            } else if (modal.classList.contains("components-reconnect-failed")) {
                recover();
            }
        };

        new MutationObserver(check).observe(modal, { attributes: true, attributeFilter: ["class"] });
        document.addEventListener("visibilitychange", check);
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", watch);
    } else {
        watch();
    }
})();

// Autocompleting tag boxes (TagListInput.razor). While the suggestion list is open
// (data-open="1"), the arrow keys, Enter and Tab drive the list instead of moving the
// caret, submitting or leaving the box; the component handles the keys themselves.
window.nanakoTagInput = {
    attach(el) {
        if (!el || el._nanakoTagInput) {
            return;
        }

        el._nanakoTagInput = true;
        el.addEventListener("keydown", e => {
            if (el.dataset.open === "1" && ["ArrowDown", "ArrowUp", "Enter", "Tab"].includes(e.key)) {
                e.preventDefault();
            }

            // Enter searches: no new line, and on a phone put the keyboard away so the
            // results are visible.
            if (el.dataset.submit === "1" && e.key === "Enter" && !e.shiftKey) {
                e.preventDefault();

                if (el.dataset.picked !== "1" && matchMedia("(pointer: coarse)").matches) {
                    setTimeout(() => el.blur(), 0);
                }
            }
        });
    },

    caret(el) {
        return el && typeof el.selectionStart === "number" ? el.selectionStart : (el?.value.length ?? 0);
    },

    setText(el, text) {
        if (el && el.value !== text) {
            el.value = text;
        }
    },

    setCaret(el, pos) {
        if (!el) {
            return;
        }

        pos = Math.min(pos, el.value.length);
        el.focus();
        el.setSelectionRange(pos, pos);
    }
};

// ---------------------------------------------------------------------------
// Installing as an app. Browsers only allow it over https (or localhost); when one offers
// it, the menu shows "Install app" (NavMenu.razor).
// ---------------------------------------------------------------------------
(function () {
    let offer = null;

    window.addEventListener("beforeinstallprompt", e => {
        e.preventDefault();
        offer = e;
        document.documentElement.classList.add("can-install");
    });

    window.addEventListener("appinstalled", () => document.documentElement.classList.remove("can-install"));

    window.nanakoInstall = async function () {
        if (offer) {
            offer.prompt();
            await offer.userChoice;
            offer = null;
            document.documentElement.classList.remove("can-install");
        }
    };

    if ("serviceWorker" in navigator && window.isSecureContext) {
        navigator.serviceWorker.register("/sw.js").catch(() => { });
    }
})();

// ---------------------------------------------------------------------------
// The filter's phone layout for typing lasts as long as its tag box has the focus
// (Filter.razor.css). Android's own "hide keyboard" button leaves the focus where it is, so
// when the screen grows back by a keyboard's height, the keyboard went away: let go of it.
// ---------------------------------------------------------------------------
(function () {
    const isTagBox = el => !!el?.matches?.(".flt-tagbox input");
    let lowest = Infinity, width = 0;

    document.addEventListener("focusin", e => {
        if (isTagBox(e.target)) {
            lowest = window.innerHeight;
            width = window.innerWidth;
        }
    });

    // Measured from the lowest point since the focus came, as a keyboard may slide away in
    // several steps. A change of width is the phone being turned, not the keyboard.
    window.addEventListener("resize", () => {
        if (window.innerWidth !== width) {
            lowest = window.innerHeight;
            width = window.innerWidth;
        }

        lowest = Math.min(lowest, window.innerHeight);

        if (window.innerHeight - lowest > 120 && width < 900 && isTagBox(document.activeElement)) {
            document.activeElement.blur();
        }
    });

    // A tap anywhere else in the panel, on a tag or an empty spot, keeps the keyboard too.
    document.addEventListener("mousedown", e => {
        if (window.innerWidth < 900 && isTagBox(document.activeElement)
            && e.target.closest?.(".flt-side") && !e.target.closest("input, textarea, select")) {
            e.preventDefault();
        }
    });
})();
