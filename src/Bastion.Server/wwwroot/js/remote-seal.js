// Ende-zu-Ende-Verschlüsselung der Fernwartung: Browser und Agent handeln einen Schlüssel aus, den der Server nie sieht.
// Ablauf und Grenzen: docs/FERNWARTUNG-VERSCHLUESSELUNG.md. Dasselbe rechnen RemoteSeal.cs (Agent für Windows) und seal.go (Linux, Mac).
(() => {
    const Handshake = 0x7E, Sealed = 0x7F, Label = 'bastion-e2e-1', KeysStore = 'bastion-remote-keys';
    const ascii = text => new TextEncoder().encode(text);
    const base64 = bytes => btoa(String.fromCharCode(...new Uint8Array(bytes)));
    const bytes = text => Uint8Array.from(atob(text), c => c.charCodeAt(0));
    const join = (...parts) => {
        const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
        let at = 0;
        for (const p of parts) { out.set(p, at); at += p.length; }
        return out;
    };
    const sha256 = async data => new Uint8Array(await crypto.subtle.digest('SHA-256', data));
    const P256 = { name: 'ECDH', namedCurve: 'P-256' };

    /** Schlüssel der Geräte, die dieser Browser schon kennt. */
    const known = {
        all() { try { return JSON.parse(localStorage.getItem(KeysStore)) ?? {}; } catch { return {}; } },
        get: device => known.all()[device],
        set(device, id) { try { localStorage.setItem(KeysStore, JSON.stringify({ ...known.all(), [device]: id })); } catch { } },
    };

    /**
     * @param session Kennung der Sitzung ohne Striche, in Kleinbuchstaben
     * @param raw schickt eine Nachricht, wie sie ist
     * @param deliver bekommt jede entschlüsselte Nachricht, in der richtigen Reihenfolge
     * @param changed das Gerät hat einen anderen Schlüssel als beim letzten Mal: false bricht ab
     * @param ready der Schlüssel steht (Sicherheitscode) oder es geht nur ohne Verschlüsselung ('')
     * @param failed etwas stimmt nicht, die Verbindung muss enden
     */
    window.bastionRemoteSeal = ({ session, device, raw, deliver, changed, ready, failed }) => {
        let own, pub, commit, keys = null, plain = false, dead = false, sent = 0n, received = 0n;
        let sending = Promise.resolve(), receiving = Promise.resolve();
        const hello = value => raw(join([Handshake], ascii(JSON.stringify(value))).buffer);
        const fail = (text, err) => { if (dead) return; dead = true; if (err) console.warn(text, err); failed(text); };
        const nonce = counter => { const n = new Uint8Array(12); new DataView(n.buffer).setBigUint64(4, counter); return n; };

        async function start() {
            // Ohne HTTPS gibt der Browser die Verschlüsselung nicht her.
            if (!window.isSecureContext || !crypto.subtle) { plain = true; hello({ v: 0 }); ready(''); return; }
            own = await crypto.subtle.generateKey(P256, false, ['deriveBits']);
            pub = new Uint8Array(await crypto.subtle.exportKey('raw', own.publicKey));
            commit = await sha256(pub);
            hello({ v: 1, commit: base64(commit) });
        }

        async function answer(data) {
            const a = JSON.parse(new TextDecoder().decode(new Uint8Array(data, 1)));
            const agent = bytes(a.pub), id = bytes(a.id);
            const identity = await crypto.subtle.importKey('raw', id, { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
            if (a.v !== 1 || !await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, identity, bytes(a.sig), join(ascii(Label + session), commit, agent)))
                throw new Error('Unterschrift ungültig');
            const before = known.get(device);
            if (before !== a.id) {
                if (before && !await changed()) { fail('Verbindung getrennt, weil sich der Schlüssel des Geräts geändert hat.'); return; }
                known.set(device, a.id);
            }
            const secret = await crypto.subtle.deriveBits({ name: 'ECDH', public: await crypto.subtle.importKey('raw', agent, P256, false, []) }, own.privateKey, 256);
            const base = await crypto.subtle.importKey('raw', secret, 'HKDF', false, ['deriveKey', 'deriveBits']);
            const salt = await sha256(join(ascii(session), pub, agent));
            const how = purpose => ({ name: 'HKDF', hash: 'SHA-256', salt, info: ascii(`${Label} ${purpose}`) });
            const key = (purpose, use) => crypto.subtle.deriveKey(how(purpose), base, { name: 'AES-GCM', length: 256 }, false, [use]);
            keys = { out: await key('browser', 'encrypt'), in: await key('agent', 'decrypt') };
            const code = new DataView(await crypto.subtle.deriveBits(how('code'), base, 32)).getUint32(0) % 1000000;
            if (dead) return;
            hello({ v: 1, pub: base64(pub) });
            ready(String(code).padStart(6, '0'));
        }

        async function open(data) {
            const view = new DataView(data);
            if (data.byteLength < 25 || view.getUint8(0) !== Sealed || view.getBigUint64(1) !== ++received) throw new Error('Nachricht passt nicht');
            return await crypto.subtle.decrypt({ name: 'AES-GCM', iv: nonce(received) }, keys.in, new Uint8Array(data, 9));
        }

        return {
            start: () => start().catch(err => fail('Die Verschlüsselung ließ sich nicht aufbauen.', err)),
            send(buffer) {
                if (dead) return;
                if (plain) { raw(buffer); return; }
                if (!keys) return;
                const counter = ++sent, head = new Uint8Array(9);
                head[0] = Sealed;
                new DataView(head.buffer).setBigUint64(1, counter);
                const secret = crypto.subtle.encrypt({ name: 'AES-GCM', iv: nonce(counter) }, keys.out, buffer);
                // Verschlüsselt wird nebeneinander, verschickt der Reihe nach.
                sending = sending.then(async () => { if (!dead) raw(join(head, new Uint8Array(await secret)).buffer); }).catch(err => fail('Die Verschlüsselung ist gestört.', err));
            },
            receive(data) {
                if (dead) return;
                if (plain) { deliver(data); return; }
                if (!keys) { answer(data).catch(err => fail('Das Gerät hat sich nicht richtig ausgewiesen. Die Verbindung wurde getrennt.', err)); return; }
                const text = open(data);
                receiving = receiving.then(async () => { const message = await text; if (!dead) deliver(message); })
                    .catch(err => fail('Eine Nachricht wurde unterwegs verändert. Die Verbindung wurde getrennt.', err));
            },
        };
    };
})();
