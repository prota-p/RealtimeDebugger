// Only the scroll position and container width (browser APIs C# cannot reach). The C# side owns column calculation, display logic and the position it remembers.
// Functions that scroll return the position after scrolling, or null if it did not move.

const states = new WeakMap();

// scroll / resize arrive in succession, so they are thinned to once per frame. Returns what is measured now.
export function observe(container, dotNet) {
    if (!container) {
        return null;
    }

    const state = { dotNet, frame: 0 };

    const notify = () => {
        state.frame = 0;
        state.dotNet.invokeMethodAsync('OnViewportScrolledAsync', container.scrollLeft, container.clientWidth, isAtEnd(container));
    };

    state.schedule = () => {
        if (state.frame === 0) {
            state.frame = requestAnimationFrame(notify);
        }
    };

    state.resizeObserver = new ResizeObserver(state.schedule);
    container.addEventListener('scroll', state.schedule, { passive: true });
    state.resizeObserver.observe(container);
    states.set(container, state);
    return { left: container.scrollLeft, width: container.clientWidth };
}

export function unobserve(container) {
    const state = container && states.get(container);
    if (!state) {
        return;
    }

    if (state.frame !== 0) {
        cancelAnimationFrame(state.frame);
    }

    container.removeEventListener('scroll', state.schedule);
    state.resizeObserver.disconnect();
    states.delete(container);
}

function moveTo(container, left) {
    const before = container.scrollLeft;
    container.scrollLeft = left;
    return container.scrollLeft !== before ? container.scrollLeft : null;
}

export function scrollTo(container, left) {
    return container ? moveTo(container, left) : null;
}

// Scrolls only while the current position is still expectedLeft (the position C# last knew). If it differs, a person moved it first, so a scroll arriving late does nothing.
// The comparison and the scroll run in one thread, so a person's scroll cannot come in between. null = unconditional.
export function scrollToEnd(container, expectedLeft) {
    if (!container || (expectedLeft !== null && expectedLeft !== undefined && Math.abs(container.scrollLeft - expectedLeft) > 1)) {
        return null;
    }

    return moveTo(container, container.scrollWidth);
}

// The right end check has 1px of tolerance (avoids "following stops although it is at the right end" with fractional scroll positions).
function isAtEnd(container) {
    return container.scrollLeft + container.clientWidth >= container.scrollWidth - 1;
}
