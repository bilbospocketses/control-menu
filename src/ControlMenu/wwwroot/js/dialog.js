// Opens and closes a <dialog>. .NET cannot call a method of an element, only a function that it finds by its
// name from window. Opening an open one or closing a closed one does nothing.
window.controlMenu = window.controlMenu || {};

window.controlMenu.openDialog = function (dialog) {
    if (dialog && !dialog.open) dialog.showModal();
};

window.controlMenu.closeDialog = function (dialog) {
    if (dialog && dialog.open) dialog.close();
};

// The windows of Modal.razor that are open, the one on top last.
window.controlMenu._modals = [];

// Blazor takes such a window out of the page and does not close it, so the browser does not give the focus back.
window.controlMenu.openModal = function (dialog) {
    if (!dialog || dialog.open) return;
    const modals = window.controlMenu._modals;
    const before = document.activeElement;
    dialog.showModal();
    modals.push(dialog);
    new MutationObserver((_, observer) => {
        if (dialog.isConnected) return;
        observer.disconnect();
        modals.splice(modals.indexOf(dialog), 1);
        if (before && before.isConnected) before.focus();
    }).observe(document.body, { childList: true, subtree: true });
};

// Esc: the page decides whether the window goes, and hears of it as "cancel". The browser must not see the key:
// Chrome closes a dialog at the second Esc, whatever the page said to the first one. The key can also come from
// beside the window, after a click there.
document.addEventListener('keydown', (e) => {
    const top = window.controlMenu._modals.at(-1);
    if (!top || e.key !== 'Escape' || e.isComposing) return;
    e.preventDefault();
    if (!e.repeat) top.dispatchEvent(new Event('cancel', { cancelable: true }));
});
