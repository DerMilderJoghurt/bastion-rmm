// „Neu installieren“ (ab 0.80.0), überall gleich: darüber oder erst deinstallieren und dann neu.
//   bastionReinstall.can(package)          geht es bei „winget:Mozilla.Firefox“ und darf es der Benutzer?
//   bastionReinstall.why(package)          warum nicht, leer = es geht
//   bastionReinstall.open(items, opts)     fragt nach und startet. items = [{ agent, package, name, device }], opts = { failed, from }
//   bastionReinstall.button(items, opts)   Knopf dafür
(() => {
    'use strict';
    const { button, call } = window.bastionDom, me = document.currentScript, may = { install: me.dataset.install === '1', uninstall: me.dataset.uninstall === '1' };
    // Dieselbe Liste wie Reinstall.Modes in Bastion.Shared.
    const Both = ['winget', 'choco', 'apt', 'dnf', 'zypper', 'pacman', 'brew', 'cask', 'flatpak'], None = ['office', 'mau', 'agent', 'apk', 'opkg', 'pkg', 'opnsense', 'homeassistant', 'truenas', 'plugin', ''];
    // Diese Quellen laden das Paket erst beim Einspielen.
    const Early = ['winget', 'apt', 'dnf', 'zypper', 'pacman', 'brew', 'cask', 'snap'];
    const source = p => (p || '').includes(':') ? p.slice(0, p.indexOf(':')) : '';
    const modes = p => None.includes(source(p)) ? [] : [...Both.includes(source(p)) ? ['over'] : [], ...may.uninstall ? ['clean'] : []];
    function why(p) {
        if (!may.install) return 'Dafür fehlt dir das Recht „Software: Neu installieren und wiederholen“.';
        if (!source(p)) return 'Neu installieren geht nicht: Dieses Programm kennt keine der Paketquellen, Bastion hat also kein Installationsprogramm dafür.';
        if (source(p) === 'office') return 'Office kann Bastion nur aktualisieren.';
        if (source(p) === 'mau') return 'Microsoft AutoUpdate kann Programme nur aktualisieren.';
        if (None.includes(source(p))) return 'Neu installieren geht mit der Paketquelle dieses Geräts nicht.';
        return modes(p).length ? '' : 'Diese Paketverwaltung müsste das Programm erst deinstallieren, dafür fehlt dir das Recht.';
    }
    const can = p => !why(p);

    async function open(items, { failed = false, from = '' } = {}) {
        const list = items.filter(x => can(x.package));
        if (!list.length) { window.bastionToast(why(items[0]?.package), 'warn', 7000); return null; }
        const over = list.every(x => modes(x.package).includes('over')), clean = list.every(x => modes(x.package).includes('clean')), one = list.length === 1 ? list[0] : null;
        const devices = new Set(list.map(x => x.agent)).size, names = [...new Set(list.map(x => x.name))];
        const head = one ? one.device ? `„${one.name}“ auf ${one.device} neu installieren?` : `„${one.name}“ neu installieren?`
            : names.length === 1 ? `„${names[0]}“ auf ${devices} Geräten neu installieren?` : `${list.length} Programme neu installieren?`;
        const text = [head, failed ? 'Hat ein Update nicht geklappt, hilft es oft, das alte Programm zuerst zu entfernen.' : 'Installiert wird die neueste Version aus der Paketquelle.',
            'Ist es gerade geöffnet, kann es dabei geschlossen werden, nicht gespeicherte Arbeit geht dann verloren.', !over ? 'Darüber installieren kann diese Paketverwaltung nicht.' : '', !clean && !may.uninstall ? 'Zum Deinstallieren fehlt dir das Recht.' : ''].filter(Boolean).join(' ');
        const early = list.every(x => Early.includes(source(x.package)));
        const choices = [
            ...over ? [{ value: 'over', label: 'Darüber installieren', hint: 'Das Programm bleibt da und bekommt seine Dateien neu. Einstellungen bleiben.' }] : [],
            ...clean ? [{ value: 'clean', label: 'Erst deinstallieren, dann neu installieren', danger: true, hint: (early ? 'Bastion lädt und prüft vorher das neue Paket. Klappt das nicht, bleibt alles, wie es ist.' : 'Bastion prüft vorher, ob es das Paket noch gibt. Vorab laden lässt es sich hier nicht.') + ' Manche Programme löschen beim Deinstallieren ihre Einstellungen.' }] : [],
        ];
        if (!choices.length) { window.bastionToast('Für diese Auswahl gibt es keinen gemeinsamen Weg. Bitte einzeln neu installieren.', 'warn', 7000); return null; }
        const value = clean && (failed || !over) ? 'clean' : 'over';
        const mode = await window.bastionChoose(text, { value, choices, ok: 'Neu installieren', danger: value === 'clean', items: one ? undefined : names.length === 1 ? list.map(x => x.device) : list.map(x => x.device ? `${x.name}: ${x.device}` : x.name) });
        if (!mode) return null;
        try {
            const r = await call('/install-errors?handler=Reinstall', { items: JSON.stringify(list.map(x => ({ agent: x.agent, package: x.package, name: x.name }))), mode, from });
            const bad = r.results.filter(x => !x.ok), good = r.results.filter(x => x.ok);
            for (const x of bad.slice(0, 3)) window.bastionToast(x.message, 'error', 8000, { title: `${x.name}: ${x.device}` });
            const waits = good.filter(x => x.queued).length;
            if (good.length === 1) window.bastionToast(good[0].message, 'ok', 5000, { title: good[0].name });
            else if (good.length) window.bastionToast(waits ? `${good.length} Neuinstallationen beauftragt, ${waits} davon starten, sobald das Gerät wieder online ist.` : `${good.length} Neuinstallationen beauftragt.`, 'ok', 6000);
            if (r.denied) window.bastionToast(`${r.denied} übersprungen, dafür fehlt die Berechtigung.`, 'warn');
            window.bastionInstalls?.refresh();
            document.dispatchEvent(new CustomEvent('bastion:reinstall', { detail: r.results }));
            return r.results;
        } catch (e) { window.bastionToast(e.message, 'error'); return null; }
    }

    window.bastionReinstall = {
        Icon: 'M4 12a8 8 0 0 1 13.7-5.6L20 8M20 3v5h-5M12 8v7M9 12.5l3 3 3-3M5 20h14',
        can, why, open, may: may.install,
        button: (items, opts = {}, cls = 'secondary small', text = 'Neu installieren') => {
            const b = button(text, cls, async () => { b.disabled = true; const r = await open(items, opts); b.disabled = false; opts.done?.(r); }), no = why(items[0]?.package);
            if (no) { b.setAttribute('aria-disabled', 'true'); b.classList.add('off'); b.dataset.tip = no; }
            return b;
        },
    };
})();
