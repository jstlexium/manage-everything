'use strict';
// Bannières de Wuthering Waves et de Zenless Zone Zero, lues sur les wikis Fandom (API MediaWiki publique, sans clé).
// Heures du wiki : début de version = UTC+8 ; le reste = heure du serveur.
// shortcut: serveur Europe (UTC+1) supposé ; ajouter un choix de serveur si un ami joue en Amérique/Asie.

const SERVER_OFFSET = 1;

async function wiki(api, query) {
  return getJson(`${api}?format=json&formatversion=2&${query}`);
}

/** Champs « |nom = valeur » des modèles de la page (le premier gagne). */
function wikiFields(text) {
  const out = {};
  for (const m of text.matchAll(/^\s*\|\s*([\w-]+)\s*=(.*)$/gm)) {
    const v = m[2].trim();
    if (v && !v.startsWith('<!--') && !(m[1].toLowerCase() in out)) out[m[1].toLowerCase()] = v;
  }
  return out;
}

async function wikiContents(api, titles) {
  const out = {};
  for (let i = 0; i < titles.length; i += 50) {
    const doc = await wiki(api, 'action=query&prop=revisions&rvprop=content&rvslots=main&titles=' + encodeURIComponent(titles.slice(i, i + 50).join('|')));
    for (const p of (doc.query && doc.query.pages) || []) {
      const content = p.revisions && p.revisions[0] && p.revisions[0].slots.main.content;
      if (content) out[p.title] = content;
    }
  }
  return out;
}

async function wikiImages(api, files) {
  const out = {};
  for (let i = 0; i < files.length; i += 50) {
    const doc = await wiki(api, 'action=query&prop=imageinfo&iiprop=url&titles=' + encodeURIComponent(files.slice(i, i + 50).map((f) => 'File:' + f).join('|')));
    for (const p of (doc.query && doc.query.pages) || []) {
      if (p.imageinfo && p.imageinfo[0]) out[p.title.slice(5)] = p.imageinfo[0].url;
    }
  }
  return out;
}

/** Bannières récentes (titres « Nom/AAAA-MM-JJ » de moins de 45 jours) des catégories données. */
async function recentBanners(api, categories) {
  const since = new Date(Date.now() - 45 * DAY).toISOString().slice(0, 10);
  const titles = [];
  for (const c of categories) {
    const doc = await wiki(api, `action=query&list=categorymembers&cmtitle=Category:${c}&cmsort=timestamp&cmdir=desc&cmlimit=30`);
    for (const m of (doc.query && doc.query.categorymembers) || []) {
      const d = (m.title.match(/\/(\d{4}-\d{2}-\d{2})$/) || [])[1];
      if (d && d >= since && !titles.includes(m.title)) titles.push(m.title);
    }
  }
  return wikiContents(api, titles);
}

