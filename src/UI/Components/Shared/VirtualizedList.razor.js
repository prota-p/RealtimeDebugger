// Only the scroll position and the height of the container (browser APIs C# cannot reach). C# holds the range to draw and the position it remembers; C# passes that position.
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
        state.dotNet.invokeMethodAsync('OnViewportChangedAsync', container.scrollTop, container.clientHeight, isAtEnd(container));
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
    return { top: container.scrollTop, height: container.clientHeight };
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

function moveTo(container, top) {
    const before = container.scrollTop;
    container.scrollTop = top;
    return container.scrollTop !== before ? container.scrollTop : null;
}

export function scrollIntoView(container, index, itemSize) {
    if (!container) {
        return null;
    }

    const top = index * itemSize;
    const bottom = top + itemSize;
    const viewTop = container.scrollTop;
    const viewBottom = viewTop + container.clientHeight;

    // A row already visible is not moved (so that the clicked row does not jump).
    if (top >= viewTop && bottom <= viewBottom) {
        return null;
    }

    return moveTo(container, Math.max(0, top - container.clientHeight / 2));
}

// Scrolls only while the current position is still expectedTop (the position C# last knew). If it differs, a person moved it first, so a scroll arriving late does nothing.
// The comparison and the scroll run in one thread, so a person's scroll cannot come in between. null = unconditional.
export function scrollToEnd(container, expectedTop) {
    if (!container || (expectedTop !== null && expectedTop !== undefined && Math.abs(container.scrollTop - expectedTop) > 1)) {
        return null;
    }

    return moveTo(container, container.scrollHeight);
}

// The end check has 1px of tolerance (avoids "following stops although it is at the end" with fractional scroll positions).
function isAtEnd(container) {
    return container.scrollTop + container.clientHeight >= container.scrollHeight - 1;
}

export function shiftBy(container, px) {
    return container ? moveTo(container, Math.max(0, container.scrollTop + px)) : null;
}
