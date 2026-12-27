// The browser drops the focus to the body when the focused element goes away.
export function rescue(id) {
    const active = document.activeElement;
    const heading = (id && document.getElementById(id)) || (document.querySelector('main [data-focus-rescue]') ?? document.querySelector('main h1'));
    if ((active && active !== document.body) || !heading) {
        return;
    }

    if (heading.tabIndex < 0 && !heading.hasAttribute('tabindex')) {
        heading.tabIndex = -1;
    }

    heading.focus({ preventScroll: true });
}

// Remembers what has the focus now, restore says whether it got it back.
export function hold() {
    const held = document.activeElement;
    return {
        restore: () => {
            if (!held?.isConnected || held === document.body) {
                return false;
            }

            held.focus();
            return document.activeElement === held;
        },
    };
}