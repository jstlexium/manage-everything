'use strict';
// Fortnite : boutique du jour (fortnite-api.com, sans compte) et compte Epic (V-Bucks, stats, rangs).
// Connexion sur la vraie page d'Epic → code → jeton du client Fortnite Android → « deviceAuth » gardée dans le trousseau.

const EPIC = {
  id: '3f69e56c7649492c8cc29f1af08a8a12',
  secret: 'b51ee9cb12234f50a69efa67ef53812e',
  account: 'https://account-public-service-prod.ol.epicgames.com/account/api',
};

// ======================= Boutique =======================
function parseOffer(e) {
  const first = (k) => (e[k] || [])[0];
  const br = first('brItems'), track = first('tracks'), instrument = first('instruments'), car = first('cars'), lego = first('legoKits');
  const bundle = e.bundle;
  const main = br || instrument || car || lego || track;
  const name = (bundle && bundle.name) || (br && br.name) || (track && track.title) || (instrument && instrument.name) || (car && car.name) || (lego && lego.name);
  if (!name || !main) return null;
  const type = bundle ? 'Pack' : track ? track.artist || 'Piste musicale' : ((main.type || {}).displayValue || '');
  const items = [...(e.brItems || []), ...(e.instruments || []), ...(e.cars || []), ...(e.legoKits || []), ...(e.tracks || [])].map((i) => ({
    id: (i.id || '').toLowerCase(),
    name: i.name || i.title || '',
    type: (i.type && i.type.displayValue) || i.artist || '',
    kind: (i.type && i.type.value) || '',
    icon: (i.images && (i.images.icon || i.images.smallIcon || i.images.small || i.images.large)) || i.albumArt,
    video: i.showcaseVideo || null,
  })).filter((i) => i.name);
  const renders = (e.newDisplayAsset && e.newDisplayAsset.renderImages) || [];
  const render = renders.find((r) => r.productTag === 'Product.BR') || renders[0];
  const images = (x) => (x && x.images) || {};
  const colors = e.colors || {};
  return {
    name: name.trim(), type,
    section: ((e.layout && e.layout.name) || 'Autres').trim(),
    sectionRank: e.layout ? e.layout.rank || 0 : -1e9,
    sort: e.sortPriority || 0,
    price: e.finalPrice || 0, regular: e.regularPrice || 0,
    image: (render && render.image) || (bundle && bundle.image) || images(br).featured || images(br).icon || (track && track.albumArt)
      || images(instrument).large || images(car).large || images(lego).large,
    banner: e.banner && e.banner.value,
    color1: colors.color1 ? '#' + colors.color1.slice(0, 6) : null,
    color2: colors.color3 || colors.color2 ? '#' + (colors.color3 || colors.color2).slice(0, 6) : null,
    description: (main.description || '').trim(),
    rarity: (main.rarity && main.rarity.displayValue) || '',
    set: (main.set && main.set.text) || '',
    intro: (main.introduction && main.introduction.text) || '',
    items,
    video: (items.find((i) => i.video && i.kind === 'outfit') || items.find((i) => i.video) || {}).video || null,
  };
}

