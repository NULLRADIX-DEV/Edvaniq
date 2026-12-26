// The lines of a new page come out of the dark one by one, the first page just stands there.
const LATE_CONTENT_MS = 1500;
const STEP_MS = 70;
const MAX_STEPS = 8;

// a section or a plain box counts as its parts
function linesOf(element) {
    return element.matches('section, div:not([class]), .one-screen') && element.children.length > 1 ? [...element.children] : [element];
}

export function watch(id) {
    const main = document.getElementById(id);
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    const moving = new Set();
    let path = location.pathname;
    let until = 0;

    function reveal(line, index) {
        moving.add(line);
        const animation = line.animate(
            [
                { opacity: 0, filter: 'blur(8px)', transform: 'translateY(14px)' },
                { opacity: 1, filter: 'blur(0)', transform: 'none' },
            ],
            { duration: 700, delay: Math.min(index, MAX_STEPS) * STEP_MS, easing: 'cubic-bezier(0.16, 1, 0.3, 1)', fill: 'backwards' });
        animation.finished.catch(() => { }).finally(() => moving.delete(line));
    }

    const observer = new MutationObserver(records => {
        const now = performance.now();
        if (location.pathname !== path) {
            path = location.pathname;
            until = now + LATE_CONTENT_MS;
        }

        if (now > until || reduced.matches) {
            return;
        }

        const added = new Set(records.flatMap(record => [...record.addedNodes])
            .filter(node => node instanceof HTMLElement && node.isConnected));
        const inside = element => {
            for (let parent = element.parentElement; parent && parent !== main; parent = parent.parentElement) {
                if (added.has(parent) || moving.has(parent)) {
                    return true;
                }
            }

            return false;
        };
        [...added].filter(element => !inside(element)).flatMap(linesOf).forEach(reveal);
    });

    if (main) {
        observer.observe(main, { childList: true, subtree: true });
    }

    return { stop: () => observer.disconnect() };
}
