const boardAnimations = new WeakMap();

// The component has already rendered the new perspective. Start it at the old
// orientation, then turn the board while keeping every piece and label upright.
export async function animateBoardReverse(board) {
    if (!board) return;
    const previous = boardAnimations.get(board);
    if (previous) for (const animation of previous) animation.cancel();
    if (!board.isConnected || typeof board.animate !== 'function'
        || board.ownerDocument.defaultView.matchMedia?.('(prefers-reduced-motion: reduce)').matches) return;

    const animations = [];
    const completions = [];
    boardAnimations.set(board, animations);
    const timing = { duration: 650, easing: 'cubic-bezier(.45,0,.2,1)', fill: 'both' };
    const track = animation => {
        animations.push(animation);
        const finished = animation.finished;
        // Attach immediately in case a later animate() call throws synchronously.
        finished.catch(() => {});
        completions.push(finished);
    };
    try {
        track(board.animate([
            { transform: 'rotate(-180deg) scale(1)', offset: 0 },
            { transform: 'rotate(-90deg) scale(.82)', offset: .5 },
            { transform: 'rotate(0deg) scale(1)', offset: 1 }
        ], timing));
        for (const element of board.querySelectorAll('.chess-piece, .rank-label, .file-label')) {
            track(element.animate([
                { transform: 'rotate(180deg)', offset: 0 },
                { transform: 'rotate(90deg)', offset: .5 },
                { transform: 'rotate(0deg)', offset: 1 }
            ], timing));
        }
        await Promise.all(completions);
    } catch {
        // Navigation, another reverse or a browser cancellation can end the effect.
    } finally {
        for (const animation of animations) animation.cancel();
        if (boardAnimations.get(board) === animations) boardAnimations.delete(board);
    }
}

