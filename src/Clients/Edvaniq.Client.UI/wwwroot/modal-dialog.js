// Doesn't get in the way of somebody who already types, picks a link or has the menu open.
export function open(dialog) {
    const busy = document.activeElement?.closest('a, button, input, select, textarea, summary, [contenteditable]')
        || document.querySelector('dialog[open], .shell-menu-button[aria-expanded="true"]');
    if (busy || !dialog?.isConnected) {
        return false;
    }

    dialog.showModal();
    return true;
}

export function close(dialog) {
    dialog?.close();
}