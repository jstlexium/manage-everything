'use strict';
// Socle : pont vers l'app iOS / Android, HTTP, cache, petit constructeur de DOM, navigation, comptes à rebours.

// Android (plugin rust/gen/android/…/NativePlugin.kt) : window.android.post(id, json), réponse par nativeReply(id, [valeur, erreur]).
const ANDROID_WAIT = new Map();
let androidSeq = 0;
function nativeReply(id, [value, error]) {
  const p = ANDROID_WAIT.get(id);
  ANDROID_WAIT.delete(id);
  if (p) error ? p.ko(new Error(error)) : p.ok(value);
}
// App Rust (Tauri) : window.TAURI ; window.PC = version PC (pages Windows), sinon téléphone (comme l'ancienne app).
window.TAURI = window.__TAURI__;
window.PC = !!window.TAURI && !/Android|iPhone|iPad/.test(navigator.userAgent);
if (window.TAURI && /Android/.test(navigator.userAgent)) window.android = { tauri: true };
const NATIVE = (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.native)
  // App Rust (rust/) : l'erreur arrive en texte, remise en Error comme sur Android / iPhone.
  || (window.TAURI && { postMessage: (m) => window.TAURI.core.invoke('native', { m }).catch((e) => { throw new Error(e); }) })
  || (window.android && {
    postMessage: (m) => new Promise((ok, ko) => {
      const id = ++androidSeq;
      ANDROID_WAIT.set(id, { ok, ko });
      window.android.post(id, JSON.stringify(m));
    }),
  });
const DAY = 86400e3;

// Thèmes = ceux du PC (Shell/AppPalettes.cs) : fond + accent + sombre / clair ; les autres couleurs en sont tirées.
const PALETTES = [
  { id: 'ambre', name: 'Ambre', bg: '#0d1218', accent: '#f5a524' },
  { id: 'noir', name: 'Noir', bg: '#000000', accent: '#ffffff' },
  { id: 'nuit', name: 'Nuit', bg: '#070b16', accent: '#7aa2ff' },
  { id: 'citron', name: 'Citron', bg: '#090a0b', accent: '#c6f432' },
  { id: 'violet', name: 'Violet', bg: '#0c0a14', accent: '#a78bfa' },
  { id: 'sakura', name: 'Sakura', bg: '#120a0e', accent: '#ff8fb8' },
  { id: 'clair', name: 'Clair', light: true, bg: '#e7ecf0', accent: '#a65a00' },
  { id: 'lavande', name: 'Lavande', light: true, bg: '#eeecf4', accent: '#6d4ae0' },
  { id: 'papier', name: 'Papier', light: true, bg: '#f2eee8', accent: '#c2410c' },
];
/** Pose les variables CSS du thème `id` ; data-theme = dark / light garde les règles propres au clair (style.css). */
function applyTheme(id) {
  const p = PALETTES.find((x) => x.id === id) || PALETTES[0];
  const rgb = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
  const mixRgb = (a, b, t) => rgb(a).map((v, i) => Math.round(v + (rgb(b)[i] - v) * t)).join(',');
  const mix = (a, b, t) => `rgb(${mixRgb(a, b, t)})`;
  const W = '#ffffff', K = '#000000', bg = p.bg, ac = p.accent;
  const v = p.light
    ? { bg: mix(bg, W, 0.3), panel: W, panel2: mix(bg, W, 0.2), line: mix(bg, K, 0.09), text: mix(bg, K, 0.92),
        dim: mix(bg, K, 0.6), accent2: mix(ac, K, 0.25), glass: `rgba(${mixRgb(bg, W, 0.3)},.92)`, glass2: 'rgba(255,255,255,.95)' }
    : { bg, panel: mix(bg, W, 0.06), panel2: mix(bg, W, 0.1), line: mix(bg, W, 0.15), text: mix(bg, W, 0.94),
        dim: mix(bg, W, 0.62), accent2: mix(ac, W, 0.4), glass: `rgba(${mixRgb(bg, K, 0)},.92)`, glass2: `rgba(${mixRgb(bg, W, 0.05)},.95)` };
  v.accent = ac;
  const [r, g, b] = rgb(ac);
  v.onaccent = 0.299 * r + 0.587 * g + 0.114 * b > 150 ? '#000' : '#fff'; // texte lisible sur un accent clair (Noir, Citron, Ambre)
  const root = document.documentElement;
  for (const k in v) root.style.setProperty('--' + k, v[k]);
  root.dataset.theme = p.light ? 'light' : 'dark';
}

