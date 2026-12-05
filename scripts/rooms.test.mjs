import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

// The production transport runs unchanged except for its deployment configuration.
// Fake peers, callbacks and a virtual clock make these tests independent of the
// public signaling server, browser permissions and actual elapsed time.
const source = (await readFile(new URL('../UnoChess.Web/wwwroot/js/rooms.js', import.meta.url), 'utf8'))
    .replace("import { peerOptions } from './config.js';", 'const peerOptions = {};');
const originals = {
    setTimeout: globalThis.setTimeout, clearTimeout: globalThis.clearTimeout,
    setInterval: globalThis.setInterval, clearInterval: globalThis.clearInterval,
    now: Date.now, window: globalThis.window
};
let sequence = 0;

class Clock {
    now = 0;
    nextId = 1;
    jobs = new Map();
    install() {
        globalThis.setTimeout = (fn, delay = 0) => this.add(fn, delay, false);
        globalThis.setInterval = (fn, delay = 0) => this.add(fn, delay, true);
        globalThis.clearTimeout = globalThis.clearInterval = id => this.jobs.delete(id);
        Date.now = () => this.now;
    }
    add(fn, delay, repeat) {
        const id = this.nextId++;
        this.jobs.set(id, { fn, due: this.now + delay, delay, repeat });
        return id;
    }
    tick(ms) {
        const until = this.now + ms;
        let runs = 0;
        while (true) {
            const next = [...this.jobs.entries()].filter(([, job]) => job.due <= until)
                .sort((a, b) => a[1].due - b[1].due || a[0] - b[0])[0];
            if (!next) break;
            assert.ok(++runs < 10000, 'Virtual clock encountered an infinite timer loop');
            const [id, job] = next;
            this.now = job.due;
            if (job.repeat) job.due += Math.max(job.delay, 1);
            else this.jobs.delete(id);
            job.fn();
        }
        this.now = until;
    }
}

class Emitter {
    handlers = new Map();
    on(event, fn) {
        const list = this.handlers.get(event) ?? [];
        list.push(fn);
        this.handlers.set(event, list);
        return this;
    }
    emit(event, ...args) {
        for (const fn of this.handlers.get(event) ?? []) fn(...args);
    }
}

class Connection extends Emitter {
    open = false;
    closed = false;
    sent = [];
    constructor(peer) { super(); this.peer = peer; }
    openNow() { this.open = true; this.emit('open'); }
    send(data) { assert.ok(this.open, 'Cannot send through a closed fake connection'); this.sent.push(data); }
    close() {
        if (this.closed) return;
        this.closed = true;
        this.open = false;
        this.emit('close');
    }
}

class Peer extends Emitter {
    static instances = [];
    connections = [];
    destroyed = false;
    disconnected = false;
    reconnects = 0;
    constructor(id, options) { super(); this.id = id; this.options = options; Peer.instances.push(this); }
    connect(id, options) {
        const connection = new Connection(id);
        connection.options = options;
        this.connections.push(connection);
        return connection;
    }
    accept(connection) { this.connections.push(connection); this.emit('connection', connection); }
    destroy() { this.destroyed = true; for (const connection of this.connections) connection.close(); }
    reconnect() { this.reconnects++; this.disconnected = false; }
}

async function flush() {
    // Drain promise continuations, including the intentionally serialized callback queue.
    for (let i = 0; i < 200; i++) await Promise.resolve();
}
function deferred() {
    let resolve;
    const promise = new Promise(done => { resolve = done; });
    return { promise, resolve };
}
async function fixture(handler) {
    const clock = new Clock();
    clock.install();
    Peer.instances = [];
    globalThis.window = { Peer };
    const rooms = await import('data:text/javascript;base64,' + Buffer.from(source + `\n// fixture ${++sequence}`).toString('base64'));
    const calls = [];
    const callback = {
        async invokeMethodAsync(method, ...args) {
            calls.push({ method, args });
            return handler?.(method, ...args);
        }
    };
    return { rooms, clock, calls, callback };
}
async function hosted(handler) {
    const f = await fixture(handler);
    const ready = f.rooms.create(f.callback);
    const peer = Peer.instances.at(-1);
    peer.emit('open');
    const code = await ready;
    return { ...f, peer, code };
}
async function connected(handler) {
    const f = await hosted(handler);
    const connection = new Connection('guest');
    f.peer.accept(connection);
    connection.openNow();
    await flush();
    return { ...f, connection };
}
const count = (f, name) => f.calls.filter(c => c.method === name).length;
const tests = [];
function test(name, run) { tests.push({ name, run }); }

