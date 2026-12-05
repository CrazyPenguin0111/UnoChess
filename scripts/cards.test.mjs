import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

// Exercise the production pointer controller without browser or network dependencies.
const source = await readFile(new URL('../UnoChess.Web/wwwroot/js/cards.js', import.meta.url), 'utf8');
const { bindCardDrag, animateBoardReverse } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));

class Events {
    listeners = new Map();
    addEventListener(type, handler) {
        const handlers = this.listeners.get(type) ?? [];
        handlers.push(handler);
        this.listeners.set(type, handlers);
    }
    removeEventListener(type, handler) {
        this.listeners.set(type, (this.listeners.get(type) ?? []).filter(item => item !== handler));
    }
    emit(type, values = {}) {
        const event = {
            target: this, pointerId: 1, pointerType: 'mouse', button: 0, isPrimary: true,
            clientX: 30, clientY: 330, cancelable: true, detail: 1, prevented: false, stopped: false,
            preventDefault() { this.prevented = true; },
            stopImmediatePropagation() { this.stopped = true; }, ...values
        };
        for (const handler of this.listeners.get(type) ?? []) {
            handler(event);
            if (event.stopped) break;
        }
        return event;
    }
    get listenerCount() { return [...this.listeners.values()].reduce((sum, handlers) => sum + handlers.length, 0); }
}

class Element extends Events {
    children = [];
    parentElement = null;
    dataset = {};
    style = {};
    attributes = new Map();
    classes = new Set();
    disabled = false;
    capturedPointer = null;
    rect = { left: 0, top: 0, right: 100, bottom: 100, width: 100, height: 100 };
    constructor(doc, name = 'div') {
        super(); this.ownerDocument = doc; this.name = name;
        this.classList = {
            add: value => this.classes.add(value),
            remove: value => this.classes.delete(value),
            contains: value => this.classes.has(value),
            toggle: (value, enabled) => enabled ? this.classes.add(value) : this.classes.delete(value)
        };
    }
    appendChild(element) { element.parentElement = this; this.children.push(element); return element; }
    remove() {
        if (this.parentElement) this.parentElement.children = this.parentElement.children.filter(item => item !== this);
        this.parentElement = null;
    }
    contains(element) { return element === this || this.children.some(child => child.contains(element)); }
    matches(selector) {
        if (selector === 'button.hand-card[data-card-id]')
            return this.name === 'button' && this.classes.has('hand-card') && this.dataset.cardId !== undefined;
        if (selector === '[data-card-drop]') return this.dataset.cardDrop !== undefined;
        if (selector === '[inert]') return this.attributes.has('inert');
        if (selector === '[id]') return this.attributes.has('id');
        throw new Error(`Unknown test selector: ${selector}`);
    }
    closest(selector) {
        for (let element = this; element; element = element.parentElement) if (element.matches(selector)) return element;
        return null;
    }
    querySelectorAll(selector) {
        return this.children.flatMap(child => [...(child.matches(selector) ? [child] : []), ...child.querySelectorAll(selector)]);
    }
    querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
    setAttribute(name, value) { this.attributes.set(name, value); }
    removeAttribute(name) {
        this.attributes.delete(name);
        if (name === 'data-card-id') delete this.dataset.cardId;
    }
    getBoundingClientRect() { return this.rect; }
    setPointerCapture(id) { this.capturedPointer = id; }
    hasPointerCapture(id) { return this.capturedPointer === id; }
    releasePointerCapture() { this.capturedPointer = null; }
    cloneNode(deep) {
        const clone = new Element(this.ownerDocument, this.name);
        clone.dataset = { ...this.dataset };
        clone.attributes = new Map(this.attributes);
        clone.classes = new Set(this.classes);
        clone.rect = { ...this.rect };
        if (deep) for (const child of this.children) clone.appendChild(child.cloneNode(true));
        return clone;
    }
}

function fixture(callback) {
    const win = new Events();
    const doc = { defaultView: win };
    doc.body = new Element(doc, 'body');
    const root = doc.body.appendChild(new Element(doc));
    const card = root.appendChild(new Element(doc, 'button'));
    card.classList.add('hand-card');
    card.dataset.cardId = '0';
    card.rect = { left: 10, top: 300, right: 90, bottom: 420, width: 80, height: 120 };
    const face = card.appendChild(new Element(doc));
    const target = root.appendChild(new Element(doc));
    target.dataset.cardDrop = '';
    target.dataset.dropEnabled = 'true';
    target.rect = { left: 200, top: 80, right: 300, bottom: 220, width: 100, height: 140 };
    const calls = [];
    const binding = bindCardDrag(root, {
        async invokeMethodAsync(method, id) { calls.push({ method, id }); await callback?.(); }
    });
    const down = (values = {}) => root.emit('pointerdown', { target: face, ...values });
    const move = (values = {}) => win.emit('pointermove', { clientX: 250, clientY: 150, ...values });
    const up = (values = {}) => win.emit('pointerup', { clientX: 250, clientY: 150, ...values });
    const ghosts = () => doc.body.children.filter(element => element.classes.has('card-drag-ghost'));
    return { win, doc, root, card, face, target, calls, binding, down, move, up, ghosts };
}
async function flush() { for (let i = 0; i < 8; i++) await Promise.resolve(); }
function clean(f) {
    assert.equal(f.ghosts().length, 0, 'Drag ghost is removed');
    assert.equal(f.card.classList.contains('card-dragging'), false, 'Source returns to its normal state');
    assert.equal(f.target.classList.contains('card-drop-over'), false, 'Drop highlight is removed');
    assert.equal(f.card.capturedPointer, null, 'Pointer capture is released');
}
const tests = [];
function test(name, run) { tests.push({ name, run }); }

