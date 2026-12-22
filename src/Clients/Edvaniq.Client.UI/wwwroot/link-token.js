// Takes the mail link token from the fragment and drops it from the address bar and history.
export function take() {
    const token = new URLSearchParams(window.location.hash.slice(1)).get('t');
    if (window.location.hash) {
        history.replaceState(history.state, '', window.location.pathname + window.location.search);
    }

    return token;
}