// Réglages de l'app (onglet Réglages) : langue et thème, gardés sur l'appareil.
const PREFS = (() => {
  let p = {};
  try { p = JSON.parse(localStorage.getItem('prefs')) || {}; } catch { /* défaut */ }
  const theme = p.theme === 'light' ? 'clair' : p.theme; // ancien réglage sombre / clair
  return {
    lang: p.lang === 'en' ? 'en' : 'fr', theme: PALETTES.some((x) => x.id === theme) ? theme : 'ambre',
    games: Array.isArray(p.games) ? p.games : ['valorant', 'fortnite'], // onglets du bas affichés (Réglages toujours)
    scanned: !!p.scanned, // vrai une fois games rempli par le scan des jeux installés (premier lancement)
    stats: p.stats !== false, // statistiques anonymes (ping de présence, voir ping() plus bas)
  };
})();
const LOCALE = PREFS.lang === 'en' ? 'en-GB' : 'fr-FR';
applyTheme(PREFS.theme);
document.documentElement.lang = PREFS.lang;
function setPref(key, value) {
  PREFS[key] = value;
  try { localStorage.setItem('prefs', JSON.stringify(PREFS)); } catch { /* sans stockage */ }
}

/** Appelle l'app iOS (ou le serveur de dev sur PC). Rejette avec le message d'erreur natif. */
async function call(action, args = {}) {
  if (NATIVE) return NATIVE.postMessage({ action, ...args });
  const r = await fetch('/native', { method: 'POST', body: JSON.stringify({ action, ...args }) });
  const j = await r.json();
  if (j.error) throw new Error(j.error);
  return j.result;
}

class HttpError extends Error {
  constructor(status, text) {
    super(`HTTP ${status}`);
    this.status = status;
    this.text = text;
  }
}

/** Requête sans CORS (faite par l'app) : {status, text}. */
function http(url, { method = 'GET', headers = {}, body = null } = {}) {
  // url gardée : affichée sous une erreur (overlay) pour savoir quel appel a échoué.
  return call('http', { url, method, headers, body }).then((r) => ({ ...r, url }));
}

function parseOk(r) {
  if (r.status < 200 || r.status >= 300) throw Object.assign(new HttpError(r.status, r.text), { url: r.url });
  return JSON.parse(r.text);
}

async function getJson(url, opts) {
  return parseOk(await http(url, opts));
}

// ---- Fichiers gardés par l'app ----
async function readFile(name) {
  return (await call('read', { name })) || null; // {text, age}
}
function writeFile(name, text) {
  return call('write', { name, text });
}
async function readJson(name) {
  const f = await readFile(name);
  try { return f ? JSON.parse(f.text) : null; } catch { return null; }
}
function writeJson(name, value) {
  return writeFile(name, JSON.stringify(value));
}

/** JSON téléchargé et gardé `maxAge` ms ; en cas d'échec réseau, la dernière copie. */
async function cachedJson(name, url, maxAge) {
  const f = await readFile(name);
  if (f && f.age < maxAge) {
    try { return JSON.parse(f.text); } catch { /* copie abîmée : on retélécharge */ }
  }
  try {
    const r = await http(url);
    const value = parseOk(r);
    writeFile(name, r.text);
    return value;
  } catch (e) {
    if (f) return JSON.parse(f.text);
    throw e;
  }
}

// ---- DOM ----
function h(tag, props, ...kids) {
  // Deuxième argument texte, nœud ou liste : c'est un enfant, pas des attributs.
  if (props != null && (typeof props !== 'object' || props instanceof Node || Array.isArray(props))) {
    kids.unshift(props);
    props = null;
  }
  const [t, ...cls] = tag.split('.');
  const el = document.createElement(t || 'div');
  if (cls.length) el.className = cls.join(' ');
  for (const [k, v] of Object.entries(props || {})) {
    if (v == null || v === false) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    // Variables CSS (--x) : setProperty, Object.assign les ignore.
    else if (k === 'style' && typeof v === 'object') for (const [p, x] of Object.entries(v)) { if (p.startsWith('--')) el.style.setProperty(p, x); else el.style[p] = x; }
    else el.setAttribute(k, v === true ? '' : v);
  }
  for (const k of kids.flat(Infinity)) {
    if (k == null || k === false) continue;
    el.append(k instanceof Node ? k : tr(String(k)));
  }
  return el;
}
const img = (src, cls) => src ? h('img' + (cls ? '.' + cls : ''), { src, loading: 'lazy', alt: '' }) : null;
const spinner = () => h('div.spin');
const errorBox = (e) => h('div.error', errorText(e));