async function renderFnShop(ctx) {
  const shop = (await cachedJson(`fn-shop-${PREFS.lang}.json`, `https://fortnite-api.com/v2/shop?language=${PREFS.lang}`, ctx.force ? 0 : 15 * 60e3)).data;
  const vbuck = shop.vbuckIcon;
  if (await epicDevice()) {
    epicVbucks().then((n) => ctx.live() && ctx.extra.prepend(h('span.chip', img(vbuck), fmt(n)))).catch(() => {});
  }
  const offers = (shop.entries || []).map(parseOffer).filter(Boolean);
  const sections = new Map();
  for (const o of offers.sort((a, b) => b.sectionRank - a.sectionRank || b.sort - a.sort)) {
    if (!sections.has(o.section)) sections.set(o.section, []);
    sections.get(o.section).push(o);
  }
  const reset = new Date();
  reset.setUTCHours(24, 0, 0, 0);
  const wish = fnWish();
  const ids = new Set(wish.map((f) => f.id));
  const favs = offers.filter((o) => o.items.some((i) => ids.has(i.id)));
  const out = [h('p.muted.small', 'Nouvelle boutique dans ', countdown(reset)),
    h('div.actions', h('button.btn.ghost.small', { onclick: () => fnTrackSheet() }, `★ Tracker un skin (${wish.length})`),
      // Android, Discord pas lié : raccourci vers Réglages › Alertes Discord.
      window.android && !discordLink().token ? h('button.btn.ghost.small', { onclick: () => go('settings') }, 'Être prévenu sur Discord') : null)];
  // Favori tracké en vente aujourd'hui : gros encart en tête (comme Valorant).
  if (favs.length) {
    out.push(h('div.favshop', h('div.small', 'Un de tes favoris est en boutique'),
      h('div.name', favs.map((o) => `${o.name} · ${fmt(o.price)} V-Bucks`).join(', '))));
  }
  for (const [name, list] of sections) {
    out.push(h('h2', name), h('div.grid', list.map((o) =>
      h('button.tile', { onclick: () => offerSheet(o, vbuck) },
        h('div.pic.cover', { style: o.color1 ? { background: `radial-gradient(circle at 50% 40%, ${o.color1}, ${o.color2 || '#111'})` } : null }, img(o.image)),
        o.banner ? h('span.badge', o.banner) : null,
        h('div.meta', h('div.name.ellipsis', o.name), h('div.sub.ellipsis', o.type),
          h('span.price', img(vbuck), fmt(o.price), o.regular > o.price ? h('s', fmt(o.regular)) : null))))));
  }
  return out;
}

// ---- Tracker un skin : favoris Fortnite (localStorage fn-wish), signalés quand ils reviennent dans la boutique ----
const FN_WISH = 'fn-wish';
function fnWish() {
  try { return JSON.parse(localStorage.getItem(FN_WISH)) || []; } catch { return []; }
}
function fnToggle(f) {
  const list = fnWish();
  const i = list.findIndex((x) => x.id === f.id);
  if (i >= 0) list.splice(i, 1); else list.push(f);
  localStorage.setItem(FN_WISH, JSON.stringify(list));
  syncFnWatch();
  return i < 0;
}
/** Android, app fermée : ShopJob.kt relit la boutique toutes les heures → notification (+ MP Discord si lié). */
async function syncFnWatch() {
  if (!window.android) return;
  const favorites = {};
  for (const f of fnWish()) favorites[f.id.toLowerCase()] = f.name; // ShopJob compare en minuscules
  const d = discordLink();
  const data = { favorites, discordId: d.id || '', discordToken: d.token || '', relay: RELAY };
  try { await call('watchShop', { game: 'fortnite', data: JSON.stringify(data) }); } catch { /* ancienne app */ }
}

/** Recherche dans tous les cosmétiques (vide = favoris actuels) ; étoile = favori. */
function fnTrackSheet() {
  const status = h('p.muted.small');
  const list = h('div');
  let seq = 0;
  const show = (items) => list.replaceChildren(...items.map((f) => {
    const star = h('button.btn.ghost.small');
    const paint = () => { star.textContent = fnWish().some((x) => x.id === f.id) ? '★' : '☆'; };
    star.onclick = () => { fnToggle(f); paint(); };
    paint();
    return h('div.row', { style: { margin: '6px 0' } }, h('div', { style: { width: '44px', height: '44px', flex: 'none' } }, img(f.icon)),
      h('div', { style: { flex: '1', minWidth: '0' } }, h('div.ellipsis', f.name), h('div.muted.small', f.type)), star);
  }));
  const favorites = () => {
    const wish = fnWish();
    status.textContent = tr(wish.length ? 'Tes favoris (signalés quand ils reviennent dans la boutique) :' : 'Aucun favori : cherche un skin, puis touche l\'étoile.');
    show(wish);
  };
  const run = async (q) => {
    const mine = ++seq;
    if (!q.trim()) return favorites();
    status.textContent = tr('Recherche…');
    try {
      const r = await http(`https://fortnite-api.com/v2/cosmetics/br/search/all?matchMethod=contains&language=${PREFS.lang}&searchLanguage=${PREFS.lang}&name=${encodeURIComponent(q.trim())}`);
      if (mine !== seq) return;
      const found = r.status === 404 ? [] : (JSON.parse(r.text).data || []).slice(0, 60).map((i) => ({
        id: (i.id || '').toLowerCase(), name: i.name || '', type: (i.type && i.type.displayValue) || '',
        icon: i.images && (i.images.smallIcon || i.images.icon),
      })).filter((f) => f.id && f.name);
      status.textContent = found.length ? tr(`${found.length} résultat${found.length > 1 ? "s" : ""}`) : tr('Aucun cosmétique trouvé.');
      show(found);
    } catch (e) {
      if (mine === seq) status.textContent = tr('Recherche impossible : ') + errorText(e);
    }
  };
  const search = h('input.search', { type: 'search', placeholder: tr('Rechercher un cosmétique'),
    onkeydown: (e) => { if (e.key === 'Enter') run(e.target.value); }, oninput: (e) => { if (!e.target.value) favorites(); } });
  favorites();
  openSheet(h('h3', 'Tracker un skin'), search, status, list);
}

