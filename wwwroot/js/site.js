// CareConnect — site.js
// Auto-dismiss toasts
document.addEventListener('DOMContentLoaded', function () {
    var toasts = document.querySelectorAll('.toast');
    toasts.forEach(function (t) {
        setTimeout(function () {
            t.style.transition = 'opacity .5s';
            t.style.opacity = '0';
            setTimeout(function () { t.remove(); }, 500);
        }, 4000);
    });
});