function errorText(e) {
  if (e instanceof HttpError) {
    if (e.status === 429) return 'Trop de demandes : réessaie dans une minute.';
    if (e.status === 401 || e.status === 403) return `Accès refusé (code ${e.status}). Reconnecte-toi puis réessaie.`;
    return `Le serveur a répondu ${e.status}.`;
  }
  return (e && e.message) || String(e);
}

const fmt = (n) => Number(n || 0).toLocaleString(LOCALE);

function fmtLeft(ms) {
  if (ms <= 0) return 'maintenant';
  const s = Math.floor(ms / 1000);
  const d = Math.floor(s / 86400), hh = Math.floor(s % 86400 / 3600), mm = Math.floor(s % 3600 / 60), ss = s % 60;
  const p = (x) => String(x).padStart(2, '0');
  return d > 0 ? `${d} j ${p(hh)} h ${p(mm)} min` : `${p(hh)}:${p(mm)}:${p(ss)}`;
}
/** Compte à rebours mis à jour chaque seconde. */
const countdown = (end) => h('span.countdown', { 'data-end': String(+end) }, fmtLeft(+end - Date.now()));
setInterval(() => {
  for (const el of document.querySelectorAll('[data-end]')) el.textContent = tr(fmtLeft(+el.dataset.end - Date.now()));
}, 1000);

