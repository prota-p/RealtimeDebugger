// Catches keyboard shortcuts for the whole screen (browser APIs C# cannot reach: keydown on document, and suppressing the default). Which key does what is hard-coded.
// How to remove the listener is passed to C# as the return value; nothing is remembered here.

// Ctrl+P (⌘P on mac). Not caught together with Shift or Alt (never takes shortcuts from the browser or other tools).
function isQuickJump(e) {
    return (e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && (e.key === 'p' || e.key === 'P');
}

// ← → (larger with Shift) = step back / forward in time. Not caught in text inputs, select inputs, or inside popovers and dialogs (there, ← → operate within the input).
// The Timeline surface and the chevrons of the value tree (← → close / open) catch them themselves, so they are not caught here (never moves twice).
function isTimeStep(e) {
    if (e.ctrlKey || e.metaKey || e.altKey || (e.key !== 'ArrowLeft' && e.key !== 'ArrowRight')) {
        return false;
    }

    const target = e.target;
    if (target instanceof Element
        && (target.closest('input, textarea, select, [contenteditable=""], [contenteditable="true"], [role="dialog"], [data-timeline-click], [data-value-toggle]'))) {
        return false;
    }

    return document.querySelector('[role="dialog"]') === null;
}

// Right-click: the browser's menu is suppressed on the whole screen (over a data-op-target Blazor shows RTD's menu; elsewhere nothing appears), so that which menu appears does not depend on what is under the pointer.
// In text inputs and with Shift + right-click, the browser's behavior is kept. It does not reach the Blazor side either (so that it does not appear beside RTD's menu).
// From a key (Shift+F10, Menu key), it is suppressed only when a list of targets (data-op-keys) has keyboard focus (the keydown of the list shows the menu).
// A contextmenu from a key is not the right mouse button (button 2).
function onContextMenu(e) {
    const target = e.target;
    if (!(target instanceof Element)) {
        return;
    }

    const inField = target.closest('input, textarea, select, [contenteditable=""], [contenteditable="true"]') !== null;
    if (e.button !== 2) {
        if (!inField && document.activeElement instanceof Element && document.activeElement.closest('[data-op-keys]')) {
            e.preventDefault();
            e.stopImmediatePropagation();
        }

        return;
    }

    if (e.shiftKey || inField) {
        e.stopImmediatePropagation();
        return;
    }

    e.preventDefault();
}

// Substitute for the "clicked point" when operating by key: the bottom left of the selected target in the list with keyboard focus. null if there is none.
export function selectedTargetPoint() {
    const active = document.activeElement;
    const row = active instanceof Element ? active.querySelector('[data-op-target][data-selected="true"]') : null;
    if (row === null) {
        return null;
    }

    const rect = row.getBoundingClientRect();
    return [rect.left + 24, rect.bottom];
}

export function listen(dotNet, keys) {
    const handler = e => {
        if (keys.quickJump && isQuickJump(e)) {
            e.preventDefault();
            dotNet.invokeMethodAsync('OnQuickJumpKeyAsync');
        } else if (keys.timeStep && isTimeStep(e)) {
            e.preventDefault();
            dotNet.invokeMethodAsync('OnTimeStepKeyAsync', e.key === 'ArrowRight', e.shiftKey);
        }
    };

    // Caught in the capture phase (so that it arrives even if an input or the like would stop it first).
    document.addEventListener('keydown', handler, true);
    // Watched in the capture phase of window (before Blazor's listener. If stopped, it does not reach Blazor).
    window.addEventListener('contextmenu', onContextMenu, true);
    return {
        stop: () => {
            document.removeEventListener('keydown', handler, true);
            window.removeEventListener('contextmenu', onContextMenu, true);
        },
    };
}