test('creates an eight-character room and reserves its signaling identifier', async () => {
    const f = await hosted();
    assert.match(f.code, /^[A-HJ-NP-Z2-9]{8}$/);
    assert.equal(f.peer.id, 'unochess-v1-' + f.code);
    assert.equal(count(f, 'OnConnected'), 0);
    f.rooms.close();
});

test('normalizes join codes and rejects invalid room codes before creating a peer', async () => {
    const f = await fixture();
    for (const value of ['', 'ABCD1234', 'ABCDEFGI', 'ABC', 'ABCDEFGHI'])
        assert.throws(() => f.rooms.join(f.callback, value), /eight-character/);
    assert.equal(Peer.instances.length, 0);
    const ready = f.rooms.join(f.callback, ' abcd-2345 ');
    const peer = Peer.instances.at(-1);
    assert.equal(peer.id, undefined);
    peer.emit('open');
    assert.equal(await ready, 'ABCD2345');
    assert.equal(peer.connections[0].peer, 'unochess-v1-ABCD2345');
    assert.deepEqual(peer.connections[0].options, { reliable: true, serialization: 'raw' });
    peer.connections[0].openNow();
    await flush();
    assert.equal(count(f, 'OnConnected'), 1);
    f.rooms.close();
});

test('reserves the second seat during negotiation and rejects every later guest', async () => {
    const f = await hosted();
    const first = new Connection('first');
    const third = new Connection('third');
    f.peer.accept(first);
    f.peer.accept(third);
    third.openNow();
    assert.equal(JSON.parse(third.sent[0]).type, 'rejected');
    f.clock.tick(250);
    assert.ok(third.closed);
    first.openNow();
    await flush();
    f.rooms.send('private state');
    assert.deepEqual(first.sent, ['private state']);
    assert.equal(count(f, 'OnConnected'), 1);
    first.close();
    const replacement = new Connection('replacement');
    f.peer.accept(replacement);
    replacement.openNow();
    assert.equal(JSON.parse(replacement.sent[0]).type, 'rejected');
    f.rooms.close();
});

test('awaits connection initialization and delivers commands in arrival order', async () => {
    const gate = deferred();
    const f = await hosted(method => method === 'OnConnected' ? gate.promise : undefined);
    const connection = new Connection('guest');
    f.peer.accept(connection);
    connection.openNow();
    connection.emit('data', '{"type":"action","revision":1}');
    connection.emit('data', '{"type":"action","revision":2}');
    await flush();
    assert.deepEqual(f.calls.map(c => c.method), ['OnConnected']);
    gate.resolve();
    await flush();
    assert.deepEqual(f.calls.map(c => c.method), ['OnConnected', 'OnMessage', 'OnMessage']);
    assert.deepEqual(f.calls.slice(1).map(c => JSON.parse(c.args[0]).revision), [1, 2]);
    f.rooms.close();
});

test('ignores malformed, non-string and oversized messages', async () => {
    const f = await connected();
    for (const invalid of [{ type: 'action' }, null, '{', 'null', '42', '"text"', 'x'.repeat(65537)])
        f.connection.emit('data', invalid);
    f.connection.emit('data', '{"type":"action"}');
    await flush();
    assert.equal(count(f, 'OnMessage'), 1);
    f.rooms.close();
});

