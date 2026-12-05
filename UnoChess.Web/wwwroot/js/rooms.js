import { peerOptions } from './config.js';

const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
const prefix = 'unochess-v1-';
let peer, connection, callback, timeout, heartbeat, lastSeen, generation = 0;
let acceptedGuest = null;
let cancelOpen = null;
let messageChain = Promise.resolve();
const pendingConnections = new Set();

function randomCode() {
    return Array.from(crypto.getRandomValues(new Uint8Array(8)), n => alphabet[n % alphabet.length]).join('');
}
function notify(method, ...args) {
    const target = callback;
    if (target) return target.invokeMethodAsync(method, ...args).catch(() => {});
    return Promise.resolve();
}
function fail(message) {
    clearTimeout(timeout);
    notify('OnNetworkError', message);
}
export function close() {
    generation++;
    const cancel = cancelOpen;
    cancelOpen = null;
    cancel?.();
    clearTimeout(timeout);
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
    if (host && (connection || acceptedGuest)) {
        conn.on('open', () => {
            conn.send(JSON.stringify({ type: 'rejected', message: 'This room already has two players.' }));
            setTimeout(() => conn.close(), 250);
        });
        setTimeout(() => conn.close(), 5000);
        return;
    }
    connection = conn;
    pendingConnections.add(conn);
    const openTimeout = setTimeout(() => {
        if (!conn.open) {
            conn.close();
            if (connection === conn) connection = null;
            if (!host) fail('Could not reach this room. Check the code and keep the host tab open. Some networks require a TURN relay.');
        }
    }, 25000);
    conn.on('open', async () => {
        clearTimeout(openTimeout);
        pendingConnections.delete(conn);
        if (generation !== currentGeneration) { conn.close(); return; }
        if (host) acceptedGuest = conn.peer;
        clearTimeout(timeout);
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
        if (generation !== currentGeneration || connection !== conn) return;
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
        clearTimeout(openTimeout);
        pendingConnections.delete(conn);
        if (generation !== currentGeneration || connection !== conn) return;
        clearInterval(heartbeat);
        connection = null;
        notify('OnDisconnected');
    });
    conn.on('error', () => {
        if (generation === currentGeneration) fail('The peer connection failed. Try another network or create a new room.');
    });
}
async function openPeer(dotnet, code, host) {
    close();
    callback = dotnet;
    const currentGeneration = generation;
    if (!window.Peer) throw new Error('The room connection library could not load. Reload the page.');
    return new Promise((resolve, reject) => {
        let ready = false;
        cancelOpen = () => reject(new Error('Connection cancelled.'));
        const instance = host ? new window.Peer(prefix + code, peerOptions) : new window.Peer(undefined, peerOptions);
        peer = instance;
        timeout = setTimeout(() => {
            if (!ready) { cancelOpen = null; reject(new Error('Room service timed out. Check your connection and try again.')); instance.destroy(); }
            else if (!host && !connection?.open) fail('Could not connect. Check the room code and ask the host to keep their tab open.');
        }, 25000);
        instance.on('open', () => {
            if (generation !== currentGeneration || ready) return;
            ready = true;
            cancelOpen = null;
            if (host) clearTimeout(timeout);
            else attach(instance.connect(prefix + code, { reliable: true, serialization: 'none' }), false, currentGeneration);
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
            if (!ready) { cancelOpen = null; clearTimeout(timeout); reject(new Error(message)); }
            else if (!connection?.open) fail(message);
        });
        instance.on('disconnected', () => {
            if (generation === currentGeneration && !instance.destroyed) {
                setTimeout(() => { if (peer === instance && instance.disconnected && !instance.destroyed) instance.reconnect(); }, 1500);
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