test('a tap or movement below eight pixels remains a normal card click', async () => {
    const f = fixture();
    f.down(); f.move({ clientX: 37, clientY: 330 }); f.up({ clientX: 37, clientY: 330 });
    assert.equal(f.root.emit('click', { target: f.face }).prevented, false);
    await flush(); assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
});

test('a mouse drag drops card zero once and suppresses only its follow-up click', async () => {
    const f = fixture();
    f.down(); f.move({ clientX: 38, clientY: 330 });
    assert.equal(f.ghosts().length, 1, 'Eight pixels starts dragging');
    assert.equal(f.card.classList.contains('card-dragging'), true);
    const move = f.move();
    assert.equal(move.prevented, true);
    assert.equal(f.target.classList.contains('card-drop-over'), true);
    assert.equal(f.ghosts()[0].style.transform, 'translate(230px, 120px)');
    f.up(); await flush();
    assert.deepEqual(f.calls, [{ method: 'DropCard', id: 0 }]); clean(f);
    const click = f.root.emit('click', { target: f.target });
    assert.equal(click.prevented, true); assert.equal(click.stopped, true);
    f.down(); f.up({ clientX: 30, clientY: 330 });
    assert.equal(f.root.emit('click', { target: f.face }).prevented, false);
    f.binding.dispose();
});

test('touch vertical dragging works while a horizontal swipe remains available to scrolling', async () => {
    const f = fixture();
    f.down({ pointerType: 'touch' });
    assert.equal(f.move({ clientX: 50, clientY: 331 }).prevented, false);
    f.up(); await flush(); assert.deepEqual(f.calls, []); clean(f);
    f.down({ pointerType: 'touch' });
    assert.equal(f.move({ clientX: 31, clientY: 310 }).prevented, true);
    f.move(); f.up(); await flush();
    assert.deepEqual(f.calls, [{ method: 'DropCard', id: 0 }]); clean(f); f.binding.dispose();
});

test('disabled cards, disabled destinations and invalid card IDs cannot begin a drag', async () => {
    for (const setup of [f => f.card.disabled = true, f => f.target.dataset.dropEnabled = 'false',
        f => f.card.dataset.cardId = 'bad', f => f.card.dataset.cardId = '', f => f.card.dataset.cardId = '-1']) {
        const f = fixture(); setup(f); f.down(); f.move(); f.up(); await flush();
        assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
    }
});

test('dropping outside the discard pile cancels without submitting a card', async () => {
    const f = fixture(); f.down(); f.move();
    f.move({ clientX: 350, clientY: 150 });
    assert.equal(f.target.classList.contains('card-drop-over'), false);
    f.up({ clientX: 350, clientY: 150 }); await flush();
    assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
});

test('a card or destination disabled during a drag is rechecked at release', async () => {
    for (const setup of [f => f.card.disabled = true, f => f.target.dataset.dropEnabled = 'false',
        f => f.card.remove(), f => f.root.setAttribute('inert', '')]) {
        const f = fixture(); f.down(); f.move(); setup(f); f.up(); await flush();
        assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
    }
});

test('secondary buttons and unrelated pointers cannot start or complete a drop', async () => {
    const f = fixture(); f.down({ button: 2 }); f.move(); assert.equal(f.ghosts().length, 0);
    f.down({ isPrimary: false }); f.move(); assert.equal(f.ghosts().length, 0);
    f.down(); f.move(); f.up({ pointerId: 2 });
    assert.equal(f.ghosts().length, 1); assert.deepEqual(f.calls, []);
    f.up(); await flush(); assert.equal(f.calls.length, 1); clean(f); f.binding.dispose();
});

test('pointer cancellation, lost capture, Escape, blur and explicit cancellation all clean up', async () => {
    for (const stop of [f => f.win.emit('pointercancel'), f => f.win.emit('lostpointercapture'),
        f => f.win.emit('keydown', { key: 'Escape' }), f => f.win.emit('blur'), f => f.binding.cancel()]) {
        const f = fixture(); f.down(); f.move(); stop(f); f.up(); await flush();
        assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
    }
});

test('a modal appearing during movement cancels the drag', async () => {
    const f = fixture(); f.down(); f.move(); f.root.setAttribute('inert', ''); f.move(); f.up();
    await flush(); assert.deepEqual(f.calls, []); clean(f); f.binding.dispose();
});

