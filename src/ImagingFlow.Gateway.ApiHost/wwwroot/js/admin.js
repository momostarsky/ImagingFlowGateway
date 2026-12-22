document.addEventListener("htmx:configRequest", function (event) {
    var meta = document.querySelector('meta[name="csrf-token"]');
    if (meta && meta.content) {
        event.detail.headers["X-CSRF-TOKEN"] = meta.content;
    }
});

document.addEventListener("htmx:responseError", function (event) {
    var target = event.detail.target;
    if (target) {
        target.setAttribute("data-htmx-error", "true");
    }
});
