// Tells .NET that the user does something, never what. Scroll is left out, focusing scrolls too
const events = ['pointerdown', 'click', 'keydown', 'input', 'wheel', 'touchmove'];
const options = { capture: true, passive: true };

export function watch(dotNet, quietMs) {
    let last = -Infinity;
    const onEvent = event => {
        const now = performance.now();
        if (!event.isTrusted || document.visibilityState !== 'visible' || now - last < quietMs) {
            return;
        }

        last = now;
        dotNet.invokeMethodAsync('Active');
    };

    events.forEach(name => document.addEventListener(name, onEvent, options));
    return {
        stop: () => events.forEach(name => document.removeEventListener(name, onEvent, options)),
    };
}