function fmtDate(d) {
  return new Date(d).toLocaleString(LOCALE, { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
}

// ---- Fiche (panneau du bas) ----
const sheet = document.getElementById('sheet');
function openSheet(...content) {
  const body = sheet.querySelector('.sheet-body');
  body.replaceChildren(...content.flat().filter(Boolean));
  sheet.hidden = false;
  sheet.querySelector('.sheet-card').scrollTop = 0;
  sheet.querySelector('.sheet-card').classList.remove('wide');
  return body;
}
function closeSheet() {
  sheet.hidden = true;
  sheet.querySelector('.sheet-body').replaceChildren(); // arrête les vidéos
}
sheet.addEventListener('click', (e) => { if (e.target === sheet) closeSheet(); });
sheet.querySelector('.sheet-close').addEventListener('click', closeSheet);

// ---- YouTube : vidéo de présentation (recherche interne du site, sans clé) ----
const ytCache = {};
// Mots d'un nom, sans accents ni casse : « Classique M8 » → [classique, m8].
const words = (s) => (s || '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().split(/[^a-z0-9]+/).filter((w) => w.length > 1);

/** Première vidéo trouvée ; avec `match`, seulement une vidéo dont le titre contient tous les mots de `match`. */
async function youtubeFirst(query, preferChannel, match) {
  const key = query + '|' + preferChannel + '|' + match;
  if (key in ytCache) return ytCache[key];
  const r = await http('https://www.youtube.com/youtubei/v1/search?prettyPrint=false', {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'User-Agent': 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36',
    },
    body: JSON.stringify({
      context: { client: { clientName: 'WEB', clientVersion: '2.20251110.01.00', hl: 'en', gl: 'FR' } },
      query, params: 'EgIQAQ%3D%3D',
    }),
  });
  const videos = [];
  (function walk(o) {
    if (Array.isArray(o)) return o.forEach(walk);
    if (!o || typeof o !== 'object') return;
    const v = o.videoRenderer;
    if (v && v.videoId) {
      videos.push({ id: v.videoId, title: ((v.title && v.title.runs) || []).map((x) => x.text).join(''),
        channel: (v.ownerText && v.ownerText.runs && v.ownerText.runs[0].text) || '' });
      return;
    }
    Object.values(o).forEach(walk);
  })(parseOk(r));
  if (match) {
    // Sinon YouTube renvoie un skin voisin (ex. Classique M8 → vidéo du Classique Sentinels).
    const need = words(match);
    const ok = videos.filter((v) => { const t = words(v.title); return need.every((w) => t.includes(w)); });
    videos.splice(0, videos.length, ...ok);
  }
  const found = (preferChannel && videos.slice(0, 5).find((v) => v.channel.toLowerCase() === preferChannel.toLowerCase()))
    || videos[0];
  return (ytCache[key] = found ? found.id : null);
}
// Vidéo lue dans l'app. YouTube refuse un lecteur intégré sans page d'origine https (erreur 153) : l'app native
// charge cette page dans une vue à part sous https://app.manage-everything.local/ (comme l'app PC).
// Ancienne app sans l'action « video » : ouverture dans YouTube.
function openYouTube(id) {
  const src = `https://www.youtube-nocookie.com/embed/${encodeURIComponent(id)}?autoplay=1&playsinline=1&rel=0&loop=1&playlist=${encodeURIComponent(id)}`;
  const html = '<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'
    + '<style>html,body{margin:0;height:100%;background:#000;display:flex;align-items:center}iframe{border:0;width:100%;aspect-ratio:16/9}</style>'
    + `</head><body><iframe src="${src}" allow="autoplay; encrypted-media; picture-in-picture; fullscreen" allowfullscreen `
    + 'referrerpolicy="strict-origin-when-cross-origin"></iframe></body></html>';
  if (window.PC) {
    // PC : la page de l'app a une origine, YouTube accepte l'iframe ici ; voile par-dessus tout (même une fiche ouverte).
    const veil = h('div', { style: { position: 'fixed', inset: 0, zIndex: 50, background: 'rgba(0,0,0,.85)', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
      h('iframe', { src, allow: 'autoplay; encrypted-media; picture-in-picture; fullscreen', allowFullscreen: true, referrerPolicy: 'strict-origin-when-cross-origin',
        style: { border: 0, width: 'min(90vw, 160vh)', aspectRatio: '16/9', borderRadius: '10px' } }));
    const close = (e) => { if (e.type === 'click' ? e.target === veil : e.key === 'Escape') { veil.remove(); removeEventListener('keydown', close); } };
    veil.onclick = close;
    addEventListener('keydown', close);
    document.body.append(veil);
    return Promise.resolve();
  }
  return call('video', { html }).catch(() => call('open', { url: 'https://www.youtube.com/watch?v=' + id }));
}

/** Bouton « Présentation YouTube » : cherche au clic puis ouvre l'app YouTube.
 * `query` : texte, ou fonction async → [texte, mots exigés dans le titre]. Sans vidéo sûre : page de recherche YouTube. */
function youtubeButton(query, preferChannel, label = '▶ Présentation YouTube') {
  const b = h('button.btn.ghost', {
    onclick: async () => {
      b.disabled = true;
      b.textContent = tr('Recherche…');
      try {
        const [q, match] = typeof query === 'function' ? await query() : [query, null];
        const id = await youtubeFirst(q, preferChannel, match);
        if (id) openYouTube(id);
        else call('open', { url: 'https://www.youtube.com/results?search_query=' + encodeURIComponent(q) });
        b.textContent = tr(label);
      } catch {
        b.textContent = tr('YouTube injoignable');
      }
      b.disabled = false;
    },
  }, label);
  return b;
}

// ---- Navigation : un jeu par onglet du bas, des sous-onglets en haut ----
const GAMES = [];
const state = { game: null, tab: null, token: 0 };
const shownPages = new WeakMap(); // onglet → nœuds de sa dernière page, montrés tout de suite au retour
const $ = (id) => document.getElementById(id);

/** Onglets du bas : les jeux cochés dans les Réglages, dans l'ordre choisi (appui long + glisser), puis les Réglages. */
const shownGames = () => [...GAMES.filter((g) => g.pc).map((g) => g.id), ...PREFS.games, ...GAMES.filter((g) => g.always).map((g) => g.id), 'settings'].map((id) => GAMES.find((g) => g.id === id)).filter(Boolean);

/** Appui long (400 ms) sur un onglet de jeu, puis glisser : change sa place ; ordre gardé dans PREFS.games. */
function dragTab(btn, game) {
  if (game.id === 'settings' || game.pc || game.always) return;
  let timer = 0;
  let dragging = false;
  let moved = false;
  btn.addEventListener('pointerdown', (e) => {
    moved = false;
    timer = setTimeout(() => { dragging = true; btn.classList.add('drag'); btn.setPointerCapture(e.pointerId); navigator.vibrate?.(15); }, 400);
  });
  btn.addEventListener('pointermove', (e) => {
    if (!dragging) return;
    e.preventDefault();
    const over = document.elementFromPoint(e.clientX, e.clientY)?.closest('#tabs button');
    const target = over?.dataset.game;
    if (!target || target === game.id || target === 'settings') return;
    const after = PREFS.games.indexOf(target) > PREFS.games.indexOf(game.id); // vers la droite : on passe après la cible
    const order = PREFS.games.filter((id) => id !== game.id);
    order.splice(order.indexOf(target) + (after ? 1 : 0), 0, game.id);
    PREFS.games = order;
    moved = true;
    $('tabs').insertBefore(btn, after ? over.nextSibling : over);
  });
  const end = () => {
    clearTimeout(timer);
    if (!dragging) return;
    dragging = false;
    btn.classList.remove('drag');
    if (moved) setPref('games', PREFS.games);
  };
  btn.addEventListener('pointerup', end);
  btn.addEventListener('pointercancel', end);
  // Après un glisser, le relâchement ne doit pas ouvrir le jeu.
  btn.addEventListener('click', (e) => { if (moved) { e.stopImmediatePropagation(); moved = false; } }, true);
  btn.addEventListener('contextmenu', (e) => e.preventDefault());
}

function go(gameId, tabId) {
  const list = shownGames();
  const game = list.find((g) => g.id === gameId) || list[0];
  const tab = game.tabs.find((t) => t.id === tabId) || game.tabs[0];
  state.game = game;
  state.tab = tab;
  try { localStorage.setItem('nav', JSON.stringify([game.id, tab.id])); } catch { /* sans stockage */ }
  renderTabs();
  refresh();
}

function renderTabs() {
  const tabs = shownGames().map((g) => {
    const b = h('button' + (g === state.game ? '.on' : ''), { onclick: () => go(g.id) },
      h('span.ic', g.glyph || img('icons/' + g.id + '.png')), g.label);
    b.dataset.game = g.id;
    dragTab(b, g);
    return b;
  });
  // PC : titres de groupe dans le menu de gauche (réglages du PC, puis jeux).
  const nPc = GAMES.filter((g) => g.pc).length;
  if (nPc) tabs.splice(nPc, 0, h('div.sep', 'JEUX')), tabs.unshift(h('div.sep', 'MON PC'));
  // PC : « + Ajouter » avant Paramètres (téléphone : pastille sur Réglages, voir plus haut).
  if (window.PC && shownGames().length < GAMES.length) tabs.splice(-1, 0, h('button', { onclick: () => go('settings') }, h('span.ic', '+'), 'Ajouter'));
  $('tabs').replaceChildren(...tabs);
  $('sub').replaceChildren(...(state.game.tabs.length > 1 ? state.game.tabs : []).map((t) =>
    h('button' + (t === state.tab ? '.on' : ''), { onclick: () => go(state.game.id, t.id) }, t.label)));
  $('title').textContent = tr(state.tab.title || state.game.name);
}

// ---- Taille d'affichage (Valorant, Fortnite) : − / + en haut à droite, gardée par jeu ----
const ZOOMS = [0.45, 0.55, 0.65, 0.75, 0.85, 1];
function zoomOf(game) {
  const saved = parseFloat(localStorage.getItem('zoom-' + game.id));
  return ZOOMS.includes(saved) ? saved : game.zoom || 1;
}
function applyZoom(extra) {
  const game = state.game;
  const z = game.zoom ? zoomOf(game) : 1;
  document.body.style.setProperty('--z', z);
  if (!game.zoom) return;
  const zoomControl = (k) => h('div.zoom',
    h('button', { 'aria-label': 'Rétrécir', disabled: k === 0, onclick: () => stepFrom(k, -1) }, '−'),
    h('button', { 'aria-label': 'Agrandir', disabled: k === ZOOMS.length - 1, onclick: () => stepFrom(k, 1) }, '+'));
  const stepFrom = (k, d) => {
    try { localStorage.setItem('zoom-' + game.id, ZOOMS[k + d]); } catch { /* sans stockage */ }
    document.body.style.setProperty('--z', ZOOMS[k + d]);
    extra.querySelector('.zoom').replaceWith(zoomControl(k + d));
  };
  extra.append(zoomControl(ZOOMS.indexOf(z)));
}

/** Redessine l'onglet affiché. `force` : relire chez le serveur plutôt que le cache. */
async function refresh(force = false) {
  const token = ++state.token;
  const main = $('main');
  const extra = $('extra');
  // PC : bouton « Actualiser » de la barre d'outils de l'ancienne app.
  extra.replaceChildren(h('button.chip.rf', { onclick: () => refresh(true) }, window.PC ? [h('i.ic-f', ''), 'Actualiser'] : '↻'));
  applyZoom(extra);
  // Onglet déjà vu pendant cette session : sa dernière page reste affichée pendant le rechargement (pas de roue).
  const tab = state.tab;
  const last = !force && shownPages.get(tab);
  const again = last && main.contains(last[0]); // même onglet redessiné (ex. mise à jour finie) : on garde le défilement
  if (!again) {
    main.replaceChildren(...(last || [spinner()]));
    window.scrollTo(0, 0);
    main.scrollTop = 0; // PC : c'est <main> qui défile
  }
  const live = () => token === state.token;
  try {
    const nodes = [await tab.render({ force, live, extra })].flat(Infinity).filter(Boolean);
    if (!live()) return;
    const top = main.scrollTop;
    main.replaceChildren(...nodes);
    if (last) main.scrollTop = top;
    shownPages.set(tab, nodes);
  } catch (e) {
    if (live()) main.replaceChildren(errorBox(e), h('div.center', h('button.btn.ghost', { onclick: () => refresh(true) }, 'Réessayer')));
  }
}

// Téléphone : les sous-onglets collent sous l'en-tête, dont la hauteur varie (2e ligne de boutons).
if (!window.PC) new ResizeObserver(() => document.documentElement.style.setProperty('--headh', $('top').offsetHeight + 'px')).observe($('top'));

async function start() {
  // Téléphone, premier lancement de l'app Rust : reprend le stockage de l'ancienne app (favoris, comptes, réglages), puis recharge.
  if (window.TAURI && !window.PC && !localStorage.getItem('ls-migrated')) {
    try {
      const old = await call('legacyStorage');
      for (const [k, v] of Object.entries(old || {})) if (localStorage.getItem(k) == null) localStorage.setItem(k, v);
    } catch { /* rien à reprendre */ }
    localStorage.setItem('ls-migrated', '1');
    return location.reload();
  }
  // Premier lancement : jeux installés sur le téléphone (Android). Valorant n'a pas de version mobile : toujours gardé.
  if (!PREFS.scanned) {
    try {
      const apps = await call('installedGames');
      if (Array.isArray(apps)) setPref('games', ['valorant', ...apps]);
    } catch { /* iOS : la liste des applis installées n'est pas lisible, défaut gardé */ }
    setPref('scanned', true);
  }
  let saved = [];
  try { saved = JSON.parse(localStorage.getItem('nav')) || []; } catch { /* rien */ }
  go(saved[0], saved[1]);
  if (NATIVE) { ping(); setInterval(ping, 10 * 6e4); }
  if (window.PC) {
    for (const g of ['valorant', 'fortnite']) {
      let r = {};
      try { r = JSON.parse(localStorage.getItem('presence-' + g)) || {}; } catch { /* ancien format : texte seul, relu à la prochaine Carrière */ }
      presenceRank(g, r.text || '', r.icon || '');
    }
  }
}

/** PC : rang (texte + icône) montré dans la Rich Presence Discord quand le jeu tourne (rust/src/presence.rs), gardé pour le prochain lancement. */
function presenceRank(game, text, icon) {
  if (!window.PC) return;
  localStorage.setItem('presence-' + game, JSON.stringify({ text, icon }));
  call('presence', { game, text, icon }).catch(() => { /* ancienne app */ });
}

/** Statistiques anonymes : identifiant tiré au hasard (jamais lié au PC ni aux comptes) + version + plateforme,
 *  toutes les 10 min, au relais (discord-relay/worker.js, /ping). Coupé dans Réglages → PREFS.stats. */
async function ping() {
  if (!PREFS.stats) return;
  let id = localStorage.getItem('install-id');
  // randomUUID exige un contexte sécurisé (pas garanti sur le schéma tauri:// d'iOS) : repli sur getRandomValues.
  if (!id) localStorage.setItem('install-id', id = crypto.randomUUID ? crypto.randomUUID()
    : '10000000-1000-4000-8000-100000000000'.replace(/[018]/g, (c) => (c ^ crypto.getRandomValues(new Uint8Array(1))[0] & 15 >> c / 4).toString(16)));
  const p = window.PC ? 'pc' : /Android/.test(navigator.userAgent) ? 'android' : 'ios';
  const v = await call('version').catch(() => '?');
  http('https://manage-everything-discord.manageeverything.workers.dev/ping', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ id, v: String(v), p }),
  }).catch(() => { /* hors ligne : rien */ });
}
