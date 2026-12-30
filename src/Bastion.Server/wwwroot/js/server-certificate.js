// Zertifikat des Servers: zeigt, wie weit Bastion bei Let's Encrypt ist.
(() => {
    'use strict';
    const box = document.querySelector('[data-cert-run]');
    if (!box) return;
    const { el } = bastionDom;
    let was = false;
    function draw(run) {
        box.hidden = !run;
        if (!run) return;
        const steps = run.steps || [];
        box.replaceChildren(el('div', 'cert-run' + (run.error ? ' bad' : run.running ? '' : ' good')));
        const inner = box.firstChild;
        inner.append(el('strong', '', run.running ? run.test ? 'Probelauf läuft' : 'Bastion holt das Zertifikat' : run.error ? run.test ? 'Der Probelauf hat nicht geklappt' : 'Das hat nicht geklappt' : run.test ? 'Der Probelauf hat geklappt' : 'Das Zertifikat ist da'));
        const list = el('ol');
        steps.forEach((s, i) => { const last = i === steps.length - 1, li = el('li', last && run.running ? 'now' : last && run.error ? 'bad' : 'done', s); li.translate = false; list.append(li); });
        if (steps.length) inner.append(list);
        if (run.error) { const p = el('p', '', run.error); p.translate = false; inner.append(p); }
    }
    async function load() {
        const r = await fetch('?handler=Progress', { headers: { Accept: 'application/json' } });
        if (!r.ok) return;
        const run = await r.json();
        draw(run);
        // Fertig: Die Seite zeigt dann das vorgemerkte Zertifikat.
        if (was && run && !run.running && !run.error && !run.test) location.reload();
        was = !!run?.running;
    }
    bastionFresh.every(load, { seconds: 2, always: true }).now();
})();
