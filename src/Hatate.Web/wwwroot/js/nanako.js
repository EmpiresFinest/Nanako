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
