'use strict';
// Valorant : boutique, casier, carrière, partie en cours.
// Connexion sur la vraie page de Riot (dans l'app) → jetons gardés en mémoire ; API non officielles du jeu, en lecture seule.
// Noms et images : valorant-api.com.

const V = {
  lang: PREFS.lang === 'en' ? 'en-US' : 'fr-FR',
  vp: '85ad13f7-3d1b-5128-9eb2-7cd8ee0b5741',
  rad: 'e59aa87c-4cbf-517a-5983-6e81511be9b7',
  kc: '85ca954a-41f2-ce94-9b45-8ca3dd39a00d',
  skinLevelType: 'e7c63390-eda7-46e0-bb7a-a6abdacd2433',
  chromaType: '3ad1b2b2-acdb-4524-852f-954a76ddae0a',
  platform: btoa('{"platformType":"PC","platformOS":"Windows","platformOSVersion":"10.0.19042.1.256.64bit","platformChipset":"Unknown"}'),
  // Avec cet en-tête, Riot renvoie l'historique et les rangs console (Xbox / PlayStation) au lieu de ceux du PC.
  console: btoa('{"platformType":"xbox","platformOS":"xbox","platformOSVersion":"10.0","platformChipset":"Unknown"}'),
};
// Cosmétiques (packs et casier) : type Riot → [nom, chemin valorant-api, champ image].
const V_KINDS = {
  'dd3bf334-87f3-40bd-b043-682a57a8dc3a': ['Porte-bonheur', 'buddies/levels', 'displayIcon'],
  '3f296c07-64c3-494c-923b-fe692a4fa1bd': ['Carte de joueur', 'playercards', 'largeArt'],
  'd5f120f8-ff8c-4aac-92ea-f2b5acbe9475': ['Tag', 'sprays', 'fullTransparentIcon'],
  'de7caa6b-adf7-4588-bbd1-143831e786c6': ['Titre', 'playertitles', ''],
  '03a572de-4234-31ed-d344-ababa488f981': ['Flex', 'flex', 'displayIcon'],
};
const currencyIcon = (id) => `https://media.valorant-api.com/currencies/${id}/displayicon.png`;
const vapi = async (path) => (await getJson('https://valorant-api.com' + path)).data;
// Le nom du cache porte la langue : passer en anglais ne relit pas les noms français gardés.
const vapiCached = async (name, path) => (await cachedJson(name.replace('.json', `-${V.lang}.json`), 'https://valorant-api.com' + path, 3 * DAY)).data;

// ======================= Session Riot =======================
/** PC : jetons du compte ouvert dans le Riot Client (API locale). `puuid` : refuse un autre compte. */
async function riotClientToken(puuid) {
  const t = await call('riotLocal', { path: '/entitlements/v1/token' })
    .catch(() => { throw new Error('Ouvre le Riot Client et connecte-toi sur ce compte, puis réessaie.'); });
  if (puuid && t.subject !== puuid) throw new Error("Ce compte n'est pas celui ouvert dans le Riot Client : connecte-le dans le Riot Client, puis réessaie.");
  const loc = await call('riotLocal', { path: '/riotclient/region-locale' }).catch(() => ({}));
  const region = ['na', 'latam', 'br', 'eu', 'ap', 'kr'].find((r) => r === (loc.region || '').toLowerCase()) || 'eu';
  return { access_token: t.accessToken, expires_in: 1800, region, client: true, puuid: t.subject };
}

const Riot = {
  s: null,

  /** Session valide ; `interactive` ouvre la page de connexion de Riot. Rejette « login » s'il faut se connecter. */
  async session(interactive = false, token = null) {
    if (!token && this.s && this.s.exp > Date.now() + 60e3) return this.s;
    // PC : un compte ajouté depuis le Riot Client se relit toujours là (pas de cookies Riot pour lui).
    // Sans puuid : si un autre compte est ouvert dans le Riot Client, l'app passe dessus (il devient le compte actif).
    const cur = window.PC && !token && !interactive ? await this.accounts().then((a) => a.list.find((x) => x.puuid === a.active)) : null;
    let t = token || (cur && cur.client ? await riotClientToken().catch(() => null) : null);
    if (!t && cur && cur.client) {
      // Riot Client fermé : connexion par les cookies gardés de ce compte (page Riot faite une fois), sans le client.
      this.clientClosed = !cur.cookies;
      await call('riotCookies', { set: cur.cookies || null });
      if (!cur.cookies) throw new Error('login');
    }
    t = t || await call('riotAuth', { interactive });
    this.clientClosed = false;
    const auth = { Authorization: 'Bearer ' + t.access_token };
    const json = { ...auth, 'Content-Type': 'application/json' };
    const [ent, info, version] = await Promise.all([
      getJson('https://entitlements.auth.riotgames.com/api/token/v1', { method: 'POST', headers: json, body: '{}' }),
      getJson('https://auth.riotgames.com/userinfo', { headers: auth }),
      vapi('/v1/version'),
    ]);
    // Le serveur de test PC donne la région du Riot Client (pas d'id_token) ; l'iPhone la demande à riot-geo.
    const geo = t.region ? null : await getJson('https://riot-geo.pas.si.riotgames.com/pas/v1/product/valorant',
      { method: 'PUT', headers: json, body: JSON.stringify({ id_token: t.id_token }) });
    const region = t.region || (geo.affinities && geo.affinities.live) || 'eu';
    const shard = { latam: 'na', br: 'na', pbe: 'na' }[region] || region;
    const acct = info.acct || {};
    this.s = {
      puuid: info.sub,
      player: acct.game_name ? `${acct.game_name}#${acct.tag_line}` : '',
      pd: `https://pd.${shard}.a.pvp.net`,
      glz: `https://glz-${region}-1.${shard}.a.pvp.net`,
      exp: Date.now() + (t.expires_in || 3600) * 1000,
      headers: {
        ...auth,
        'X-Riot-Entitlements-JWT': ent.entitlements_token,
        'X-Riot-ClientPlatform': V.platform,
        'X-Riot-ClientVersion': version.riotClientVersion,
      },
    };
    // Cookies de ce compte gardés à chaque connexion (Riot peut les renouveler) : de quoi revenir dessus plus tard.
    // Compte lu dans le Riot Client : ses cookies d'avant restent (connexion sans le client quand il est fermé).
    const a = await this.accounts();
    const old = a.list.find((x) => x.puuid === this.s.puuid);
    const cookies = t.client ? (old && old.cookies) || null : await call('riotCookies').catch(() => null);
    a.list = a.list.filter((x) => x.puuid !== this.s.puuid).concat({ puuid: this.s.puuid, player: this.s.player, cookies, client: !!t.client });
    a.active = this.s.puuid;
    await this.save(a);
    syncWatch();
    return this.s;
  },

  // ---- Plusieurs comptes : {active: puuid, list: [{puuid, player, cookies}]} dans le trousseau ----
  async accounts() {
    try { return JSON.parse(await call('secretGet', { key: 'riot-accounts' })) || { active: null, list: [] }; } catch { return { active: null, list: [] }; }
  },
  save(a) {
    return call('secretSet', { key: 'riot-accounts', value: JSON.stringify(a) });
  },
  /** Passe sur un compte gardé : remet ses cookies puis reconnexion silencieuse ; s'ils ont expiré, page de connexion Riot. */
  async use(puuid) {
    const a = await this.accounts();
    const acc = a.list.find((x) => x.puuid === puuid);
    if (!acc) return this.session();
    this.s = null;
    // Compte Riot Client : lu dans le client s'il y est ouvert ; sinon page Riot une fois, ses cookies le passent en bascule 1 clic.
    if (acc.client && window.PC && !acc.cookies) {
      const t = await riotClientToken(puuid).catch(() => null);
      if (t) return this.session(false, t);
      await call('riotCookies', { set: null });
      return this.session(true);
    }
    await call('riotCookies', { set: acc.cookies || null });
    a.active = puuid;
    await this.save(a);
    return this.session().catch((e) => { if (e.message === 'login') return this.session(true); throw e; });
  },
  /** Nouveau compte : page Riot sans cookies (sinon Riot reconnecte le compte ouvert). Annulé : retour au compte d'avant. */
  async add() {
    const a = await this.accounts();
    // PC : la page Riot refuse parfois le mot de passe dans l'app ; d'abord le compte ouvert dans le Riot Client s'il est nouveau.
    if (window.PC) {
      const t = await riotClientToken().catch(() => null);
      if (t && !a.list.some((x) => x.puuid === t.puuid)) return this.session(false, t);
    }
    this.s = null;
    await call('riotCookies', { set: null });
    try {
      return await this.session(true);
    } catch (e) {
      const cur = a.list.find((x) => x.puuid === a.active);
      if (cur) await call('riotCookies', { set: cur.cookies || null });
      throw e;
    }
  },
  /** Retire un compte ; si c'était le compte ouvert, passe au suivant gardé. */
  async remove(puuid) {
    const a = await this.accounts();
    a.list = a.list.filter((x) => x.puuid !== puuid);
    if (a.active !== puuid) return this.save(a);
    this.s = null;
    a.active = a.list.length ? a.list[0].puuid : null;
    await this.save(a);
    await call('riotCookies', { set: a.list.length ? a.list[0].cookies : null });
  },

  limitedUntil: {}, // type de demande → fin de la pause
  async req(url, opts = {}) {
    // Riot limite le débit par type de demande (429, ~40 s ; mesuré : « mmr » refusé pendant que « store », « personalization »
    // et « match-details » répondent). Pendant la pause, seul ce type échoue tout de suite en 429 au lieu de prolonger la
    // limite : lire des parties ne doit jamais bloquer la boutique ni le casier.
    // Pause partagée avec l'overlay (autre fenêtre, même localStorage) : sinon chacun relance la limite de l'autre.
    const kind = (/\/\/pd\.[^/]+\/([^/]+)/.exec(url) || [])[1];
    if (kind && Date.now() < Math.max(this.limitedUntil[kind] || 0, +localStorage.getItem('riot-limited-' + kind) || 0)) return { status: 429, text: '', url };
    const s = await this.session();
    const r = await http(url, { ...opts, headers: { ...s.headers, ...(opts.headers || {}) } });
    if (kind && r.status === 429) {
      this.limitedUntil[kind] = Date.now() + 40e3;
      try { localStorage.setItem('riot-limited-' + kind, this.limitedUntil[kind]); } catch { /* sans stockage */ }
    }
    // Jeton gardé refusé avant son heure (le Riot Client l'a renouvelé) : nouvelle session, un seul essai.
    // Riot répond alors 401, ou 400 « BAD_CLAIMS ».
    if (r.status !== 401 && !(r.status === 400 && (r.text || '').includes('BAD_CLAIMS'))) return r;
    if (this.s === s) this.s = null;
    const s2 = await this.session();
    return http(url, { ...opts, headers: { ...s2.headers, ...(opts.headers || {}) } });
  },
  async get(url, opts) {
    return parseOk(await this.req(url, opts));
  },
  async logout() {
    await this.remove((await this.accounts()).active);
  },
};

/** Objets possédés d'un type (ids en minuscules), gardés le temps de la session. */
const ownedCache = {};
function ownedSet(s, type) {
  const key = s.puuid + type;
  return ownedCache[key] || (ownedCache[key] = Riot.get(`${s.pd}/store/v1/entitlements/${s.puuid}/${type}`)
    .then((r) => new Set((r.Entitlements || []).map((e) => (e.ItemID || '').toLowerCase())))
    .catch((e) => { delete ownedCache[key]; throw e; }));
}

const needsLogin = (e) => e && (e.message === 'login' || e.message === 'cancel');

/** Page « connecte-toi » ; sinon la page demandée. */
async function withRiot(ctx, render) {
  try {
    const s = await Riot.session();
    if (window.PC) { if (ctx.live()) await pcValBar(s, ctx.force); } else if (ctx.live()) ctx.extra.prepend(h('button.chip', { onclick: () => accountSheet(s) }, s.player || 'Compte'));
    return await render(s);
  } catch (e) {
    if (!needsLogin(e)) throw e;
    if (window.PC && ctx.live()) pcValBar(null);
    return h('div.empty',
      h('div', { style: { fontSize: '40px' } }, '🔒'),
      h('p', 'Connecte ton compte Riot pour voir ta boutique, ton casier et ta carrière.'),
      Riot.clientClosed ? h('p.small', 'Le Riot Client est fermé : connecte-toi une fois ici, ensuite l\'app marche aussi sans lui.') : null,
      h('p.small', 'La connexion se fait sur la page officielle de Riot : l\'app ne voit jamais ton mot de passe.'),
      h('button.btn', {
        onclick: async () => {
          try {
            await Riot.session(true);
          } catch (err) {
            if (err.message !== 'cancel') alert(errorText(err));
          }
          refresh();
        },
      }, 'Se connecter à Riot'));
  }
}

async function accountSheet(s) {
  const a = await Riot.accounts();
  openSheet(
    h('h3', s.player || 'Compte Riot'),
    h('p.muted.small', 'Région : ' + s.pd.split('.')[1].toUpperCase()),
    accountSwitcher(a.list.map((x) => ({ id: x.puuid, name: x.player })), s.puuid,
      { use: (id) => Riot.use(id), add: () => Riot.add(), remove: (id) => Riot.remove(id) }));
}