/** « 2026-07-29 11:00[:00] » à l'heure UTC+offset → horodatage. */
function wikiTime(text, offset) {
  const m = (text || '').trim().match(/^(\d{4})-(\d{2})-(\d{2})(?:\s+(\d{2}):(\d{2})(?::(\d{2}))?)?$/);
  if (!m) return null;
  return Date.UTC(+m[1], +m[2] - 1, +m[3], (+m[4] || 0) - offset, +m[5] || 0, +m[6] || 0);
}
const changeVersion = (text) => (text.match(/\{\{Change History\|([\d.]+)/) || [])[1] || '';
const splitNames = (s) => (s || '').split(';').map((x) => x.trim()).filter(Boolean);

// ---- Wuthering Waves ----
async function fetchWuwa() {
  const api = 'https://wutheringwaves.fandom.com/api.php';
  const pages = await recentBanners(api, ['Featured_Resonator_Convenes', 'Featured_Weapon_Convenes']);
  const raw = [];
  for (const [page, text] of Object.entries(pages)) {
    const f = wikiFields(text);
    const weapon = /weapon/i.test(f.type || '');
    const featured = f[weapon ? 'weapon_5_f' : 'resonator_5_f'];
    if (!featured || !f.time_start || !f.time_end) continue;
    raw.push({ page, title: page.split('/')[0], weapon, version: changeVersion(text), start: f.time_start, end: f.time_end,
      image: f.image, featured: [featured], fours: splitNames(f[weapon ? 'weapon_4_f' : 'resonator_4_f']) });
  }
  const now = Date.now();
  const current = raw.filter((b) => wikiTime(b.start, 8) <= now).sort((a, b) => b.start.localeCompare(a.start))[0]
    || raw.sort((a, b) => a.start.localeCompare(b.start))[0];
  let version = null;
  if (current && current.version) {
    const vtext = Object.values(await wikiContents(api, ['Version/' + current.version]))[0];
    if (vtext) {
      const f = wikiFields(vtext);
      version = { number: current.version, title: f.title || '', start: wikiTime(f.date, 8), end: wikiTime(f.date_end, 8), image: f.image };
    }
  }
  const icon = (n, w) => `${w ? 'Weapon' : 'Resonator'} ${n.replace(/:/g, '')}.png`;
  const sprite = (n) => `${n.replace(/:/g, '')} Full Sprite.png`;
  const files = new Set([version && version.image].filter(Boolean));
  for (const b of raw) {
    if (b.image) files.add(b.image);
    if (!b.weapon) files.add(sprite(b.featured[0]));
    for (const n of [...b.featured, ...b.fours]) files.add(icon(n, b.weapon));
  }
  const urls = await wikiImages(api, [...files]);
  const banners = raw.map((b) => {
    // Début/fin à l'heure mondiale quand ils tombent sur ceux de la version.
    const g = (t, v) => version && wikiTime(t, 8) === v ? 8 : SERVER_OFFSET;
    return {
      ...b, start: wikiTime(b.start, g(b.start, version && version.start)), end: wikiTime(b.end, g(b.end, version && version.end)),
      image: urls[b.image] || (!b.weapon && urls[sprite(b.featured[0])]) || urls[icon(b.featured[0], b.weapon)],
      featuredIcons: b.featured.map((n) => urls[icon(n, b.weapon)]),
      fourIcons: b.fours.map((n) => urls[icon(n, b.weapon)]),
    };
  });
  if (version) version.image = urls[version.image];
  return { version, banners };
}

// ---- Zenless Zone Zero ----
async function fetchZzz() {
  const api = 'https://zenless-zone-zero.fandom.com/api.php';
  const pages = await recentBanners(api, ['Exclusive_Channel_Signal_Searches', 'W-Engine_Channel_Signal_Searches']);
  const offset = (s) => {
    const n = parseInt((s || '').replace(/GMT|UTC/g, ''), 10);
    return Number.isNaN(n) ? SERVER_OFFSET : n;
  };
  const raw = [];
  for (const [page, text] of Object.entries(pages)) {
    const f = wikiFields(text);
    const weapon = /w-engine/i.test(f.type || '');
    const kind = weapon ? 'w-engine' : 'agent';
    const featured = splitNames(f[`${kind}_s_f`]);
    const start = wikiTime(f.time_start, offset(f.time_start_offset));
    const end = wikiTime(f.time_end, offset(f.time_end_offset));
    if (!featured.length || start == null || end == null) continue;
    raw.push({ page, title: page.split('/')[0], weapon, version: changeVersion(text), start, end, image: f.image,
      featured, fours: splitNames(f[`${kind}_a_f`]) });
  }
  const now = Date.now();
  const current = raw.filter((b) => b.start <= now).sort((a, b) => b.start - a.start)[0] || raw.sort((a, b) => a.start - b.start)[0];
  let version = null;
  if (current && current.version) {
    const vtext = Object.values(await wikiContents(api, ['Version/' + current.version]))[0];
    if (vtext) {
      const f = wikiFields(vtext);
      const months = ['january', 'february', 'march', 'april', 'may', 'june', 'july', 'august', 'september', 'october', 'november', 'december'];
      const m = (f.date || '').match(/^(\w+)\s+(\d+),\s*(\d{4})/);
      const start = m && months.includes(m[1].toLowerCase()) ? Date.UTC(+m[3], months.indexOf(m[1].toLowerCase()), +m[2], -8) : null;
      // Pas de date de fin sur le wiki : fin de la dernière bannière de la version.
      const end = Math.max(...raw.filter((b) => b.version === current.version).map((b) => b.end));
      version = { number: current.version, title: f.title || '', start, end, image: f.image1 };
    }
  }
  const icon = (n, w) => `${w ? 'W-Engine' : 'Agent'} ${n} Icon.png`;
  const art = (n, w) => w ? `W-Engine ${n}.png` : `Agent ${n} Portrait.png`;
  const files = new Set([version && version.image].filter(Boolean));
  for (const b of raw) {
    if (b.image) files.add(b.image);
    files.add(art(b.featured[0], b.weapon));
    for (const n of [...b.featured, ...b.fours]) files.add(icon(n, b.weapon));
  }
  const urls = await wikiImages(api, [...files]);
  const banners = raw.map((b) => ({
    ...b,
    image: urls[b.image] || urls[art(b.featured[0], b.weapon)] || urls[icon(b.featured[0], b.weapon)],
    featuredIcons: b.featured.map((n) => urls[icon(n, b.weapon)]),
    fourIcons: b.fours.map((n) => urls[icon(n, b.weapon)]),
  }));
  if (version) version.image = urls[version.image];
  return { version, banners };
}

// ---- Affichage commun ----
function gachaPage(game) {
  return async (ctx) => {
    const file = `gacha-${game.id}.json`;
    const cached = await readFile(file);
    let data;
    if (!ctx.force && cached && cached.age < 3600e3) data = JSON.parse(cached.text);
    else {
      try {
        data = await game.fetch();
        await writeJson(file, data);
      } catch (e) {
        if (!cached) throw e;
        data = JSON.parse(cached.text);
      }
    }
    const now = Date.now();
    const banners = data.banners.filter((b) => b.end > now).sort((a, b) => a.start - b.start || a.weapon - b.weapon);
    const live = banners.filter((b) => b.start <= now), soon = banners.filter((b) => b.start > now);
    const v = data.version;
    const out = [];
    if (v) {
      out.push(h('div.hero', img(v.image), h('div.over',
        h('div.name', `Version ${v.number}${v.title ? ' · ' + v.title : ''}`),
        v.end && v.end > now ? h('div.small', 'Fin de la version dans ', countdown(v.end)) : null)));
    }
    const card = (b) => {
      const when = b.start > now ? ['commence dans ', countdown(b.start)] : ['fin dans ', countdown(b.end)];
      const hero = h('div.hero', { style: { borderRadius: 0 } }, img(b.image),
        h('div.over', h('div.name', b.featured.join(' · ')), h('div.small', `${b.weapon ? game.weapon : game.character} · `, when)));
      // Le wiki ne liste pas toujours les vedettes du rang inférieur (pas encore annoncées).
      const fours = b.fours.length ? h('div.pad', { style: { paddingTop: '8px' } },
        h('div.small.muted', `${game.low} : ${b.fours.join(', ')}`),
        h('div.icons', b.fourIcons.filter(Boolean).map((u) => img(u)))) : null;
      return h('button.card', { style: { width: '100%', textAlign: 'left', display: 'block' }, onclick: () => bannerSheet(game, b) }, hero, fours);
    };
    out.push(h('h2', 'En cours'), live.length ? h('div.list', live.map(card)) : h('p.muted', 'Aucune bannière trouvée.'));
    out.push(h('h2', 'À venir'), soon.length ? h('div.list', soon.map(card)) : h('p.muted.small', game.notAnnounced));
    out.push(h('p.small.muted', { style: { marginTop: '20px' } }, `Source : wiki ${game.name} (Fandom), heures du serveur Europe.`));
    return out;
  };
}

function bannerSheet(game, b) {
  const all = [...b.featured.map((n, i) => [n, b.featuredIcons[i], game.top]), ...b.fours.map((n, i) => [n, b.fourIcons[i], game.low])];
  openSheet(
    img(b.image),
    h('h3', { style: { marginTop: '12px' } }, b.title),
    h('p.small.muted', `${fmtDate(b.start)} → ${fmtDate(b.end)}`),
    h('div.list', all.map(([name, icon, rank]) => h('div.card.pad.row',
      img(icon, 'agent'), h('div.grow', h('b', name), h('div.small.muted', `${rank} · ${b.weapon ? game.weapon : game.character}`)),
      youtubeButton(game.query(name, b.weapon), game.channel, '▶')))));
}

const WUWA = {
  id: 'wuwa', name: 'Wuthering Waves', top: '5★', low: '4★', character: 'Personnage', weapon: 'Arme', channel: 'Wuthering Waves',
  fetch: fetchWuwa,
  query: (n, w) => w ? `Wuthering Waves ${n} weapon showcase` : `Wuthering Waves Resonator Showcase ${n}`,
  notAnnounced: 'Pas encore annoncées : elles apparaissent ici dès que Kuro Games les dévoile.',
};
const ZZZ = {
  id: 'zzz', name: 'Zenless Zone Zero', top: 'S', low: 'A', character: 'Agent', weapon: 'W-Engine', channel: 'Zenless Zone Zero',
  fetch: fetchZzz,
  query: (n, w) => w ? `Zenless Zone Zero ${n} W-Engine showcase` : `Zenless Zone Zero Agent Showcase ${n}`,
  notAnnounced: 'Pas encore annoncées : elles apparaissent ici dès que HoYoverse les dévoile.',
};

GAMES.push(
  { id: 'wuwa', name: 'Wuthering Waves', label: 'Wuwa', short: 'W', tabs: [{ id: 'banners', label: 'Bannières', render: gachaPage(WUWA) }] },
  { id: 'zzz', name: 'Zenless Zone Zero', label: 'ZZZ', short: 'Z', tabs: [{ id: 'banners', label: 'Bannières', render: gachaPage(ZZZ) }] },
);
