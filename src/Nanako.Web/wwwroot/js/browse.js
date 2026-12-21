// Browse page: the thumbnail grid and the full-screen viewer. Everything that has to
// follow a finger happens here, without a server round trip; .NET is told the outcome.

// ---------------------------------------------------------------------------
// Viewer (Components/Browsing/BrowseViewer.razor)
//
// Slides sit side by side at index * 100%, and the track is moved so the current one
// fills the stage. Blazor renders the slides around the index it knows about; the
// index here can run ahead of it during fast swiping.
// ---------------------------------------------------------------------------
window.nanakoViewer = (function () {
    const MOVE_MS = 220;
    const MAX_ZOOM = 8;
    let v = null;

    const isPhone = () => !matchMedia("(min-width: 900px)").matches;
    const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));

    function remember(key, value) {
        try {
            if (value === undefined) {
                return localStorage.getItem(key);
            }

            localStorage.setItem(key, value);
        } catch { }

        return null;
    }

    const slide = () => v.track.querySelector(`.bv-slide[data-i="${v.index}"]`);
    const media = () => slide()?.querySelector(".bv-media") ?? null;

    function place(dx, dy, animate) {
        v.track.style.transition = animate ? `transform ${MOVE_MS}ms cubic-bezier(.2,.8,.3,1)` : "none";
        v.track.style.transform = `translate3d(calc(${-v.index * 100}% + ${dx}px), ${dy}px, 0)`;
        v.root.style.backgroundColor = dy > 0 ? `rgba(8, 9, 11, ${Math.max(0.35, 1 - dy / 500)})` : "";
    }

    /* ----- zoom ----- */

    // The image's size on screen before zooming.
    function shownSize(el) {
        const w = v.stage.clientWidth, h = v.stage.clientHeight;
        const nw = el.naturalWidth || el.videoWidth || w, nh = el.naturalHeight || el.videoHeight || h;
        let scale = Math.min(w / nw, h / nh);

        if (getComputedStyle(el).objectFit === "scale-down") {
            scale = Math.min(1, scale);
        }

        return { w: nw * scale, h: nh * scale };
    }

    function zoomTo(scale, x, y, animate) {
        const el = media();

        if (!el || el.tagName === "VIDEO") {
            return;
        }

        const size = shownSize(el);
        const maxX = Math.max(0, (size.w * scale - v.stage.clientWidth) / 2);
        const maxY = Math.max(0, (size.h * scale - v.stage.clientHeight) / 2);

        v.zoom = { scale, x: clamp(x, -maxX, maxX), y: clamp(y, -maxY, maxY) };
        el.style.transition = animate ? "transform 180ms ease-out" : "none";
        el.style.transform = scale === 1 ? "" : `translate(${v.zoom.x}px, ${v.zoom.y}px) scale(${scale})`;

        // Zoomed in, the phone-sized preview isn't enough: switch to the original.
        if (scale > 1.2 && el.hasAttribute("srcset")) {
            el.removeAttribute("srcset");
            el.src = el.getAttribute("src");
        }
    }

    // Zoom by a factor around a point of the stage, keeping that point still.
    function zoomAt(scale, px, py, animate) {
        const cx = px - v.stage.clientWidth / 2, cy = py - v.stage.clientHeight / 2;
        const f = scale / v.zoom.scale;
        zoomTo(scale, cx - (cx - v.zoom.x) * f, cy - (cy - v.zoom.y) * f, animate);
    }

    function resetZoom() {
        for (const el of v.track.querySelectorAll(".bv-media")) {
            el.style.transition = "none";
            el.style.transform = "";
        }

        v.zoom = { scale: 1, x: 0, y: 0 };
    }

    /* ----- moving ----- */

    function go(delta, animate = true) {
        const next = v.index + delta;

        if (delta === 0 || next < 0 || next >= v.count) {
            place(0, 0, true);
            return;
        }

        v.track.querySelector("video")?.pause();
        resetZoom();
        v.index = next;
        v.shown = slide();
        place(0, 0, animate);
        v.ahead++;
        const mine = v;
        mine.dotnet.invokeMethodAsync("ShowIndex", next).catch(() => { }).finally(() => mine.ahead--);
    }

    function setInfo(open) {
        v.root.dataset.info = open ? "1" : "0";
        v.dotnet.invokeMethodAsync("InfoShown", open).catch(() => { });

        if (!isPhone()) {
            remember("nanakoViewerInfo", open ? "1" : "0");
        }
    }

    const infoOpen = () => v.root.dataset.info === "1";

    function toggleFullscreen() {
        // The whole page rather than the viewer, so it stays on while browsing.
        if (document.fullscreenElement) {
            document.exitFullscreen();
        } else {
            document.documentElement.requestFullscreen?.().catch(() => { });
        }
    }

    function canShareFiles() {
        try {
            return !!navigator.share && navigator.canShare({ files: [new File(["x"], "x.png", { type: "image/png" })] });
        } catch {
            return false;
        }
    }

    // Hand the file itself to the phone's share sheet.
    async function share() {
        const { url, name, mime } = v.root.dataset, dotnet = v.dotnet;

        try {
            const blob = await (await fetch(url)).blob();
            await navigator.share({ files: [new File([blob], name, { type: mime || blob.type })] });
        } catch (e) {
            if (e.name !== "AbortError") { // closed without picking anything
                dotnet.invokeMethodAsync("Say", "Couldn't share this file. Try downloading it instead.").catch(() => { });
            }
        }
    }

    function act(name) {
        switch (name) {
            case "close": close(); break;
            case "prev": go(-1); break;
            case "next": go(1); break;
            case "info": setInfo(!infoOpen()); break;
            case "fullscreen": toggleFullscreen(); break;
            case "share": share(); break;
        }
    }

    /* ----- closing: also what the phone's back button does ----- */

    const ours = () => history.state?.nanakoViewer === true;

    function close() {
        if (ours()) {
            history.back(); // onPop finishes the job
        } else {
            finish();
        }
    }

    function finish() {
        const mine = v;
        tearDown();
        mine.root.style.display = "none";
        mine.dotnet.invokeMethodAsync("Close").catch(() => { });
    }

    function onPop() {
        if (v && !ours()) {
            finish();
        }
    }

    function tearDown() {
        document.removeEventListener("keydown", onKey, true);
        window.removeEventListener("popstate", onPop);
        window.removeEventListener("resize", onResize);
        document.documentElement.classList.remove("viewer-open");
        v.track.querySelector("video")?.pause();
        v = null;
    }

    function onResize() {
        resetZoom();
        place(0, 0, false);
    }

    function onKey(e) {
        if (e.ctrlKey || e.altKey || e.metaKey || e.target.closest?.("input, textarea, select") || document.querySelector(".browse-modal")) {
            return;
        }

        const action = {
            ArrowLeft: "prev", ArrowRight: "next", Escape: "close", i: "info", f: "fullscreen",
        }[e.key.length === 1 ? e.key.toLowerCase() : e.key];

        if (action) {
            e.preventDefault();
            e.stopPropagation();
            act(action);
        }
    }

    /* ----- fingers and mouse ----- */

    function gestures() {
        const stage = v.stage, pointers = new Map();
        let drag = null, pinch = null, lastTap = null, tapTimer = 0;

        const at = e => {
            const r = stage.getBoundingClientRect();
            return { x: e.clientX - r.left, y: e.clientY - r.top };
        };

        const startPinch = () => {
            const [a, b] = [...pointers.values()];
            pinch = { distance: Math.hypot(a.x - b.x, a.y - b.y) || 1, scale: v.zoom.scale, x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
            drag = null;
            place(0, 0, true);
        };

        const startDrag = (p, touch) => {
            drag = { x: p.x, y: p.y, zx: v.zoom.x, zy: v.zoom.y, time: performance.now(), axis: null, touch };
        };

        stage.addEventListener("pointerdown", e => {
            if (!v || e.button !== 0 || e.target.closest("button, a")) {
                return;
            }

            const p = at(e);

            // Leave the bottom of a video to its own controls.
            if (e.target.tagName === "VIDEO" && p.y > stage.clientHeight - (isPhone() ? 150 : 70)) {
                return;
            }

            // A tap outside the open info sheet closes it.
            if (isPhone() && infoOpen()) {
                setInfo(false);
                return;
            }

            pointers.set(e.pointerId, p);
            try { stage.setPointerCapture(e.pointerId); } catch { }

            if (pointers.size === 2) {
                startPinch();
            } else if (pointers.size === 1) {
                startDrag(p, e.pointerType !== "mouse");
            }
        });

        stage.addEventListener("pointermove", e => {
            if (!v || !pointers.has(e.pointerId)) {
                return;
            }

            const p = at(e);
            pointers.set(e.pointerId, p);

            if (pinch && pointers.size === 2) {
                const [a, b] = [...pointers.values()];
                const x = (a.x + b.x) / 2, y = (a.y + b.y) / 2;
                const scale = clamp(pinch.scale * Math.hypot(a.x - b.x, a.y - b.y) / pinch.distance, 1, MAX_ZOOM);

                // Follow the fingers as they move together, too.
                v.zoom.x += x - pinch.x;
                v.zoom.y += y - pinch.y;
                pinch.x = x;
                pinch.y = y;
                zoomAt(scale, x, y, false);
                return;
            }

            if (!drag) {
                return;
            }

            const dx = p.x - drag.x, dy = p.y - drag.y;

            if (!drag.axis) {
                if (Math.hypot(dx, dy) < 8) {
                    return;
                }

                drag.axis = v.zoom.scale > 1 ? "pan" : Math.abs(dx) > Math.abs(dy) ? "x" : "y";
            }

            if (drag.axis === "pan") {
                zoomTo(v.zoom.scale, drag.zx + dx, drag.zy + dy, false);
            } else if (drag.axis === "x") {
                // Resist at either end of the list.
                const edge = (v.index === 0 && dx > 0) || (v.index === v.count - 1 && dx < 0);
                place(edge ? dx * 0.25 : dx, 0, false);
            } else {
                place(0, Math.max(0, dy), false);
            }
        });

        const end = e => {
            if (!pointers.delete(e.pointerId) || !v) {
                return;
            }

            if (pinch) {
                if (pointers.size === 1) {
                    // One finger left: carry on panning with it.
                    pinch = null;
                    startDrag([...pointers.values()][0], true);
                    drag.axis = v.zoom.scale > 1 ? "pan" : "none";
                }

                if (v.zoom.scale < 1.05) {
                    zoomTo(1, 0, 0, true);
                }

                return;
            }

            if (!drag) {
                return;
            }

            const p = at(e), d = drag;
            const dx = p.x - d.x, dy = p.y - d.y, ms = Math.max(1, performance.now() - d.time);
            drag = null;

            if (e.type === "pointercancel") {
                place(0, 0, true);
            } else if (d.axis === "x") {
                const far = Math.abs(dx) > stage.clientWidth * 0.25;
                const fast = Math.abs(dx) > 25 && Math.abs(dx) / ms > 0.35;
                go(far || fast ? (dx < 0 ? 1 : -1) : 0);
            } else if (d.axis === "y") {
                if (dy > 110 || (dy > 40 && dy / ms > 0.5)) {
                    close();
                } else {
                    place(0, 0, true);

                    if (dy < -50) {
                        setInfo(true);
                    }
                }
            } else if (!d.axis) {
                tap(p, d.touch);
            }
        };

        stage.addEventListener("pointerup", end);
        stage.addEventListener("pointercancel", end);

        function tap(p, touch) {
            const now = performance.now();

            if (lastTap && now - lastTap.time < 300 && Math.hypot(p.x - lastTap.x, p.y - lastTap.y) < 40) {
                clearTimeout(tapTimer);
                lastTap = null;

                if (v.zoom.scale > 1) {
                    zoomTo(1, 0, 0, true);
                } else {
                    zoomAt(2.5, p.x, p.y, true);
                }

                return;
            }

            lastTap = { ...p, time: now };
            const mine = v;

            // Wait to see whether a second tap follows.
            tapTimer = setTimeout(() => {
                if (v !== mine) {
                    return;
                }

                if (touch) {
                    v.root.dataset.chrome = v.root.dataset.chrome === "0" ? "1" : "0";
                    return;
                }

                // With a mouse, clicking beside the image closes the viewer.
                const el = media(), size = el && shownSize(el);

                if (!size || Math.abs(p.x - stage.clientWidth / 2) > size.w / 2 || Math.abs(p.y - stage.clientHeight / 2) > size.h / 2) {
                    close();
                }
            }, 300);
        }

        stage.addEventListener("wheel", e => {
            if (v) {
                e.preventDefault();
                const p = at(e), scale = clamp(v.zoom.scale * (e.deltaY < 0 ? 1.25 : 0.8), 1, MAX_ZOOM);

                if (scale < 1.05) {
                    zoomTo(1, 0, 0, false);
                } else {
                    zoomAt(scale, p.x, p.y, false);
                }
            }
        }, { passive: false });
    }

    /* ----- lifecycle ----- */

    function open(root, dotnet, index, count) {
        v = {
            root, dotnet, index, count, ahead: 0,
            stage: root.querySelector(".bv-stage"), track: root.querySelector(".bv-track"),
            zoom: { scale: 1, x: 0, y: 0 },
        };

        root.dataset.chrome = "1";
        root.dataset.share = canShareFiles() ? "1" : "0";
        setInfo(!isPhone() && remember("nanakoViewerInfo") !== "0");
        document.documentElement.classList.add("viewer-open");

        // Drop the thumbnail behind an image once the image itself is in.
        v.track.addEventListener("load", e => e.target.closest(".bv-slide")?.classList.add("ready"), true);
        root.addEventListener("click", e => {
            const name = e.target.closest("[data-act]")?.dataset.act;

            if (name && v) {
                act(name);
            }
        });

        gestures();
        document.addEventListener("keydown", onKey, true);
        window.addEventListener("popstate", onPop);
        window.addEventListener("resize", onResize);

        // An entry of our own, so the back button closes the viewer and not the page.
        // Scroll positions are ours to keep: going "back" must not move the page behind.
        history.scrollRestoration = "manual";

        if (!ours()) {
            history.pushState({ ...history.state, nanakoViewer: true }, "");
        }
    }

    return {
        // Called after every render while the viewer is open.
        sync(root, dotnet, index, count) {
            if (!root) {
                return;
            }

            const isNew = !v || v.root !== root;

            if (isNew) {
                if (v) {
                    tearDown();
                }

                if (root.style.display === "none") {
                    return; // closing; Blazor is about to remove it
                }

                open(root, dotnet, index, count);
            }

            v.count = count;

            // Mid-swipe the server is behind; it will catch up.
            if (isNew || (v.ahead === 0 && v.index !== index)) {
                v.index = index;
                place(0, 0, false);
            }

            // Another file in the same spot (after a delete or an undo) starts unzoomed.
            if (v.ahead === 0 && v.shown !== slide()) {
                v.shown = slide();
                resetZoom();
            }

            for (const el of v.track.querySelectorAll("img.bv-media")) {
                if (el.complete && el.naturalWidth > 0) {
                    el.closest(".bv-slide").classList.add("ready");
                }
            }

            const video = media();

            if (video?.tagName === "VIDEO" && video.paused && !video.dataset.started) {
                video.dataset.started = "1";
                // Browsers refuse sound before the page has been touched; play muted then.
                video.play().catch(() => { video.muted = true; video.play().catch(() => { }); });
            }
        },

        // .NET closed it (a tag was tapped, the last file was deleted…).
        closed() {
            if (v) {
                tearDown();
            }

            if (ours()) {
                history.back();
            }
        }
    };
})();

