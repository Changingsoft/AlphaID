(function () {
    "use strict";

    function randomSecret() {
        const bytes = new Uint8Array(24);
        window.crypto.getRandomValues(bytes);
        let binary = "";
        bytes.forEach(function (b) {
            binary += String.fromCharCode(b);
        });
        return btoa(binary);
    }

    async function copyText(text) {
        if (navigator.clipboard && window.isSecureContext) {
            try {
                await navigator.clipboard.writeText(text);
                return true;
            } catch (e) {
                // 降级到 execCommand。
            }
        }
        const textarea = document.createElement("textarea");
        textarea.value = text;
        textarea.setAttribute("readonly", "");
        textarea.style.position = "fixed";
        textarea.style.opacity = "0";
        document.body.appendChild(textarea);
        textarea.select();
        let ok = false;
        try {
            ok = document.execCommand("copy");
        } catch (e) {
            ok = false;
        }
        document.body.removeChild(textarea);
        return ok;
    }

    document.addEventListener("click", async function (event) {
        const regenerate = event.target.closest("[data-regenerate-secret]");
        if (regenerate) {
            const input = document.querySelector(regenerate.getAttribute("data-regenerate-secret"));
            if (input) {
                input.value = randomSecret();
                input.dispatchEvent(new Event("input", { bubbles: true }));
                input.focus();
            }
            return;
        }

        const copyButton = event.target.closest("[data-copy-target]");
        if (copyButton) {
            const source = document.querySelector(copyButton.getAttribute("data-copy-target"));
            const text = source ? ("value" in source ? source.value : source.textContent) : "";
            if (!text) {
                return;
            }
            const original = copyButton.textContent;
            const ok = await copyText(text);
            if (ok) {
                const copiedLabel = copyButton.getAttribute("data-copied-label");
                if (copiedLabel) {
                    copyButton.textContent = copiedLabel;
                    window.setTimeout(function () {
                        copyButton.textContent = original;
                    }, 1500);
                }
            }
        }
    });
})();
