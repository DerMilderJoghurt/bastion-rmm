// Bastion RMM – VM-Konsole (Proxmox-QEMU) mit noVNC (ab 0.22.0).
// Der Agent schickt zuerst ein JSON mit dem Einmal-Kennwort (oder einem Fehler), danach den RFB-Strom der VM.
import RFB from '/lib/novnc/core/rfb.js';

const root = document.querySelector('[data-vnc]');
const $ = s => root.querySelector(s);
const stateEl = $('[data-vnc-state]'), info = $('[data-vnc-info]');
const setState = (text, cls) => { stateEl.textContent = text; stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
let rfb = null, closedByUser = false;

const ws = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/relay/${root.dataset.session}/viewer`);
ws.binaryType = 'arraybuffer';
ws.onmessage = e => {
    if (typeof e.data !== 'string') return;
    let hello;
    try { hello = JSON.parse(e.data); } catch { hello = { error: 'Unerwartete Antwort vom Agent.' }; }
    if (hello.error) { setState('Fehler', 'down'); info.textContent = hello.error; ws.close(); return; }
    setState('Anmelden …', 'maint');
    // Ab hier gehört der WebSocket noVNC (es setzt onmessage selbst).
    rfb = new RFB($('[data-vnc-screen]'), ws, { credentials: { password: hello.password } });
    rfb.scaleViewport = $('[data-vnc-scale]').checked;
    rfb.resizeSession = false;
    rfb.focusOnClick = true;
    rfb.addEventListener('connect', () => { setState('Verbunden', 'ok'); info.textContent = ''; rfb.focus(); });
    rfb.addEventListener('disconnect', ev => {
        setState(closedByUser ? 'Getrennt' : 'Verbindung beendet', closedByUser || ev.detail.clean ? '' : 'down');
        if (!ev.detail.clean && !closedByUser) info.textContent = 'Die VM-Konsole wurde unterbrochen. Neu laden (F5) verbindet erneut.';
    });
    rfb.addEventListener('credentialsrequired', () => rfb.sendCredentials({ password: hello.password }));
    rfb.addEventListener('securityfailure', ev => { setState('Anmeldung fehlgeschlagen', 'down'); info.textContent = ev.detail.reason || ''; });
    rfb.addEventListener('desktopname', ev => { if (ev.detail.name) document.title = `${ev.detail.name} · Konsole`; });
};
ws.onclose = () => { if (!rfb) { if (stateEl.textContent !== 'Fehler') setState('Keine Verbindung', 'down'); } };
ws.onerror = () => { if (!rfb) { setState('Keine Verbindung', 'down'); info.textContent = 'Das Gerät hat sich nicht gemeldet.'; } };

$('[data-vnc-cad]').addEventListener('click', () => rfb?.sendCtrlAltDel());
$('[data-vnc-scale]').addEventListener('change', e => { if (rfb) rfb.scaleViewport = e.target.checked; });
$('[data-vnc-full]').addEventListener('click', () => document.fullscreenElement ? document.exitFullscreen() : root.requestFullscreen?.());
$('[data-vnc-close]').addEventListener('click', () => {
    closedByUser = true;
    if (rfb) rfb.disconnect(); else ws.close();
    if (window.opener && !window.opener.closed) window.close();
});