test('handles ping and pong without exposing them as game commands', async () => {
    const f = await connected();
    f.connection.emit('data', '{"type":"ping"}');
    assert.deepEqual(f.connection.sent.map(JSON.parse), [{ type: 'pong' }]);
    f.connection.emit('data', '{"type":"pong"}');
    f.clock.tick(10000);
    assert.deepEqual(f.connection.sent.map(JSON.parse), [{ type: 'pong' }, { type: 'ping' }]);
    await flush();
    assert.equal(count(f, 'OnMessage'), 0);
    f.clock.tick(30000);
    assert.ok(f.connection.closed);
    assert.equal(count(f, 'OnDisconnected'), 1);
    f.rooms.close();
});

test('limits command bursts and accepts commands again in the next window', async () => {
    const f = await connected();
    for (let i = 0; i < 25; i++) f.connection.emit('data', JSON.stringify({ type: 'action', revision: i }));
    await flush();
    assert.equal(count(f, 'OnMessage'), 20);
    f.clock.tick(1001);
    f.connection.emit('data', '{"type":"action","revision":25}');
    await flush();
    assert.equal(count(f, 'OnMessage'), 21);
    f.rooms.close();
});

test('notifies disconnect once and prevents sending after a disconnect', async () => {
    const f = await connected();
    f.connection.close();
    f.connection.close();
    await flush();
    assert.equal(count(f, 'OnDisconnected'), 1);
    assert.throws(() => f.rooms.send('message'), /disconnected/);
    f.rooms.close();
});

test('close rejects an unresolved room creation and stale peer events stay silent', async () => {
    const f = await fixture();
    const pending = f.rooms.create(f.callback);
    const rejection = assert.rejects(pending, /cancelled/);
    const oldPeer = Peer.instances.at(-1);
    f.rooms.close();
    await rejection;
    assert.ok(oldPeer.destroyed);
    const ready = f.rooms.create(f.callback);
    const newPeer = Peer.instances.at(-1);
    oldPeer.emit('open');
    oldPeer.emit('error', { type: 'network' });
    const staleConnection = new Connection('late guest');
    oldPeer.accept(staleConnection);
    assert.ok(staleConnection.closed);
    newPeer.emit('open');
    await ready;
    await flush();
    assert.deepEqual(f.calls, []);
    f.rooms.close();
});

test('stale connection events and queued messages cannot reach a new session', async () => {
    const gate = deferred();
    const f = await connected(method => method === 'OnConnected' ? gate.promise : undefined);
    f.connection.emit('data', '{"type":"action","revision":1}');
    f.rooms.close();
    const newCalls = [];
    const ready = f.rooms.create({ async invokeMethodAsync(method, ...args) { newCalls.push({ method, args }); } });
    Peer.instances.at(-1).emit('open');
    await ready;
    f.connection.emit('data', '{"type":"action","revision":2}');
    f.connection.emit('error');
    f.connection.emit('close');
    f.connection.emit('open');
    gate.resolve();
    await flush();
    assert.deepEqual(newCalls, []);
    assert.equal(count(f, 'OnMessage'), 0);
    f.rooms.close();
});

test('times out an unavailable signaling server without leaving an unresolved promise', async () => {
    const f = await fixture();
    const pending = f.rooms.create(f.callback);
    const rejection = assert.rejects(pending, /timed out/);
    const peer = Peer.instances.at(-1);
    f.clock.tick(25000);
    await rejection;
    assert.ok(peer.destroyed);
    f.rooms.close();
});

test('reports a missing room and does not reconnect a superseded peer', async () => {
    const f = await fixture();
    const ready = f.rooms.join(f.callback, 'ABCD2345');
    const peer = Peer.instances.at(-1);
    peer.emit('open');
    await ready;
    peer.emit('error', { type: 'peer-unavailable' });
    await flush();
    assert.match(f.calls.find(c => c.method === 'OnNetworkError').args[0], /Room not found/);
    peer.disconnected = true;
    peer.emit('disconnected');
    f.rooms.close();
    f.clock.tick(1500);
    assert.equal(peer.reconnects, 0);
});

