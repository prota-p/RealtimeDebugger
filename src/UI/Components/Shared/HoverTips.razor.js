// Shows the hover text (`title`, and the `<title>` of an SVG mark) of what is under the pointer in one box of our own, sooner than the browser does
// (the delay and the look of the browser's own hover cannot be changed from a page). While its box is up, the texts are taken out of the element and
// its ancestors, so that the browser's hover does not come up as well; they are put back when the pointer leaves.
// The watch holds what only JS can hold (timers, the element under the pointer, the texts taken out). C# holds the way to remove it as the return value.

const HOLDER = '[title], svg, g';

// The elements from `start` up to the root that carry a hover text, nearest first.
function holders(start) {
    const found = [];
    for (let el = start instanceof Element ? start.closest(HOLDER) : null; el !== null; el = el.parentElement?.closest(HOLDER) ?? null) {
        if ((el.getAttribute('title') ?? '') !== '' || (svgTitle(el)?.textContent ?? '') !== '') {
            found.push(el);
        }
    }

    return found;
}

function svgTitle(el) {
    if (!(el instanceof SVGElement)) {
        return null;
    }

    for (const child of el.children) {
        if (child.tagName === 'title') {
            return child;
        }
    }

    return null;
}

function place(box, anchor, pointerX, pointerY) {
    const gap = 6;
    const margin = 4;
    const rect = anchor.getBoundingClientRect();

    // Measured at the corner: where the box was last would narrow it against the right edge and make it taller than it will be.
    box.style.left = '0px';
    box.style.top = '0px';
    const width = box.offsetWidth;
    const height = box.offsetHeight;

    // A tall target (a pane, a track) is anchored at the pointer; a small one at its own edge, so that the box does not move with the pointer.
    const tall = rect.height > 48;
    const below = tall ? pointerY + 18 : rect.bottom + gap;
    const above = (tall ? pointerY - 12 : rect.top - gap) - height;
    const top = below + height + margin <= window.innerHeight || above < margin ? below : above;
    const wanted = Math.min(Math.max(pointerX - 12, rect.left), Math.max(rect.left, rect.right - 24));
    const left = Math.max(margin, Math.min(wanted, window.innerWidth - width - margin));
    box.style.left = `${left}px`;
    box.style.top = `${Math.max(margin, top)}px`;
}

