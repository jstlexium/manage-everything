'use strict';
// PC (app Rust) : coquille de l'ancienne app WinUI (MainWindow.xaml) au lieu de la mise en page du téléphone.
// Barre de titre (logo, recherche, Discord, boutons de fenêtre), menu à gauche en deux groupes repliables
// (RÉGLAGES DU PC, JEUX) avec badges d'état, Paramètres en pied de menu, barre d'état en bas (port de Shell/SystemStatus.cs).
if (window.PC) (() => {
  document.documentElement.classList.add('pc');
  const G = (code) => h('i.ic-f', String.fromCharCode(code)); // glyphe Segoe Fluent Icons
  const GLYPH = { profiles: 0xE77B, sound: 0xE767, display: 0xE7F4, network: 0xE701, wallpaper: 0xE91B, apps: 0xE71D, optimize: 0xEC4A, settings: 0xE713 };
  window.PC_GLYPH = GLYPH;
  const SUBTITLE = {
    valorant: 'Boutiques et infos du jour de tes jeux, mises à jour toutes seules',
    fortnite: 'Boutiques et infos du jour de tes jeux, mises à jour toutes seules',
    sens: 'Convertis ta sensi d\'un jeu à l\'autre, au cm/360 près',
    gcfg: 'Les meilleurs réglages de chaque jeu, appliqués en un clic',
    settings: "Tes jeux, tes comptes, les alertes Discord et l'apparence",
  };

  // ---- Barre de titre : la fenêtre n'a plus de cadre Windows (tauri.conf.json : decorations false) ----
  const win = window.TAURI.window.getCurrentWindow();
  const maxBtn = h('button', { title: tr('Agrandir'), onclick: () => win.toggleMaximize() }, '');
  const syncMax = () => win.isMaximized().then((m) => { maxBtn.textContent = m ? '' : ''; }).catch(() => {});
  win.onResized(syncMax);
  syncMax();
  const clyde = '<svg viewBox="0 0 127 96" width="16" height="12" fill="#fff"><path d="M107.7,8.07A105.15,105.15,0,0,0,81.47,0a72.06,72.06,0,0,0-3.36,6.83A97.68,97.68,0,0,0,49,6.83,72.37,72.37,0,0,0,45.64,0,105.89,105.89,0,0,0,19.39,8.09C2.79,32.65-1.71,56.6.54,80.21h0A105.73,105.73,0,0,0,32.71,96.36,77.7,77.7,0,0,0,39.6,85.25a68.42,68.42,0,0,1-10.85-5.18c.91-.66,1.8-1.34,2.66-2a75.57,75.57,0,0,0,64.32,0c.87.71,1.76,1.39,2.66,2a68.68,68.68,0,0,1-10.87,5.19,77,77,0,0,0,6.89,11.1A105.25,105.25,0,0,0,126.6,80.22h0C129.24,52.84,122.09,29.11,107.7,8.07ZM42.45,65.69C36.18,65.69,31,60,31,53s5-12.74,11.43-12.74S54,46,53.89,53,48.84,65.69,42.45,65.69Zm42.24,0C78.41,65.69,73.25,60,73.25,53s5-12.74,11.44-12.74S96.23,46,96.12,53,91.08,65.69,84.69,65.69Z"/></svg>';
  const discord = h('button.discord', { title: tr('Rejoindre le serveur Discord Track Anything'), onclick: () => joinDiscord() }, 'Discord');
  discord.insertAdjacentHTML('afterbegin', clyde);
  const title = h('div', { id: 'pctitle', 'data-tauri-drag-region': true },
    h('div.logo', h('span.tile', img('icons/logo.png')), 'Track Anything'),
    h('div.mid', { id: 'pcsearchslot', 'data-tauri-drag-region': true }),
    discord,
    h('div.caps',
      h('button', { title: tr('Réduire'), onclick: () => win.minimize() }, ''),
      maxBtn,
      h('button.x', { title: tr('Fermer'), onclick: () => win.close() }, ''))); // fermer = ranger dans la zone de notification (lib.rs)
  title.querySelector('.logo').setAttribute('data-tauri-drag-region', '');

  // ---- Menu latéral (#tabs gardé : core.js et le glisser des jeux s'en servent) + pied : Paramètres et rappel ----
  const settingsNav = h('button.nav', { onclick: () => go('settings') }, G(GLYPH.settings), h('span.lbl', 'Paramètres'));
  const side = h('div', { id: 'pcside' }, $('tabs'),
    h('div.foot', settingsNav,
      h('div.hint', G(0xE946), h('span', 'Fermer la fenêtre la range dans la zone de notification. Quitter depuis son icône.'))));

  // ---- Espace de travail : en-tête de page (titre, sous-titre, commandes), onglets, contenu ----
  const subt = h('div.subt');
  $('title').after(subt);
  const work = h('div', { id: 'pcwork' }, $('top'), $('sub'), $('main'));
  // Clic sur un pseudo dans l'overlay (rust/src/overlay.rs, action overlay.open) : ouvre son Tracker ici.
  window.TAURI.event.listen('go', ({ payload: p }) => openTracker(p.puuid, p.player));

  // ---- Barre d'état ----
  const item = (glyph, page) => {
    const g = G(glyph), t = h('span'), v = h('b');
    return { el: h('button.it', page ? { onclick: () => go(page) } : {}, g, t, v), g, t, v };
  };
  const sSound = item(0xE995, 'sound'), sNet = item(0xE701, 'network'), sIp = item(0xE7B3), sDisp = item(0xE7F4, 'display'), sWp = item(0xE91B, 'wallpaper');
  const clock = h('span');
  const status = h('div', { id: 'pcstatus' }, sSound.el, h('i.sep'), sNet.el, sIp.el, h('i.sep'), sDisp.el, h('i.sep'), sWp.el,
    h('div.clock', G(0xE823), clock));
  const tick = () => { clock.textContent = new Date().toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit' }); };
  tick();
  setInterval(tick, 10000);

  document.body.prepend(title, side, work, status);

  // ---- Menu : remplace renderTabs (core.js) ----
  const open = { pc: localStorage.getItem('pc-open') === '1', games: localStorage.getItem('games-open') !== '0' };
  const badges = {};
  const badge = (id) => (badges[id] ||= h('span.bdg'));
  const group = (key, label, onPage) => {
    if (onPage) open[key] = true; // une page du groupe ouverte : groupe déplié tout seul
    return h('button.grp', { onclick: () => { open[key] = !open[key]; localStorage.setItem(key === 'pc' ? 'pc-open' : 'games-open', open[key] ? '1' : '0'); renderTabs(); } },
      label, h('i.ic-f', open[key] ? '' : ''));
  };
  // eslint-disable-next-line no-global-assign
  renderTabs = function () {
    const list = shownGames();
    const pcs = list.filter((g) => g.pc), games = list.filter((g) => !g.pc && g.id !== 'settings');
    const nav = (g) => {
      const icon = g.pc || g.fluent ? G(g.fluent || GLYPH[g.id] || 0xE7FC) : img('icons/' + g.id + '.png', 'gi');
      const b = h('button.nav' + (g === state.game ? '.on' : ''), { onclick: () => go(g.id) }, icon, h('span.lbl', g.name), g.pc ? badge(g.id) : null);
      b.dataset.game = g.id;
      if (!g.pc && !g.always) dragTab(b, g);
      return b;
    };
    const kids = [group('pc', 'RÉGLAGES DU PC', state.game.pc)];
    if (open.pc) kids.push(...pcs.map(nav));
    kids.push(group('games', 'JEUX', !state.game.pc && state.game.id !== 'settings'));
    if (open.games) kids.push(...games.map(nav));
    // Jeux cachés : ouvre Paramètres › Mes jeux.
    if (open.games && list.length < GAMES.length) kids.push(h('button.nav.add', { title: tr('Choisis les jeux du menu dans les Paramètres'), onclick: () => go('settings') }, G(0xE710), h('span.lbl', 'Ajouter un jeu')));
    $('tabs').replaceChildren(...kids);
    settingsNav.classList.toggle('on', state.game.id === 'settings');
    $('sub').replaceChildren(...(state.game.tabs.length > 1 ? state.game.tabs : []).map((t) =>
      h('button' + (t === state.tab ? '.on' : ''), { onclick: () => go(state.game.id, t.id) }, t.icon ? h('i.ic-f', t.icon) : null, t.label)));
    $('title').textContent = tr(state.game.id === 'settings' ? "Paramètres de l'application" : state.tab.title || state.game.name);
    subt.textContent = SUBTITLE[state.game.id] ? tr(SUBTITLE[state.game.id]) : '';
    $('main').scrollTop = 0;
  };

  // ---- État du PC : barre d'état + badges du menu. Son toutes les 2 s, le reste une fois sur deux ; rien fenêtre cachée ----
  let ip = null, showIp = false;
  const drawIp = () => {
    sIp.el.hidden = !ip;
    sIp.g.textContent = showIp ? '' : '';
    sIp.t.textContent = showIp ? ip : '•••.•••.•.••';
    sIp.el.title = tr(showIp ? 'Masquer l\'adresse IP' : 'Afficher l\'adresse IP');
  };
  sIp.el.onclick = () => { showIp = !showIp; drawIp(); };
  drawIp();
  let n = 0;
  async function refreshStatus() {
    if (document.hidden) return;
    try {
      const st = await call('snd.state');
      const out = st.outputs.find((o) => o.id === st.default);
      const m = st.master;
      sSound.g.textContent = !m || m.muted || m.volume === 0 ? '' : m.volume < 34 ? '' : m.volume < 67 ? '' : '';
      sSound.t.textContent = out ? out.name : tr('Aucune sortie');
      sSound.el.title = sSound.t.textContent;
      sSound.v.textContent = m ? (m.muted ? tr('Muet') : `${m.volume} %`) : '';
      badge('sound').textContent = sSound.v.textContent;
    } catch { /* service audio occupé : au prochain passage */ }
    if (n++ % 2) return;
    call('net.connection').then((c) => {
      ip = c ? c.ip : null;
      sNet.g.textContent = !c ? '' : c.wifi ? '' : '';
      sNet.t.textContent = !c ? tr('Hors ligne') : c.wifi ? (c.ssid || 'Wi-Fi') : 'Ethernet';
      badge('network').replaceChildren(...(c ? [h('i'), c.wifi ? 'Wi-Fi' : 'Ethernet'] : [tr('Hors ligne')]));
      drawIp();
    }).catch(() => {});
    call('disp.list').then((list) => {
      const p = list.find((d) => d.primary) || list[0];
      const count = list.length === 0 ? tr('Aucun écran') : list.length === 1 ? tr('1 écran') : tr(`${list.length} écrans`);
      sDisp.t.textContent = p && p.current ? `${count} · ${p.current[0]} × ${p.current[1]} · ${p.current[2]} Hz` : count;
      badge('display').textContent = list.length ? String(list.length) : '';
    }).catch(() => {});
    call('wp.state').then((s) => {
      sWp.t.textContent = tr(!s.installed ? 'Wallpaper Engine absent' : s.running ? 'Wallpaper Engine actif' : 'Wallpaper Engine arrêté');
      badge('wallpaper').textContent = s.running ? tr('Actif') : '';
    }).catch(() => {});
    call('prof.load').then((p) => {
      const a = p && (p.Profiles || []).find((x) => x.Id === p.ActiveId);
      badge('profiles').textContent = a ? tr(a.Name) : '';
    }).catch(() => {});
  }
  refreshStatus();
  setInterval(refreshStatus, 2000);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { n = 0; refreshStatus(); } });

  // ---- Nouveautés au 1er lancement d'une version : grand panneau comme ChangelogOverlay du C# ----
  // eslint-disable-next-line no-global-assign
  showChangelog = async function (current) {
    if (localStorage.getItem('last-version') === current) return;
    const rel = parseOk(await http(`https://api.github.com/repos/jstlexium/track-anything/releases/tags/v${current}`, GH_HEADERS));
    const notes = (rel.body || '').split('\n').map((l) => l.trim().replace(/^[-*•]\s*/, '')).filter(Boolean);
    localStorage.setItem('last-version', current);
    if (!notes.length) return;
    const close = () => box.remove();
    const box = h('div', { id: 'pcnews' }, h('div.box',
      h('div.left', h('div.ring', img('icons/logo.png')), h('div.pill', 'NOUVELLE MISE À JOUR'), h('div.app', 'Track Anything'),
        h('div.ver', current), h('button.go', { onclick: close }, "C'est parti !")),
      h('div.right', h('div.hd', 'Les nouveautés', h('button', { title: tr('Fermer'), onclick: close }, '')),
        h('div.list', notes.map((t) => h('div', t))))));
    document.body.append(box);
    return true;
  };
})();