test('the production serializer constructs and exchanges strings with the actual bundled PeerJS', async () => {
    const f = await fixture();
    const joining = f.rooms.join(f.callback, 'ABCD2345');
    const transportPeer = Peer.instances.at(-1);
    transportPeer.emit('open');
    await joining;
    const transportOptions = transportPeer.connections[0].options;

    // Run the shipped library, not a model of its serializer registry. Signaling
    // and RTC are deliberately offline; only native channel operations are stubbed.
    const sandbox = {
        window: {}, navigator: { userAgent: 'Node compatibility test', platform: 'Linux' },
        console, setTimeout: () => 0, clearTimeout: () => {}, TextEncoder, TextDecoder
    };
    sandbox.window.navigator = sandbox.navigator;
    vm.createContext(sandbox);
    const bundle = await readFile(new URL('../UnoChess.Web/wwwroot/vendor/peerjs.min.js', import.meta.url), 'utf8');
    vm.runInContext(bundle, sandbox);
    // With RTC absent the constructor builds its real registry but does not open
    // a signaling socket. Install the RTC stub only for the connect() contract.
    const actualPeer = new sandbox.window.Peer('offline-regression-test');
    assert.throws(() => actualPeer.connect('other-peer', { serialization: 'none' }), /not a constructor/,
        'The old serializer name reproduces the production join failure');
    class NativeConnection {
        constructor(config) { this.config = config; this.signalingState = 'stable'; }
        createDataChannel(label, options) {
            return { label, ordered: options.ordered, readyState: 'open', bufferedAmount: 0,
                sent: [], listeners: new Map(), send(value) { this.sent.push(value); }, close() {},
                addEventListener(type, handler) { this.listeners.set(type, handler); },
                receive(data) { this.onmessage?.({ data }); this.listeners.get('message')?.({ data }); } };
        }
        async createOffer() { return { type: 'offer', sdp: '' }; }
        async setLocalDescription(description) { this.localDescription = description; }
        close() { this.signalingState = 'closed'; }
    }
    sandbox.RTCPeerConnection = NativeConnection;
    const actualConnection = actualPeer.connect('other-peer', transportOptions);
    assert.equal(actualConnection.serialization, 'raw');
    assert.ok(actualConnection.peerConnection instanceof NativeConnection);
    const received = [];
    actualConnection.on('data', data => received.push(data));
    actualConnection.dataChannel.onopen();
    const message = '{"type":"state","revision":7}';
    actualConnection.send(message);
    actualConnection.dataChannel.receive(message);
    assert.deepEqual(actualConnection.dataChannel.sent, [message]);
    assert.deepEqual(received, [message]);
    await flush();
    actualConnection.close();
    actualPeer.destroy();
    f.rooms.close();
});

test('synchronous peer construction failure rejects promptly and allows a clean retry', async () => {
    const f = await fixture();
    globalThis.window.Peer = class { constructor() { throw new Error('Browser initialization failed'); } };
    await assert.rejects(f.rooms.join(f.callback, 'ABCD2345'), /could not start/);
    assert.equal(f.clock.jobs.size, 0);
    globalThis.window.Peer = Peer;
    const retry = f.rooms.create(f.callback);
    Peer.instances.at(-1).emit('open');
    await retry;
    assert.deepEqual(f.calls, []);
    f.rooms.close();
});

test('synchronous connect failure rejects the join promise and silences late callbacks', async () => {
    const f = await fixture();
    const joining = f.rooms.join(f.callback, 'ABCD2345');
    const rejection = assert.rejects(joining, /could not start/);
    const oldPeer = Peer.instances.at(-1);
    oldPeer.connect = () => { throw new TypeError('Serializer is not a constructor'); };
    assert.doesNotThrow(() => oldPeer.emit('open'));
    await rejection;
    assert.ok(oldPeer.destroyed);
    assert.equal(f.clock.jobs.size, 0);
    oldPeer.emit('open'); oldPeer.emit('error', { type: 'network' }); oldPeer.emit('disconnected');
    f.clock.tick(30000);
    await flush();
    assert.deepEqual(f.calls, []);
    f.rooms.close();
});

