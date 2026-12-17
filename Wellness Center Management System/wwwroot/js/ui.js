// Small browser helpers called from Blazor components through IJSRuntime.
window.wcUi = {
    // Announcement banners a visitor has closed. Kept in this browser so they stay closed after a reload or a new sign-in.
    getDismissedBanners: function () {
        try {
            const parsed = JSON.parse(localStorage.getItem("wc-dismissed-banners") || "[]");
            return Array.isArray(parsed) ? parsed.filter(Number.isInteger) : [];
        } catch {
            return [];
        }
    },

    dismissBanner: function (id) {
        try {
            const ids = window.wcUi.getDismissedBanners().filter(x => x !== id);
            ids.push(id);
            localStorage.setItem("wc-dismissed-banners", JSON.stringify(ids.slice(-200)));
        } catch {
            // Storage can be blocked; the banner simply comes back next visit.
        }
    },

    // Brings a form or panel into view and puts the cursor in its first field.
    focusSection: function (id) {
        const el = document.getElementById(id);
        if (!el) {
            return false;
        }

        el.scrollIntoView({ behavior: "smooth", block: "start" });
        const field = el.matches("input,select,textarea")
            ? el
            : el.querySelector("input:not([type=hidden]):not([disabled]),select:not([disabled]),textarea:not([disabled])");
        if (field) {
            field.focus({ preventScroll: true });
        }

        return true;
    }
};

// A button marked data-focus="someId" takes the visitor to that element once it exists, so "Edit" lands on the edit form.
// The form is usually rendered a moment after the click (the click goes to the server first), so wait for it briefly.
document.addEventListener("click", function (event) {
    const trigger = event.target instanceof Element ? event.target.closest("[data-focus]") : null;
    if (!trigger) {
        return;
    }

    const id = trigger.getAttribute("data-focus");
    let attempts = 0;
    const timer = setInterval(function () {
        attempts++;
        if (window.wcUi.focusSection(id) || attempts >= 40) {
            clearInterval(timer);
        }
    }, 50);
});