// ======================= Catalogue (armes, skins, éditions) =======================
let vCat = null;
async function vCatalog() {
  if (vCat) return vCat;
  const [weapons, tiers] = await Promise.all([
    vapiCached('val-weapons.json', `/v1/weapons?language=${V.lang}`),
    vapiCached('val-tiers.json', '/v1/contenttiers'),
  ]);
  const order = ['Sidearm', 'SMG', 'Shotgun', 'Rifle', 'Sniper', 'Heavy', 'Melee'];
  const cat = { weapons: [], weapon: {}, skin: {}, level: {}, chroma: {}, tier: {} };
  for (const t of tiers) {
    cat.tier[t.uuid] = { icon: t.displayIcon, color: t.highlightColor ? '#' + t.highlightColor.slice(0, 6) : null, rank: t.rank };
  }
  for (const w of weapons) {
    const category = (w.category || '').split('::').pop();
    const idx = order.indexOf(category);
    const weapon = {
      id: w.uuid, name: w.displayName, image: w.displayIcon, category, defaultSkin: w.defaultSkinUuid,
      order: (idx < 0 ? 9 : idx) * 10000 + ((w.shopData && w.shopData.cost) || 0),
    };
    cat.weapons.push(weapon);
    cat.weapon[w.uuid] = weapon;
    for (const s of w.skins || []) {
      // Skin standard : valorant-api donne une image « X » générique (skin et niveau) → icône de l'arme.
      const standard = s.uuid === w.defaultSkinUuid;
      const levels = (s.levels || []).map((l) => (standard ? { ...l, displayIcon: null } : l)), chromas = s.chromas || [];
      const skin = {
        id: s.uuid, name: s.displayName, weaponId: w.uuid, tierId: s.contentTierUuid, levels, chromas,
        random: /Random/i.test(s.assetPath || ''), // « Skin favori aléatoire » : pas un vrai skin
        image: (standard && w.displayIcon) || s.displayIcon || (levels.find((l) => l.displayIcon) || {}).displayIcon || (chromas.find((c) => c.fullRender) || {}).fullRender,
      };
      cat.skin[s.uuid] = skin;
      for (const l of levels) cat.level[l.uuid.toLowerCase()] = skin;
      for (const c of chromas) cat.chroma[c.uuid.toLowerCase()] = c.fullRender || c.displayIcon;
    }
  }
  cat.weapons.sort((a, b) => a.order - b.order);
  return (vCat = cat);
}
const tierOf = (cat, skin) => (skin && cat.tier[skin.tierId]) || {};

function priceTag(price, base) {
  return h('span.price', img(currencyIcon(V.vp)), fmt(price), base && base > price ? h('s', fmt(base)) : null);
}

function skinTile(cat, levelId, price, base, badge, owned) {
  const skin = cat.level[(levelId || '').toLowerCase()];
  const tier = tierOf(cat, skin);
  if (owned) badge = 'Possédé';
  // PC : vignette de l'ancienne app (SkinTileTemplate) : fond teinté de la rareté, nom et prix en bas.
  if (window.PC) {
    return h('button.vskin' + (owned ? '.owned' : ''), { style: { '--tc': tier.color || '#8b7cf6' }, title: skin ? skin.name : '', onclick: () => skin && skinSheet(skin) },
      h('div.top', img(tier.icon), badge ? h('span.badge', badge) : null),
      h('div.pic', img(skin && skin.levels[0] && skin.levels[0].displayIcon || skin && skin.image)),
      h('div.ft', h('b', skin ? skin.name : 'Skin inconnu'), price ? priceTag(price, base) : null));
  }
  return h('button.tile' + (owned ? '.owned' : ''), {
    style: tier.color ? { boxShadow: `inset 0 -3px 0 ${tier.color}`, '--tc': tier.color } : null,
    onclick: () => skin && skinSheet(skin),
  },
  h('div.pic', img(skin && skin.levels[0] && skin.levels[0].displayIcon || skin && skin.image)),
  badge ? h('span.badge', badge) : null,
  h('div.meta',
    h('div.row', img(tier.icon, 'tiericon'), h('div.name.ellipsis.grow', skin ? skin.name : 'Skin inconnu')),
    price ? priceTag(price, base) : null));
}

const chromaName = (c) => {
  const n = c.displayName || '';
  const open = n.lastIndexOf('(');
  return open >= 0 && n.endsWith(')') ? n.slice(open + 1, -1).trim() : 'Base';
};

// ---- Fiche d'un skin : niveaux, variantes, vidéos ; `actions` (équiper, favori) et `back` (retour au catalogue) facultatifs ----
function skinSheet(skin, actions, back) {
  const levelName = (l, i) => {
    const effect = {
      VFX: 'effets visuels', Animation: 'animation', Finisher: 'finisher', SoundEffects: 'sons',
      KillCounter: 'compteur', KillBanner: 'bannière', InspectAndKill: 'inspection', Randomizer: 'aléatoire',
      TopFrag: 'top frag', AttackerDefenderSwap: 'selon le camp',
    }[(l.levelItem || '').split('::').pop()];
    return `Niveau ${i + 1}` + (effect ? ' · ' + effect : '');
  };
  const variants = [
    ...skin.levels.map((l, i) => ({ name: levelName(l, i), image: l.displayIcon || skin.image, video: l.streamedVideo })),
    ...(skin.chromas.length > 1 ? skin.chromas.map((c) => ({ name: chromaName(c), image: c.fullRender || c.displayIcon, video: c.streamedVideo, swatch: c.swatch })) : []),
  ];
  const stage = h('div');
  const show = (v, btn) => {
    stage.replaceChildren(v.video
      ? h('video', { src: v.video, controls: true, autoplay: true, playsinline: true, loop: true })
      : h('div.card.pad', img(v.image)));
    for (const b of bar.children) b.classList.toggle('on', b === btn);
  };
  const bar = h('div.variants', variants.map((v) => {
    const b = h('button', { onclick: () => show(v, b) }, img(v.swatch), v.name, v.video ? ' ▶' : '');
    return b;
  }));
  // Recherche avec le nom anglais (titres YouTube) ; la vidéo doit contenir tout le nom, sinon page de recherche.
  const yt = async () => {
    const en = V.lang === 'en-US' ? skin.name : ((await vapi(`/v1/weapons/skins/${skin.id}`).catch(() => null)) || {}).displayName || skin.name;
    return [`${en} Valorant skin showcase`, en];
  };
  openSheet(back ? h('button.btn.ghost.small', { onclick: back }, '← Retour') : null, h('h3', skin.name), stage, bar,
    actions && actions.length ? h('div.actions', actions) : null, h('div', { style: { marginTop: '10px' } }, youtubeButton(yt)));
  const first = variants.findIndex((v) => v.video);
  show(variants[Math.max(0, first)] || { image: skin.image }, bar.children[Math.max(0, first)]);
}

