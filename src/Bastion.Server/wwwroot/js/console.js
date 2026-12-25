// Bastion RMM – VM-Konsole (Proxmox-QEMU) mit noVNC (ab 0.22.0).
// Der Agent schickt zuerst ein JSON mit dem Einmal-Kennwort (oder einem Fehler), danach den RFB-Strom der VM.
import RFB from '/lib/novnc/core/rfb.js';

const root = document.querySelector('[data-vnc]');
const $ = s => root.querySelector(s);
const stateEl = $('[data-vnc-state]'), info = $('[data-vnc-info]');
const setState = (text, cls) => { stateEl.textContent = bastionSay(text); stateEl.className = 'status' + (cls ? ' ' + cls : ''); };
let rfb = null, closedByUser = false, failed = false;

const ws = new WebSocket(`${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}/relay/${root.dataset.session}/viewer`);
ws.binaryType = 'arraybuffer';
ws.onmessage = e => {
    if (typeof e.data !== 'string') return;
    let hello;
    try { hello = JSON.parse(e.data); } catch { hello = { error: 'Unerwartete Antwort vom Agent.' }; }
    if (hello.error) { failed = true; setState('Fehler', 'down'); info.textContent = bastionSay(hello.error); ws.close(); return; }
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
    rfb.addEventListener('securityfailure', ev => { setState('Anmeldung fehlgeschlagen', 'down'); info.textContent = bastionSay(ev.detail.reason) || ''; });
    rfb.addEventListener('desktopname', ev => { if (ev.detail.name) document.title = `${ev.detail.name} · Konsole`; });
};
ws.onclose = () => { if (!rfb) { if (!failed) setState('Keine Verbindung', 'down'); } };
ws.onerror = () => { if (!rfb) { setState('Keine Verbindung', 'down'); info.textContent = 'Das Gerät hat sich nicht gemeldet.'; } };

$('[data-vnc-cad]').addEventListener('click', () => rfb?.sendCtrlAltDel());
$('[data-vnc-scale]').addEventListener('change', e => { if (rfb) rfb.scaleViewport = e.target.checked; });
$('[data-vnc-full]').addEventListener('click', () => document.fullscreenElement ? document.exitFullscreen() : root.requestFullscreen?.());
$('[data-vnc-close]').addEventListener('click', () => {
    closedByUser = true;
    if (rfb) rfb.disconnect(); else ws.close();
    if (window.opener && !window.opener.closed) window.close();
});

// Zwischenablage als Tastenanschläge tippen (ab 0.35.0). noVNC schickt Keysyms ohne Scancode, QEMU setzt sie nach dem
// Tastaturlayout der VM (Proxmox-Option „Tastaturlayout“) in Tasten um. Zeilenumbruch = Enter, Tab = Tab.
const MaxKeys = 10000;
const keysym = c => c === '\n' ? 0xff0d : c === '\t' ? 0xff09 : (c.codePointAt(0) < 0x100 ? c.codePointAt(0) : 0x01000000 + c.codePointAt(0));
let typing = false;
async function typeKeys(text) {
    text = text.replace(/\r\n?/g, '\n');
    if (!rfb || typing || !text) return;
    if (text.length > MaxKeys) { window.bastionToast?.(`Höchstens ${MaxKeys.toLocaleString(bastionLang.numbers)} Zeichen`, 'error'); return; }
    typing = true;
    info.textContent = `Tippe ${text.length.toLocaleString(bastionLang.numbers)} Zeichen …`;
    try {
        for (const c of text) {
            if (!rfb) break;
            const k = keysym(c);
            rfb.sendKey(k, null, true);
            rfb.sendKey(k, null, false);
            await new Promise(r => setTimeout(r, 12));
        }
    } finally { typing = false; info.textContent = ''; rfb?.focus(); }
}
const textDialog = document.querySelector('[data-vnc-text-dialog]');
const textInput = textDialog.querySelector('[data-vnc-text-input]');
textDialog.querySelectorAll('[data-close]').forEach(b => b.addEventListener('click', () => textDialog.close()));
textDialog.querySelector('[data-vnc-text-type]').addEventListener('click', () => {
    const text = textInput.value;
    if (!text) return;
    textDialog.close();
    typeKeys(text);
});
/** Mit Leserecht auf die Zwischenablage sofort tippen, sonst den Dialog zum Einfügen öffnen. */
async function fromClipboard() {
    let text = null;
    try { text = await navigator.clipboard.readText(); } catch { /* kein Leserecht */ }
    if (text) { typeKeys(text); return; }
    textInput.value = '';
    textDialog.showModal();
    textInput.focus();
}
$('[data-vnc-typekeys]').addEventListener('click', fromClipboard);

// Strg+V (am Mac auch Cmd+V) fügt in der VM ein (ab 0.76.1). Mit Umschalt geht das Kürzel selbst an die VM.
// noVNC hört auf dieselben Tasten, deshalb hier beim Einfangen am Fenster.
const Mac = /Mac|iPhone|iPad/.test(navigator.platform);
const Modifiers = [[0xffe3, 'ControlLeft'], [0xffe4, 'ControlRight'], [0xffe1, 'ShiftLeft'], [0xffe2, 'ShiftRight'], [0xffe9, 'AltLeft'], [0xffea, 'AltRight'], [0xffeb, 'MetaLeft'], [0xffec, 'MetaRight'], [0xffe9, 'MetaLeft'], [0xffeb, 'MetaRight']];
/** Die VM hält Strg noch für gedrückt. Sonst würde aus jedem Zeichen ein Tastenkürzel. */
const release = () => { for (const [k, code] of Modifiers) rfb.sendKey(k, code, false); };
const atScreen = e => rfb && !textDialog.open && !e.target.closest?.('input, textarea, select, dialog');
let waiting = 0;
window.addEventListener('keydown', e => {
    if (e.key.toLowerCase() !== 'v' || e.altKey || !(e.ctrlKey || Mac && e.metaKey) || !atScreen(e)) return;
    e.stopImmediatePropagation();
    if (e.shiftKey) {
        e.preventDefault();
        release();
        rfb.sendKey(0xffe3, 'ControlLeft', true);
        rfb.sendKey(0x76, 'KeyV', true); rfb.sendKey(0x76, 'KeyV', false);
        rfb.sendKey(0xffe3, 'ControlLeft', false);
        return;
    }
    if (e.repeat) { e.preventDefault(); return; }
    release();
    // Der Browser liefert den Text gleich mit seinem Einfügen-Ereignis, ganz ohne Leserecht. Bleibt es aus, geht es wie beim Knopf weiter.
    clearTimeout(waiting);
    waiting = setTimeout(fromClipboard, 200);
}, true);
window.addEventListener('paste', e => {
    if (!atScreen(e)) return;
    clearTimeout(waiting);
    e.preventDefault(); e.stopImmediatePropagation();
    const text = e.clipboardData?.getData('text/plain');
    if (text) typeKeys(text); else window.bastionToast?.('In der Zwischenablage ist kein Text.', 'info');
}, true);
