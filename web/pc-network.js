'use strict';
// PC (app Rust) : page Réseau = port de Pages/NetworkPage + ViewModels/NetworkViewModel.cs.
// Connexion actuelle, test de débit Speedtest by Ookla, Wi-Fi (enregistrés / à proximité).
if (window.PC) (() => {
  document.documentElement.classList.add('pc');

  const nf = (v, d) => Number(v || 0).toLocaleString(LOCALE, { minimumFractionDigits: d, maximumFractionDigits: d });
  const fmtLink = (bps) => bps >= 1e9 ? `${Number((bps / 1e9).toFixed(1)).toLocaleString(LOCALE)} Gbit/s` : `${Math.round(bps / 1e6)} Mbit/s`;
  const MASK = '•••.•••.•.••';

  // Gardé d'une visite à l'autre : dernier résultat, adresses visibles, onglet Wi-Fi.
  const S = { last: null, reveal: false, nearby: false, adapter: null, servers: null, server: 0, running: false };

  /** Licence d'Ookla, présentée une fois avant le premier test. */
  const confirmLicense = () => new Promise((ok) => {
    const link = (label, url) => h('a', { href: '#', onclick: (e) => { e.preventDefault(); call('open', { url }); } }, label);
    const done = (v) => { closeSheet(); ok(v); };
    openSheet(
      h('h2', 'Licence Speedtest by Ookla'),
      h('p', 'Le test utilise Speedtest CLI d\'Ookla. Il n\'est autorisé que pour un usage personnel et non commercial. '
        + 'Ookla recueille ton adresse IP et des informations sur ta connexion, qu\'il peut partager avec des fournisseurs d\'accès.'),
      h('p', link('Contrat de licence', 'https://www.speedtest.net/about/eula'), '  ·  ',
        link('Conditions d\'utilisation', 'https://www.speedtest.net/about/terms'), '  ·  ',
        link('Confidentialité', 'https://www.speedtest.net/about/privacy')),
      h('div.row', h('button.btn', { onclick: () => done(true) }, 'J\'accepte'), h('button.btn.ghost', { onclick: () => done(false) }, 'Annuler')));
    sheet.querySelector('.sheet-close').addEventListener('click', () => ok(false), { once: true });
  });

  async function render({ live }) {
    // ---- Connexion actuelle ----
    const conn = h('div');
    let lastConn = null;
    const drawConn = () => {
      const c = lastConn;
      const addr = c && [c.ip && `IP ${S.reveal ? c.ip : MASK}`, c.gateway && `${tr('Passerelle')} ${S.reveal ? c.gateway : MASK}`].filter(Boolean).join(' · ');
      conn.replaceChildren(h('div.row',
        h('span', { style: { fontSize: '26px' } }, !c ? '⛔' : c.wifi ? '📶' : '🖧'),
        h('div.grow',
          h('div', { style: { fontSize: '18px', fontWeight: 650 } }, !c ? 'Hors ligne' : c.wifi ? (c.ssid || 'Wi-Fi') : 'Ethernet'),
          h('div.small.muted', !c ? 'Aucune carte réseau n\'a d\'accès à Internet.' : c.speed > 0 ? `${c.adapter} · ${tr('Liaison')} ${fmtLink(c.speed)}` : c.adapter),
          addr ? h('div.small.muted.row', addr, h('button.chip', { title: tr(S.reveal ? 'Masquer les adresses' : 'Afficher les adresses'),
            onclick: () => { S.reveal = !S.reveal; drawConn(); } }, S.reveal ? '🙈' : '👁')) : null),
        h('button.btn.ghost.small', { onclick: () => call('settings', { page: 'network' }) }, 'Paramètres réseau')));
    };
    const refreshConn = async () => { lastConn = await call('net.connection'); drawConn(); };

    // ---- Test de débit ----
    const st = h('div');
    let info = await call('st.info');
    const T = { status: 'Mesure le ping, le débit descendant et montant avec les serveurs Speedtest by Ookla.', phase: 'done',
      live: '–', unit: 'Mbit/s', label: 'Prêt', progress: 0, ping: '–', jitter: '', down: '–', up: '–', result: '', url: null };
    const showResult = (r) => Object.assign(T, { ping: nf(r.ping, 0), jitter: `${tr('gigue')} ${nf(r.jitter, 1)} ms`, down: nf(r.download, 1),
      up: nf(r.upload, 1), live: nf(r.download, 1), unit: 'Mbit/s', label: 'Débit descendant', progress: 100, result: `${r.isp} · ${tr('serveur')} ${r.server}`, url: r.url });
    if (S.last) showResult(S.last);
    const loadServers = async () => {
      if (S.servers || !info.exe) return;
      try { S.servers = await call('st.servers'); drawSt(); } catch { /* serveurs : la liste reste « Automatique » */ }
    };
    const op = (tile) => !S.running || T.phase === tile || T.phase === 'connecting' ? 1 : 0.45;
    const drawSt = () => {
      if (!info.exe) {
        st.replaceChildren(h('div.row', h('div.grow', h('div', { style: { fontWeight: 650 } }, 'Speedtest by Ookla n\'est pas installé'),
          h('div.small.muted', T.status)),
        h('button.btn', { disabled: T.installing, onclick: install }, T.installing ? 'Installation…' : 'Installer (winget)')));
        return;
      }
      const select = h('select', { disabled: S.running, onchange: (e) => { S.server = +e.target.value; } },
        [{ id: 0, name: tr('Automatique'), location: '' }, ...(S.servers || [])].map((s) =>
          h('option', { value: s.id, selected: s.id === S.server }, s.location ? `${s.name} — ${s.location}` : s.name)));
      const tile = (k, v, sub, phase) => h('div.stat', { style: { opacity: op(phase) } }, h('div.k', k), h('div.v', v), sub ? h('div.k', sub) : null);
      st.replaceChildren(...[
        h('div.row', h('label.small.muted', 'Serveur'), select, h('div.grow'),
          h('button.btn', { onclick: runOrStop }, S.running ? '■ Arrêter' : '▶ Lancer le test')),
        h('div.center', { style: { marginTop: '16px' } }, h('div.big', T.live, h('span.muted', { style: { fontSize: '18px', marginLeft: '6px' } }, T.unit)),
          h('div.muted', T.label)),
        h('div.bar', h('i', { style: { width: T.progress + '%' } })),
        h('div.pc-tiles', tile('Ping (ms)', T.ping, T.jitter, 'ping'), tile('Descendant (Mbit/s)', T.down, null, 'download'),
          tile('Montant (Mbit/s)', T.up, null, 'upload')),
        h('p.small.muted', T.status),
        T.result ? h('div.small.muted', T.result) : null,
        T.url && !S.running ? h('button.btn.ghost.small', { onclick: () => call('open', { url: T.url }) }, 'Voir sur speedtest.net') : null].filter(Boolean));
    };
    async function install() {
      T.installing = true;
      T.status = 'Installation de Speedtest by Ookla avec winget…';
      drawSt();
      const err = await call('st.install');
      T.installing = false;
      info = await call('st.info');
      T.status = err || 'Speedtest by Ookla est installé. Lance le test.';
      drawSt();
    }
    async function runOrStop() {
      if (S.running) return call('st.stop');
      if (!info.license) {
        if (!await confirmLicense()) { T.status = 'Le test Ookla demande d\'accepter sa licence.'; return drawSt(); }
        info.license = true;
        loadServers();
      }
      S.running = true;
      Object.assign(T, { url: null, result: '', ping: '–', down: '–', up: '–', jitter: '', progress: 0, phase: 'connecting',
        live: '–', label: 'Connexion au serveur…', status: 'Test en cours. Évite les gros téléchargements pendant la mesure.' });
      drawSt();
      const un = await window.TAURI.event.listen('speedtest', ({ payload: p }) => {
        if (!S.running) return;
        T.phase = p.phase;
        if (p.phase === 'ping') Object.assign(T, { ping: nf(p.value, 0), jitter: `${tr('gigue')} ${nf(p.jitter, 1)} ms`, live: nf(p.value, 0), unit: 'ms', label: 'Ping', progress: 10 * p.progress });
        if (p.phase === 'download') Object.assign(T, { down: nf(p.value, 1), live: nf(p.value, 1), unit: 'Mbit/s', label: 'Débit descendant', progress: 10 + 45 * p.progress });
        if (p.phase === 'upload') Object.assign(T, { up: nf(p.value, 1), live: nf(p.value, 1), unit: 'Mbit/s', label: 'Débit montant', progress: 55 + 45 * p.progress });
        if (st.isConnected) drawSt();
      });
      try {
        S.last = await call('st.run', { server: S.server });
        showResult(S.last);
        T.status = 'Test terminé.';
      } catch (e) {
        const stopped = e.message === 'stopped';
        Object.assign(T, { live: '–', progress: 0, label: stopped ? 'Test arrêté' : 'Échec', status: stopped ? 'Test arrêté.' : e.message });
      } finally {
        un();
        S.running = false;
        T.phase = 'done';
        if (st.isConnected) drawSt();
      }
    }

    // ---- Wi-Fi ----
    const wifi = h('div');
    const adapters = await call('net.adapters');
    let blocked = !await call('net.location');
    if (!adapters.some((a) => a.id === S.adapter))
      S.adapter = (adapters.find((a) => a.connected) || adapters.find((a) => a.saved > 0) || adapters[0] || {}).id || null;
    let saved = { names: [], connected: null }, nets = [], scanning = false;
    const busy = {}, msg = {}, open = {}, pass = {};
    const message = () => !adapters.length ? 'Aucune carte Wi-Fi sur ce PC.'
      : !S.nearby && !saved.names.length ? 'Aucun réseau enregistré sur cette carte. Va dans « À proximité » pour en ajouter un.'
        : S.nearby && !blocked && !scanning && !nets.length ? 'Aucun réseau Wi-Fi à portée.' : '';
    const disconnect = async () => { await call('net.disconnect', { id: S.adapter }); refreshConn(); loadSaved(); };
    const bars = (n) => ['▂', '▂▄', '▂▄▆', '▂▄▆█'][Math.max(0, Math.min(3, n - 1))] || '▂';
    const drawWifi = () => {
      const m = message();
      const rows = S.nearby
        ? blocked
          ? [h('div', h('h3', 'Pourquoi la localisation ?'),
            h('p.small', 'Pour voir les Wi-Fi autour de toi, Windows exige que la localisation soit activée : la liste des réseaux voisins suffirait à situer un PC, alors Windows la protège comme une position. C\'est la seule raison.'),
            h('p.small.muted', 'Track Anything demande seulement à Windows la liste des réseaux Wi-Fi. Elle ne lit jamais ta position, ni par GPS ni par adresse.'),
            h('p.small.muted', 'Rien n\'est envoyé : aucune information Wi-Fi ni de localisation ne quitte ton PC.'),
            h('p.small.muted', 'Rien n\'est enregistré : la liste reste en mémoire le temps de l\'affichage et disparaît quand tu quittes la page.'),
            h('p.small', 'Dans la page qui s\'ouvre, active « Services de localisation » puis « Autoriser les applications de bureau à accéder à votre position ». Les réseaux apparaîtront ici tout seuls.'),
            h('button.btn', { onclick: () => call('settings', { page: 'location' }) }, 'Ouvrir les paramètres de localisation'),
            h('p.small.muted', 'Ce réglage est celui de Windows : il vaut aussi pour tes autres applis, et tu peux le couper quand tu veux. Sans lui, tes réseaux enregistrés restent utilisables.'))]
          : nets.map((n) => {
            const on = n.ssid === saved.connected;
            return h('div', h('div.pc-row', { style: { cursor: 'pointer' }, onclick: () => { if (!on) { open[n.ssid] = !open[n.ssid]; drawWifi(); } } },
              h('span', { title: `${n.bars}/4` }, bars(n.bars)),
              h('div.grow', h('div', n.ssid, n.secured ? ' 🔒' : ''),
                h('div.small.muted', `${tr(n.secured ? 'Sécurisé' : 'Ouvert')} · ${n.band} · ${n.rssi} dBm`)),
              on ? [h('span.small.ok', 'Connecté'), h('button.btn.ghost.small', { onclick: (e) => { e.stopPropagation(); disconnect(); } }, 'Déconnecter')] : null),
            open[n.ssid] && !on ? h('div.row', { style: { padding: '0 0 10px 30px' } },
              n.secured ? h('input', { type: 'password', placeholder: tr('Mot de passe'), value: pass[n.ssid] || '',
                oninput: (e) => { pass[n.ssid] = e.target.value; } }) : null,
              h('button.btn.small', { disabled: busy[n.ssid], onclick: () => connectNear(n) }, busy[n.ssid] ? 'Connexion…' : 'Connecter'),
              msg[n.ssid] ? h('span.small.muted', msg[n.ssid]) : null) : null);
          })
        : saved.names.map((name) => {
          const on = name === saved.connected;
          return h('div.pc-row', h('span', '📶'), h('div.grow', h('div', name), msg[name] ? h('div.small.muted', msg[name]) : null),
            on ? h('span.small.ok', 'Connecté') : null,
            on ? h('button.btn.ghost.small', { onclick: disconnect }, 'Se déconnecter')
              : h('button.btn.small', { disabled: busy[name], onclick: () => connectSaved(name) }, busy[name] ? 'Connexion…' : 'Se connecter'));
        });
      wifi.replaceChildren(
        h('div.row', adapters.length > 1 ? h('select', { onchange: (e) => { S.adapter = e.target.value; nets = []; loadSaved(); if (S.nearby) scan(); } },
          adapters.map((a) => h('option', { value: a.id, selected: a.id === S.adapter }, a.name))) : null,
        h('div.seg', h('button' + (S.nearby ? '' : '.on'), { onclick: () => { S.nearby = false; loadSaved(); } }, 'Enregistrés'),
          h('button' + (S.nearby ? '.on' : ''), { onclick: () => { S.nearby = true; drawWifi(); scan(); } }, 'À proximité')),
        h('div.grow'), h('button.chip', { disabled: scanning || !S.adapter || (S.nearby && blocked), onclick: () => { refreshConn(); S.nearby ? scan() : loadSaved(); } },
          scanning ? '…' : '↻')),
        ...[m ? h('p.small.muted', m) : null, h('div', rows)].filter(Boolean));
    };
    async function loadSaved() {
      if (S.adapter) saved = await call('net.saved', { id: S.adapter });
      drawWifi();
    }
    async function scan() {
      if (!S.adapter || scanning || blocked) return;
      scanning = true;
      drawWifi();
      try {
        nets = await call('net.scan', { id: S.adapter });
        saved.connected = await call('net.connected', { id: S.adapter });
        const i = nets.findIndex((n) => n.ssid === saved.connected);
        if (i > 0) nets.unshift(...nets.splice(i, 1));
      } catch { blocked = true; }
      scanning = false;
      drawWifi();
    }
    async function connectSaved(name) {
      if (busy[name]) return;
      busy[name] = true;
      msg[name] = 'Connexion…';
      drawWifi();
      msg[name] = await call('net.connectSaved', { id: S.adapter, name }) || '';
      busy[name] = false;
      refreshConn();
      loadSaved();
    }
    async function connectNear(n) {
      busy[n.ssid] = true;
      msg[n.ssid] = 'Connexion…';
      drawWifi();
      const err = await call('net.connect', { ssid: n.ssid, password: pass[n.ssid] || null });
      busy[n.ssid] = false;
      if (err) { msg[n.ssid] = err; open[n.ssid] = true; drawWifi(); return; }
      pass[n.ssid] = ''; msg[n.ssid] = ''; open[n.ssid] = false;
      refreshConn();
      scan();
    }

    // Horloge (2 s) : connexion, localisation, réseau connecté ; s'arrête quand on quitte la page.
    const timer = setInterval(async () => {
      if (!live()) return clearInterval(timer);
      refreshConn();
      const nowBlocked = !await call('net.location');
      if (nowBlocked !== blocked) { blocked = nowBlocked; drawWifi(); if (!blocked && S.nearby) scan(); }
      if (S.adapter) {
        const c = await call('net.connected', { id: S.adapter });
        if (c !== saved.connected) { saved.connected = c; drawWifi(); }
      }
    }, 2000);

    await refreshConn();
    drawSt();
    if (info.exe && info.license) loadServers();
    await loadSaved();
    if (S.nearby) scan();
    return [
      h('p.muted', 'Wi-Fi, connexion actuelle et test de débit Speedtest by Ookla'),
      h('div.pc-card', h('div.cap', 'CONNEXION'), conn),
      h('div.pc-card', h('div.cap', 'TEST DE DÉBIT'), st),
      h('div.pc-card', h('div.cap', 'WI-FI'), wifi),
    ];
  }

  GAMES.push({ id: 'network', pc: true, name: 'Réseau', label: 'Réseau', glyph: '🌐', tabs: [{ id: 'main', label: 'Réseau', render }] });
})();
