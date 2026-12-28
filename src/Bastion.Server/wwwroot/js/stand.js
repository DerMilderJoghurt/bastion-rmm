// Stand der Reiter auf der Geräteseite (ab 0.46.0): zuerst der gespeicherte Stand der Inventarisierung, „Live abfragen“
// holt ihn direkt vom Gerät. Mit every (ms) bleibt der Reiter danach live, solange er offen ist. Sonst kommt der gespeicherte Stand von selbst nach (ab 0.98.0),
// neu gezeichnet wird nur, wenn sich daran etwas geändert hat. held() = true, solange der Reiter selbst nachlädt.
window.bastionStand = ({ root, setState, load, every = 0, held }) => {
    const button = root.querySelector('[data-live-refresh]');
    const stand = { live: false, offline: false };
    let quiet = false, at = 0;
    const time = v => {
        const at = new Date(v), today = at.toDateString() === new Date().toDateString();
        return at.toLocaleString(bastionLang.dates, today ? { hour: '2-digit', minute: '2-digit' } : { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
    };
    const idle = () => { button.disabled = stand.offline; button.dataset.tip = stand.offline ? 'Das Gerät ist offline, eine Live-Abfrage geht erst wieder, wenn es online ist' : 'Aktuellen Stand direkt beim Gerät abfragen'; };
    stand.refresh = async () => {
        button.disabled = true;
        setState('Wird live abgefragt …', 'maint');
        stand.live = every > 0;
        try { await load(true); } finally { idle(); }
    };
    // Antwort des Servers anzeigen; gibt false zurück, wenn sie keine Daten enthält.
    stand.show = r => {
        const silent = quiet;
        quiet = false;
        if (!r.ok) { stand.live = false; setState(r.message, ''); return false; }
        const offline = r.online === false, time0 = new Date(r.at).getTime() || 0;
        if (bastionFresh.same(root, r.data) && silent && offline === stand.offline && time0 <= at) return false;
        stand.offline = offline; at = time0;
        if (stand.offline) stand.live = false;
        setState(stand.offline ? `Gerät offline, Stand der Inventarisierung ${time(r.at)}`
            : r.live ? `Live, Stand ${new Date(r.at).toLocaleTimeString(bastionLang.dates)}` : `Stand der Inventarisierung ${time(r.at)}`, r.live ? 'online' : '');
        idle();
        return true;
    };
    button.addEventListener('click', stand.refresh);
    // Manuelle Inventarisierung: die Einträge bleiben stehen und werden danach aus dem neuen Stand ersetzt.
    document.addEventListener('bastion:inventory', e => {
        e.preventDefault();
        if (!e.detail.done) setState(e.detail.state === 'running' ? 'Wird inventarisiert …' : 'Inventarisierung angefordert …', 'maint');
        else if (!stand.live) load();
    });
    bastionFresh.every(async () => { quiet = true; try { await load(stand.live); } finally { quiet = false; } }, { seconds: () => stand.live ? every / 1000 : 30, busy: () => button.disabled && !stand.offline || held?.() });
    return stand;
};

// Rückfrage vor der Übernahme in eine Paketquelle aus einer Erweiterung, gleich in den Reitern „Software“ und „Updates“.
window.bastionTakeoverQuestion = c => {
    const source = (window.bastionSources || []).find(s => s.id === c.source)?.name || c.source;
    return `„${c.name}“ in ${source} übernehmen? Paket: ${c.package}, Version ${c.version}. Installiert ist ${c.installed || 'eine unbekannte Version'}. `
        + (c.sure ? '' : `Bastion ist sich nicht sicher, ob das Paket${c.title ? ` „${c.title}“` : ''} dasselbe Programm ist. Bitte vorher prüfen. `)
        + (c.sure && !c.newer ? `${source} trägt das Programm nur ein. `
            : `${source} installiert sein Paket einmal über das vorhandene Programm, das dafür geschlossen sein sollte. Passt die Ausgabe nicht (32 oder 64 Bit, Sprache), kann das Programm danach doppelt da sein. `)
        + `Künftige Updates kommen über ${source}.`;
};
