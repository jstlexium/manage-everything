'use strict';
// PC (app Rust) : page Applications = port de Pages/AppsPage + AppsViewModel (programmes en cours, démarrage).
if (window.PC) (() => {
  const S = { tab: 'running' };
  const ICONS = new Map();
  // Un échec n'est pas gardé : la prochaine ligne qui demande ce fichier retentera.
  const icon = (path) => {
    const img = h('img', { alt: '', style: { width: '32px', height: '32px', objectFit: 'contain', visibility: 'hidden' } });
    if (!path) return img;
    if (!ICONS.has(path)) ICONS.set(path, call('apps.icon', { path }).then((u) => { if (!u) ICONS.delete(path); return u; }).catch(() => { ICONS.delete(path); return null; }));
    ICONS.get(path).then((u) => { if (u) { img.src = u; img.style.visibility = 'visible'; } });
    return img;
  };
  const bytes = (b) => { const mb = b / 1048576; return mb >= 1024 ? `${(mb / 1024).toLocaleString(LOCALE, { maximumFractionDigits: 1, minimumFractionDigits: 1 })} ${tr('Go')}` : `${Math.round(mb)} ${tr('Mo')}`; };
  const SOURCES = { UserRegistry: 'Registre (ton compte)', MachineRegistry: 'Registre (tous les comptes)', UserFolder: 'Dossier Démarrage',
    MachineFolder: 'Dossier Démarrage (tous les comptes)', Package: 'Application du Store' };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const anyAlive = (procs) => call('apps.alive', { procs });
  async function waitExit(procs, ms) {
    const end = Date.now() + ms;
    while (Date.now() < end) { if (!await anyAlive(procs)) return true; await sleep(250); }
    return false;
  }

  async function render({ live }) {
    let apps = await call('apps.scan'), startup = null, startupExes = new Set(), scanning = false;
    const busy = new Set(), force = new Set();
    const status = h('p.small', { style: { color: 'var(--accent)' } });
    const lists = { window: h('div'), tray: h('div'), background: h('div') };
    const counts = { window: h('span.chip'), tray: h('span.chip'), background: h('span.chip') };
    const EMPTY = { window: 'Aucune fenêtre ouverte.', tray: 'Aucun programme dans la zone de notification.', background: 'Rien d\'autre ne tourne.' };
    const exeName = (p) => (p || '').split('\\').pop().toLowerCase();

    function drawRunning() {
      for (const kind of Object.keys(lists)) {
        const mine = apps.filter((a) => a.kind === kind).sort((a, b) => a.name.localeCompare(b.name, LOCALE, { sensitivity: 'base' }));
        counts[kind].textContent = mine.length;
        lists[kind].replaceChildren(...(mine.length ? mine.map(row) : [h('p.small.muted', EMPTY[kind])]));
      }
    }
    function row(a) {
      const n = a.procs.length;
      const sub = `${n === 1 ? tr('1 processus') : `${n} ${tr('processus')}`} · ${bytes(a.bytes)}${startupExes.has(exeName(a.exe)) ? ` · ${tr('se lance au démarrage')}` : ''}`;
      const label = busy.has(a.key) ? 'Fermeture…' : force.has(a.key) ? 'Forcer' : 'Fermer';
      return h('div.pc-row', { oncontextmenu: (e) => window.pcMenu(e, [['Forcer la fermeture', () => close(a, true)], ['Ouvrir l\'emplacement du fichier', () => call('apps.openLocation', { path: a.exe })]]) },
        icon(a.exe), h('div.grow', h('div', { style: { fontWeight: 650 } }, a.name), h('div.small.muted', sub)),
        h('button.btn.ghost.small', { disabled: busy.has(a.key), title: tr(a.kind === 'window' ? 'Ferme ses fenêtres, comme la croix. Elle peut te demander d\'enregistrer.' : 'Termine le programme (comme « Fin de tâche »).'),
          onclick: () => close(a, force.has(a.key)) }, label));
    }
    async function refresh() {
      if (scanning) return;
      scanning = true;
      try { apps = await call('apps.scan'); [...force].forEach((k) => { if (!apps.some((a) => a.key === k && a.kind === 'window')) force.delete(k); }); drawRunning(); }
      catch (e) { status.textContent = tr('Lecture des programmes impossible : ') + e.message; }
      scanning = false;
    }
    const refreshNow = async () => { while (scanning) await sleep(50); await refresh(); };

    // Fenêtres : on demande la fermeture (WM_CLOSE) et on attend ; si elles restent, le bouton devient « Forcer ».
    // Zone de notification / arrière-plan, ou « Forcer » : fin de tâche. Un programme admin passe par taskkill élevé (invite UAC).
    async function close(a, forced) {
      if (busy.has(a.key)) return;
      // Forcer une fenêtre peut perdre un travail non enregistré : on demande d'abord.
      if (forced && a.kind === 'window' && !await new Promise((res) => {
        const done = (v) => { closeSheet(); res(v); };
        openSheet(h('h2', `${tr('Forcer la fermeture de')} ${a.name} ?`), h('p', 'Le programme est arrêté immédiatement : ce qui n\'est pas enregistré sera perdu.'),
          h('div.row', h('button.btn', { onclick: () => done(true) }, 'Forcer'), h('button.btn.ghost', { onclick: () => done(false) }, 'Annuler')));
      })) return;
      busy.add(a.key); status.textContent = ''; drawRunning();
      try {
        if (!forced && a.kind === 'window' && !force.has(a.key)) {
          await call('apps.close', { procs: a.procs });
          const closed = await waitExit(a.procs, 6000);
          busy.delete(a.key);
          await refreshNow();
          // Encore là avec une fenêtre : elle attend une réponse (enregistrer ?) ou refuse.
          if (!closed && apps.some((x) => x.key === a.key && x.kind === 'window')) { force.add(a.key); drawRunning(); }
          return;
        }
        const denied = await call('apps.kill', { procs: a.procs });
        if (denied.length) {
          status.textContent = `${a.name} ${tr('tourne en administrateur : Windows te demande l\'autorisation.')}`;
          status.textContent = await call('apps.killElevated', { procs: denied }) ? '' : `${a.name} ${tr('n\'a pas été fermée (autorisation refusée ou programme protégé).')}`;
        }
        await waitExit(a.procs, 3000);
        busy.delete(a.key);
        await refreshNow();
        if (apps.some((x) => x.key === a.key) && await anyAlive(a.procs) && !status.textContent)
          status.textContent = `${a.name} ${tr('est toujours en cours : elle s\'est peut-être relancée toute seule.')}`;
      } finally { busy.delete(a.key); force.delete(a.key); drawRunning(); }
    }

    // ---- Démarrage ----
    const sumText = h('span.small.muted');
    const startupStatus = h('p.small', { style: { color: 'var(--accent)' } });
    const startupList = h('div', spinner());
    const syncExes = () => {
      startupExes = new Set((startup || []).filter((e) => e.enabled && e.exe).map((e) => exeName(e.exe)));
      const on = (startup || []).filter((e) => e.enabled).length;
      sumText.textContent = startup ? tr(`${on} ${on > 1 ? 'activés' : 'activé'} sur ${startup.length}`) : '';
    };
    function drawStartup() {
      startupList.replaceChildren(...startup.map((e) => {
        const box = h('input', { type: 'checkbox', checked: e.enabled, disabled: e.locked, onchange: async (ev) => {
          const want = ev.target.checked;
          ev.target.disabled = true;
          startupStatus.textContent = e.admin ? `${e.name} ${tr('concerne tous les comptes : Windows te demande l\'autorisation.')}` : '';
          let ok = false;
          try { ok = await call('apps.setStartup', { id: e.id, enabled: want }); } catch { ok = false; }
          e.enabled = ok ? want : !want;
          ev.target.checked = e.enabled; ev.target.disabled = false;
          startupStatus.textContent = ok
            ? `${e.name} ${tr(want ? 'se lancera à la prochaine ouverture de session.' : 'ne se lancera plus à la prochaine ouverture de session.')}`
            : `${e.name} ${tr(e.admin ? ': changement non enregistré (autorisation refusée).' : ': changement non enregistré.')}`;
          syncExes(); drawRunning();
        } });
        return h('div.pc-row', { style: { opacity: e.missing ? 0.6 : 1 } }, icon(e.icon),
          h('div.grow', h('div', { style: { fontWeight: 650 } }, e.name, e.admin ? h('span', { title: tr('Concerne tous les comptes : Windows demandera l\'autorisation administrateur.') }, ' 🛡') : null),
            h('div.small.muted', [e.publisher, tr(SOURCES[e.source]), e.missing ? tr('Fichier introuvable') : ''].filter(Boolean).join(' · '))), box);
      }));
    }
    async function loadStartup() {
      startupList.replaceChildren(spinner());
      try { startup = await call('apps.startup'); syncExes(); drawStartup(); drawRunning(); }
      catch (e) { startupStatus.textContent = tr('Lecture du démarrage impossible : ') + e.message; startupList.replaceChildren(); }
    }

    // L'horloge de balayage ne tourne que tant que la page est affichée.
    const timer = setInterval(() => { if (!live()) clearInterval(timer); else if (S.tab === 'running') refresh(); }, 3000);
    loadStartup();
    drawRunning();

    const section = (kind, title, note, extra) => h('div.pc-card', h('div.row', h('span.cap.grow', title), counts[kind]), h('p.small.muted', note), lists[kind], extra ? h('p.small.muted', extra) : null);
    const running = h('div',
      section('window', 'FENÊTRES OUVERTES', '« Fermer » fait comme la croix : l\'app peut te demander d\'enregistrer'),
      section('tray', 'ZONE DE NOTIFICATION', 'Les icônes derrière la flèche de la barre des tâches', '« Fermer » arrête complètement le programme (comme « Fin de tâche »). Une icône fantôme peut rester dans la zone de notification jusqu\'à ce que la souris passe dessus.'),
      section('background', 'ARRIÈRE-PLAN', 'Sans fenêtre ni icône · les composants de Windows ne sont pas listés'));
    const startPanel = h('div.pc-card', h('div.row', h('span.cap.grow', 'AU DÉMARRAGE'), sumText, h('button.btn.ghost.small', { title: tr('Relire la liste'), onclick: loadStartup }, '↻')),
      startupStatus, startupList,
      h('p.small.muted', 'Même réglage que l\'onglet Démarrage du Gestionnaire des tâches : rien n\'est supprimé, tu peux réactiver à tout moment. Le changement compte à la prochaine ouverture de session.'));
    const sub = h('p.muted.grow');
    const show = () => {
      running.hidden = S.tab !== 'running'; startPanel.hidden = S.tab !== 'startup';
      sub.textContent = tr(S.tab === 'startup' ? 'Les programmes qui se lancent tout seuls quand tu ouvres ta session' : 'Les programmes qui tournent en ce moment : ferme ceux dont tu n\'as pas besoin');
    };
    const tabs = h('div.seg', [['running', 'En cours'], ['startup', 'Démarrage']].map(([v, l]) => h('button' + (S.tab === v ? '.on' : ''), { onclick: (e) => {
      S.tab = v; [...tabs.children].forEach((b) => b.classList.toggle('on', b === e.currentTarget)); show(); if (v === 'running') refresh();
    } }, l)));
    show();
    return [h('div.row', sub, tabs, h('button.btn.ghost.small', { title: tr('Ouvre le Gestionnaire des tâches de Windows'), onclick: () => call('apps.taskmgr') }, 'Gestionnaire des tâches')),
      status, running, startPanel];
  }

  GAMES.push({ id: 'apps', pc: true, name: 'Applications', label: 'Applications', glyph: '🧩', tabs: [{ id: 'main', label: 'Applications', render }] });
})();