export function listen(restMilliseconds, graceMilliseconds) {
    const box = document.createElement('div');
    box.className = 'hover-tip';
    box.setAttribute('role', 'tooltip');
    box.hidden = true;
    document.body.appendChild(box);

    const watch = {
        anchor: null,     // the nearest element with a text, while the pointer (or the keyboard focus) is on it
        taken: [],        // { el, text, node } of each text taken out (node = the text holder of an SVG title)
        timer: 0,
        hiddenAt: -Infinity,
        inside: false,    // the pointer is over the page
        frame: 0,
        muted: false,     // dismissed by a press or Esc, until the pointer leaves the target
        x: 0,
        y: 0,
    };

    // The screen is drawn again under a pointer that does not move (a live list on every tick), and no pointer event tells of it. So every change of
    // a text or of the elements is followed by a look at what is under the pointer now: a text Blazor wrote again is taken out too, a text Blazor removed
    // is forgotten (never put a stale one back), and a new element under the pointer becomes the target.
    const observer = new MutationObserver(records => {
        let rewritten = false;
        for (const record of records) {
            const entry = record.type === 'attributes' ? watch.taken.find(taken => taken.el === record.target && taken.node === null) : undefined;
            if (entry === undefined) {
                continue;
            }

            const written = entry.el.getAttribute('title');
            entry.text = written;
            rewritten = true;
            if (written !== null) {
                entry.el.removeAttribute('title');
            }
        }

        observer.takeRecords();
        if (rewritten && watch.anchor !== null && !box.hidden) {
            show();
        }

        cancelAnimationFrame(watch.frame);
        watch.frame = requestAnimationFrame(recheck);
    });

    function recheck() {
        if (!watch.inside) {
            return;
        }

        const wasUp = !box.hidden;
        if (watch.anchor !== null && !watch.anchor.isConnected) {
            leave();
        }

        const under = document.elementFromPoint(watch.x, watch.y);
        if (under !== null) {
            enter(under, watch.x, watch.y, wasUp);
        }
    }

    function takeOut(start) {
        for (const el of holders(start)) {
            if (el.hasAttribute('title')) {
                watch.taken.push({ el, text: el.getAttribute('title'), node: null });
                el.removeAttribute('title');
            }

            const title = svgTitle(el);
            if (title !== null && title.firstChild !== null) {
                watch.taken.push({ el, text: title.firstChild.data, node: title.firstChild });
                title.firstChild.data = '';
            }
        }

        observer.takeRecords();
    }

    function putBack() {
        for (const taken of watch.taken) {
            if (taken.node !== null) {
                taken.node.data = taken.text;
            } else if (taken.text !== null && taken.el.isConnected) {
                taken.el.setAttribute('title', taken.text);
            }
        }

        watch.taken = [];
        observer.takeRecords();
    }

    function show() {
        const text = watch.taken.find(taken => taken.text)?.text;
        if (watch.muted) {
            return;
        }

        if (watch.anchor === null || !watch.anchor.isConnected || !text) {
            leave();
            return;
        }

        box.textContent = text;
        box.hidden = false;
        place(box, watch.anchor, watch.x, watch.y);
        observer.takeRecords();
    }

    function leave() {
        clearTimeout(watch.timer);
        if (!box.hidden) {
            box.hidden = true;
            watch.hiddenAt = performance.now();
        }

        putBack();
        watch.anchor = null;
        watch.muted = false;
    }

    // A press or Esc: the box goes and does not come back until the pointer leaves this target. The texts stay taken out, so the browser's hover does not come up in its place.
    function dismiss() {
        clearTimeout(watch.timer);
        box.hidden = true;
        watch.hiddenAt = -Infinity;
        watch.muted = watch.anchor !== null;
    }

    function enter(start, x, y, immediately) {
        // Still on the same target: its text is taken out while the pointer is on it, so it is told by containment and not by looking for the text again.
        // A nearer text inside it (a mark in a button with its own text) is a new target.
        if (watch.anchor !== null && start instanceof Node && watch.anchor.contains(start)) {
            const nearer = holders(start)[0] ?? null;
            if (nearer === null || nearer === watch.anchor || !watch.anchor.contains(nearer)) {
                // A text written again above the target (Blazor drew it again) would come up as the browser's hover: take it out too.
                if (nearer !== null && nearer !== watch.anchor) {
                    takeOut(start);
                }

                return;
            }
        }

        leave();
        const anchor = holders(start)[0] ?? null;
        if (anchor === null) {
            return;
        }

        watch.anchor = anchor;
        watch.x = x;
        watch.y = y;
        takeOut(start);

        // Moving on from one box to the next thing shows at once (reading a row of buttons one by one).
        const wait = immediately || performance.now() - watch.hiddenAt < graceMilliseconds ? 0 : restMilliseconds;
        watch.timer = setTimeout(show, wait);
    }

    const onMove = e => {
        if (e.pointerType === 'touch') {
            return;
        }

        watch.inside = true;
        watch.x = e.clientX;
        watch.y = e.clientY;
        enter(e.target, e.clientX, e.clientY, false);
        if (watch.anchor !== null && !watch.anchor.isConnected) {
            leave();
        }
    };

    const onLeaveWindow = () => {
        watch.inside = false;
        leave();
    };

    const onFocus = e => {
        if (e.target instanceof Element && e.target.matches(':focus-visible') && !e.target.matches('input, textarea, select')) {
            const rect = e.target.getBoundingClientRect();
            enter(e.target, rect.left, rect.bottom, true);
        }
    };

    // Only a scroll that moves the target hides its text (a live list elsewhere scrolls on every tick).
    const onScroll = e => {
        if (watch.anchor !== null && e.target instanceof Node && e.target.contains(watch.anchor)) {
            leave();
        }
    };

    const onKey = e => {
        if (e.key === 'Escape') {
            dismiss();
        }
    };

    observer.observe(document.body, { attributes: true, attributeFilter: ['title'], childList: true, subtree: true });
    document.addEventListener('pointermove', onMove, true);
    document.addEventListener('pointerdown', dismiss, true);
    document.documentElement.addEventListener('pointerleave', onLeaveWindow);
    document.addEventListener('focusin', onFocus, true);
    document.addEventListener('focusout', leave, true);
    document.addEventListener('keydown', onKey, true);
    document.addEventListener('scroll', onScroll, true);
    window.addEventListener('blur', leave);
    return {
        stop: () => {
            document.removeEventListener('pointermove', onMove, true);
            document.removeEventListener('pointerdown', dismiss, true);
            document.documentElement.removeEventListener('pointerleave', onLeaveWindow);
            observer.disconnect();
            cancelAnimationFrame(watch.frame);
            document.removeEventListener('focusin', onFocus, true);
            document.removeEventListener('focusout', leave, true);
            document.removeEventListener('keydown', onKey, true);
            document.removeEventListener('scroll', onScroll, true);
            window.removeEventListener('blur', leave);
            leave();
            box.remove();
        },
    };
}
