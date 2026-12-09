'use strict';
// PC (app Rust) : page Fond d'écran = port de Pages/WallpaperPage + Wallpaper/WorkshopViewModel + WindowsWallpaperViewModel.
if (window.PC) (() => {
  const src = (p) => p ? window.TAURI.core.convertFileSrc(p) : null;
  const TYPES = { scene: 'Scène', video: 'Vidéo', web: 'Web', application: 'Application' };
  const SOURCES = { workshop: 'Workshop', myprojects: 'Mes projets', default: 'Par défaut' };
  const CATS = ['', 'Montagne', 'Ciel', 'Forêt', 'Mer', 'Désert'];
  // Gardé d'une visite à l'autre.
  const S = { tab: 'library', type: '', search: '', target: -1, unsub: new Set(), ws: null, cat: '' };
  const onScreens = (list) => list.length === 1 ? `${tr('Écran')} ${list[0]}` : `${tr('Écrans')} ${list.join(', ')}`;
  const compact = (n) => n >= 1e6 ? `${(n / 1e6).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} M` : n >= 1e3 ? `${Math.round(n / 1e3)} k` : String(n);
  const size = (b) => b >= 2 ** 30 ? `${(b / 2 ** 30).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} ${tr('Go')}` : b >= 2 ** 20 ? `${Math.round(b / 2 ** 20)} ${tr('Mo')}` : `${Math.max(1, Math.round(b / 1024))} ${tr('Ko')}`;

  /** Petit menu (clic droit) : [libellé, action] ; null = séparateur. Partagé avec les autres pages PC (window.pcMenu). */
  const menu = window.pcMenu = (e, items) => {
    e.preventDefault();
    document.querySelector('.ctx')?.remove();
    const m = h('div.ctx', { style: { position: 'fixed', left: e.clientX + 'px', top: e.clientY + 'px', zIndex: 50, background: 'var(--panel2)',
      border: '1px solid var(--line)', borderRadius: '10px', padding: '4px', minWidth: '220px', boxShadow: '0 8px 30px rgba(0,0,0,.4)' } },
    items.map((it) => it ? h('button', { style: { display: 'block', width: '100%', textAlign: 'left', padding: '7px 10px', borderRadius: '7px' },
      onclick: () => { m.remove(); it[1](); } }, it[0]) : h('hr', { style: { border: 0, borderTop: '1px solid var(--line)', margin: '4px 0' } })));
    document.body.append(m);
    setTimeout(() => addEventListener('click', () => m.remove(), { once: true }), 0);
  };

  const tile = (pic, title, sub, badges, props) => h('button.tile', props,
    h('div.pic.cover', { style: { aspectRatio: '16/10' } }, pic ? h('img', { src: pic, loading: 'lazy', alt: '' }) : h('span.muted', '🖼')),
    badges.filter(Boolean).length ? h('div', { style: { position: 'absolute', top: '6px', left: '6px', display: 'flex', gap: '4px' } }, badges.filter(Boolean).map((b) => h('span.chip', { style: { fontSize: '11px', background: 'var(--accent)', color: 'var(--onaccent)' } }, b))) : null,
    h('div.meta', h('div.name', title), h('div.sub', sub)));

  async function render({ live }) {
    const lib = await call('wp.library');
    return lib.installed ? engine(lib, live) : withoutEngine(live);
  }

  // ===================== Avec Wallpaper Engine =====================

  async function engine(lib, live) {
    let items = lib.items, st = await call('wp.state'), selecting = false;
    const chosen = new Set();
    const status = h('p.small.muted', '');
    const screens = h('div.grid');
    const grid = h('div.grid', { style: { gridTemplateColumns: 'repeat(auto-fill, minmax(190px, 1fr))' } });
    const count = h('span.small.muted');
    const selBar = h('div');
    const target = h('select');
    let busy = false;
    const monitors = () => Math.max(st.monitors || 1, ...Object.keys(st.current).map((k) => +k + 1));
    const curOn = (it) => Object.entries(st.current).filter(([, k]) => k === it.key).map(([i]) => +i + 1).sort((a, b) => a - b);
    const isFav = (it) => st.favorites.includes(it.key) || (it.workshopId && st.favorites.includes(it.workshopId));
    const rank = (it) => { const r = st.recent.indexOf(it.key); return r < 0 ? 1e9 : r; };
    const canUnsub = (it) => it.workshopId && !curOn(it).length;
    const SRC = ['workshop', 'myprojects', 'default'];
    const order = new Map([...items].sort((a, b) => SRC.indexOf(a.source) - SRC.indexOf(b.source) || a.title.localeCompare(b.title, LOCALE, { sensitivity: 'base' })).map((it, i) => [it, i]));

    async function run(working, fn) {
      if (busy) return;
      busy = true;
      status.textContent = tr(st.running ? working : 'Démarrage de Wallpaper Engine…');
      try { status.textContent = tr(await fn()); } catch (e) { status.textContent = `${tr('Échec :')} ${e.message}`; }
      busy = false;
    }
    const apply = (it, mon = S.target) => {
      const targets = mon >= 0 ? [mon] : [...Array(monitors()).keys()];
      run(`Application de « ${it.title} »…`, async () => {
        for (const i of targets) await call('wp.command', { command: 'openWallpaper', file: it.project, monitor: i });
        // Affichage immédiat ; config.json confirmera au prochain passage du minuteur.
        for (const i of targets) st.current[i] = it.key;
        draw();
        return targets.length === 1 && monitors() > 1 ? `« ${it.title} » ${tr('sur l\'écran')} ${targets[0] + 1}.` : `« ${it.title} » ${tr('appliqué.')}`;
      });
    };
    const command = (c, done) => run('Envoi à Wallpaper Engine…', async () => { await call('wp.command', { command: c }); return done; });
    const tileMenu = (it) => (e) => menu(e, [['Appliquer', () => apply(it)],
      ...(monitors() > 1 ? [...[...Array(monitors()).keys()].map((i) => [`${tr('Mettre sur l\'écran')} ${i + 1}`, () => apply(it, i)]),
        ['Mettre sur tous les écrans', () => apply(it, -1)], null] : []),
      ['Ouvrir le dossier', () => call('wp.openFolder', { folder: it.folder })],
      it.workshopId ? ['Voir sur le Workshop', () => call('wp.steam', { kind: 'file', id: it.workshopId })] : null].filter((x) => x !== undefined));

    function drawScreens() {
      const n = monitors();
      target.replaceChildren(...[n > 1 ? [-1, 'Tous les écrans'] : null, ...[...Array(n).keys()].map((i) => [i, `${tr('Écran')} ${i + 1}`])].filter(Boolean)
        .map(([v, l]) => h('option', { value: v, selected: v === S.target }, l)));
      if (n < 2) S.target = 0;
      screens.replaceChildren(...[...Array(n).keys()].map((i) => {
        const shown = items.find((it) => it.key === st.current[i]);
        const on = S.target < 0 || S.target === i;
        return h('button.tile', { style: { outline: on ? '2px solid var(--accent)' : 'none' }, onclick: () => { S.target = i; drawScreens(); } },
          h('div.pic.cover', { style: { aspectRatio: '16/9' } }, shown && shown.preview ? h('img', { src: src(shown.preview), alt: '' }) : h('span.muted', '🖥')),
          h('div.meta', h('div.sub', `${tr('Écran')} ${i + 1}`), h('div.name', shown ? shown.title : st.current[i] ? 'Fond inconnu' : 'Aucun fond')));
      }));
    }
    function drawGrid() {
      const words = S.search.toLowerCase().split(' ').filter(Boolean);
      const group = (it) => curOn(it).length ? 0 : isFav(it) ? 1 : rank(it) < 1e9 ? 2 : 3;
      const shown = items.filter((it) => !(it.workshopId && S.unsub.has(it.workshopId)) && (!S.type || it.type === S.type)
        && words.every((w) => it.title.toLowerCase().includes(w)))
        .sort((a, b) => group(a) - group(b) || rank(a) - rank(b) || order.get(a) - order.get(b));
      count.textContent = shown.length === items.length ? `${items.length} ${tr('fonds')}` : `${shown.length} ${tr('sur')} ${items.length} ${tr('fonds')}`;
      grid.replaceChildren(...(shown.length ? shown.map((it) => {
        const on = curOn(it);
        const t = tile(src(it.preview), it.title, `${tr(TYPES[it.type] || 'Autre')} · ${tr(SOURCES[it.source])}`,
          [on.length ? onScreens(on) : null, isFav(it) ? '♥' : null], {
            onclick: () => { if (!selecting) return apply(it); if (!canUnsub(it)) return; chosen.has(it) ? chosen.delete(it) : chosen.add(it); drawGrid(); drawSel(); },
            oncontextmenu: tileMenu(it), style: { opacity: selecting && !canUnsub(it) ? 0.45 : 1, outline: chosen.has(it) ? '2px solid var(--accent)' : 'none' } });
        return t;
      }) : [h('p.muted', 'Aucun fond ne correspond.')]));
    }
    function drawSel() {
      const n = chosen.size;
      selBar.replaceChildren(...(selecting ? [h('div.pc-card.row',
        h('span.grow', n === 0 ? 'Aucun fond sélectionné' : n === 1 ? '1 fond sélectionné' : `${n} ${tr('fonds sélectionnés')}`),
        h('button.btn.ghost.small', { onclick: () => { items.filter(canUnsub).forEach((i) => chosen.add(i)); drawGrid(); drawSel(); } }, 'Tout sélectionner'),
        h('button.btn.ghost.small', { onclick: () => { chosen.clear(); drawGrid(); drawSel(); } }, 'Aucun'),
        h('button.btn.small', { disabled: !n, onclick: unsubscribe }, n ? `${tr('Se désabonner')} (${n})` : 'Se désabonner')),
      h('p.small.muted', 'Seuls les fonds du Workshop se désabonnent ; ceux affichés sur un écran sont protégés. Steam doit être ouvert.')] : []));
    }
    async function unsubscribe() {
      const list = [...chosen];
      const ok = await new Promise((res) => {
        const done = (v) => { closeSheet(); res(v); };
        openSheet(h('h2', list.length === 1 ? 'Se désabonner de ce fond ?' : `${tr('Se désabonner de')} ${list.length} ${tr('fonds')} ?`),
          h('p', list.slice(0, 8).map((i) => h('div', '• ' + i.title)), list.length > 8 ? h('div', `… ${tr('et')} ${list.length - 8} ${tr('autre(s)')}`) : null),
          h('p', 'Steam les retire de ton compte et supprime leurs fichiers. Tu pourras te réabonner depuis le Workshop.'),
          h('div.row', h('button.btn', { onclick: () => done(true) }, 'Se désabonner'), h('button.btn.ghost', { onclick: () => done(false) }, 'Annuler')));
      });
      if (!ok) return;
      run(`Désabonnement de ${list.length} fond(s) via Steam…`, async () => {
        const r = await call('wp.unsubscribe', { ids: list.map((i) => i.workshopId) });
        // Steam supprime les fichiers un peu après : en attendant, on cache les fonds désabonnés.
        r.ok.forEach((id) => S.unsub.add(id));
        chosen.clear();
        drawGrid(); drawSel();
        if (!r.failed.length) return `${r.ok.length} ${tr('fond(s) désabonné(s). Steam supprime les fichiers.')}`;
        const first = list.find((i) => i.workshopId === r.failed[0][0]);
        return `${r.ok.length} ${tr('désabonné(s)')}, ${r.failed.length} ${tr('en échec')} (« ${first ? first.title : r.failed[0][0]} » : ${r.failed[0][1]})`;
      });
    }
    const draw = () => { drawScreens(); drawGrid(); };

    // Le fond peut changer ailleurs (playlist, interface de Wallpaper Engine) : on relit config.json ; un nouveau téléchargement recharge.
    let sig = JSON.stringify(st);
    const timer = setInterval(async () => {
      if (!live()) return clearInterval(timer);
      const next = await call('wp.state');
      if (next.ready !== st.ready) { const l = await call('wp.library'); items = l.items || items; order.clear(); items.forEach((it, i) => order.set(it, i)); }
      const s = JSON.stringify(next);
      st = next;
      if (s !== sig) { sig = s; if (S.tab === 'library') draw(); else if (wsRefresh) wsRefresh(); }
    }, 3000);

    target.onchange = (e) => { S.target = +e.target.value; drawScreens(); };
    const search = h('input', { placeholder: tr('Rechercher'), value: S.search, oninput: (e) => { S.search = e.target.value; drawGrid(); } });
    const typeSeg = h('div.seg', [['', 'Tous'], ['scene', 'Scènes'], ['video', 'Vidéos'], ['web', 'Web']].map(([v, l]) =>
      h('button' + (S.type === v ? '.on' : ''), { onclick: (e) => { S.type = v; [...typeSeg.children].forEach((b) => b.classList.toggle('on', b === e.currentTarget)); drawGrid(); } }, l)));
    const selToggle = h('button.btn.ghost.small', { onclick: () => { selecting = !selecting; chosen.clear(); selToggle.classList.toggle('on', selecting); drawGrid(); drawSel(); } }, 'Sélectionner');
    const btn = (label, c, done, tip) => h('button.btn.ghost.small', { title: tip ? tr(tip) : null, onclick: () => command(c, done) }, label);

    // ---- Workshop ----
    let wsRefresh = null;
    const wsPanel = h('div');
    function workshopPanel() {
      S.ws = S.ws || { text: '', sort: 'trend', type: '', page: 0, pages: 0, items: [], status: '' };
      const W = S.ws;
      const wsGrid = h('div.grid', { style: { gridTemplateColumns: 'repeat(auto-fill, minmax(190px, 1fr))' } });
      const wsStatus = h('p.small.muted');
      const more = h('div.center');
      let seq = 0, debounce = 0;
      const installed = (id) => items.some((i) => i.workshopId === id) && !S.unsub.has(id);
      const drawWs = () => {
        wsStatus.textContent = tr(W.status);
        wsGrid.replaceChildren(...W.items.map((r) => {
          const ok = installed(r.id);
          const sub = [tr(TYPES[r.type] || ''), r.subscriptions ? `${compact(r.subscriptions)} ${tr('abonnés')}` : '', r.size ? size(r.size) : ''].filter(Boolean).join(' · ');
          return tile(r.preview, r.title, sub, [ok ? 'Installé' : null], {
            // Déjà téléchargé : on l'applique. Sinon, sa page Steam (bouton « S'abonner »).
            onclick: () => { const it = items.find((i) => i.workshopId === r.id); if (ok && it) apply(it); else call('wp.steam', { kind: 'file', id: r.id }); },
            oncontextmenu: (e) => menu(e, [['Ouvrir dans Steam', () => call('wp.steam', { kind: 'file', id: r.id })],
              ['Ouvrir dans le navigateur', () => call('open', { url: `https://steamcommunity.com/sharedfiles/filedetails/?id=${r.id}` })]]),
          });
        }));
        more.replaceChildren(...(W.page > 0 && W.page < W.pages && !W.searching ? [h('button.btn.ghost', { onclick: () => load(W.page + 1) }, 'Afficher plus')] : []));
      };
      wsRefresh = drawWs;
      async function load(page) {
        const my = ++seq;
        if (page === 1) { W.items = []; W.page = 0; }
        W.searching = true;
        W.status = 'Recherche dans le Workshop…';
        drawWs();
        try {
          const r = await call('wp.search', { text: W.text, sort: W.sort, type: W.type || null, page, lang: PREFS.lang });
          if (my !== seq) return;
          const known = new Set(W.items.map((i) => i.id));
          W.items.push(...r.results.filter((x) => !known.has(x.id)));
          W.page = page; W.pages = r.pages;
          W.status = r.total === 0 ? 'Aucun fond trouvé.' : `${r.total.toLocaleString(LOCALE)} ${tr('fonds sur le Workshop')} · ${W.items.length} ${tr('affichés')}`;
        } catch (e) { if (my === seq) W.status = e.message; }
        if (my === seq) { W.searching = false; drawWs(); }
      }
      const tseg = h('div.seg', [['', 'Tous'], ['Scene', 'Scènes'], ['Video', 'Vidéos'], ['Web', 'Web']].map(([v, l]) =>
        h('button' + (W.type === v ? '.on' : ''), { onclick: (e) => { W.type = v; [...tseg.children].forEach((b) => b.classList.toggle('on', b === e.currentTarget)); load(1); } }, l)));
      wsPanel.replaceChildren(
        h('div.row', { style: { flexWrap: 'wrap', marginBottom: '10px' } },
          h('input', { placeholder: tr('Rechercher dans le Workshop'), value: W.text, style: { minWidth: '260px' },
            oninput: (e) => { W.text = e.target.value; clearTimeout(debounce); debounce = setTimeout(() => load(1), 500); },
            onkeydown: (e) => { if (e.key === 'Enter') { clearTimeout(debounce); load(1); } } }),
          h('select', { onchange: (e) => { W.sort = e.target.value; load(1); } },
            [['trend', 'Tendances (7 jours)'], ['popular', 'Les plus populaires'], ['recent', 'Les plus récents'], ['toprated', 'Les mieux notés']]
              .map(([v, l]) => h('option', { value: v, selected: W.sort === v }, l))),
          tseg, h('div.grow'),
          h('button.btn.ghost.small', { onclick: () => call('wp.steam', { kind: 'browse', id: '0' }) }, 'Voir sur le Workshop')),
        h('p.small.muted', 'Clic sur un fond : sa page s\'ouvre dans Steam, « S\'abonner » et il arrive ici tout seul.'),
        wsStatus, wsGrid, more);
      if (W.page === 0 && !W.searching) load(1); else drawWs();
    }

    const libPanel = h('div',
      h('div.pc-card', h('div.row', h('div.cap.grow', 'EN COURS'), h('span.small.muted', 'Clique sur un écran : le prochain fond ira dessus.')), screens,
        h('div.row', { style: { marginTop: '10px' } }, h('span.small.muted', 'APPLIQUER SUR'), target)),
      h('div.pc-card', h('div.row', { style: { flexWrap: 'wrap' } },
        h('span.cap', 'LECTURE'), btn('▶', 'play', 'Lecture reprise.', 'Lecture'), btn('⏸', 'pause', 'Fonds en pause.', 'Pause'),
        btn('⏹', 'stop', 'Fonds arrêtés.', 'Arrêter'), btn('⏭', 'nextWallpaper', 'Fond suivant de la playlist.', 'Fond suivant'),
        h('span.cap', { style: { marginLeft: '12px' } }, 'SON'), btn('Couper', 'mute', 'Son coupé.'), btn('Rétablir', 'unmute', 'Son rétabli.'),
        h('span.cap', { style: { marginLeft: '12px' } }, 'ICÔNES DU BUREAU'), btn('Masquer', 'hideIcons', 'Icônes du bureau masquées.'), btn('Afficher', 'showIcons', 'Icônes du bureau affichées.'),
        h('div.grow'), h('button.btn.small', { onclick: () => call('wp.openApp').catch((e) => { status.textContent = `${tr('Impossible d\'ouvrir Wallpaper Engine :')} ${e.message}`; }) }, 'Ouvrir Wallpaper Engine')), status),
      h('div.row', { style: { flexWrap: 'wrap', margin: '6px 0 10px' } }, search, typeSeg, count, h('div.grow'), selToggle),
      selBar, grid);

    const tabs = h('div.seg', [['library', 'Ma bibliothèque'], ['workshop', 'Workshop']].map(([v, l]) =>
      h('button' + (S.tab === v ? '.on' : ''), { onclick: (e) => {
        S.tab = v; [...tabs.children].forEach((b) => b.classList.toggle('on', b === e.currentTarget));
        libPanel.hidden = v !== 'library'; wsPanel.hidden = v !== 'workshop';
        sub.textContent = tr(v === 'workshop' ? 'Cherche des fonds pas encore téléchargés ; ceux déjà installés s\'appliquent en un clic' : 'Clique sur un fond pour l\'appliquer, clic droit pour plus d\'options');
        if (v === 'workshop') workshopPanel(); else draw();
      } }, l)));
    const sub = h('p.muted', S.tab === 'workshop' ? 'Cherche des fonds pas encore téléchargés ; ceux déjà installés s\'appliquent en un clic' : 'Clique sur un fond pour l\'appliquer, clic droit pour plus d\'options');
    libPanel.hidden = S.tab !== 'library';
    wsPanel.hidden = S.tab !== 'workshop';
    if (S.tab === 'workshop') workshopPanel(); else draw();
    return [h('div.row', sub, h('div.grow'), tabs), libPanel, wsPanel];
  }

  // ===================== Sans Wallpaper Engine =====================

  async function withoutEngine(live) {
    // Wallpaper Engine vient d'être installé (Steam a fini) : la page bascule toute seule.
    const timer = setInterval(async () => {
      if (!live()) return clearInterval(timer);
      if ((await call('wp.state')).installed) { clearInterval(timer); refresh(); }
    }, 3000);
    const all = await call('wp.builtin');
    if (localStorage.getItem('wpMode') !== 'builtin') {
      const steam = await call('wp.hasSteam');
      const pick = (f) => all.find((x) => x.path.endsWith(f));
      return [h('p.muted', 'Choisis comment changer ton fond d\'écran'), h('h2', 'Quels fonds d\'écran veux-tu utiliser ?'),
        h('div.grid', { style: { gridTemplateColumns: 'repeat(auto-fit, minmax(320px, 1fr))' } },
          h('div.pc-card', h('div.row', h('h3.grow', 'Fonds animés'), h('span.chip', 'Payant · Steam')), h('div', { style: { fontWeight: 650 } }, 'Wallpaper Engine'),
            h('p.small', 'Un logiciel vendu sur Steam qui remplace le fond de Windows par des fonds animés. Une fois installé, tout se pilote d\'ici.'),
            h('ul.small.muted', h('li', 'Scènes, vidéos et pages web animées, avec le son'), h('li', 'Des millions de fonds sur le Workshop Steam'), h('li', 'Un fond différent sur chaque écran')),
            h('button.btn', { onclick: () => call('wp.steam', { kind: 'store', id: '0' }) }, steam ? 'Voir sur Steam' : 'Voir la page de la boutique'),
            h('p.small.muted', steam ? 'Achète-le et installe-le depuis Steam : cette page se mettra à jour toute seule.'
              : 'Il faut d\'abord installer Steam (gratuit), puis Wallpaper Engine : cette page se mettra à jour toute seule.')),
          h('div.pc-card', h('div.row', h('h3.grow', 'Fonds intégrés'), h('span.chip', 'Gratuit')),
            h('div.row', ['01.jpg', '06.jpg', '12.jpg'].map(pick).filter(Boolean).map((b) => h('img', { src: src(b.path), style: { width: '32%', borderRadius: '8px', aspectRatio: '16/10', objectFit: 'cover' } }))),
            h('p.small', `${all.length} ${tr('photos de paysages (montagnes, aurores, forêts, mer, désert) fournies avec l\'app, posées comme fond Windows.')}`),
            h('ul.small.muted', h('li', 'Rien à installer ni à acheter'), h('li', 'Un fond différent sur chaque écran')),
            h('button.btn', { onclick: () => { localStorage.setItem('wpMode', 'builtin'); refresh(); } }, 'Utiliser les fonds intégrés'))),
        h('p.small.muted', 'Tu pourras changer d\'avis à tout moment.')];
    }

    let ws = await call('wp.windows');
    const status = h('p.small.muted');
    const screens = h('div.grid');
    const grid = h('div.grid', { style: { gridTemplateColumns: 'repeat(auto-fill, minmax(190px, 1fr))' } });
    const count = h('span.small.muted');
    let busy = false;
    const n = () => ws.screens.length;
    const paths = () => n() ? ws.screens.map((s) => s.path) : [ws.global || ''];
    const same = (a, b) => a && b && a.toLowerCase() === b.toLowerCase();
    if (S.target >= n()) S.target = -1;
    const applyImg = async (path, title, mon = S.target) => {
      if (busy) return;
      busy = true;
      const id = mon >= 0 && mon < n() ? ws.screens[mon].id : null;
      status.textContent = `${tr('Application de')} « ${title} »…`;
      try {
        await call('wp.setWindows', { id, path });
        status.textContent = !id || n() < 2 ? `« ${title} » ${tr('appliqué.')}` : `« ${title} » ${tr('appliqué sur l\'écran')} ${mon + 1}.`;
      } catch (e) { status.textContent = e.message; }
      busy = false;
      ws = await call('wp.windows');
      draw();
    };
    const label = (p) => { const b = all.find((x) => same(x.path, p)); return b ? tr(b.title) : p ? p.split('\\').pop().replace(/\.[^.]+$/, '') : tr('Couleur unie'); };
    function draw() {
      // Écrans non identifiables : une seule carte, le fond commun à tous.
      const slots = n() ? ws.screens.map((s, i) => [i, `${tr('Écran')} ${i + 1}`, s.path]) : [[-1, 'Tous les écrans', ws.global]];
      screens.replaceChildren(...slots.map(([i, name, p]) => h('button.tile', { style: { outline: S.target < 0 || S.target === i ? '2px solid var(--accent)' : 'none' },
        onclick: () => { if (i >= 0) { S.target = i; draw(); } } },
      h('div.pic.cover', { style: { aspectRatio: '16/9' } }, p ? h('img', { src: src(p), alt: '' }) : h('span.muted', '🖥')),
      h('div.meta', h('div.sub', name), h('div.name', label(p))))));
      const list = all.filter((b) => !S.cat || b.category === S.cat);
      count.textContent = `${list.length} ${tr(list.length > 1 ? 'fonds' : 'fond')}`;
      grid.replaceChildren(...list.map((b) => {
        const on = paths().map((p, i) => same(p, b.path) ? i + 1 : 0).filter(Boolean);
        const badge = !on.length ? null : !n() ? 'En fond' : on.length === paths().length && on.length > 1 ? 'Tous les écrans' : onScreens(on);
        return tile(src(b.path), tr(b.title), `${tr(b.category)} · ${b.author}`, [badge], {
          title: `${tr('Photo :')} ${b.author} (${b.license}, Wikimedia Commons)`,
          onclick: () => applyImg(b.path, tr(b.title)),
          oncontextmenu: (e) => menu(e, [['Appliquer', () => applyImg(b.path, tr(b.title))],
            ...(n() > 1 ? [...ws.screens.map((_, i) => [`${tr('Mettre sur l\'écran')} ${i + 1}`, () => applyImg(b.path, tr(b.title), i)]),
              ['Mettre sur tous les écrans', () => applyImg(b.path, tr(b.title), -1)], null] : []),
            ['Voir la source de la photo', () => call('open', { url: b.source })]]),
        });
      }));
    }
    // Le fond peut aussi changer depuis les Paramètres de Windows : on relit régulièrement.
    const t2 = setInterval(async () => {
      if (!live()) return clearInterval(t2);
      const next = await call('wp.windows');
      if (JSON.stringify(next) !== JSON.stringify(ws)) { ws = next; draw(); }
    }, 3000);
    const cats = h('div.seg', CATS.map((c) => h('button' + (S.cat === c ? '.on' : ''), { onclick: (e) => {
      S.cat = c; [...cats.children].forEach((b) => b.classList.toggle('on', b === e.currentTarget)); draw();
    } }, c || 'Tous')));
    draw();
    return [h('div.row', h('p.muted.grow', 'Clique sur une photo pour la mettre en fond, clic droit pour choisir l\'écran'),
      h('button.btn.ghost.small', { onclick: async () => { const p = await call('wp.pick'); if (p) applyImg(p, p.split('\\').pop().replace(/\.[^.]+$/, '')); } }, 'Choisir une image…'),
      h('button.btn.ghost.small', { onclick: () => { localStorage.removeItem('wpMode'); refresh(); } }, 'Wallpaper Engine')),
    h('div.pc-card', h('div.row', h('div.cap.grow', 'ÉCRANS'), h('span.small.muted', 'Clique sur un écran : le prochain fond ira dessus.')), screens, status),
    h('div.row', { style: { margin: '6px 0 10px' } }, cats, count, h('div.grow'), h('span.small.muted', 'Ou n\'importe quelle image de ton PC')),
    grid, h('p.small.muted', 'Photos libres de droits (CC0) issues de Wikimedia Commons, fournies avec l\'app.')];
  }

  GAMES.push({ id: 'wallpaper', pc: true, name: 'Fond d\'écran', label: 'Fond d\'écran', glyph: '🖼', tabs: [{ id: 'main', label: 'Fond d\'écran', render }] });
})();