// ======================= Boutique =======================
async function renderStore(ctx) {
  return withRiot(ctx, async (s) => {
    const cat = await vCatalog();
    let r = await Riot.req(`${s.pd}/store/v3/storefront/${s.puuid}`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' });
    if (r.status === 404 || r.status === 405) r = await Riot.req(`${s.pd}/store/v2/storefront/${s.puuid}`);
    const store = parseOk(r);
    for (const k of Object.keys(ownedCache)) delete ownedCache[k]; // un achat fait en jeu doit se voir
    const wallet = await Riot.get(`${s.pd}/store/v1/wallet/${s.puuid}`).catch(() => null);
    const now = Date.now();
    const cost = (c) => (c && c[V.vp]) || 0;
    const offerItem = (o) => ((o.Rewards && o.Rewards[0]) || {}).ItemID || o.OfferID;
    // Marché nocturne : en bas de la boutique (PC et téléphone), pas d'onglet à part.
    const nightPart = async () => {
      const out = [];
      const bonus = store.BonusStore;
      if (bonus && bonus.BonusStoreOffers) {
        const end = now + (bonus.BonusStoreRemainingDurationInSeconds || 0) * 1000;
        // Clé du marché comme sur PC : puuid + fin arrondie à l'heure, pour ne révéler qu'une fois par marché.
        const market = `${s.puuid}:${Math.round(end / 3600000)}:`;
        out.push(h('h2' + (window.PC ? '.vshd' : ''), 'Marché nocturne', h('span.muted', 'fin dans ', countdown(end))),
          h('div.grid.nights' + (window.PC ? '.vskins' : ''), bonus.BonusStoreOffers.map((o) => {
            const id = offerItem(o.Offer || {}), sk = cat.level[(id || '').toLowerCase()];
            return nightCard(market + id, skinTile(cat, id, cost(o.DiscountCosts), cost((o.Offer || {}).Cost), `-${o.DiscountPercent}%`), !!sk && wishlist().has(sk.id));
          })));
      } else {
        // Riot ne donne pas la date avant l'ouverture : tenue à la main dans docs/nightmarket.json du dépôt (comme sur PC).
        const next = await http('https://raw.githubusercontent.com/jstlexium/track-anything/main/docs/nightmarket.json')
          .then((x) => Date.parse(parseOk(x).start)).catch(() => NaN);
        if (next > now) out.push(h('div.night-soon', h('div.muted.small', 'Le marché nocturne ouvre dans'), h('div.big', countdown(next)), h('div.muted.small', fmtDate(next))));
      }
      return out;
    };
    const out = [];
    // Porte-monnaie en tête de page : l'en-tête n'a pas la place à côté du compte et du zoom.
    if (!window.PC && wallet && wallet.Balances) { // PC : dans la barre du compte
      out.push(h('div.row', { style: { marginTop: '6px' } },
        h('span.chip', img(currencyIcon(V.vp)), fmt(wallet.Balances[V.vp])),
        h('span.chip', img(currencyIcon(V.rad)), fmt(wallet.Balances[V.rad])),
        h('span.chip', img(currencyIcon(V.kc)), fmt(wallet.Balances[V.kc]))));
    }

    const panel = store.SkinsPanelLayout || {};
    const daily = (panel.SingleItemStoreOffers || []).map((o) => [offerItem(o), cost(o.Cost)]);
    if (!daily.length) for (const id of panel.SingleItemOffers || []) daily.push([id, 0]);
    // Favori du casier en vente dans les offres du jour : gros encart en tête (marché nocturne exclu : surprise au retournement).
    const wish = wishlist();
    const favs = daily.map(([id, price]) => [cat.level[(id || '').toLowerCase()], price]).filter(([sk]) => sk && wish.has(sk.id));
    // Tracker un skin = l'ajouter aux favoris (catalogue du casier) : signalé quand il arrive dans la boutique.
    out.push(h('div.actions', { style: { marginTop: '10px' } }, h('button.btn.ghost.small', {
      onclick: async () => {
        try {
          skinBrowser(cat, await loadLocker(s), 'Favoris', Object.values(cat.skin).filter((sk) => !sk.random && sk.image), () => {}, 'wish');
        } catch (e) { alert(errorText(e)); }
      },
    }, `★ Tracker un skin (${wish.size})`),
    // Android, Discord pas lié : raccourci vers Réglages › Alertes Discord.
    window.android && !discordLink().token ? h('button.btn.ghost.small', { onclick: () => go('settings') }, 'Être prévenu sur Discord') : null));
    if (favs.length) {
      out.push(h('div.favshop', h('div.small', 'Un de tes favoris est en boutique'),
        h('div.name', favs.map(([sk, price]) => `${sk.name} · ${fmt(price)} VP`).join(', '))));
    }
    out.push(h('h2' + (window.PC ? '.vshd' : ''), 'Offres du jour', h('span.muted', 'fin dans ', countdown(now + Math.max(60, panel.SingleItemOffersRemainingDurationInSeconds || 0) * 1000))),
      h('div.grid' + (window.PC ? '.vskins' : ''), daily.map(([id, price]) => skinTile(cat, id, price))));

    const featured = store.FeaturedBundle || {};
    const bundles = featured.Bundles && featured.Bundles.length ? featured.Bundles : featured.Bundle ? [featured.Bundle] : [];
    const packs = h('div.packs');
    if (bundles.length) out.push(h('h2' + (window.PC ? '.vshd' : ''), window.PC ? 'Packs en vedette' : 'Packs'), packs);
    for (const b of bundles) {
      // Deux essais : un échec passager de valorant-api donnait « Pack » sans image.
      const info = await vapi(`/v1/bundles/${b.DataAssetID}?language=${V.lang}`)
        .catch(() => vapi(`/v1/bundles/${b.DataAssetID}?language=${V.lang}`)).catch(() => ({}));
      if (!info.displayIcon) info.displayIcon = `https://media.valorant-api.com/bundles/${b.DataAssetID}/displayicon.png`;
      const seconds = b.DurationRemainingInSeconds > 0 ? b.DurationRemainingInSeconds : featured.BundleRemainingDurationInSeconds;
      const price = cost(b.TotalDiscountedCost) || cost(b.TotalBaseCost);
      packs.append(h('button.hero', { style: { textAlign: 'left' }, onclick: () => bundleSheet(cat, info, b.Items || [], s) },
        img(info.displayIcon || info.displayIcon2),
        h('div.over',
          h('div.name', info.displayName || 'Pack'),
          h('div.row.small', priceTag(price, cost(b.TotalBaseCost)), h('span.muted', 'fin dans ', countdown(now + (seconds || 0) * 1000))))));
    }

    out.push(...await nightPart());
    return out;
  });
}

/** Carte du marché nocturne (verticale, dos aux couleurs de Valorant), retournée au toucher (une seule fois par marché, gardé dans localStorage). */
function nightCard(key, tile, tracked) {
  let seen = [];
  try { seen = JSON.parse(localStorage.getItem('val-night')) || []; } catch { /* rien */ }
  // Skin traqué (favori) : cadre doré et tampon « Traqué » ; révélation plus longue (tremblement, éclat doré, onde).
  // Tampon dans la zone du nom (PC .ft, téléphone .meta) : jamais sur l'image du skin.
  if (tracked) { tile.classList.add('tracked'); (tile.querySelector('.ft, .meta') || tile).prepend(h('div.night-stamp', '★ Traqué')); }
  if (seen.includes(key)) return tile;
  // Couleur de rareté de la vignette (--tc) pour l'éclat au retournement.
  const card = h('div.night' + (tracked ? '.tracked' : ''), { style: { '--tc': tile.style.getPropertyValue('--tc') || '#8b7cf6' } }, tile);
  card.append(h('button.night-back', {
    onclick: () => {
      try { localStorage.setItem('val-night', JSON.stringify([...seen.slice(-50), key])); } catch { /* sans stockage */ }
      card.classList.add('open');
    },
  }, img('icons/valorant.png'), h('div.t', 'Marché nocturne'), h('div.small', window.PC ? 'Clique pour révéler' : 'Toucher pour révéler')), h('div.night-flash'));
  if (tracked) card.append(h('div.night-ring'));
  return card;
}

async function bundleSheet(cat, info, items, s) {
  const body = openSheet(h('h3', info.displayName || 'Pack'), img(info.displayIcon), spinner());
  const kinds = V_KINDS;
  // Objets du pack déjà possédés : grisés avec « Possédé ».
  const has = async (item) => (await ownedSet(s, (item.ItemTypeID || '').toLowerCase()).catch(() => new Set()))
    .has((item.ItemID || '').toLowerCase());
  const tiles = await Promise.all(items.map(async (i) => {
    const item = i.Item || {};
    const price = i.DiscountedPrice || i.BasePrice || 0;
    const owned = await has(item);
    if ((item.ItemTypeID || '').toLowerCase() === V.skinLevelType) return [1, price, skinTile(cat, item.ItemID, price, 0, null, owned)];
    const [kind, path, field] = kinds[(item.ItemTypeID || '').toLowerCase()] || ['Objet', '', ''];
    let name = kind, pic = null;
    if (path) {
      try {
        const d = await vapi(`/v1/${path}/${item.ItemID}?language=${V.lang}`);
        name = d.titleText || d.displayName || kind;
        pic = field ? d[field] || d.displayIcon : null;
      } catch { /* nom générique */ }
    }
    return [0, price, h('div.tile' + (owned ? '.owned' : ''), h('div.pic', img(pic)), owned ? h('span.badge', 'Possédé') : null,
      h('div.meta', h('div.name', name), h('div.sub', kind)))];
  }));
  tiles.sort((a, b) => b[0] - a[0] || b[1] - a[1]);
  body.lastChild.replaceWith(h('div.grid', { style: { marginTop: '12px' } }, tiles.map((t) => t[2])));
}

// ======================= Casier =======================
// Équiper = relire playerloadout puis le renvoyer modifié (PUT, même version), comme le salon du jeu : le jeu n'a pas besoin d'être lancé.
// Favoris : signalés dans la boutique et dans le Tracker Live (allié qui en a un équipé).
const WISH = 'val-wish';
const idSet = (key) => { try { return new Set(JSON.parse(localStorage.getItem(key)) || []); } catch { return new Set(); } };
function toggleId(key, id) {
  const w = idSet(key);
  if (w.has(id)) w.delete(id); else w.add(id);
  try { localStorage.setItem(key, JSON.stringify([...w])); } catch { /* sans stockage */ }
  return w.has(id);
}
// Ancien « skin tracker » (val-track), fusionné une fois dans les favoris.
try {
  const old = idSet('val-track');
  if (old.size) {
    localStorage.setItem(WISH, JSON.stringify([...new Set([...idSet(WISH), ...old])]));
    localStorage.removeItem('val-track');
  }
} catch { /* sans stockage */ }
const wishlist = () => idSet(WISH);
const toggleWish = (id) => { const on = toggleId(WISH, id); syncWatch(); return on; };

// ---- Android, app fermée : le téléphone vérifie la boutique toutes les heures (ShopJob.kt) → notification + MP Discord ----
// Relais Discord (dossier discord-relay du dépôt) : le token du bot y reste.
// shortcut: URL fixe du Worker, à changer ici (et dans DiscordAlerts.cs) si le relais est redéployé ailleurs.
const RELAY = 'https://manage-everything-discord.manageeverything.workers.dev';
const discordLink = () => { try { return JSON.parse(localStorage.getItem('discord')) || {}; } catch { return {}; } };
/** Envoie au natif le compte ouvert, ses favoris (par niveau de skin : ce que Riot vend) et la liaison Discord. */
async function syncWatch() {
  if (!window.android || !Riot.s) return;
  try {
    const s = Riot.s;
    const cat = await vCatalog();
    const favorites = {};
    for (const id of wishlist()) for (const l of (cat.skin[id] || { levels: [] }).levels) favorites[l.uuid.toLowerCase()] = cat.skin[id].name;
    const d = discordLink();
    await call('watchShop', { data: JSON.stringify({
      puuid: s.puuid, player: s.player, pd: s.pd, clientVersion: s.headers['X-Riot-ClientVersion'],
      favorites, discordId: d.id || '', discordToken: d.token || '', relay: RELAY,
    }) });
  } catch { /* ancienne app sans « watchShop » ou hors ligne : réessayé à la prochaine connexion */ }
}
async function relay(path, body) {
  const r = await http(RELAY + path, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  let x = {};
  try { x = JSON.parse(r.text); } catch { /* page d'erreur */ }
  if (r.status >= 400) throw new Error(x.error || `Relais Discord : erreur ${r.status}`);
  return x;
}

async function loadLocker(s) {
  const [levels, chromas] = await Promise.all([ownedSet(s, V.skinLevelType), ownedSet(s, V.chromaType)]);
  for (const version of ['v3', 'v2']) {
    const loadout = await Riot.get(`${s.pd}/personalization/${version}/players/${s.puuid}/playerloadout`).catch(() => null);
    if (loadout) return { s, version, loadout, levels, chromas };
  }
  throw new Error('Riot ne renvoie pas ton équipement : réessaie dans un instant.');
}

/** Applique `change` au casier et l'enregistre chez Riot ; en cas d'échec, remet l'ancien et l'affiche. */
async function equip(st, change) {
  const before = JSON.stringify(st.loadout);
  change(st.loadout);
  try {
    const r = await Riot.req(`${st.s.pd}/personalization/${st.version}/players/${st.s.puuid}/playerloadout`,
      { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(st.loadout) });
    st.loadout = parseOk(r);
    return true;
  } catch (e) {
    st.loadout = JSON.parse(before);
    alert(tr('Impossible d\'équiper : ') + errorText(e));
    return false;
  }
}

const gunOf = (st, weaponId) => (st.loadout.Guns || []).find((g) => (g.ID || '').toLowerCase() === weaponId.toLowerCase());
const isOwned = (cat, st, sk) => sk.id === (cat.weapon[sk.weaponId] || {}).defaultSkin || sk.levels.some((l) => st.levels.has(l.uuid.toLowerCase()));

/** Boutons d'une fiche de skin : favori (même non possédé) et « Équiper » par variante possédée. */
function skinActions(cat, st, sk, changed) {
  const star = h('button.btn.ghost.small', {
    onclick: () => { star.textContent = tr(toggleWish(sk.id) ? '★ Favori' : '☆ Ajouter aux favoris'); changed(); },
  }, wishlist().has(sk.id) ? '★ Favori' : '☆ Ajouter aux favoris');
  const out = [star];
  if (!isOwned(cat, st, sk)) return out;
  const chromas = sk.chromas.filter((c, i) => i === 0 || st.chromas.has(c.uuid.toLowerCase()));
  for (const c of chromas.length ? chromas : [null]) {
    const g = gunOf(st, sk.weaponId) || {};
    const on = g.SkinID === sk.id && (!c || (g.ChromaID || '').toLowerCase() === c.uuid.toLowerCase());
    const label = chromas.length > 1 ? `Équiper · ${tr(chromaName(c))}` : 'Équiper';
    const b = h('button.btn.small', {
      disabled: on,
      onclick: async () => {
        b.disabled = true;
        b.textContent = tr('Enregistrement…');
        // Niveau le plus haut possédé (effets, animations) ; le standard n'a qu'un niveau.
        const level = [...sk.levels].reverse().find((l) => st.levels.has(l.uuid.toLowerCase())) || sk.levels[0];
        const ok = await equip(st, () => Object.assign(gunOf(st, sk.weaponId), {
          SkinID: sk.id, SkinLevelID: level && level.uuid, ChromaID: c ? c.uuid : (sk.chromas[0] || {}).uuid,
        }));
        b.textContent = tr(ok ? 'Équipé' : label);
        b.disabled = ok;
        if (ok) changed();
      },
    }, on ? 'Équipé' : label);
    out.push(b);
  }
  return out;
}

function lockerSkinTile(cat, st, sk, changed, back) {
  const tier = tierOf(cat, sk);
  const owned = isOwned(cat, st, sk);
  const on = (gunOf(st, sk.weaponId) || {}).SkinID === sk.id;
  const chromaCount = 1 + sk.chromas.slice(1).filter((c) => st.chromas.has(c.uuid.toLowerCase())).length;
  return h('button.tile' + (owned ? '' : '.notowned'), {
    style: tier.color ? { boxShadow: `inset 0 -3px 0 ${tier.color}` } : null,
    onclick: () => skinSheet(sk, skinActions(cat, st, sk, changed), back),
  },
  h('div.pic', img(sk.image)), on ? h('span.badge', 'Équipé') : null, wishlist().has(sk.id) ? h('span.star', '★') : null,
  h('div.meta', h('div.name.ellipsis', sk.name),
    h('div.sub', !owned ? 'Non possédé' : sk.chromas.length > 1 ? `${chromaCount}/${sk.chromas.length} variantes` : 'Possédé')));
}

/** Catalogue de skins (une arme ou toutes) : recherche, filtre Tous / Possédés / Favoris, fiche avec aperçu vidéo. */
function skinBrowser(cat, st, title, skins, draw, mode = 'all') {
  let q = '';
  // Aucun favori : ouvre sur « Tous » pour en choisir.
  if (mode === 'wish' && !wishlist().size) mode = 'all';
  const grid = h('div.grid');
  const fill = () => {
    const wish = wishlist();
    const need = words(q);
    const list = skins
      .filter((sk) => (mode !== 'owned' || isOwned(cat, st, sk)) && (mode !== 'wish' || wish.has(sk.id))
        && need.every((w) => words(sk.name).some((x) => x.startsWith(w))))
      .sort((a, b) => isOwned(cat, st, b) - isOwned(cat, st, a) || (tierOf(cat, b).rank || 0) - (tierOf(cat, a).rank || 0)
        || a.name.localeCompare(b.name));
    // 120 vignettes au plus : la recherche affine (toutes armes = plus de 2 000 skins).
    grid.replaceChildren(...(list.length ? list.slice(0, 120).map((sk) => lockerSkinTile(cat, st, sk, changed, reopen))
      : [h('p.muted', 'Aucun skin trouvé.')]));
  };
  const changed = () => { fill(); draw(); };
  const seg = h('div.seg', [['all', 'Tous'], ['owned', 'Possédés'], ['wish', 'Favoris']].map(([v, l]) => {
    const b = h('button' + (v === mode ? '.on' : ''), { onclick: () => { mode = v; for (const x of seg.children) x.classList.toggle('on', x === b); fill(); } }, l);
    return b;
  }));
  const search = h('input.search', { type: 'search', placeholder: tr('Rechercher un skin'), oninput: (e) => { q = e.target.value; fill(); } });
  const nodes = [h('h3', title), search, seg, grid];
  const reopen = () => { openSheet(nodes); fill(); };
  reopen();
}

async function renderLocker(ctx) {
  return withRiot(ctx, async (s) => {
    const cat = await vCatalog();
    const st = await loadLocker(s);
    const cosmetics = await lockerCosmetics(st).catch(() => []);
    const root = h('div');
    const draw = () => root.replaceChildren(...lockerPage(cat, st, cosmetics, draw).flat().filter(Boolean));
    draw();
    return root;
  });
}

function lockerPage(cat, st, cosmetics, draw) {
  const lo = st.loadout;
  const ident = lo.Identity || {};
  const equipped = equippedIds(lo);
  const allSkins = Object.values(cat.skin).filter((sk) => !sk.random && sk.image);
  const owned = allSkins.filter((sk) => sk.levels.some((l) => st.levels.has(l.uuid.toLowerCase())));
  const card = ((cosmetics.find((g) => g.kind === 'card') || { items: [] }).items.find((i) => i.id === (ident.PlayerCardID || '').toLowerCase()) || {});
  const title = ((cosmetics.find((g) => g.kind === 'title') || { items: [] }).items.find((i) => i.id === (ident.PlayerTitleID || '').toLowerCase()) || {});
  const wish = wishlist();
  return [
    // PC : bandeau fin (ancienne app, GamesPage.xaml) ; téléphone : grande carte.
    window.PC ? h('div.vlockhd', card.wide ? img(card.wide, 'bg') : null,
      h('div.tx', h('div.nm', st.s.player), h('div.sub', [title.name, `${owned.length} skins`].filter(Boolean).join('   ·   '))))
      : card.wide ? h('div.hero', img(card.wide), h('div.over', h('div.name', st.s.player), title.name ? h('div.small', title.name) : null)) : null,
    h('div.actions', { style: { marginTop: '10px' } },
      h('button.btn.ghost.small', { onclick: () => skinBrowser(cat, st, 'Tous les skins', allSkins, draw) }, '🔍 Tous les skins'),
      h('button.btn.ghost.small', { onclick: () => skinBrowser(cat, st, 'Favoris', allSkins, draw, 'wish') }, `★ Favoris (${wish.size})`)),
    h('h2', 'Équipement', h('span.muted', `${owned.length} skins possédés`)),
    window.PC ? pcLockerColumns(cat, st, allSkins, owned, draw) : h('div.grid', cat.weapons.map((w) => {
      const e = gunOf(st, w.id);
      const skin = e && cat.skin[e.SkinID];
      const pic = (e && cat.chroma[(e.ChromaID || '').toLowerCase()]) || (skin && skin.tierId ? skin.image : w.image);
      const color = skin && tierOf(cat, skin).color;
      return h('button.tile', {
        style: color ? { boxShadow: `inset 0 -3px 0 ${color}` } : null,
        onclick: () => skinBrowser(cat, st, w.name, allSkins.filter((sk) => sk.weaponId === w.id), draw),
      },
      h('div.pic', img(pic)),
      h('div.meta', h('div.name.ellipsis', skin && skin.tierId ? skin.name : w.name), h('div.sub', w.name)));
    })),
    cosmetics.length ? [h('h2', 'Cosmétiques'), h('div.grid', cosmetics.map((g) => {
      const first = g.items.find((i) => equipped.has(i.id)) || g.items[0];
      return h('button.tile', { onclick: () => cosmeticSheet(st, g, cosmetics, draw) },
        h('div.pic', first.image ? img(first.image) : h('b', { style: { padding: '0 10px', textAlign: 'center' } }, first.name)),
        equipped.has(first.id) ? h('span.badge', 'Équipé') : null,
        h('div.meta', h('div.name.ellipsis', g.label), h('div.sub', `${g.items.length} possédés`)));
    }))] : null,
  ];
}

function equippedIds(lo) {
  const ident = lo.Identity || {};
  return new Set([ident.PlayerCardID, ident.PlayerTitleID,
    ...(lo.ActiveExpressions || []).map((x) => x.AssetID),
    ...((lo.Sprays && lo.Sprays.SpraySelections) || []).map((x) => x.SprayID),
    ...(Array.isArray(lo.Sprays) ? lo.Sprays.map((x) => x.SprayID) : []),
    ...(lo.Guns || []).flatMap((g) => [g.CharmID, g.CharmLevelID])].filter(Boolean).map((x) => x.toLowerCase()));
}

// Cartes, tags, titres, porte-bonheurs, flex possédés : [type Riot, genre, nom, chemin valorant-api, image].
const COSMETICS = [
  ['3f296c07-64c3-494c-923b-fe692a4fa1bd', 'card', 'Cartes de joueur', 'playercards', (d) => d.largeArt || d.displayIcon],
  ['d5f120f8-ff8c-4aac-92ea-f2b5acbe9475', 'spray', 'Tags', 'sprays', (d) => d.fullTransparentIcon || d.displayIcon],
  ['de7caa6b-adf7-4588-bbd1-143831e786c6', 'title', 'Titres', 'playertitles', null],
  ['dd3bf334-87f3-40bd-b043-682a57a8dc3a', 'buddy', 'Porte-bonheurs', 'buddies', (d) => d.displayIcon],
  ['03a572de-4234-31ed-d344-ababa488f981', 'flex', 'Flex', 'flex', (d) => d.displayIcon],
];
async function lockerCosmetics(st) {
  const groups = await Promise.all(COSMETICS.map(async ([type, kind, label, path, pic]) => {
    const [mine, list] = await Promise.all([ownedSet(st.s, type).catch(() => new Set()),
      vapiCached(`val-${path}.json`, `/v1/${path}?language=${V.lang}`).catch(() => [])]);
    if (!mine.size) return null;
    const items = [];
    for (const d of list) {
      // Porte-bonheurs : Riot donne l'id du niveau, valorant-api le range sous le porte-bonheur.
      const ids = [d.uuid, ...(d.levels || []).map((l) => l.uuid)].map((x) => x.toLowerCase());
      if (!ids.some((x) => mine.has(x))) continue;
      const name = d.titleText || d.displayName;
      if (name) items.push({ id: d.uuid.toLowerCase(), ids, name, image: pic ? pic(d) : null, wide: d.wideArt });
    }
    items.sort((a, b) => a.name.localeCompare(b.name));
    return items.length ? { type, kind, label, items, text: !pic } : null;
  }));
  return groups.filter(Boolean);
}

/** Emplacements de la roue (tags, flex) : ActiveExpressions (v3), sinon les tags de v2. */
function expressionSlots(lo, kind) {
  if (Array.isArray(lo.ActiveExpressions) && lo.ActiveExpressions.length) {
    return { list: lo.ActiveExpressions, id: (x) => x.AssetID, set: (x, type, id) => Object.assign(x, { TypeID: type, AssetID: id }) };
  }
  if (kind !== 'spray') return null;
  const sprays = lo.Sprays && Array.isArray(lo.Sprays.SpraySelections) ? lo.Sprays.SpraySelections : Array.isArray(lo.Sprays) ? lo.Sprays : null;
  return sprays && sprays.length ? { list: sprays, id: (x) => x.SprayID, set: (x, type, id) => Object.assign(x, { SprayID: id, SprayLevelID: null }) } : null;
}

function cosmeticSheet(st, g, cosmetics, draw) {
  const names = Object.fromEntries(cosmetics.flatMap((c) => c.items.map((i) => [i.id, i.name])));
  const canEquip = g.kind === 'card' || g.kind === 'title' || ((g.kind === 'spray' || g.kind === 'flex') && expressionSlots(st.loadout, g.kind));
  const done = async (change, b) => {
    if (b) { b.disabled = true; b.textContent = tr('Enregistrement…'); }
    if (await equip(st, change)) { draw(); show(); }
    else if (b) b.disabled = false;
  };
  const pick = (i) => {
    if (g.kind === 'card') return done((lo) => { lo.Identity.PlayerCardID = i.id; });
    if (g.kind === 'title') return done((lo) => { lo.Identity.PlayerTitleID = i.id; });
    // Tag ou flex : choisir l'emplacement de la roue à remplacer.
    const slots = expressionSlots(st.loadout, g.kind);
    openSheet(h('button.btn.ghost.small', { onclick: show }, '← Retour'), h('h3', i.name), i.image ? h('div.card.pad', img(i.image)) : null,
      h('p.muted.small', 'Choisis l\'emplacement à remplacer :'),
      h('div.list', slots.list.map((x, n) => {
        const b = h('button.btn.ghost', { style: { width: '100%', justifyContent: 'flex-start' }, onclick: () => done(() => slots.set(slots.list[n], g.type, i.id), b) },
          `${n + 1}. ${names[(slots.id(x) || '').toLowerCase()] || tr(slots.id(x) ? 'Autre' : 'Vide')}`);
        return b;
      })));
  };
  const show = () => {
    const eq = equippedIds(st.loadout);
    const tap = canEquip ? (i) => () => (eq.has(i.id) && g.kind !== 'spray' && g.kind !== 'flex' ? null : pick(i)) : () => null;
    openSheet(h('h3', g.label), canEquip ? h('p.muted.small', window.PC ? 'Clic sur un objet pour l\'équiper.' : 'Touche un objet pour l\'équiper.') : null, g.text
      ? h('div.chips', { style: { gap: '6px' } }, g.items.map((i) => h('button', {
        style: { fontSize: '13px', padding: '6px 10px', outline: eq.has(i.id) ? '2px solid var(--accent)' : null }, onclick: tap(i),
      }, i.name)))
      : h('div.grid3', g.items.map((i) => h('button.tile', { onclick: tap(i) }, h('div.pic', img(i.image)),
        i.ids.some((x) => eq.has(x)) ? h('span.badge', 'Équipé') : null,
        h('div.meta', h('div.name.ellipsis', { style: { fontSize: '12px' } }, i.name))))));
  };
  show();
}

// ======================= Carrière =======================
let cCat = null;
const careerFresh = new Map(); // fichier → « Riot limite » de la mise à jour qui vient de finir
const careerJobs = {}; // fichier → mise à jour en cours { saved, known, partial, ready }
const careerAt = {}; // fichier → heure de la dernière relecture finie (une toutes les 2 min au plus, sauf Actualiser)
let careerShown = ''; // fichier de la carrière affichée en dernier
async function careerCatalog() {
  if (cCat) return cCat;
  const q = `?language=${V.lang}`;
  const [tierSets, comp, seasons, maps, agents, queues, weapons] = await Promise.all([
    vapiCached('val-ranks.json', '/v1/competitivetiers' + q),
    vapiCached('val-comp.json', '/v1/seasons/competitive'),
    vapiCached('val-seasons.json', '/v1/seasons' + q),
    vapiCached('val-maps.json', '/v1/maps' + q),
    vapiCached('val-agents.json', `/v1/agents${q}&isPlayableCharacter=true`),
    vapiCached('val-queues.json', '/v1/gamemodes/queues' + q).catch(() => []),
    vapiCached('val-weapons.json', '/v1/weapons' + q),
  ]);
  // \s : valorant-api met parfois une espace insécable (« Acte vi »).
  const cap = (s) => (s || '').split(/\s+/).map((w) =>
    w.length <= 1 || /\d/.test(w) || /^[IVXLC]+$/i.test(w) ? w.toUpperCase() : w[0].toUpperCase() + w.slice(1).toLowerCase()).join(' ');
  const c = { sets: {}, seasonSet: {}, season: {}, map: {}, agent: {}, queue: {}, weapon: {}, ability: {}, latest: null, cap };
  for (const w of weapons) c.weapon[w.uuid.toLowerCase()] = { name: w.displayName, icon: w.killStreamIcon || w.displayIcon };
  for (const set of tierSets) {
    c.sets[set.uuid] = Object.fromEntries((set.tiers || []).map((t) => [t.tier, {
      name: cap(t.tierName), icon: t.largeIcon || t.smallIcon, color: t.color ? '#' + t.color.slice(0, 6) : null,
    }]));
    c.latest = set.uuid; // du plus ancien au plus récent
  }
  for (const s of comp) if (s.seasonUuid) c.seasonSet[s.seasonUuid] = s.competitiveTiersUuid;
  for (const s of seasons) {
    c.season[s.uuid] = { name: cap(s.displayName), start: Date.parse(s.startTime), end: Date.parse(s.endTime), parent: s.parentUuid, type: s.type || '' };
  }
  for (const m of maps) if (m.mapUrl) c.map[m.mapUrl] = { name: m.displayName, image: m.listViewIcon || m.splash, splash: m.splash || m.listViewIcon };
  for (const a of agents) {
    c.agent[a.uuid.toLowerCase()] = { name: a.displayName, icon: a.displayIconSmall || a.displayIcon, portrait: a.fullPortrait,
      background: a.background, colors: (a.backgroundGradientColors || []).map((x) => '#' + x.slice(0, 6)) };
    for (const ab of a.abilities || []) if (ab.slot && ab.displayName) c.ability[`${a.uuid.toLowerCase()}/${ab.slot}`] = { name: ab.displayName, icon: ab.displayIcon };
  }
  for (const x of queues) if (x.queueId) c.queue[x.queueId] = cap(x.dropdownText || x.displayName);
  const now = Date.now();
  c.currentAct = (Object.entries(c.season).find(([, s]) => s.type.endsWith('Act') && s.start <= now && now < s.end) || [])[0];
  c.setOf = (seasonId) => {
    const own = c.seasonSet[seasonId];
    if (own && c.sets[own]) return own;
    const parent = c.season[seasonId] && c.seasonSet[c.season[seasonId].parent];
    return parent && c.sets[parent] ? parent : null;
  };
  c.tier = (seasonId, tier) => {
    const t = (c.sets[c.setOf(seasonId) || c.latest] || {})[tier];
    if (tier === 0) return { name: 'Non classé', icon: t && t.icon, color: null };
    return t || { name: `Rang ${tier}`, icon: null, color: null };
  };
  // Avant l'Épisode 5 (pas d'Ascendant), Immortel commençait au rang 21 : on décale pour comparer les actes.
  c.normalize = (seasonId, tier) => {
    const set = c.setOf(seasonId);
    if (tier < 21 || !set) return tier;
    return Math.max(...Object.keys(c.sets[set]).map(Number)) <= 24 ? tier + 3 : tier;
  };
  c.act = (id) => {
    const s = c.season[id];
    if (!s) return 'Acte inconnu';
    const ep = s.parent && c.season[s.parent];
    return ep && ep.name ? `${ep.name} · ${s.name}` : s.name;
  };
  c.queueName = (id) => !id ? 'Personnalisée' : c.queue[id] || {
    competitive: 'Compétition', unrated: 'Non classé', swiftplay: 'Swiftplay', spikerush: 'Spike Rush',
    deathmatch: 'Deathmatch', hurm: 'Deathmatch par équipe', premier: 'Premier', ggteam: 'Escalade', onefa: 'Réplication',
  }[id] || id;
  return (cCat = c);
}

/** Actes classés d'une réponse mmr/v1/players ; sur console la file peut s'appeler « console_competitive » (non vérifié). */
function compSeasons(mmr) {
  const q = mmr.QueueSkills || {};
  const pick = (k) => (q[k] || {}).SeasonalInfoBySeasonID;
  return pick('competitive') || pick('console_competitive') || {};
}

/** Acte choisi pour les stats de carrière : null = tous les actes, sinon id de l'acte ('act' = acte en cours). */
function careerAct(c) {
  const p = localStorage.getItem('val-career-period') || 'act';
  return p === 'all' ? null : p !== 'act' && c.season[p] ? p : c.currentAct;
}
const inCareerAct = (c, id, m) => !id || (c.season[id] && m.start >= c.season[id].start && m.start < c.season[id].end);

/** Choix de période : tous les actes, acte actuel, puis chaque acte passé du plus récent au premier joué par le compte. */
function careerPeriods(c, mmr, matches) {
  const now = Date.now();
  const played = [...Object.entries(compSeasons(mmr)).map(([k, v]) => (c.season[v.SeasonID || k] || {}).start), ...matches.map((m) => m.start)].filter(Boolean);
  const first = played.length ? Math.min(...played) : now;
  const past = Object.entries(c.season).filter(([id, s]) => s.type.endsWith('Act') && id !== c.currentAct && s.start <= now && s.end > first)
    .sort((a, b) => b[1].start - a[1].start).map(([id]) => [id, c.act(id)]);
  return [['all', 'Tous les actes'], ['act', c.currentAct ? `Acte actuel · ${c.act(c.currentAct)}` : 'Acte actuel'], ...past];
}

/** Rang actuel et pic d'après une réponse mmr/v1/players. */
function rankInfo(mmr, c) {
  const seasons = compSeasons(mmr);
  const info = (c.currentAct && seasons[c.currentAct]) || {};
  let tier = info.CompetitiveTier || 0, rr = info.RankedRating || 0;
  const latest = mmr.LatestCompetitiveUpdate || {};
  if (latest.SeasonID === c.currentAct && latest.TierAfterUpdate > 0) [tier, rr] = [latest.TierAfterUpdate, latest.RankedRatingAfterUpdate];
  let peak = { tier: 0, season: '', n: 0 };
  for (const [key, s] of Object.entries(seasons)) {
    const id = s.SeasonID || key;
    for (const t of [s.CompetitiveTier || 0, ...Object.keys(s.WinsByTier || {}).map(Number)]) {
      const n = c.normalize(id, t);
      if (n > peak.n) peak = { tier: t, season: id, n };
    }
  }
  return { tier, rr, info, peak };
}

function parseMatch(root, me, c) {
  const info = root.matchInfo || {};
  const players = root.players || [];
  const self = players.find((p) => p.subject === me);
  if (!self) return null;
  const queue = info.queueID || info.queueId || '';
  const teams = root.teams || [];
  const mine = teams.find((t) => t.teamId === self.teamId) || {};
  const enemy = Math.max(0, ...teams.filter((t) => t.teamId !== self.teamId).map((t) => t.roundsWon || 0));
  const dm = teams.length > 2 || queue === 'deathmatch';
  const score = (p) => (p.stats && p.stats.score) || 0;
  const placement = [...players].sort((a, b) => score(b) - score(a)).indexOf(self) + 1;
  const teamMvp = players.filter((p) => p.teamId === self.teamId).every((p) => score(p) <= score(self));
  const st = self.stats || {};
  let result, ours = mine.roundsWon || 0;
  if (dm) { ours = st.kills || 0; result = placement === 1 ? 1 : -1; }
  else result = mine.won ? 1 : ours === enemy ? 0 : -1;
  let damage = 0, head = 0, body = 0, legs = 0;
  for (const round of root.roundResults || []) {
    for (const ps of round.playerStats || []) {
      if (ps.subject !== me) continue;
      for (const d of ps.damage || []) { damage += d.damage || 0; head += d.headshots || 0; body += d.bodyshots || 0; legs += d.legshots || 0; }
    }
  }
  const rounds = st.roundsPlayed || (root.roundResults || []).length || 1;
  return {
    id: info.matchId, start: info.gameStartMillis || 0, queue, mapId: info.mapId, agentId: (self.characterId || '').toLowerCase(),
    result, ours, enemy: dm ? null : enemy, placement, teamMvp, players: players.length,
    kills: st.kills || 0, deaths: st.deaths || 0, assists: st.assists || 0,
    acs: Math.round((st.score || 0) / rounds), adr: Math.round(damage / rounds),
    score: st.score || 0, rounds, head, shots: head + body + legs,
    hs: head + body + legs ? Math.round(100 * head / (head + body + legs)) : 0, rr: null,
  };
}

async function renderCareer(ctx) {
  return withRiot(ctx, (s) => careerBody(s, s.puuid, ctx.force));
}

/** Carrière de `me` (le compte connecté, ou un autre joueur pour l'onglet Tracker) : mêmes jetons, son puuid dans les adresses. */
async function careerBody(s, me, force = false) {
  {
    const c = await careerCatalog();
    // PC ou console : même compte, historique et rangs séparés chez Riot (choisis par l'en-tête de plateforme).
    const onConsole = localStorage.getItem('val-platform') === 'console';
    const ph = onConsole ? { headers: { 'X-Riot-ClientPlatform': V.console } } : {};
    V.careerHeaders = ph.headers || {};
    const file = `val-career-${me}${onConsole ? '-console' : ''}.json`;
    const disk = (await readJson(file)) || { matches: [] };
    // Mise à jour en cours : ses données (pas encore toutes sur le disque), au lieu d'en lancer une deuxième.
    const { saved, known } = careerJobs[file] || { saved: disk, known: Object.fromEntries(disk.matches.map((m) => [m.id, m])) };

    // Riot limite le débit pour tout le compte (429, ~30-40 s mesurées) : on attend la fin de la limite au lieu d'abandonner.
    // Une seule attente partagée (les 4 lecteurs de parties ne cumulent pas) ; au-delà de 60 s, message « Riot limite… ».
    let waited = 0, gate = null;
    const pause = () => gate || (gate = (async () => {
      if (waited >= 60e3) return false;
      waited += 10e3;
      await new Promise((r) => setTimeout(r, 10e3));
      return true;
    })().finally(() => { gate = null; }));
    const getRetry = async (url, opts) => {
      for (;;) {
        try { return await Riot.get(url, opts); } catch (e) {
          if (e.status !== 429 || !(await pause())) throw e;
        }
      }
    };
    let xp = null;
    const update = async (onRank, onFirstPage) => {
      // Toujours limité (la limite de Riot dure ~40 s) : rang gardé en cache, si on a déjà vu ce joueur.
      let mmrLimited = false;
      saved.mmr = await getRetry(`${s.pd}/mmr/v1/players/${me}`, ph)
        .catch((e) => { if (e.status === 429 && saved.mmr) { mmrLimited = true; return saved.mmr; } throw e; });
      let mastery;
      [xp, mastery] = await Promise.all([
        Riot.get(`${s.pd}/account-xp/v1/players/${me}`).catch(() => null),
        Riot.get(`${s.pd}/bloomline/v0/players/${me}`).catch(() => null),
      ]);
      // Autre joueur : account-xp répond 403 → niveau lu dans ses parties (accountLevel), gardé dans le cache.
      if (xp && xp.Progress) saved.level = xp.Progress.Level;
      if (mastery) saved.mastery = mastery;
      onRank();
      // Stats sur tout l'historique gardé par Riot : toutes les pages lues d'un coup (parties déjà en cache non redemandées).
      let lim = mmrLimited;
      for (let i = 0; !lim; i += 20) {
        lim = await loadMatches(i);
        if (!i) onFirstPage();
        if (i + 20 >= histTotal) break;
      }
      await writeJson(file, saved);
      return lim;
    };

    let histTotal = 0, compSeen = 0;
    const loadMatches = async (startIndex) => {
      if (startIndex) waited = 0; // « Charger plus » : nouvelle réserve d'attente
      // 404 RESOURCE_NOT_FOUND = aucune partie sur cette plateforme (ex. Console sans partie console) : historique vide.
      // 429 même après les nouvelles tentatives : on garde les parties en cache (message « Riot limite… »).
      const hist = await getRetry(`${s.pd}/match-history/v1/history/${me}?startIndex=${startIndex}&endIndex=${startIndex + 20}`, ph)
        .catch((e) => { if (e.status === 404) return { History: [], Total: 0 }; if (e.status === 429) return null; throw e; });
      if (!hist) return true;
      histTotal = (hist.History || []).length ? hist.Total || 0 : 0; // page vide : fin de l'historique
      if (!startIndex) compSeen = 0;
      const compStart = compSeen; // index dans competitiveupdates = parties classées des pages précédentes
      compSeen += (hist.History || []).filter((x) => onConsole || x.QueueID === 'competitive').length;
      const updates = await Riot.get(`${s.pd}/mmr/v1/players/${me}/competitiveupdates?startIndex=${compStart}&endIndex=${compStart + 20}${onConsole ? '' : '&queue=competitive'}`, ph).catch(() => null);
      const rr = {};
      for (const u of (updates && updates.Matches) || []) if (u.TierAfterUpdate > 0) rr[u.MatchID] = u;
      const todo = (hist.History || []).map((x) => x.MatchID).filter((id) => !known[id]);
      let limited = false;
      // 4 à la fois ; sur 429, attente de la fin de la limite puis on reprend la même partie.
      const worker = async () => {
        while (todo.length && !limited) {
          const id = todo.shift();
          const r = await Riot.req(`${s.pd}/match-details/v1/matches/${id}`, ph).catch(() => null);
          if (!r) continue;
          if (r.status === 429) {
            if (await pause()) { todo.unshift(id); continue; }
            limited = true; break;
          }
          if (r.status !== 200) continue;
          writeFile(`val-match-${id}.json`, r.text); // détail manche par manche, sans redemander à Riot
          const root = JSON.parse(r.text);
          const m = parseMatch(root, me, c);
          if (m) known[id] = m;
          const self = (root.players || []).find((p) => p.subject === me);
          if (!(xp && xp.Progress) && self && self.accountLevel > (saved.level || 0)) saved.level = self.accountLevel;
        }
      };
      await Promise.all([worker(), worker(), worker(), worker()]);
      // Rang après la partie (logo à côté du ±RR) : complété aussi pour les parties déjà en cache.
      for (const [id, u] of Object.entries(rr)) if (known[id] && known[id].tier == null) Object.assign(known[id], { rr: u.RankedRatingEarned, tier: u.TierAfterUpdate, season: u.SeasonID });
      saved.matches = Object.values(known).sort((a, b) => b.start - a.start); // pas de plafond : les parties lues restent, « Tous les actes » s'enrichit avec le temps
      saved.total = Math.max(hist.Total || 0, saved.matches.length);
      await writeJson(file, saved);
      return limited;
    };
    // Déjà vu : cache affiché tout de suite, Riot relu en arrière-plan puis l'onglet redessiné (depuis le cache à jour).
    const limited = careerFresh.get(file) || false;
    const fresh = careerFresh.delete(file);
    careerShown = file;
    if (!careerJobs[file] && (!saved.mmr || (!fresh && (force || !(Date.now() - (careerAt[file] || 0) < 120e3))))) {
      // Redessine si cette carrière est toujours affichée : un clic sur Actualiser pendant la relecture ne doit pas la jeter.
      const tab = state.tab;
      const shown = () => state.tab === tab && careerShown === file;
      // Jamais vu : affiché dès que le rang est lu, redessiné après les 20 premières parties puis à la fin
      // (tout l'historique peut prendre plus d'une minute quand Riot limite le débit).
      const partial = !saved.mmr;
      let onRank;
      const ranked = new Promise((r) => { onRank = r; });
      const done = update(onRank, () => { if (partial && shown()) refresh(); });
      const job = careerJobs[file] = { saved, known, partial, ready: Promise.race([ranked, done]) };
      job.ready.catch(() => {}); // erreur avant le rang : affichée par le await plus bas
      done.catch(async (e) => { if (!partial || !saved.mmr) throw e; await writeJson(file, saved); return true; }) // historique coupé en route : le reste au prochain ↻
        .then((lim) => {
          delete careerJobs[file]; // avant de redessiner
          careerAt[file] = Date.now();
          if (shown()) { careerFresh.set(file, lim); refresh(); }
        })
        .catch(() => { delete careerJobs[file]; });
    }
    if (!saved.mmr) await careerJobs[file].ready;
    const reading = careerJobs[file] && careerJobs[file].partial ? h('p.small.muted', 'Lecture de l\'historique des parties…') : null;
    const { mmr, mastery } = saved;
    const rank = rankInfo(mmr, c);
    if (me === s.puuid && !onConsole) {
      const t = c.tier(c.currentAct, rank.tier);
      presenceRank('valorant', t.name + (rank.tier ? ` · ${rank.rr} RR` : ''), t.icon || '');
    }
    if (window.PC) return [reading, await pcCareer({ s, me, c, saved, mmr, rank, mastery, limited, loadMatches, onConsole })];

    const cur = c.tier(c.currentAct, rank.tier);
    const peak = c.tier(rank.peak.season, rank.peak.tier);
    const platform = (value, label) => h('button' + (onConsole === (value === 'console') ? '.on' : ''), {
      onclick: () => { localStorage.setItem('val-platform', value); refresh(); },
    }, label);
    const out = [
      reading,
      h('div.seg', { style: { marginBottom: '10px' } }, platform('pc', 'PC'), platform('console', 'Console')),
      h('div.card.pad',
        h('div.rank', img(cur.icon),
          h('div.grow',
            h('div', { style: { fontSize: '20px', fontWeight: 750, color: cur.color || 'inherit' } }, cur.name),
            rank.tier >= 3 ? h('div', h('div.small.muted', `${rank.rr} RR`), h('div.bar', h('div', { style: { width: Math.min(100, rank.rr) + '%' } }))) : null,
            h('div.small.muted', c.currentAct ? c.act(c.currentAct) : ''))),
        h('div.grid', { style: { marginTop: '12px' } },
          h('div.stat', h('div.k', 'Pic'), h('div.row', img(peak.icon, 'mini'), h('div.v', { style: { fontSize: '15px' } }, rank.peak.tier ? peak.name : '—'))),
          h('div.stat', h('div.k', 'Niveau'), h('div.v', saved.level || '—')),
          h('div.stat', h('div.k', 'Victoires (acte)'), h('div.v', rank.info.NumberOfWinsWithPlacements || rank.info.NumberOfWins || 0)),
          h('div.stat', h('div.k', 'Parties (acte)'), h('div.v', rank.info.NumberOfGames || 0)))),
    ];
    // Période : tous les actes (lifetime), acte en cours ou n'importe quel acte passé. Stats façon tracker sur les parties classées gardées en cache (100 max) ;
    // victoires et parties classées comptées par Riot pour chaque acte (vrai lifetime, au-delà des 100 parties lues).
    const inPeriod = (m) => inCareerAct(c, careerAct(c), m);
    const statsBox = h('div');
    const drawStats = () => {
      const comp = saved.matches.filter((m) => /competitive/.test(m.queue) && inPeriod(m));
      const rows = Object.entries(compSeasons(mmr)).filter(([k, v]) => !careerAct(c) || (v.SeasonID || k) === careerAct(c)).map(([, v]) => v);
      const actGames = rows.reduce((t, v) => t + (v.NumberOfGames || 0), 0);
      const actWins = rows.reduce((t, v) => t + (v.NumberOfWinsWithPlacements || v.NumberOfWins || 0), 0);
      if (!comp.length && !actGames) return statsBox.replaceChildren(h('p.muted', 'Aucune partie classée sur cette période.'));
      const sum = (k) => comp.reduce((t, m) => t + (m[k] || 0), 0);
      const avg = (k) => (comp.length ? Math.round(sum(k) / comp.length) : '—');
      const kills = sum('kills'), deaths = sum('deaths'), n = Math.max(1, comp.length);
      const riot = actGames > comp.length;
      const wins = riot ? actWins : comp.filter((m) => m.result > 0).length;
      const games = riot ? actGames : comp.length;
      const losses = riot ? actGames - actWins : comp.filter((m) => m.result < 0).length;
      const stat = (k, v) => h('div.stat', h('div.k', k), h('div.v', v));
      statsBox.replaceChildren(h('div.grid',
        stat('Parties', games),
        stat('Victoires %', Math.round(100 * wins / Math.max(1, games)) + ' %'),
        stat('V / D', `${wins} / ${losses}`),
        stat('K/D', comp.length ? (kills / Math.max(1, deaths)).toFixed(2) : '—'),
        stat('Headshot %', comp.length ? avg('hs') + ' %' : '—'),
        stat('Dégâts / manche', avg('adr')),
        stat('ACS', avg('acs')),
        stat('KDA', comp.length ? `${(kills / n).toFixed(1)} / ${(deaths / n).toFixed(1)} / ${(sum('assists') / n).toFixed(1)}` : '—')),
      h('p.small.muted', `K/D, HS, dégâts, ACS : sur ${comp.length} parties classées lues par l'app.`));
    };
    const period = h('select', { style: { marginBottom: '10px' }, onchange: () => { localStorage.setItem('val-career-period', period.value); drawStats(); fill(); } },
      careerPeriods(c, mmr, saved.matches).map(([v, l]) => h('option', { value: v }, l)));
    period.value = localStorage.getItem('val-career-period') || 'act';
    out.push(h('h2', 'Statistiques (classé)'), period, statsBox);
    // Rang de chaque acte joué, du plus récent au plus ancien.
    // Maîtrise des agents, façon écran Riot : grande carte pour le 1er, lignes pour les suivants
    // (bloomline : BonsaiID = id de l'agent, Flourish.LongLevel = niveau, Flourish.Points = MP).
    // shortcut: le seuil de MP du niveau suivant n'est pas connu → pas de « X / Y MP » ; à ajouter si Riot le donne.
    const masteries = ((mastery && mastery.Bonsais) || [])
      .map((b) => ({ agent: c.agent[(b.BonsaiID || '').toLowerCase()], level: (b.Flourish || {}).LongLevel || 0, points: (b.Flourish || {}).Points || 0 }))
      .filter((m) => m.agent && m.level > 0).sort((a, b) => b.level - a.level || b.points - a.points).slice(0, 5);
    if (masteries.length) {
      const [top, ...rest] = masteries;
      const [c1 = '#7c5cff', c2 = '#2a1d4f'] = top.agent.colors || [];
      const pips = (n) => h('div.pips', Array.from({ length: 10 }, (_, i) => h('span' + (i < n ? '.on' : ''))));
      out.push(h('h2', 'Maîtrise des agents'),
        h('div.mtop', { style: { background: `linear-gradient(135deg, ${c1}, ${c2})` } },
          top.agent.background ? h('img.bg', { src: top.agent.background, alt: '' }) : null,
          top.agent.portrait ? h('img.portrait', { src: top.agent.portrait, alt: '' }) : null,
          h('div.mtext', h('span.mlvl', String(top.level)), h('div.mname', top.agent.name.toUpperCase()),
            h('div.msub', `Maîtrise ${top.level}`), top.points ? h('div.small', `${fmt(top.points)} MP`) : null),
          h('div.mfoot', pips(top.level), h('span.mbadge', String(top.level)))),
        rest.length ? h('div.card', rest.map((m) => h('div.mrow',
          h('div.mico', img(m.agent.icon), h('span', String(m.level).padStart(2, '0'))),
          h('div.grow', h('div.row', h('b.grow', m.agent.name), h('span.muted', `Maîtrise ${m.level}`)),
            pips(m.level), m.points ? h('div.k', `${fmt(m.points)} MP`) : null)))) : null);
    }
    const seasons = compSeasons(mmr);
    const acts = Object.entries(seasons).map(([k, v]) => ({ id: v.SeasonID || k, ...v }))
      .filter((a) => a.NumberOfGames > 0 || a.CompetitiveTier > 0)
      .sort((a, b) => ((c.season[b.id] || {}).start || 0) - ((c.season[a.id] || {}).start || 0));
    if (acts.length) {
      out.push(h('h2', 'Rang par acte'), h('div.acts', acts.map((a) => {
        const t = c.tier(a.id, a.CompetitiveTier || 0);
        return h('div.stat.center', img(t.icon, 'act'), h('div.small', { style: { color: t.color || 'inherit', fontWeight: 650 } }, t.name),
          h('div.k', c.act(a.id)), h('div.k', `${a.NumberOfWinsWithPlacements || a.NumberOfWins || 0} V · ${a.NumberOfGames} parties`),
          (c.season[a.id] || {}).start ? h('div.k', { style: { fontSize: '10px', opacity: 0.55 } }, String(new Date(c.season[a.id].start).getFullYear())) : null);
      })));
    }
    if (limited) out.push(h('div.error', 'Riot limite le nombre de demandes : le reste de l\'historique sera lu au prochain ↻.'));

    // Classé (compétition seulement, par défaut) ou Non classé (toutes les autres files : non classé, swiftplay, deathmatch…).
    const list = h('div.list');
    const count = h('span.muted');
    const ranked = (m) => /competitive/.test(m.queue);
    const fill = () => {
      const want = (localStorage.getItem('val-career-queue') || 'ranked') === 'ranked';
      const shown = saved.matches.filter((m) => ranked(m) === want && inPeriod(m));
      list.replaceChildren(...(shown.length ? shown.map((m) => matchRow(m, c, me)) : [h('p.muted', 'Aucune partie de ce type dans l\'historique chargé.')]));
      count.textContent = `${shown.length}`;
    };
    const kind = (value, label) => {
      const b = h('button' + ((localStorage.getItem('val-career-queue') || 'ranked') === value ? '.on' : ''), {
        onclick: () => { localStorage.setItem('val-career-queue', value); for (const x of b.parentNode.children) x.classList.toggle('on', x === b); fill(); },
      }, label);
      return b;
    };
    fill();
    drawStats();
    out.push(h('h2', 'Dernières parties', count), h('div.seg', { style: { marginBottom: '10px' } }, kind('ranked', 'Classé'), kind('unrated', 'Non classé')), list);
    if (onConsole && !saved.matches.length) out.push(h('p.muted', 'Aucune partie sur console pour ce compte.'));
    if ((saved.total || 0) > saved.matches.length && saved.matches.length < 100) {
      const more = h('button.btn.ghost', {
        style: { width: '100%', marginTop: '10px' },
        onclick: async () => {
          more.disabled = true;
          more.textContent = 'Chargement…';
          try { await loadMatches(saved.matches.length); fill(); more.textContent = 'Charger plus'; } catch (e) { more.textContent = errorText(e); }
          more.disabled = false;
        },
      }, 'Charger plus');
      out.push(more);
    }
    return out;
  }
}

/** Logo du rang atteint après la partie classée (null si inconnu : vieux cache sans `tier`). */
const rankIcon = (m, c) => (m.tier > 0 ? img(c.tier(m.season, m.tier).icon, 'rkic') : null);

function matchRow(m, c, puuid) {
  const agent = c.agent[m.agentId] || {};
  const map = c.map[m.mapId] || {};
  const cls = m.result > 0 ? '.win' : m.result < 0 ? '.loss' : '';
  return h('button.match' + cls, { style: { width: '100%', textAlign: 'left' }, onclick: () => matchSheet(m.id, puuid) },
    img(agent.icon, 'agent'),
    h('div.grow',
      h('div.row', h('span.score', m.enemy == null ? `#${m.placement}` : `${m.ours}-${m.enemy}`),
        h('span.ellipsis', map.name || ''), m.rr != null ? h('span.small.rrk' + (m.rr >= 0 ? '.win-t' : '.loss-t'), `${m.rr >= 0 ? '+' : ''}${m.rr} RR`, rankIcon(m, c)) : null),
      h('div.small.muted.ellipsis', `${c.queueName(m.queue)} · ${new Date(m.start).toLocaleDateString(LOCALE, { day: 'numeric', month: 'short' })}`)),
    h('div.small', { style: { textAlign: 'right' } },
      h('div', h('b', `${m.kills}/${m.deaths}/${m.assists}`)),
      h('div.muted', `ACS ${m.acs} · HS ${m.hs}%`)));
}

// ======================= Partie en cours =======================
// Rangs (clé plateforme:puuid, 10 min) et stats de l'acte (puuid → progression), gardés le temps de la session.
const liveRanks = {};
let liveRankError = ''; // dernière erreur de lecture d'un rang (429 = Riot limite), montrée à côté de « Rang non lu »
const liveNames = {}; // puuid → Riot ID ('' : caché)
const liveAct = {};
const liveOpen = new Set(); // joueurs dont on a déplié les skins
let liveLoadoutCache = { id: null, at: 0, map: null };
let liveTimer = 0;

// Sockets d'un objet de loadout (core-game) : skin et variante.
const SOCKET_SKIN = 'bcef87d6-209b-46c6-8b19-fbe40bd95abc';
const SOCKET_CHROMA = '3ad1b2b2-acdb-4524-852f-954a76ddae0a';

/** Partie console ? File « console_… » ou joueurs marqués Xbox / PlayStation. Les rangs console se lisent avec l'en-tête console. */
function isConsoleMatch(match, queueId, players) {
  return /console/i.test(queueId || '') || /console/i.test(match.ProvisioningFlow || match.ProvisioningFlowID || '')
    || players.some((p) => /xbox|playstation|ps[45]|console/i.test(p.PlatformType || ''));
}

// Stats : 2 joueurs à la fois ; un 429 (débit limité) garde ce qui est lu et reprend à la prochaine actualisation.
const statsJobs = {};
const statsQueue = [];
let statsRunning = 0;
function pumpStats() {
  while (statsRunning < 2 && statsQueue.length) {
    const [job, done, fail] = statsQueue.shift();
    statsRunning++;
    job().then(done, fail).finally(() => { statsRunning--; pumpStats(); });
  }
}
function statsFor(s, c, puuid, ph) {
  const a = liveAct[puuid] || (liveAct[puuid] = { ids: null, next: 0, games: [] });
  // Acte lu en entier, ou lecture en cours : ce qu'on a déjà.
  if (a.ids && (a.next === a.ids.length || statsJobs[puuid])) return Promise.resolve(actSnapshot(a));
  if (!statsJobs[puuid]) {
    statsJobs[puuid] = new Promise((done, fail) => statsQueue.push([() => playerStats(s, c, a, puuid, ph), done, fail]))
      .finally(() => { delete statsJobs[puuid]; });
    pumpStats();
  }
  return statsJobs[puuid];
}

// Après un 429 (rangs ou parties), ni stat ni groupe lu pendant 45 s : les rangs passent avant (leur pause est dans Riot.req).
let statsPausedUntil = 0;
const pauseStats = () => { statsPausedUntil = Date.now() + 45e3; };

/** K/D, ACS, HS % des 20 dernières parties compétitives de l'acte en cours (tous agents). Riot ne donne pas ces totaux :
 * chaque partie est lue (détails gardés en fichier, comme la carrière). L'acte entier des 10 joueurs = des centaines
 * de demandes : Riot bloquait alors aussi les rangs. */
async function playerStats(s, c, a, puuid, ph) {
  if (Date.now() < statsPausedUntil) return actSnapshot(a);
  if (!a.ids && (await actIds(s, c, a, puuid, ph)) === 429) return actSnapshot(a);
  if (!a.ids) return actSnapshot(a);
  for (; a.next < a.ids.length && Date.now() >= statsPausedUntil; a.next++) {
    const root = await matchJson(s, a.ids[a.next], ph);
    if (root === 429) break;
    if (!root) continue;
    if (a.next === 0) a.party = partyOf(root, puuid);
    const m = parseMatch(root, puuid, c);
    if (m) a.games.push(m);
  }
  return actSnapshot(a);
}

/** Parties compétitives de l'acte en cours dans a.ids (competitiveupdates : du plus récent au plus ancien, arrêt au
 * premier match d'un autre acte). 429 si Riot limite le débit. */
async function actIds(s, c, a, puuid, ph) {
  if (!c.currentAct) return;
  const r = await Riot.req(`${s.pd}/mmr/v1/players/${puuid}/competitiveupdates?startIndex=0&endIndex=20${ph.headers ? '' : '&queue=competitive'}`, ph);
  if (r.status === 429) { pauseStats(); return 429; }
  const matches = parseOk(r).Matches || [];
  const cut = matches.findIndex((m) => m.SeasonID !== c.currentAct);
  a.ids = a.ids || [...new Set((cut < 0 ? matches : matches.slice(0, cut)).map((m) => m.MatchID).filter(Boolean))];
}

/** Détails d'une partie (fichier gardé, partagé avec la carrière) ; null si échec, 429 si débit limité. */
async function matchJson(s, id, ph) {
  const cached = await readJson(`val-match-${id}.json`);
  if (cached) return cached;
  const r = await Riot.req(`${s.pd}/match-details/v1/matches/${id}`, ph);
  if (r.status === 429) { pauseStats(); return 429; }
  if (r.status !== 200) return null;
  writeFile(`val-match-${id}.json`, r.text);
  return JSON.parse(r.text);
}

/** Groupe probable : coéquipiers du même groupe (partyId) dans une partie. */
function partyOf(root, puuid) {
  const self = (root.players || []).find((p) => p.subject === puuid);
  return self && self.partyId ? root.players.filter((p) => p.partyId === self.partyId && p.subject !== puuid).map((p) => p.subject) : [];
}

/** Groupe probable lu tout de suite, avec le rang (2 demandes : parties de l'acte puis la dernière), sans attendre les
 * stats (lues 2 joueurs à la fois : le dernier joueur attendait des minutes). Une fois par joueur ; échec ou débit
 * limité : réessayé à l'actualisation suivante. */
async function liveParty(s, c, puuid, ph) {
  const a = liveAct[puuid] || (liveAct[puuid] = { ids: null, next: 0, games: [] });
  if (a.party) return; // pas de pause des stats ici : prioritaire, comme les rangs (2 demandes par joueur)
  try {
    if (!a.ids) await actIds(s, c, a, puuid, ph);
    if (!a.ids) return;
    if (!a.ids.length) { a.party = []; return; }
    const root = await matchJson(s, a.ids[0], ph);
    if (root && root !== 429) a.party = a.party || partyOf(root, puuid);
  } catch { /* réessayé plus tard */ }
}

function actSnapshot(a) {
  const g = a.games;
  const sum = (k) => g.reduce((t, m) => t + m[k], 0);
  return {
    games: g.length, total: a.ids ? a.ids.length : 0, complete: !!a.ids && a.next === a.ids.length,
    kd: sum('deaths') ? sum('kills') / sum('deaths') : sum('kills'),
    acs: Math.round(sum('score') / (sum('rounds') || 1)), hs: Math.round(100 * sum('head') / (sum('shots') || 1)),
    last: g.slice(0, 5).map((m) => m.result),
  };
}

async function liveLoadouts(s, inGame, id) {
  if (liveLoadoutCache.id === id && Date.now() - liveLoadoutCache.at < 60e3) return liveLoadoutCache.map;
  const r = await Riot.get(`${s.glz}/${inGame ? 'core-game' : 'pregame'}/v1/matches/${id}/loadouts`);
  const map = {};
  for (const l of r.Loadouts || []) {
    const lo = l.Loadout || l; // core-game : { CharacterID, Loadout } ; pregame : le loadout directement
    const items = {};
    for (const [k, v] of Object.entries(lo.Items || {})) items[k.toLowerCase()] = v;
    if (lo.Subject) map[lo.Subject] = items;
  }
  liveLoadoutCache = { id, at: Date.now(), map };
  return map;
}

/** Skins équipés d'un joueur (hors skins standard). */
function playerSkins(cat, items) {
  const out = [];
  for (const w of cat.weapons) {
    const sockets = (items[w.id.toLowerCase()] || {}).Sockets || {};
    const skinId = ((sockets[SOCKET_SKIN] || {}).Item || {}).ID;
    const skin = skinId && cat.skin[skinId];
    if (!skin || skin.id === w.defaultSkin) continue;
    const chroma = ((sockets[SOCKET_CHROMA] || {}).Item || {}).ID;
    out.push(h('button.tile', { style: tierOf(cat, skin).color ? { boxShadow: `inset 0 -3px 0 ${tierOf(cat, skin).color}` } : null, onclick: (e) => { e.stopPropagation(); skinSheet(skin); } },
      h('div.pic', img(cat.chroma[(chroma || '').toLowerCase()] || skin.image)),
      h('div.meta', h('div.name.ellipsis', { style: { fontSize: '12px' } }, skin.name), h('div.sub', w.name))));
  }
  return out.length ? h('div.grid3', out) : h('p.muted.small', 'Que des skins standard.');
}

// Rang pas encore lu (Riot limite le débit) : « Rang non lu », pas « Non classé ».
const liveTier = (c, rk) => rk ? c.tier(c.currentAct, rk.tier) : { ...c.tier(c.currentAct, 0), name: tr('Rang non lu') + (liveRankError ? ` (${liveRankError})` : '') };

async function renderLive(ctx) {
  clearTimeout(liveTimer);
  // Actualiser : rangs et skins relus tout de suite (sinon gardés 10 min / 1 min) ; si Riot refuse (429), l'ancien rang reste.
  if (ctx.force) { for (const r of Object.values(liveRanks)) r.at = 0; liveLoadoutCache.at = 0; }
  let next = 10e3; // pas de partie : on regarde toutes les 10 s
  try {
    return await withRiot(ctx, async (s) => {
      const out = await liveContent(s);
      next = out.next;
      return out.nodes;
    });
  } finally {
    // Actualisation sans écran de chargement, tant que l'onglet est affiché : 4 s en sélection d'agents (changement d'agent).
    if (Riot.s) {
      liveTimer = setTimeout(async function tick() {
        if (!ctx.live()) return;
        // Fenêtre cachée ou réduite (l'overlay a sa propre boucle) : pas de demandes, on regarde de nouveau dans 5 s.
        if (document.hidden) { liveTimer = setTimeout(tick, 5e3); return; }
        try {
          const nodes = await renderLive({ ...ctx, extra: h('div') });
          if (ctx.live()) $('main').replaceChildren(...[nodes].flat(Infinity).filter(Boolean));
        } catch { /* on garde l'affichage */ }
      }, next);
    }
  }
}

async function liveContent(s) {
  const c = await careerCatalog();
  const matchId = async (kind) => {
    const r = await Riot.req(`${s.glz}/${kind}/v1/players/${s.puuid}`);
    if (r.status === 404) return null;
    return parseOk(r).MatchID;
  };
  let inGame = true;
  let id = await matchId('core-game');
  if (!id) { inGame = false; id = await matchId('pregame'); }
  if (!id) {
    // PC : session gardée d'un autre compte (overlay créé au démarrage, changement de compte) → relue si le Riot Client joue sur un autre.
    const rc = window.PC ? await call('riotLocal', { path: '/entitlements/v1/token' }).catch(() => null) : null;
    if (rc && rc.subject !== s.puuid) {
      // Tracker Live suit le compte qui joue : l'app passe sur le compte ouvert dans le Riot Client.
      const s2 = await riotClientToken().then((t) => Riot.session(false, t)).catch(() => null);
      if (s2 && s2.puuid !== s.puuid) return liveContent(s2);
      return { next: 10e3, nodes: h('div.empty', h('div', { style: { fontSize: '40px' } }, '🎮'),
        h('p', 'Le Riot Client est ouvert sur un autre compte que celui choisi dans Track Anything.'),
        h('button.btn.ghost', { onclick: () => refresh(true) }, 'Actualiser')) };
    }
    return { next: 10e3, nodes: h('div.empty', h('div', { style: { fontSize: '40px' } }, '🎮'),
      h('p', 'Tu n\'es ni en sélection d\'agents ni en partie.'),
      h('button.btn.ghost', { onclick: () => refresh(true) }, 'Actualiser')) };
  }
  const match = await Riot.get(`${s.glz}/${inGame ? 'core-game' : 'pregame'}/v1/matches/${id}`);
  const players = inGame ? match.Players || [] : (match.AllyTeam || {}).Players || [];
  const myTeam = (players.find((p) => p.Subject === s.puuid) || {}).TeamID;
  const raw = players.map((p) => ({ p, ally: !inGame || p.TeamID === myTeam }));
  const queueId = inGame ? (match.MatchmakingData || {}).QueueID : match.QueueID;
  const onConsole = isConsoleMatch(match, queueId, players);
  const ph = onConsole ? { headers: { 'X-Riot-ClientPlatform': V.console } } : {};
  const ids = raw.map((x) => x.p.Subject);
  // Noms gardés le temps de la session : demandés une fois par joueur, pas à chaque actualisation (4-30 s).
  const names = liveNames;
  const unnamed = ids.filter((x) => !(x in names));
  if (unnamed.length) try {
    for (const n of await Riot.get(`${s.pd}/name-service/v2/players`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(unnamed) })) {
      names[n.Subject] = n.GameName ? (n.TagLine ? `${n.GameName}#${n.TagLine}` : n.GameName) : '';
    }
  } catch { /* noms facultatifs */ }
  // Ton groupe (duo, trio, five) : même couleur que toi.
  const mates = new Set([s.puuid]);
  try {
    const pid = (await Riot.get(`${s.glz}/parties/v1/players/${s.puuid}`)).CurrentPartyID;
    if (pid) for (const m of (await Riot.get(`${s.glz}/parties/v1/parties/${pid}`)).Members || []) mates.add(m.Subject);
  } catch { /* groupe facultatif */ }
  // Rangs : 3 demandes à la fois, gardés 10 min.
  const key = (p) => (onConsole ? 'console:' : 'pc:') + p;
  // Tous les rangs d'abord (ce qu'on regarde en premier), puis les groupes : sinon les derniers rangs attendaient
  // derrière 2 demandes de groupe par joueur et tombaient dans la limite de Riot.
  const queue = [...ids];
  const partyQueue = [...ids];
  const partyWorker = async () => {
    while (partyQueue.length && Date.now() >= statsPausedUntil) await liveParty(s, c, partyQueue.shift(), ph);
  };
  const rankWorker = async () => {
    while (queue.length) {
      const p = queue.shift();
      if (!liveRanks[key(p)] || Date.now() - liveRanks[key(p)].at >= 600e3) {
        // Échec : l'ancien rang reste affiché ; 429 → stats en pause, les rangs passent avant.
        const mmr = await Riot.get(`${s.pd}/mmr/v1/players/${p}`, ph).catch((e) => { liveRankError = e.status || e.message; if (e.status === 429) pauseStats(); return null; });
        if (mmr) liveRanks[key(p)] = { at: Date.now(), ...rankInfo(mmr, c) };
      }
    }
  };
  await Promise.all([rankWorker(), rankWorker(), rankWorker()]);
  // Groupe probable dès le premier affichage (sélection d'agents comprise), pas après les stats. Déjà lu : rien.
  await Promise.all([partyWorker(), partyWorker()]);
  const cat = await vCatalog();

  // Groupes, comme le PC : badge « DUO », « TON TRIO »… + bande de couleur, membres côte à côte ; joueur seul = rien.
  // Ton groupe (vert) vient du serveur des groupes ; ceux des autres sont probables (partyId de leur dernière partie
  // classée, lue avec les stats : complétés aux actualisations suivantes).
  const side = Object.fromEntries(raw.map((x) => [x.p.Subject, x.ally]));
  const parent = {};
  const find = (x) => { while (parent[x] && parent[x] !== x) x = parent[x]; return x; };
  const join = (x, y) => { if (x in side && y in side && side[x] === side[y]) parent[find(x)] = find(y); };
  for (const m of mates) join(m, s.puuid);
  for (const x of ids) for (const y of (liveAct[x] || {}).party || []) join(x, y);
  const groups = {};
  for (const x of ids) (groups[find(x)] = groups[find(x)] || []).push(x);
  // Au plus 2 autres groupes par équipe de 5 : une couleur chacun (violet, cyan / rose, orange), loin du vert de ton groupe.
  const cool = ['#a78bfa', '#22d3ee'], warm = ['#f472b6', '#fb923c'];
  const tierOf = (x) => (liveRanks[key(x)] || {}).tier || 0;
  const best = (g) => Math.max(...g.map(tierOf));
  const party = {};
  let nAlly = 0, nEnemy = 0;
  // Meilleur rang d'abord, comme l'ordre d'affichage : le 1er groupe affiché a la 1re couleur.
  for (const [r, g] of Object.entries(groups).sort((a, b) => best(b[1]) - best(a[1]))) {
    const mine = r === find(s.puuid);
    const label = g.length < 2 ? null : (mine ? 'TON ' : '') + (g.length === 2 ? 'DUO' : g.length === 3 ? 'TRIO' : `GROUPE DE ${g.length}`);
    const col = !label ? null : mine ? '#34d399' : side[r] ? cool[nAlly++ % 2] : warm[nEnemy++ % 2];
    for (const x of g) party[x] = { key: r, best: best(g), label, col };
  }
  // Rang le plus haut en premier ; un groupe reste d'un bloc, rangé à son meilleur rang.
  raw.sort((a, b) => party[b.p.Subject].best - party[a.p.Subject].best
    || party[a.p.Subject].key.localeCompare(party[b.p.Subject].key) || tierOf(b.p.Subject) - tierOf(a.p.Subject));

  const map = c.map[match.MapID] || {};
  const next = !inGame ? 4e3 : ids.some((x) => !(liveAct[x] || {}).party) ? 5e3 : 30e3;
  if (window.PC) return { next, nodes: pcLive({ s, c, cat, match, map, inGame, id, raw, party, key, names, queueId, onConsole, ph }) };
  const card = ({ p, ally }) => {
    const me = p.Subject === s.puuid;
    const ident = p.PlayerIdentity || {};
    const rk = liveRanks[key(p.Subject)];
    const t = liveTier(c, rk);
    const peak = rk && rk.peak.tier ? c.tier(rk.peak.season, rk.peak.tier) : null;
    const agent = c.agent[(p.CharacterID || '').toLowerCase()] || {};
    // Sélection d'agents : tant que l'agent n'est pas verrouillé, c'est un survol qui peut encore changer.
    const locked = inGame || p.CharacterSelectionState === 'locked';
    const agentText = !agent.name ? 'Choix en cours' : locked ? agent.name : `${agent.name} (pas verrouillé)`;
    // Nom caché : on montre l'agent joué, comme en jeu.
    const hidden = ident.Incognito && !me;
    const name = hidden ? agent.name || 'Joueur caché' : names[p.Subject] || '…';
    const stat = (label) => { const v = h('div.v', '…'); return [v, h('div.cell', v, h('div.k', label))]; };
    const [kd, kdCell] = stat('K/D'), [acs, acsCell] = stat('ACS'), [hs, hsCell] = stat('HS %'), [last, lastCell] = stat('5 dernières');
    const skins = h('div.pskins');
    const progress = h('div.small.muted');
    const open = async () => {
      skins.replaceChildren(spinner());
      try { skins.replaceChildren(playerSkins(cat, (await liveLoadouts(s, inGame, id))[p.Subject] || {})); } catch (e) { skins.replaceChildren(errorBox(e)); }
    };
    const { label, col } = party[p.Subject];
    const el = h('div.pcard', {
      // Groupe : bande de gauche + lueur douce qui s'arrête après le pseudo (alpha 0x38, comme le PC) ; seul : carte neutre.
      style: col ? { borderLeftColor: col, background: `linear-gradient(90deg, ${col}38, transparent 20%), var(--panel)` } : null,
      onclick: () => {
        if (liveOpen.has(p.Subject)) { liveOpen.delete(p.Subject); skins.replaceChildren(); el.classList.remove('open'); }
        else { liveOpen.add(p.Subject); el.classList.add('open'); open(); }
      },
    },
    h('div.row',
      img(agent.icon, 'agent' + (locked ? '' : '.hover')),
      h('div.grow',
        h('div.pline',
          hidden || !names[p.Subject]
            ? h('div.pname.ellipsis', name)
            : h('button.pname.link.ellipsis', {
              onclick: (e) => { e.stopPropagation(); openTracker(p.Subject, name); },
            }, name),
          // Même badge, même couleur pour tous les membres du groupe (affichés côte à côte).
          label ? h('span.pparty', { style: { color: col, borderColor: col, background: `${col}2e` } }, label) : null),
        h('div.small.muted.ellipsis', [hidden ? null : agentText, !locked && hidden ? 'pas verrouillé' : null,
          ident.HideAccountLevel && !me ? null : `niv. ${ident.AccountLevel || 0}`].filter(Boolean).join(' · '))),
      h('div.prank', img(t.icon, 'tier'), h('div.small', { style: { color: t.color || 'inherit' } }, t.name + (rk && rk.tier >= 3 ? ` · ${rk.rr} RR` : ''))),
      h('span.chev', '⌄')),
    h('div.pstats', kdCell, acsCell, hsCell,
      h('div.cell', h('div.v', { style: { color: peak && peak.color || 'inherit' } }, peak ? peak.name : '—'), h('div.k', 'Pic')), lastCell),
    progress, skins);
    if (liveOpen.has(p.Subject)) { el.classList.add('open'); open(); }
    // Favoris : allié (pas toi) avec un skin en favori équipé → onglet « Skin favori : … ».
    const want = wishlist();
    if (ally && !me && want.size) {
      liveLoadouts(s, inGame, id).then((all) => {
        const items = all[p.Subject] || {};
        const hits = cat.weapons.map((w) => (((items[w.id.toLowerCase()] || {}).Sockets || {})[SOCKET_SKIN] || {}).Item)
          .map((it) => it && cat.skin[it.ID]).filter((sk) => sk && want.has(sk.id)).map((sk) => sk.name);
        if (!hits.length) return;
        el.classList.add('tracked');
        el.insertBefore(h('div.trackhit', `${tr('Skin favori :')} ${hits.join(', ')}`), skins);
      }).catch(() => { /* loadouts pas encore prêts : réessayé à l'actualisation suivante */ });
    }
    statsFor(s, c, p.Subject, ph).then((x) => {
      // Acte pas encore lu en entier (Riot limite le débit) : « 45/138 parties », complété aux actualisations suivantes.
      if (!x.complete && x.total) progress.textContent = tr('{0}/{1} parties').replace('{0}', x.games).replace('{1}', x.total);
      kd.textContent = x.games ? x.kd.toFixed(2) : '—';
      kd.classList.toggle('win-t', x.games > 0 && x.kd >= 1.2);
      acs.textContent = x.games ? x.acs : '—';
      hs.textContent = x.games ? `${x.hs} %` : '—';
      last.replaceChildren(...(x.games ? x.last.map((r) => h('i.dot' + (r > 0 ? '.w' : r < 0 ? '.l' : ''))) : ['—']));
    }, () => { for (const v of [kd, acs, hs, last]) if (v.textContent === '…') v.textContent = '—'; });
    return el;
  };
  const allies = raw.filter((x) => x.ally), enemies = raw.filter((x) => !x.ally);
  return {
    // 5 s tant qu'un groupe n'a pas pu être lu (débit limité par Riot), sinon 30 s en partie.
    next,
    nodes: [
      h('div.hero', img(map.splash || map.image), h('div.over', h('div.name', map.name || 'Carte'),
        h('div.small', `${c.queueName(queueId)} · ${inGame ? 'en partie' : 'sélection d\'agents'}${onConsole ? ' · console' : ''}`))),
      h('p.small.muted', window.PC ? 'Clique sur un joueur pour voir ses skins, son nom pour ouvrir son tracker. K/D, ACS et HS % : ses 20 dernières parties compétitives de l\'acte.' : 'Touche un joueur pour voir ses skins, son nom pour ouvrir son tracker. K/D, ACS et HS % : ses 20 dernières parties compétitives de l\'acte.'),
      h('h2', 'Ton équipe'), h('div.list', allies.map(card)),
      enemies.length ? [h('h2', 'Adversaires'), h('div.list', enemies.map(card))] : null,
    ],
  };
}

// ---- Tracker : carrière d'un autre joueur, cherché par son Riot ID (Pseudo#TAG) ----
// Riot ID → puuid : api.account.riotgames.com/aliases/v1/aliases (jeton du compte connecté, sans Riot Client).
// Son casier est refusé par Riot (entitlements / playerloadout des autres = 403).
// Ouvre le Tracker sur ce joueur. Oublie la page gardée de l'onglet : sinon l'ancien joueur reste affiché pendant tout le chargement.
function openTracker(puuid, player) {
  localStorage.setItem('val-tracker', JSON.stringify({ puuid, player }));
  shownPages.delete(GAMES.find((g) => g.id === 'valorant').tabs.find((t) => t.id === 'tracker'));
  go('valorant', 'tracker');
}

async function renderTracker(ctx) {
  return withRiot(ctx, async (s) => {
    let target = null;
    try { target = JSON.parse(localStorage.getItem('val-tracker')); } catch { /* rien */ }
    const msg = h('p.small.muted', 'Joueurs de ta région seulement. Le casier d\'un autre joueur n\'est pas lisible : Riot le refuse (ses skins équipés se voient dans Tracker Live, en partie avec lui).');
    const input = h('input.search', { type: 'search', placeholder: 'Pseudo#TAG', value: target ? target.player : '' });
    const search = async () => {
      const [name, tag] = input.value.trim().split('#');
      if (!name || !tag) { msg.textContent = tr('Joueur introuvable. Écris son Riot ID complet : Pseudo#TAG.'); return; }
      msg.textContent = tr('Recherche…');
      try {
        const hits = await Riot.get(`https://api.account.riotgames.com/aliases/v1/aliases?gameName=${encodeURIComponent(name.trim())}&tagLine=${encodeURIComponent(tag.trim())}`);
        const hit = Array.isArray(hits) && hits[0];
        if (!hit || !hit.puuid) { msg.textContent = tr('Joueur introuvable. Écris son Riot ID complet : Pseudo#TAG.'); return; }
        openTracker(hit.puuid, `${hit.alias.game_name}#${hit.alias.tag_line}`);
      } catch (e) { msg.textContent = errorText(e); }
    };
    input.addEventListener('keydown', (e) => { if (e.key === 'Enter') search(); });
    const bar = [h('div.row', { style: { gap: '8px', marginBottom: '6px' } }, input, h('button.btn', { onclick: search }, 'Chercher')), msg];
    if (!target) return bar;
    // Erreur affichée sous la barre : sinon la page entière plante et on ne peut plus chercher un autre joueur.
    const body = await careerBody(s, target.puuid, ctx.force).catch((e) => h('div.error', errorText(e)));
    return [bar, window.PC ? null : h('h2', target.player), body];
  });
}

GAMES.push({
  id: 'valorant', name: 'Valorant', label: 'Valorant', zoom: 0.75,
  tabs: [
    { id: 'store', label: 'Boutique', icon: '\uE719', render: renderStore },
    { id: 'locker', label: 'Casier', icon: '\uE7B8', render: renderLocker },
    { id: 'career', label: 'Carrière', icon: '\uE9D2', render: renderCareer },
    { id: 'tracker', label: 'Tracker', icon: '\uE721', render: renderTracker },
    { id: 'live', label: 'Tracker Live', icon: '\uE7FC', render: renderLive },
    { id: 'cfg', label: 'Réglages', icon: '\uE713', render: () => renderGameCfg('valorant') },
    !window.PC && { id: 'sens', label: 'Sensi', render: () => renderSens('valorant') }, // PC : page Sensi à part
  ].filter(Boolean),
});
