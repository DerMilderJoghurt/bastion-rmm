// Passkeys (WebAuthn) für Bastion: Umwandlung zwischen base64url und ArrayBuffer, Aufrufe an den Server.
(() => {
    const toBuf = s => {
        const b64 = s.replace(/-/g, '+').replace(/_/g, '/') + '==='.slice((s.length + 3) % 4);
        return Uint8Array.from(atob(b64), c => c.charCodeAt(0)).buffer;
    };
    const toB64 = buf => btoa(String.fromCharCode(...new Uint8Array(buf)))
        .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
    const token = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';

    async function post(url, body) {
        const res = await fetch(url, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token() },
            body: JSON.stringify(body ?? {}),
            credentials: 'same-origin',
        });
        if (res.status === 429) throw new Error('Zu viele Versuche. Bitte in einer Minute noch einmal.');
        if (!res.ok) throw new Error('Server antwortet mit ' + res.status);
        return res.json();
    }

    function ensureSupported() {
        if (!window.PublicKeyCredential || !navigator.credentials)
            throw new Error('Dieser Browser unterstützt keine Passkeys (oder die Seite läuft nicht über HTTPS).');
    }

    async function register(optionsUrl, finishUrl, name) {
        ensureSupported();
        const { requestId, options } = await post(optionsUrl);
        options.challenge = toBuf(options.challenge);
        options.user.id = toBuf(options.user.id);
        options.excludeCredentials = options.excludeCredentials.map(c => ({ ...c, id: toBuf(c.id) }));
        const cred = await navigator.credentials.create({ publicKey: options });
        return post(finishUrl, {
            requestId,
            name,
            clientDataJson: toB64(cred.response.clientDataJSON),
            attestationObject: toB64(cred.response.attestationObject),
        });
    }

    async function login(optionsUrl, finishUrl, returnUrl) {
        ensureSupported();
        const { requestId, options } = await post(optionsUrl);
        options.challenge = toBuf(options.challenge);
        options.allowCredentials = options.allowCredentials.map(c => ({ ...c, id: toBuf(c.id) }));
        const cred = await navigator.credentials.get({ publicKey: options });
        return post(finishUrl, {
            requestId,
            id: toB64(cred.rawId),
            userHandle: cred.response.userHandle ? toB64(cred.response.userHandle) : null,
            clientDataJson: toB64(cred.response.clientDataJSON),
            authenticatorData: toB64(cred.response.authenticatorData),
            signature: toB64(cred.response.signature),
            returnUrl,
        });
    }

    function message(e) {
        if (e && e.name === 'NotAllowedError') return 'Abgebrochen oder Zeit abgelaufen.';
        if (e && e.name === 'InvalidStateError') return 'Dieser Passkey ist bereits hinterlegt.';
        if (e && e.name === 'SecurityError') return 'Passkeys gehen nur über HTTPS mit einem Domainnamen (nicht über eine IP-Adresse).';
        return (e && e.message) || 'Unbekannter Fehler.';
    }

    window.BastionWebAuthn = { register, login, message };
})();