// Pointer dragging supplements the normal card buttons for mouse, pen and touch.
// Only the C# component can accept a card; this module supplies its local ID.
export function bindCardDrag(root, dotnet) {
    const doc = root.ownerDocument;
    const win = doc.defaultView;
    let active = null;
    let suppressClick = false;
    let disposed = false;

    const sourceFor = target => target?.closest?.('button.hand-card[data-card-id]');
    const sourceEnabled = source => root.contains(source) && !source.disabled && !source.closest('[inert]');
    const targetFor = () => root.querySelector('[data-card-drop]');
    const targetEnabled = target => target && target.dataset.dropEnabled === 'true' && !target.closest('[inert]');
    const containsPoint = (element, x, y) => {
        const rect = element.getBoundingClientRect();
        return x >= rect.left && x <= rect.right && y >= rect.top && y <= rect.bottom;
    };

    function clean() {
        const previous = active;
        active = null;
        if (!previous) return;
        previous.source.classList.remove('card-dragging');
        previous.target?.classList.remove('card-drop-over');
        previous.ghost?.remove();
        try {
            if (previous.source.hasPointerCapture?.(previous.pointerId))
                previous.source.releasePointerCapture(previous.pointerId);
        } catch { /* The browser may already have cancelled the pointer. */ }
    }

    function cancel() {
        if (active?.dragging) suppressClick = true;
        clean();
    }

    function pointerDown(event) {
        if (disposed || active || event.button !== 0 || event.isPrimary === false) return;
        suppressClick = false;
        const source = sourceFor(event.target);
        if (!source || !sourceEnabled(source) || !targetEnabled(targetFor())) return;
        const cardId = Number(source.dataset.cardId);
        if (source.dataset.cardId === '' || !Number.isSafeInteger(cardId) || cardId < 0) return;
        const rect = source.getBoundingClientRect();
        active = {
            source, cardId, pointerId: event.pointerId, pointerType: event.pointerType,
            x: event.clientX, y: event.clientY,
            offsetX: event.clientX - rect.left, offsetY: event.clientY - rect.top,
            width: rect.width, height: rect.height, dragging: false, ghost: null, target: null
        };
    }

    function pointerMove(event) {
        if (!active || event.pointerId !== active.pointerId) return;
        if (!sourceEnabled(active.source) || !targetEnabled(targetFor())) { cancel(); return; }
        if (!active.dragging) {
            const dx = event.clientX - active.x, dy = event.clientY - active.y;
            if (Math.hypot(dx, dy) < 8) return;
            // Horizontal touch gestures belong to the scrollable hand.
            if (active.pointerType === 'touch' && Math.abs(dx) > Math.abs(dy)) { clean(); return; }
            active.dragging = true;
            const ghost = active.source.cloneNode(true);
            ghost.removeAttribute('id');
            ghost.removeAttribute('data-card-id');
            for (const element of ghost.querySelectorAll('[id]')) element.removeAttribute('id');
            ghost.setAttribute('aria-hidden', 'true');
            ghost.setAttribute('inert', '');
            ghost.tabIndex = -1;
            ghost.classList.add('card-drag-ghost');
            Object.assign(ghost.style, {
                position: 'fixed', left: '0', top: '0', width: `${active.width}px`,
                height: `${active.height}px`, margin: '0', pointerEvents: 'none', zIndex: '1000'
            });
            active.ghost = ghost;
            doc.body.appendChild(ghost);
            active.source.classList.add('card-dragging');
            try { active.source.setPointerCapture?.(active.pointerId); } catch { }
        }
        if (event.cancelable) event.preventDefault();
        active.ghost.style.transform = `translate(${event.clientX - active.offsetX}px, ${event.clientY - active.offsetY}px)`;
        const target = targetFor();
        if (active.target !== target) active.target?.classList.remove('card-drop-over');
        active.target = target;
        target.classList.toggle('card-drop-over', containsPoint(target, event.clientX, event.clientY));
    }

    function pointerUp(event) {
        if (!active || event.pointerId !== active.pointerId) return;
        const { source, cardId, dragging } = active;
        const target = targetFor();
        const accepted = dragging && sourceEnabled(source) && targetEnabled(target)
            && containsPoint(target, event.clientX, event.clientY);
        if (dragging) {
            suppressClick = true;
            if (event.cancelable) event.preventDefault();
        }
        clean();
        if (accepted) {
            // A disposed .NET component or a rejected game action must not leave a ghost behind.
            void Promise.resolve().then(() => {
                if (!disposed) return dotnet.invokeMethodAsync('DropCard', cardId);
            }).catch(() => {});
        }
    }

    function pointerCancel(event) {
        if (active?.pointerId === event.pointerId) cancel();
    }

    function click(event) {
        if (!suppressClick || event.detail === 0) return;
        suppressClick = false;
        event.preventDefault();
        event.stopImmediatePropagation();
    }

    function nativeDrag(event) {
        if (sourceFor(event.target)) event.preventDefault();
    }

    function keyDown(event) {
        if (event.key === 'Escape') cancel();
    }

    root.addEventListener('pointerdown', pointerDown);
    root.addEventListener('click', click, true);
    root.addEventListener('dragstart', nativeDrag);
    win.addEventListener('pointermove', pointerMove, { passive: false });
    win.addEventListener('pointerup', pointerUp);
    win.addEventListener('pointercancel', pointerCancel);
    win.addEventListener('lostpointercapture', pointerCancel);
    win.addEventListener('blur', cancel);
    win.addEventListener('keydown', keyDown);

    return {
        cancel,
        dispose() {
            if (disposed) return;
            disposed = true;
            clean();
            root.removeEventListener('pointerdown', pointerDown);
            root.removeEventListener('click', click, true);
            root.removeEventListener('dragstart', nativeDrag);
            win.removeEventListener('pointermove', pointerMove);
            win.removeEventListener('pointerup', pointerUp);
            win.removeEventListener('pointercancel', pointerCancel);
            win.removeEventListener('lostpointercapture', pointerCancel);
            win.removeEventListener('blur', cancel);
            win.removeEventListener('keydown', keyDown);
        }
    };
}
