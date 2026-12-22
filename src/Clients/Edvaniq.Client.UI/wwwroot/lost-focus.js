// The browser drops the focus to the body when the focused element goes away.
export function rescue() {
    const active = document.activeElement;
    const heading = document.querySelector('main [data-focus-rescue]') ?? document.querySelector('main h1');
    if ((active && active !== document.body) || !heading) {
        return;
    }

    if (!heading.hasAttribute('tabindex')) {
        heading.tabIndex = -1;
    }

    heading.focus({ preventScroll: true });
}