test('keyboard card activation is not swallowed after a cancelled drag', () => {
    const f = fixture(); f.down(); f.move(); f.binding.cancel();
    assert.equal(f.root.emit('click', { target: f.face, detail: 0 }).prevented, false);
    clean(f); f.binding.dispose();
});

test('disposing a live binding removes listeners and prevents queued callbacks', async () => {
    const f = fixture(); f.down(); f.move(); f.up(); f.binding.dispose(); f.binding.dispose();
    await flush(); assert.deepEqual(f.calls, []); clean(f);
    assert.equal(f.root.listenerCount, 0); assert.equal(f.win.listenerCount, 0);
    f.down(); f.move(); f.up(); await flush(); assert.deepEqual(f.calls, []);
});

test('a rejected asynchronous .NET callback leaves no drag state or unhandled rejection', async () => {
    const f = fixture(() => { throw new Error('Component was disposed'); });
    f.down(); f.move(); f.up(); await flush();
    assert.equal(f.calls.length, 1); clean(f); f.binding.dispose();
});

function reverseFixture({ reducedMotion = false, connected = true } = {}) {
    const animations = [];
    const animate = (frames, timing) => {
        let resolve, reject, settled = false;
        const animation = {
            frames, timing: { ...timing }, cancelled: false,
            finished: new Promise((yes, no) => { resolve = yes; reject = no; }),
            finish() { settled = true; resolve(); },
            fail() { settled = true; reject(new Error('Animation failed')); },
            cancel() {
                this.cancelled = true;
                if (!settled) { settled = true; reject(new Error('Animation cancelled')); }
            }
        };
        animations.push(animation);
        return animation;
    };
    const children = Array.from({ length: 4 }, () => ({ animate }));
    const board = {
        isConnected: connected, animate,
        ownerDocument: { defaultView: { matchMedia(query) {
            assert.equal(query, '(prefers-reduced-motion: reduce)');
            return { matches: reducedMotion };
        } } },
        querySelectorAll(selector) {
            assert.equal(selector, '.chess-piece, .rank-label, .file-label');
            return children;
        }
    };
    return { board, children, animations };
}

test('reverse rotates the board 180 degrees while pieces and labels counterrotate in sync', async () => {
    const f = reverseFixture();
    let finished = false;
    const pending = animateBoardReverse(f.board).then(() => { finished = true; });
    assert.equal(f.animations.length, 5);
    const board = f.animations[0];
    assert.deepEqual(board.frames.map(frame => frame.transform), [
        'rotate(-180deg) scale(1)', 'rotate(-90deg) scale(.82)', 'rotate(0deg) scale(1)'
    ]);
    assert.equal(board.timing.duration, 650);
    for (const child of f.animations.slice(1)) {
        assert.deepEqual(child.frames.map(frame => frame.transform), ['rotate(180deg)', 'rotate(90deg)', 'rotate(0deg)']);
        assert.deepEqual(child.frames.map(frame => frame.offset), board.frames.map(frame => frame.offset));
        assert.deepEqual(child.timing, board.timing);
    }
    await flush(); assert.equal(finished, false, 'Caller remains blocked while the board is rotating');
    for (const animation of f.animations) animation.finish();
    await pending;
    assert.equal(finished, true);
    assert.ok(f.animations.every(animation => animation.cancelled), 'Finished effects release their transforms');
});

test('reverse skips reduced motion, detached boards and browsers without animation support', async () => {
    for (const options of [{ reducedMotion: true }, { connected: false }, {}]) {
        const f = reverseFixture(options);
        if (!options.reducedMotion && options.connected !== false) delete f.board.animate;
        await animateBoardReverse(f.board);
        assert.equal(f.animations.length, 0);
    }
    await animateBoardReverse(null);
});

test('a second reverse cancels the previous effects without cancelling the newer animation', async () => {
    const f = reverseFixture();
    const first = animateBoardReverse(f.board);
    const previous = [...f.animations];
    const second = animateBoardReverse(f.board);
    const current = f.animations.slice(previous.length);
    assert.ok(previous.every(animation => animation.cancelled));
    await first;
    assert.ok(current.every(animation => !animation.cancelled));
    for (const animation of current) animation.finish();
    await second;
    assert.ok(current.every(animation => animation.cancelled));
});

test('a rejected reverse effect releases the remaining effects and resolves safely', async () => {
    const f = reverseFixture();
    const pending = animateBoardReverse(f.board);
    f.animations[2].fail();
    await pending;
    assert.ok(f.animations.every(animation => animation.cancelled));
});

test('partial reverse creation failures clean up effects that already started', async () => {
    const f = reverseFixture();
    f.children[1].animate = () => { throw new Error('Element was detached'); };
    await animateBoardReverse(f.board);
    assert.equal(f.animations.length, 2);
    assert.ok(f.animations.every(animation => animation.cancelled));
});

for (const { name, run } of tests) {
    await run();
    console.log(`PASS ${name}`);
}
console.log(`${tests.length} card interaction tests passed.`);