// Comme la fiche d'un skin Valorant : une scène + une barre (l'offre, puis chaque objet du pack) ; ▶ = vidéo lue dans l'app.
function offerSheet(o, vbuck) {
  const bg = o.color1 ? { background: `radial-gradient(circle at 50% 40%, ${o.color1}, ${o.color2 || '#111'})` } : null;
  const views = [{ name: 'Présentation', image: o.image, video: o.video },
    ...(o.items.length > 1 ? o.items.map((i) => ({ name: i.name, image: i.icon, video: i.video, swatch: i.icon })) : [])];
  const stage = h('div');
  const show = (v, btn) => {
    stage.replaceChildren(h('div.card.stage', { style: bg }, img(v.image),
      v.video ? h('button.play', { onclick: () => openYouTube(v.video), 'aria-label': 'Lire la vidéo' }, '▶') : null));
    for (const b of bar.children) b.classList.toggle('on', b === btn);
  };
  const bar = h('div.variants', views.map((v) => {
    const b = h('button', { onclick: () => { show(v, b); if (v.video) openYouTube(v.video); } }, img(v.swatch), v.name, v.video ? ' ▶' : '');
    return b;
  }));
  openSheet(
    h('h3', o.name), stage, views.length > 1 ? bar : null,
    h('div.row', { style: { marginTop: '10px' } }, h('span.price', img(vbuck), fmt(o.price)), h('span.muted.small', [o.type, o.rarity].filter(Boolean).join(' · '))),
    o.description ? h('p', o.description) : null,
    o.set ? h('p.small.muted', o.set) : null,
    o.intro ? h('p.small.muted', o.intro) : null,
    o.video ? null : youtubeButton(`${o.name} Fortnite`, null));
  show(views[0], bar.children[0]);
}

// ======================= Compte Epic =======================
let epicSession = null;

// Plusieurs comptes : {active: accountId, list: [{accountId, deviceId, secret, name}]} dans le trousseau.
async function epicAccounts() {
  let a = null;
  try { a = JSON.parse(await call('secretGet', { key: 'epic-accounts' })); } catch { /* vide */ }
  if (a) return a;
  // Ancienne version : un seul compte sous « epic-device ».
  let old = null;
  try { old = JSON.parse(await call('secretGet', { key: 'epic-device' })); } catch { /* vide */ }
  a = { active: old ? old.accountId : null, list: old ? [old] : [] };
  if (old) {
    await epicSave(a);
    await call('secretSet', { key: 'epic-device', value: null });
  }
  return a;
}
function epicSave(a) {
  return call('secretSet', { key: 'epic-accounts', value: JSON.stringify(a) });
}

/** Autorisation du compte Epic ouvert, ou null. */
async function epicDevice() {
  const a = await epicAccounts();
  return a.list.find((d) => d.accountId === a.active) || null;
}

async function epicUse(accountId) {
  const a = await epicAccounts();
  a.active = accountId;
  epicSession = null;
  await epicSave(a);
}

