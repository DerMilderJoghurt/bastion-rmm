// Activity Feed: Stand der Prüfung auf Veränderungen (ab 0.113.0), siehe Users/AuditChain.cs.
(() => {
    'use strict';
    const button = document.querySelector('[data-audit-chain]'), dialog = document.querySelector('[data-audit-chain-dialog]');
    if (!button) return;
    const $ = sel => dialog.querySelector(sel);
    const accept = $('[data-chain-accept]'), verify = $('[data-chain-verify]'), list = $('[data-chain-problems]');
    const may = b => !b.dataset.need || window.bastionMay?.(b.dataset.need) !== false;
    const day = t => new Date(t).toLocaleString(bastionLang.dates, { dateStyle: 'medium', timeStyle: 'short' });
    let now = JSON.parse(document.getElementById('audit-chain').textContent);

    function show() {
        button.classList.toggle('bad', now.broken);
        button.querySelector('span').textContent = now.broken ? 'Verändert' : now.at ? 'Unverändert' : 'Noch nicht geprüft';
        const state = $('[data-chain-state]');
        state.textContent = now.trouble ? now.trouble
            : !now.at ? 'Die erste Prüfung läuft kurz nach dem Start von Bastion.'
            : now.broken ? `Bastion hat ${now.fresh.toLocaleString(bastionLang.numbers)} Abweichungen gefunden, zuletzt geprüft am ${day(now.at)}.`
            : `Alles unverändert. ${now.count.toLocaleString(bastionLang.numbers)} Einträge geprüft am ${day(now.at)}.`;
        $('[data-chain-since]').textContent = now.since ? `Geschützt seit ${day(now.since)}. Was älter ist, steht so da wie an diesem Tag.` : '';
        list.hidden = !now.problems.length;
        list.replaceChildren(...now.problems.slice(0, 200).map(p => {
            const li = document.createElement('li'), text = document.createElement('span');
            text.textContent = bastionSay(p.text);
            li.append(text);
            if (p.accepted) { const b = document.createElement('span'); b.className = 'badge'; b.textContent = 'Bestätigt'; li.append(b); }
            return li;
        }));
        accept.hidden = !now.fresh || !may(accept);
    }
    async function post(handler, body = new FormData()) {
        body.append('__RequestVerificationToken', document.querySelector('[data-audit-form] input[name="__RequestVerificationToken"]').value);
        const r = await fetch(`${location.pathname}?handler=${handler}`, { method: 'POST', body });
        if (!r.ok) throw new Error(r.status);
        now = await r.json();
        show();
    }
    const busy = async (b, work) => { b.disabled = true; try { await work(); } catch { bastionToast('Das hat nicht geklappt. Versuch es noch einmal.', 'error'); } finally { b.disabled = false; } };

    button.addEventListener('click', () => { show(); dialog.showModal(); });
    dialog.querySelector('[data-close]').addEventListener('click', () => dialog.close());
    verify.addEventListener('click', () => busy(verify, async () => { await post('Verify'); if (!now.broken) bastionToast('Geprüft, der Activity Feed ist unverändert.'); }));
    accept.addEventListener('click', async () => {
        if (!await bastionConfirm('Bastion warnt danach nicht mehr vor diesen Abweichungen. Sie bleiben hier in der Liste stehen, und im Activity Feed steht, dass du sie bestätigt hast.', { title: 'Abweichungen bestätigen', ok: 'Bestätigen', danger: true })) return;
        const body = new FormData();
        for (const p of now.problems) if (!p.accepted) body.append('keys', p.key);
        await busy(accept, () => post('Accept', body));
    });
    bastionFresh.every(async () => { const r = await fetch(`${location.pathname}?handler=Chain`, { cache: 'no-store' }); if (!r.ok || r.redirected) return false; now = await r.json(); show(); }, { seconds: 60 });
    show();
})();