// ---------------------------------------------------------------------------
// Thumbnail grid (Components/Pages/Browse.razor)
// ---------------------------------------------------------------------------
window.nanakoGrid = (function () {
    const HOLD_MS = 420;
    const SCROLL_KEY = "nanakoBrowseScroll";
    let g = null;

    // Bootstrap turns on smooth scrolling for the whole page; these are jumps.
    const jump = to => scrollTo({ ...to, behavior: "instant" });

    function load(key) {
        try { return sessionStorage.getItem(key); } catch { return null; }
    }

    function save(key, value) {
        try { sessionStorage.setItem(key, value); } catch { }
    }

    // Ask for more cells when the end is less than two screens away.
    async function more() {
        if (!g || g.busy || !g.el.querySelector("[data-more]")) {
            return;
        }

        if (g.el.getBoundingClientRect().bottom > innerHeight * 3) {
            return;
        }

        g.busy = true;

        try {
            await g.dotnet.invokeMethodAsync("ShowMore");
        } catch { }

        if (g) {
            g.busy = false;
            requestAnimationFrame(more);
        }
    }

    function onScroll() {
        if (!g || g.waiting) {
            return;
        }

        g.waiting = true;
        requestAnimationFrame(() => {
            if (g) {
                g.waiting = false;

                if (!document.documentElement.classList.contains("viewer-open")) {
                    save(SCROLL_KEY, Math.round(scrollY));
                }

                more();
            }
        });
    }

    function attach(el, dotnet) {
        g = { el, dotnet, busy: false, waiting: false };
        let touch = false, hold = 0, start = null, held = false;

        const cellOf = e => e.target.closest(".browse-cell");

        el.addEventListener("pointerdown", e => {
            touch = e.pointerType !== "mouse";
            held = false;
            clearTimeout(hold);
            const cell = cellOf(e);

            if (!touch || !cell) {
                return;
            }

            start = { x: e.clientX, y: e.clientY };
            hold = setTimeout(() => {
                held = true;
                navigator.vibrate?.(15);
                dotnet.invokeMethodAsync("ToggleCell", cell.dataset.key).catch(() => { });
            }, HOLD_MS);
        });

        el.addEventListener("pointermove", e => {
            if (start && Math.hypot(e.clientX - start.x, e.clientY - start.y) > 10) {
                clearTimeout(hold);
            }
        });

        for (const type of ["pointerup", "pointercancel"]) {
            el.addEventListener(type, () => clearTimeout(hold));
        }

        // On a touch screen: a long press selects, and while selecting a tap does too.
        // Handled before Blazor sees the click.
        el.addEventListener("click", e => {
            const cell = cellOf(e);

            if (!touch || !cell) {
                return;
            }

            if (held) {
                e.preventDefault();
                e.stopPropagation();
            } else if (el.dataset.selecting === "1") {
                e.preventDefault();
                e.stopPropagation();
                dotnet.invokeMethodAsync("ToggleCell", cell.dataset.key).catch(() => { });
            }

            held = false;
        }, true);

        // …and the browser's own long-press menu stays out of the way.
        el.addEventListener("contextmenu", e => {
            if (touch) {
                e.preventDefault();
                e.stopPropagation();
            }
        }, true);

        addEventListener("scroll", onScroll, { passive: true });
        addEventListener("resize", onScroll);
    }

    return {
        // Called after every render of the page.
        sync(el, dotnet) {
            if (el && (!g || g.el !== el)) {
                this.detach();
                attach(el, dotnet);
            }

            more();
        },

        detach() {
            removeEventListener("scroll", onScroll);
            removeEventListener("resize", onScroll);
            g = null;
        },

        // Back where this tab left off, when the same results are still up.
        restore() {
            const y = Number(load(SCROLL_KEY));

            if (y > 0) {
                jump({ top: y });
            }
        },

        top() {
            save(SCROLL_KEY, 0);

            // Only when scrolled into the results.
            if (g && g.el.getBoundingClientRect().top < 0) {
                jump({ top: 0 });
            }
        },

        // Bring a cell into view if it isn't: after closing the viewer further along.
        reveal(key) {
            // Going back in history can restore an old scroll position; win over that.
            requestAnimationFrame(() => requestAnimationFrame(() => {
                const cell = g?.el.querySelector(`.browse-cell[data-key="${key}"]`);
                const r = cell?.getBoundingClientRect();

                if (r && (r.top < 90 || r.bottom > innerHeight)) {
                    cell.scrollIntoView({ block: "center", behavior: "instant" });
                }
            }));
        }
    };
})();