async function epicToken(form) {
  const r = await http(`${EPIC.account}/oauth/token`, {
    method: 'POST',
    headers: { Authorization: 'Basic ' + btoa(`${EPIC.id}:${EPIC.secret}`), 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams(form).toString(),
  });
  if (r.status === 400 || r.status === 401 || r.status === 404) {
    const err = new Error(epicError(r.text) || 'Connexion Epic refusée.');
    err.auth = true;
    throw err;
  }
  const j = parseOk(r);
  return { accountId: j.account_id, name: j.displayName || '', token: j.access_token, exp: Date.now() + (j.expires_in || 3600) * 1000 };
}

function epicError(text) {
  try { return JSON.parse(text).errorMessage; } catch { return null; }
}

async function epicConnect() {
  // Sans ses cookies, la page Epic redemande le compte (sinon elle reconnecte celui déjà ouvert).
  await call('logout', { site: 'epicgames' }).catch(() => {});
  const code = await call('epicLogin');
  const s = await epicToken({ grant_type: 'authorization_code', code });
  const r = await http(`${EPIC.account}/public/account/${s.accountId}/deviceAuth`, {
    method: 'POST', headers: { Authorization: 'Bearer ' + s.token, 'Content-Type': 'application/json' }, body: '{}',
  });
  const d = parseOk(r);
  const a = await epicAccounts();
  a.list = a.list.filter((x) => x.accountId !== s.accountId).concat({ accountId: s.accountId, deviceId: d.deviceId, secret: d.secret, name: s.name });
  a.active = s.accountId;
  await epicSave(a);
  epicSession = s;
}

async function epicGetSession() {
  if (epicSession && epicSession.exp > Date.now() + 120e3) return epicSession;
  const d = await epicDevice();
  if (!d) throw new Error('epic-login');
  try {
    epicSession = await epicToken({ grant_type: 'device_auth', account_id: d.accountId, device_id: d.deviceId, secret: d.secret });
  } catch (e) {
    if (e.auth) {
      // Autorisation retirée chez Epic : compte oublié, à reconnecter.
      const a = await epicAccounts();
      a.list = a.list.filter((x) => x.accountId !== d.accountId);
      a.active = null;
      await epicSave(a);
      throw new Error('epic-login');
    }
    throw e;
  }
  return epicSession;
}

/** Retire un compte Epic (le compte ouvert par défaut) et son autorisation chez Epic ; passe au suivant gardé. */
async function epicDisconnect(accountId) {
  const a = await epicAccounts();
  const d = a.list.find((x) => x.accountId === (accountId || a.active));
  if (!d) return;
  try {
    const s = await epicToken({ grant_type: 'device_auth', account_id: d.accountId, device_id: d.deviceId, secret: d.secret });
    await http(`${EPIC.account}/public/account/${d.accountId}/deviceAuth/${d.deviceId}`, { method: 'DELETE', headers: { Authorization: 'Bearer ' + s.token } });
  } catch { /* hors ligne ou déjà retirée */ }
  a.list = a.list.filter((x) => x !== d);
  if (a.active === d.accountId) {
    a.active = a.list.length ? a.list[0].accountId : null;
    epicSession = null;
  }
  await epicSave(a);
}

async function epicAccountSheet() {
  const a = await epicAccounts();
  openSheet(h('h3', 'Comptes Epic Games'),
    accountSwitcher(a.list.map((x) => ({ id: x.accountId, name: x.name })), a.active,
      { use: epicUse, add: epicConnect, remove: epicDisconnect }));
}

async function epicGet(url, opts = {}) {
  const s = await epicGetSession();
  const r = await http(url, { ...opts, headers: { Authorization: 'Bearer ' + s.token, ...(opts.headers || {}) } });
  if (r.status === 403) throw new Error(epicError(r.text) || 'Ces infos sont privées.');
  if (r.status < 200 || r.status >= 300) throw new Error(epicError(r.text) || `Epic a répondu ${r.status}.`);
  return JSON.parse(r.text);
}

async function epicVbucks() {
  const s = await epicGetSession();
  const doc = await epicGet(`https://fngw-mcp-gc-livefn.ol.epicgames.com/fortnite/api/game/v2/profile/${s.accountId}/client/QueryProfile?profileId=common_core&rvn=-1`,
    { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' });
  const profile = ((doc.profileChanges || [])[0] || {}).profile || {};
  const platform = ((profile.stats || {}).attributes || {}).current_mtx_platform || 'EpicPC';
  let matching = 0, all = 0;
  for (const item of Object.values(profile.items || {})) {
    if (!/^Currency:Mtx/i.test(item.templateId || '')) continue;
    all += item.quantity || 0;
    const p = (item.attributes || {}).platform || 'Shared';
    if (p === 'Shared' || p === platform) matching += item.quantity || 0;
  }
  return matching || all;
}

const FN_MODES = ['Solo', 'Duo', 'Trio', 'Section', 'Modes temporaires'];
async function epicStats(accountId) {
  const doc = await epicGet(`https://statsproxy-public-service-live.ol.epicgames.com/statsproxy/api/statsv2/account/${accountId}`);
  const modeOf = (p) => p.includes('solo') ? 'Solo' : p.includes('duo') ? 'Duo' : p.includes('trio') ? 'Trio' : p.includes('squad') ? 'Section' : 'Modes temporaires';
  const topKey = (m) => m === 'Solo' ? 'placetop10' : m === 'Duo' ? 'placetop5' : 'placetop3';
  const modes = {};
  for (const [key, v] of Object.entries(doc.stats || {})) {
    const parts = key.split('_');
    const at = parts.indexOf('playlist');
    if (parts.length < 6 || parts[0] !== 'br' || at < 0 || typeof v !== 'number') continue;
    const mode = modeOf(parts.slice(at + 1).join('_'));
    const m = modes[mode] || (modes[mode] = { mode, matches: 0, wins: 0, top: 0, kills: 0, minutes: 0 });
    const k = parts[1];
    if (k === 'matchesplayed') m.matches += v;
    else if (k === 'placetop1') m.wins += v;
    else if (k === topKey(mode)) m.top += v;
    else if (k === 'kills') m.kills += v;
    else if (k === 'minutesplayed') m.minutes += v;
  }
  const list = Object.values(modes).filter((m) => m.matches > 0).sort((a, b) => FN_MODES.indexOf(a.mode) - FN_MODES.indexOf(b.mode));
  if (list.length) {
    const sum = (k) => list.reduce((t, m) => t + m[k], 0);
    list.unshift({ mode: 'Toutes', matches: sum('matches'), wins: sum('wins'), top: sum('top'), kills: sum('kills'), minutes: sum('minutes') });
  }
  return list;
}

async function epicRanks(accountId) {
  const now = new Date().toISOString();
  const list = await epicGet(`https://fn-service-habanero-live-public.ogs.live.on.epicgames.com/api/v1/games/fortnite/trackprogress/${accountId}?endsAfter=${encodeURIComponent(now)}`);
  const seen = new Set();
  // Une file jamais jouée revient en « Bronze 1, 0 % » : on ne la montre pas.
  return (Array.isArray(list) ? list : []).filter((t) => t.rankingType && (t.currentDivision > 0 || t.highestDivision > 0 || t.promotionProgress > 0)
    && !seen.has(t.rankingType) && seen.add(t.rankingType));
}

function fnQueueName(type) {
  type = type.toLowerCase();
  const zb = type.includes('zb') || type.includes('nobuild');
  if (type.includes('blast') || type.includes('reload')) return zb ? 'Reload zéro construction' : 'Reload';
  // « squareclub » = nom de code Epic du classé Arène Boxfights (1v1 / 2v2 en boîtes, avec construction).
  if (type.includes('squareclub')) return 'Boxfights (Arène 1v1 / 2v2)';
  if (type.includes('figment')) return zb ? 'OG zéro construction' : 'OG';
  if (/^ranked[-_]zb/.test(type)) return 'Zéro construction';
  if (/^ranked[-_]br/.test(type)) return 'Battle Royale';
  return type.replace(/[-_]/g, ' ').replace('ranked', '').trim();
}
function fnDivision(d) {
  if (d < 0) return 'Non classé';
  if (d < 15) return ['Bronze', 'Argent', 'Or', 'Platine', 'Diamant'][Math.floor(d / 3)] + ' ' + (d % 3 + 1);
  return d === 15 ? 'Élite' : d === 16 ? 'Champion' : 'Unreal';
}

async function renderFnAccount(ctx) {
  const device = await epicDevice();
  if (!device) {
    return h('div.empty', h('div', { style: { fontSize: '40px' } }, '🔒'),
      h('p', 'Connecte ton compte Epic Games pour voir tes V-Bucks, tes stats et tes rangs.'),
      h('p.small', 'La connexion se fait sur la page officielle d\'Epic : l\'app ne voit jamais ton mot de passe.'),
      h('button.btn', {
        onclick: async () => {
          try { await epicConnect(); } catch (e) { if (e.message !== 'cancel') alert(errorText(e)); }
          refresh();
        },
      }, 'Se connecter à Epic Games'));
  }
  let s;
  try {
    s = await epicGetSession();
  } catch (e) {
    if (e.message === 'epic-login') return renderFnAccount(ctx);
    throw e;
  }
  if (ctx.live()) ctx.extra.prepend(h('button.chip', { onclick: () => epicAccountSheet() }, s.name || device.name || 'Compte'));
  // Tracker (façon Valorant) : recherche d'un autre joueur par pseudo Epic, gardé dans fn-tracker.
  let target = null;
  try { target = JSON.parse(localStorage.getItem('fn-tracker')); } catch { /* rien */ }
  const msg = h('p.small.muted');
  const input = h('input.search', { type: 'search', placeholder: tr("Pseudo d'un autre joueur"), value: target ? target.name : '' });
  const search = async () => {
    const name = input.value.trim();
    if (!name) { localStorage.removeItem('fn-tracker'); refresh(); return; }
    msg.textContent = tr('Recherche…');
    try {
      const a = await epicGet(`${EPIC.account}/public/account/displayName/${encodeURIComponent(name)}`);
      localStorage.setItem('fn-tracker', JSON.stringify({ id: a.id, name: a.displayName || name }));
      refresh();
    } catch (e) { msg.textContent = tr('Aucun compte Epic avec ce pseudo.'); }
  };
  input.addEventListener('keydown', (e) => { if (e.key === 'Enter') search(); });
  const me = !target || target.id === s.accountId;
  const id = me ? s.accountId : target.id;
  const name = me ? s.name || device.name : target.name;
  const [vbucks, stats, ranks] = await Promise.all([me ? epicVbucks().catch(() => null) : null, epicStats(id).catch((e) => e), epicRanks(id).catch(() => [])]);
  const out = [h('div.row', { style: { gap: '8px', marginBottom: '6px' } }, input, h('button.btn', { onclick: search }, 'Chercher'),
    me ? null : h('button.btn.ghost', { onclick: () => { localStorage.removeItem('fn-tracker'); refresh(); } }, 'Moi')), msg];

  // Profil : meilleur rang actuel (toutes files) et pic, comme la carte de rang Valorant.
  const rankColor = (d) => d < 3 ? '#b07a4f' : d < 6 ? '#a8b4c0' : d < 9 ? '#e8b93a' : d < 12 ? '#4fc3c9' : d < 15 ? '#4f8cf0' : d === 15 ? '#c9c9d6' : d === 16 ? '#f07a3a' : '#b36bf0';
  // Icônes officielles des divisions (wiki Fortnite sur Fandom) : Bronze I … Diamant III, Élite, Champion, Unreal.
  const FN_RANK_ICONS = ['4/44/Bronze_I', '9/92/Bronze_II', '7/74/Bronze_III', 'c/c3/Silver_I', '1/1d/Silver_II', '0/0a/Silver_III',
    '3/37/Gold_I', 'f/fb/Gold_II', 'c/cf/Gold_III', '2/2a/Platinum_I', '3/3e/Platinum_II', '3/30/Platinum_III',
    '9/98/Diamond_I', 'd/db/Diamond_II', 'e/e1/Diamond_III', '2/2e/Elite', '2/2a/Champion', '6/6c/Unreal'];
  const badge = (d, size) => d >= 0
    ? h('img', { src: `https://static.wikia.nocookie.net/fortnite/images/${FN_RANK_ICONS[Math.min(d, 17)]}_-_Icon_-_Fortnite.png/revision/latest/scale-to-width-down/128`,
      alt: '', style: { width: size + 'px', height: size + 'px', objectFit: 'contain', flex: 'none' } })
    : h('div', { style: { width: size + 'px', height: size + 'px', borderRadius: '50%', flex: 'none', background: 'var(--panel2)' } });
  const best = ranks.filter((r) => r.currentDivision >= 0).sort((x, y) => y.currentDivision - x.currentDivision || y.promotionProgress - x.promotionProgress)[0];
  const peak = ranks.filter((r) => r.highestDivision >= 0).sort((x, y) => y.highestDivision - x.highestDivision)[0];
  const all = Array.isArray(stats) && stats.find((m) => m.mode === 'Toutes');
  const kd = (m) => (m.matches - m.wins > 0 ? m.kills / (m.matches - m.wins) : m.kills).toFixed(2);
  const stat = (k, v, color) => h('div.stat', h('div.k', k), h('div.v', color ? { style: { color } } : null, v));
  const progress = best ? Math.max(0, Math.min(1, best.promotionProgress || 0)) * 100 : 0;
  out.push(h('div.card.pad',
    h('div.row', h('div.grow', h('div', { style: { fontSize: '20px', fontWeight: 750 } }, name), h('div.small.muted', me ? 'Compte Epic Games' : 'Autre joueur')),
      vbucks != null ? h('span.chip', { style: { fontSize: '16px' } }, img('https://fortnite-api.com/images/vbuck.png'), fmt(vbucks)) : null),
    h('div.rank', { style: { marginTop: '12px' } }, badge(best ? best.currentDivision : -1, 56),
      h('div.grow',
        h('div', { style: { fontSize: '20px', fontWeight: 750, color: best ? rankColor(best.currentDivision) : 'inherit' } }, best ? fnDivision(best.currentDivision) : 'Non classé'),
        best ? h('div.bar', { style: { margin: '4px 0' } }, h('div', { style: { width: progress + '%' } })) : null,
        h('div.small.muted', best ? fnQueueName(best.rankingType) : 'Aucune partie classée'))),
    h('div.grid', { style: { marginTop: '12px' } },
      h('div.stat', h('div.k', 'Pic'), h('div.row', peak ? badge(peak.highestDivision, 26) : null,
        h('div.v', { style: { fontSize: '15px' } }, peak ? fnDivision(peak.highestDivision) : '—'))),
      all ? stat('Parties', fmt(all.matches)) : null,
      all ? stat('Victoires %', (100 * all.wins / all.matches).toFixed(1) + ' %') : null,
      all ? stat('K/D', kd(all)) : null)));

  if (ranks.length) {
    out.push(h('h2', 'Rang par file'), h('div.list', ranks.map((r) => {
      const p = Math.max(0, Math.min(1, r.promotionProgress || 0)) * 100;
      return h('div.card.pad',
        h('div.row', badge(r.currentDivision, 36), h('b.grow', fnQueueName(r.rankingType)),
          h('span', { style: { color: rankColor(r.currentDivision), fontWeight: 650 } }, fnDivision(r.currentDivision))),
        h('div.bar', { style: { margin: '8px 0 4px' } }, h('div', { style: { width: p + '%' } })),
        h('div.small.muted', r.currentDivision >= 17 && r.currentPlayerRanking ? `#${fmt(r.currentPlayerRanking)} Unreal`
          : `${Math.round(p)} % · meilleur : ${fnDivision(r.highestDivision)}`));
    })));
  }
  out.push(h('h2', 'Statistiques', h('span.muted', 'depuis toujours')));
  if (stats instanceof Error) out.push(errorBox(stats));
  else if (!stats.length) out.push(h('p.muted', 'Aucune partie trouvée.'));
  else {
    out.push(h('div.grid',
      stat('Parties', fmt(all.matches)),
      stat('Victoires %', (100 * all.wins / all.matches).toFixed(1) + ' %'),
      stat('Top 1', fmt(all.wins), '#f5c518'),
      stat('K/D', kd(all)),
      stat('Éliminations', fmt(all.kills)),
      stat('Élim. / partie', (all.kills / all.matches).toFixed(1)),
      stat('Heures', fmt(Math.round(all.minutes / 60)))));
    out.push(h('h2', 'Par mode'), h('div.list', stats.filter((m) => m !== all).map((m) => h('div.card.pad',
      h('div.row', h('b.grow', m.mode), h('span.muted', `${fmt(m.matches)} parties`)),
      h('div.grid3', { style: { marginTop: '8px' } },
        stat('Top 1', fmt(m.wins), '#f5c518'),
        stat('% victoire', (100 * m.wins / m.matches).toFixed(1)),
        stat('K/D', kd(m)),
        stat('Éliminations', fmt(m.kills)),
        stat('Élim. / partie', (m.kills / m.matches).toFixed(1)),
        stat('Heures', fmt(Math.round(m.minutes / 60))))))));
  }
  out.push(h('div.center', { style: { marginTop: '20px' } },
    h('button.btn.ghost', { onclick: async () => { await epicDisconnect(); refresh(); } }, 'Se déconnecter')));
  return out;
}

GAMES.push({
  id: 'fortnite', name: 'Fortnite', label: 'Fortnite', zoom: 0.65,
  tabs: [
    { id: 'shop', label: 'Boutique', render: renderFnShop },
    { id: 'account', label: 'Tracker', render: renderFnAccount },
  ],
});
