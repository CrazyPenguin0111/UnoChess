import { peerOptions } from './config.js';

const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
const prefix = 'unochess-v1-';
let peer, connection, callback, timeout, heartbeat, lastSeen, generation = 0;
let acceptedGuest = null;
let cancelOpen = null;
let messageChain = Promise.resolve();
const pendingConnections = new Set();
const scheduledTimers = new Set();

function later(action, delay) {
    const timer = setTimeout(() => { scheduledTimers.delete(timer); action(); }, delay);
    scheduledTimers.add(timer);
    return timer;
}
function cancelTimer(timer) {
    clearTimeout(timer);
    scheduledTimers.delete(timer);
}

function randomCode() {
    return Array.from(crypto.getRandomValues(new Uint8Array(8)), n => alphabet[n % alphabet.length]).join('');
}
function notify(method, ...args) {
    const target = callback;
    if (target) return target.invokeMethodAsync(method, ...args).catch(() => {});
    return Promise.resolve();
}
function fail(message) {
    const target = callback;
    close();
    if (target) void target.invokeMethodAsync('OnNetworkError', message).catch(() => {});
}
export function close() {
    generation++;
    const cancel = cancelOpen;
    cancelOpen = null;
    cancel?.();
    for (const timer of scheduledTimers) clearTimeout(timer);
    scheduledTimers.clear();
    clearInterval(heartbeat);
    callback = null;
    const oldPeer = peer;
    peer = null;
    connection = null;
    acceptedGuest = null;
    messageChain = Promise.resolve();
    for (const pending of pendingConnections) pending.close();
    pendingConnections.clear();
    oldPeer?.destroy();
}
function attach(conn, host, currentGeneration) {
    if (!conn || typeof conn.on !== 'function' || typeof conn.close !== 'function')
        throw new Error('The room connection could not be created.');
    if (host && (connection || acceptedGuest)) {
        pendingConnections.add(conn);
        let rejectedClosed = false;
        const closeRejected = () => { rejectedClosed = true; pendingConnections.delete(conn); conn.close(); };
        conn.on('open', () => {
            if (generation !== currentGeneration || rejectedClosed) { closeRejected(); return; }
            conn.send(JSON.stringify({ type: 'rejected', message: 'This room already has two players.' }));
            later(closeRejected, 250);
        });
        later(closeRejected, 5000);
        return;
    }
    connection = conn;
    pendingConnections.add(conn);
    let opened = false, retired = false;
    const retire = () => {
        retired = true;
        cancelTimer(openTimeout);
        pendingConnections.delete(conn);
        if (connection === conn) connection = null;
        if (opened) clearInterval(heartbeat);
        conn.close();
    };
    const openTimeout = later(() => {
        if (generation !== currentGeneration || connection !== conn || retired) return;
        if (!opened) {
            retire();
            if (!host) fail('Could not reach this room. Check the code and keep the host tab open. Some networks require a TURN relay.');
        }
    }, 25000);
    conn.on('open', async () => {
        if (generation !== currentGeneration || connection !== conn || retired) { conn.close(); return; }
        if (opened) return;
        opened = true;
        cancelTimer(openTimeout);
        pendingConnections.delete(conn);
        if (host) acceptedGuest = conn.peer;
        cancelTimer(timeout);
        lastSeen = Date.now();
        heartbeat = setInterval(() => {
            if (connection !== conn || !conn.open) return;
            if (Date.now() - lastSeen > 35000) { conn.close(); return; }
            conn.send(JSON.stringify({ type: 'ping' }));
        }, 10000);
        messageChain = messageChain.then(() => generation === currentGeneration ? notify('OnConnected') : undefined);
        await messageChain;
    });
    let windowStart = Date.now(), received = 0;
    conn.on('data', data => {
        if (generation !== currentGeneration || connection !== conn || retired || !opened) return;
        if (typeof data !== 'string' || data.length > 65536) return;
        lastSeen = Date.now();
        let parsed;
        try { parsed = JSON.parse(data); } catch { return; }
        if (!parsed || typeof parsed !== 'object') return;
        if (parsed.type === 'ping') { conn.send(JSON.stringify({ type: 'pong' })); return; }
        if (parsed.type === 'pong') return;
        if (parsed.type === 'rejected') { fail('This room already has two players. Create another room.'); return; }
        if (Date.now() - windowStart > 1000) { windowStart = Date.now(); received = 0; }
        if (++received > 20) return;
        messageChain = messageChain.then(() => generation === currentGeneration ? notify('OnMessage', data) : undefined);
    });
    conn.on('close', () => {
        cancelTimer(openTimeout);
        pendingConnections.delete(conn);
        if (generation !== currentGeneration || connection !== conn || retired) return;
        retired = true;
        clearInterval(heartbeat);
        connection = null;
        if (opened) notify('OnDisconnected');
        else if (!host) fail('The connection closed before the room was ready. Try joining again.');
    });
    conn.on('error', () => {
        if (generation !== currentGeneration || connection !== conn || retired) return;
        retire();
        // An unused host room remains available after a failed guest negotiation.
        if (!host || opened) fail('The peer connection failed. Try another network or create a new room.');
    });
}
async function openPeer(dotnet, code, host) {
    close();
    callback = dotnet;
    const currentGeneration = generation;
    if (!window.Peer) { close(); throw new Error('The room connection library could not load. Reload the page.'); }
    return new Promise((resolve, reject) => {
        let ready = false;
        cancelOpen = () => reject(new Error('Connection cancelled.'));
        const rejectSetup = message => {
            if (generation !== currentGeneration) return;
            cancelOpen = null;
            reject(new Error(message));
            close();
        };
        let instance;
        try { instance = host ? new window.Peer(prefix + code, peerOptions) : new window.Peer(undefined, peerOptions); }
        catch { rejectSetup('The room connection could not start. Reload the page and try again.'); return; }
        peer = instance;
        timeout = later(() => {
            if (generation !== currentGeneration || peer !== instance) return;
            if (!ready) rejectSetup('Room service timed out. Check your connection and try again.');
            else if (!host && !connection?.open) fail('Could not connect. Check the room code and ask the host to keep their tab open.');
        }, 25000);
        instance.on('open', () => {
            if (generation !== currentGeneration || ready) return;
            try {
                if (host) cancelTimer(timeout);
                // PeerJS 1.5.5 names the unencoded string serializer "raw".
                else attach(instance.connect(prefix + code, { reliable: true, serialization: 'raw' }), false, currentGeneration);
            } catch {
                rejectSetup('The room connection could not start. Reload the page and try again.');
                return;
            }
            ready = true;
            cancelOpen = null;
            resolve(code);
        });
        instance.on('connection', conn => {
            if (generation !== currentGeneration || !host) { conn.close(); return; }
            attach(conn, true, currentGeneration);
        });
        instance.on('error', error => {
            if (generation !== currentGeneration) return;
            const messages = {
                'unavailable-id': 'This room code is already in use. Please create a room again.',
                'peer-unavailable': 'Room not found. Check the code and ask your friend to keep the room open.',
                'network': 'Could not reach the room service. Check your internet connection.',
                'browser-incompatible': 'This browser does not support WebRTC. Try a current Chrome, Firefox, Edge or Safari.'
            };
            const message = messages[error.type] || 'The room connection failed. Please try again.';
            if (!ready) rejectSetup(message);
            else if (!connection?.open) fail(message);
        });
        instance.on('disconnected', () => {
            if (generation === currentGeneration && !instance.destroyed) {
                later(() => {
                    if (generation !== currentGeneration || peer !== instance || !instance.disconnected || instance.destroyed) return;
                    try { instance.reconnect(); }
                    catch { fail('The room service could not reconnect. Create a new room and try again.'); }
                }, 1500);
            }
        });
    });
}
export function create(dotnet) { return openPeer(dotnet, randomCode(), true); }
export function join(dotnet, rawCode) {
    const code = rawCode.toUpperCase().replace(/[\s-]/g, '');
    if (!/^[A-HJ-NP-Z2-9]{8}$/.test(code)) throw new Error('Enter the eight-character room code.');
    return openPeer(dotnet, code, false);
}
export function send(message) {
    if (!connection?.open) throw new Error('Your opponent is disconnected. The game is paused.');
    connection.send(message);
}
export async function copy(text) {
    if (navigator.clipboard && window.isSecureContext) { await navigator.clipboard.writeText(text); return; }
    const input = document.createElement('textarea');
    input.value = text;
    input.style.position = 'fixed';
    input.style.opacity = '0';
    document.body.appendChild(input);
    input.select();
    const success = document.execCommand('copy');
    input.remove();
    if (!success) throw new Error('Copy unavailable. Select and copy the room code manually.');
}