test('an unavailable connection result rejects without poisoning cleanup', async () => {
    const f = await fixture();
    const joining = f.rooms.join(f.callback, 'ABCD2345');
    const rejection = assert.rejects(joining, /could not start/);
    const peer = Peer.instances.at(-1);
    peer.connect = () => undefined;
    assert.doesNotThrow(() => peer.emit('open'));
    await rejection;
    assert.ok(peer.destroyed);
    assert.equal(f.clock.jobs.size, 0);
    assert.doesNotThrow(() => f.rooms.close());
});

test('failed or timed-out host negotiations release the seat and cannot interrupt a retry', async () => {
    for (const failure of ['error', 'timeout', 'close']) {
        const f = await hosted();
        const abandoned = new Connection('abandoned');
        f.peer.accept(abandoned);
        if (failure === 'timeout') f.clock.tick(25000);
        else if (failure === 'close') abandoned.close();
        else abandoned.emit('error');
        assert.ok(abandoned.closed);
        assert.deepEqual(f.calls, []);
        const retry = new Connection('retry');
        f.peer.accept(retry); retry.openNow(); await flush();
        abandoned.emit('error'); abandoned.emit('open'); abandoned.emit('data', '{"type":"action"}');
        await flush();
        assert.equal(count(f, 'OnConnected'), 1);
        assert.equal(count(f, 'OnNetworkError'), 0);
        assert.equal(count(f, 'OnDisconnected'), 0);
        assert.equal(count(f, 'OnMessage'), 0);
        f.rooms.send('retry state');
        assert.deepEqual(retry.sent, ['retry state']);
        f.rooms.close();
        assert.equal(f.clock.jobs.size, 0);
    }
});

test('failed guest negotiation reports once, closes resources and ignores delayed events', async () => {
    const f = await fixture();
    const joining = f.rooms.join(f.callback, 'ABCD2345');
    const peer = Peer.instances.at(-1); peer.emit('open'); await joining;
    const pending = peer.connections[0];
    f.clock.tick(25000); await flush();
    assert.equal(count(f, 'OnNetworkError'), 1);
    assert.ok(peer.destroyed && pending.closed);
    assert.equal(f.clock.jobs.size, 0);
    pending.emit('open'); pending.emit('error'); peer.emit('error', { type: 'network' });
    f.clock.tick(30000); await flush();
    assert.equal(count(f, 'OnNetworkError'), 1);
    assert.equal(count(f, 'OnConnected'), 0);
    f.rooms.close();
});

test('closing a room cancels pending third-guest and reconnect timers', async () => {
    const f = await connected();
    const third = new Connection('third');
    f.peer.accept(third);
    f.peer.disconnected = true;
    f.peer.emit('disconnected');
    assert.ok(f.clock.jobs.size > 0);
    f.rooms.close();
    assert.ok(third.closed);
    assert.equal(f.clock.jobs.size, 0);
    third.emit('open');
    f.clock.tick(30000);
    assert.equal(third.sent.length, 0);
    assert.equal(f.peer.reconnects, 0);
});

let failures = 0;
try {
    for (const { name, run } of tests) {
        try { await run(); console.log('PASS ' + name); }
        catch (error) { failures++; console.error('FAIL ' + name); console.error(error); }
    }
} finally {
    globalThis.setTimeout = originals.setTimeout;
    globalThis.clearTimeout = originals.clearTimeout;
    globalThis.setInterval = originals.setInterval;
    globalThis.clearInterval = originals.clearInterval;
    Date.now = originals.now;
    if (originals.window === undefined) delete globalThis.window;
    else globalThis.window = originals.window;
}
console.log(`\n${tests.length - failures}/${tests.length} transport tests passed.`);
if (failures) process.exitCode = 1;
