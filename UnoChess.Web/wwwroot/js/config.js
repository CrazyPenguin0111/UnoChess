// Optional deployment settings. The default uses PeerJS Cloud for signaling.
// For restrictive networks, configure your own TURN relay with short-lived
// credentials. Anything placed in this static file is public.
export const peerOptions = {
    debug: 0,
    config: { iceServers: [{ urls: "stun:stun.l.google.com:19302" }] }
};
