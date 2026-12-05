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
const Riot = {
  s: null,

  /** Session valide ; `interactive` ouvre la page de connexion de Riot. Rejette « login » s'il faut se connecter. */
  async session(interactive = false) {
    if (this.s && this.s.exp > Date.now() + 60e3) return this.s;
    const t = await call('riotAuth', { interactive });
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
    return this.s;
  },

  async req(url, opts = {}) {
    const s = await this.session();
    return http(url, { ...opts, headers: { ...s.headers, ...(opts.headers || {}) } });
  },
  async get(url, opts) {
    return parseOk(await this.req(url, opts));
  },
  async logout() {
    this.s = null;
    await call('logout', { site: 'riotgames' });
  },
};

const needsLogin = (e) => e && (e.message === 'login' || e.message === 'cancel');

/** Page « connecte-toi » ; sinon la page demandée. */
async function withRiot(ctx, render) {
  try {
    const s = await Riot.session();
    if (ctx.live()) ctx.extra.prepend(h('button.chip', { onclick: () => accountSheet(s) }, s.player || 'Compte'));
    return await render(s);
  } catch (e) {
    if (!needsLogin(e)) throw e;
    return h('div.empty',
      h('div', { style: { fontSize: '40px' } }, '🔒'),
      h('p', 'Connecte ton compte Riot pour voir ta boutique, ton casier et ta carrière.'),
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

function accountSheet(s) {
  openSheet(
    h('h3', s.player || 'Compte Riot'),
    h('p.muted.small', 'Région : ' + s.pd.split('.')[1].toUpperCase()),
    h('button.btn.ghost', {
      onclick: async () => {
        await Riot.logout();
        closeSheet();
        refresh();
      },
    }, 'Se déconnecter'));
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
      const levels = s.levels || [], chromas = s.chromas || [];
      const skin = {
        id: s.uuid, name: s.displayName, weaponId: w.uuid, tierId: s.contentTierUuid, levels, chromas,
        image: s.displayIcon || (levels.find((l) => l.displayIcon) || {}).displayIcon || (chromas.find((c) => c.fullRender) || {}).fullRender,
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

function skinTile(cat, levelId, price, base, badge) {
  const skin = cat.level[(levelId || '').toLowerCase()];
  const tier = tierOf(cat, skin);
  return h('button.tile', {
    style: tier.color ? { boxShadow: `inset 0 -3px 0 ${tier.color}` } : null,
    onclick: () => skin && skinSheet(skin),
  },
  h('div.pic', img(skin && skin.levels[0] && skin.levels[0].displayIcon || skin && skin.image)),
  badge ? h('span.badge', badge) : null,
  h('div.meta',
    h('div.row', img(tier.icon, 'tiericon'), h('div.name.ellipsis.grow', skin ? skin.name : 'Skin inconnu')),
    price ? priceTag(price, base) : null));
}

// ---- Fiche d'un skin : niveaux, variantes, vidéos ----
function skinSheet(skin) {
  const levelName = (l, i) => {
    const effect = {
      VFX: 'effets visuels', Animation: 'animation', Finisher: 'finisher', SoundEffects: 'sons',
      KillCounter: 'compteur', KillBanner: 'bannière', InspectAndKill: 'inspection', Randomizer: 'aléatoire',
      TopFrag: 'top frag', AttackerDefenderSwap: 'selon le camp',
    }[(l.levelItem || '').split('::').pop()];
    return `Niveau ${i + 1}` + (effect ? ' · ' + effect : '');
  };
  const chromaName = (c) => {
    const n = c.displayName || '';
    const open = n.lastIndexOf('(');
    return open >= 0 && n.endsWith(')') ? n.slice(open + 1, -1).trim() : 'Base';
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
  openSheet(h('h3', skin.name), stage, bar, h('div', { style: { marginTop: '10px' } }, youtubeButton(yt)));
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
    const wallet = await Riot.get(`${s.pd}/store/v1/wallet/${s.puuid}`).catch(() => null);
    const now = Date.now();
    const cost = (c) => (c && c[V.vp]) || 0;
    const offerItem = (o) => ((o.Rewards && o.Rewards[0]) || {}).ItemID || o.OfferID;
    const out = [];
    // Porte-monnaie en tête de page : l'en-tête n'a pas la place à côté du compte et du zoom.
    if (wallet && wallet.Balances) {
      out.push(h('div.row', { style: { marginTop: '6px' } },
        h('span.chip', img(currencyIcon(V.vp)), fmt(wallet.Balances[V.vp])),
        h('span.chip', img(currencyIcon(V.rad)), fmt(wallet.Balances[V.rad])),
        h('span.chip', img(currencyIcon(V.kc)), fmt(wallet.Balances[V.kc]))));
    }

    const panel = store.SkinsPanelLayout || {};
    const daily = (panel.SingleItemStoreOffers || []).map((o) => [offerItem(o), cost(o.Cost)]);
    if (!daily.length) for (const id of panel.SingleItemOffers || []) daily.push([id, 0]);
    out.push(h('h2', 'Offres du jour', h('span.muted', 'fin dans ', countdown(now + Math.max(60, panel.SingleItemOffersRemainingDurationInSeconds || 0) * 1000))),
      h('div.grid', daily.map(([id, price]) => skinTile(cat, id, price))));

    const featured = store.FeaturedBundle || {};
    const bundles = featured.Bundles && featured.Bundles.length ? featured.Bundles : featured.Bundle ? [featured.Bundle] : [];
    const packs = h('div.packs');
    if (bundles.length) out.push(h('h2', 'Packs'), packs);
    for (const b of bundles) {
      // Deux essais : un échec passager de valorant-api donnait « Pack » sans image.
      const info = await vapi(`/v1/bundles/${b.DataAssetID}?language=${V.lang}`)
        .catch(() => vapi(`/v1/bundles/${b.DataAssetID}?language=${V.lang}`)).catch(() => ({}));
      if (!info.displayIcon) info.displayIcon = `https://media.valorant-api.com/bundles/${b.DataAssetID}/displayicon.png`;
      const seconds = b.DurationRemainingInSeconds > 0 ? b.DurationRemainingInSeconds : featured.BundleRemainingDurationInSeconds;
      const price = cost(b.TotalDiscountedCost) || cost(b.TotalBaseCost);
      packs.append(h('button.hero', { style: { textAlign: 'left' }, onclick: () => bundleSheet(cat, info, b.Items || []) },
        img(info.displayIcon || info.displayIcon2),
        h('div.over',
          h('div.name', info.displayName || 'Pack'),
          h('div.row.small', priceTag(price, cost(b.TotalBaseCost)), h('span.muted', 'fin dans ', countdown(now + (seconds || 0) * 1000))))));
    }

    const bonus = store.BonusStore;
    if (bonus && bonus.BonusStoreOffers) {
      out.push(h('h2', 'Marché nocturne', h('span.muted', 'fin dans ', countdown(now + (bonus.BonusStoreRemainingDurationInSeconds || 0) * 1000))),
        h('div.grid', bonus.BonusStoreOffers.map((o) =>
          skinTile(cat, offerItem(o.Offer || {}), cost(o.DiscountCosts), cost((o.Offer || {}).Cost), `-${o.DiscountPercent}%`))));
    }
    return out;
  });
}

async function bundleSheet(cat, info, items) {
  const body = openSheet(h('h3', info.displayName || 'Pack'), img(info.displayIcon), spinner());
  const kinds = V_KINDS;
  const tiles = await Promise.all(items.map(async (i) => {
    const item = i.Item || {};
    const price = i.DiscountedPrice || i.BasePrice || 0;
    if ((item.ItemTypeID || '').toLowerCase() === V.skinLevelType) return [1, price, skinTile(cat, item.ItemID, price)];
    const [kind, path, field] = kinds[(item.ItemTypeID || '').toLowerCase()] || ['Objet', '', ''];
    let name = kind, pic = null;
    if (path) {
      try {
        const d = await vapi(`/v1/${path}/${item.ItemID}?language=${V.lang}`);
        name = d.titleText || d.displayName || kind;
        pic = field ? d[field] || d.displayIcon : null;
      } catch { /* nom générique */ }
    }
    return [0, price, h('div.tile', h('div.pic', img(pic)), h('div.meta', h('div.name', name), h('div.sub', kind)))];
  }));
  tiles.sort((a, b) => b[0] - a[0] || b[1] - a[1]);
  body.lastChild.replaceWith(h('div.grid', { style: { marginTop: '12px' } }, tiles.map((t) => t[2])));
}

// ======================= Casier =======================
async function renderLocker(ctx) {
  return withRiot(ctx, async (s) => {
    const cat = await vCatalog();
    const owned = async (type) => new Set(((await Riot.get(`${s.pd}/store/v1/entitlements/${s.puuid}/${type}`)).Entitlements || [])
      .map((e) => (e.ItemID || '').toLowerCase()));
    const [levels, chromas] = await Promise.all([owned(V.skinLevelType), owned(V.chromaType)]);
    let loadout = null;
    for (const v of ['v3', 'v2']) {
      loadout = await Riot.get(`${s.pd}/personalization/${v}/players/${s.puuid}/playerloadout`).catch(() => null);
      if (loadout) break;
    }
    const equipped = {};
    for (const g of (loadout && loadout.Guns) || []) equipped[(g.ID || '').toLowerCase()] = g;
    const card = loadout && loadout.Identity && loadout.Identity.PlayerCardID;
    const cardInfo = card ? await vapi(`/v1/playercards/${card}`).catch(() => null) : null;

    const ownedSkins = Object.values(cat.skin).filter((sk) => sk.levels.some((l) => levels.has(l.uuid.toLowerCase())));
    const out = [];
    if (cardInfo) out.push(h('div.hero', img(cardInfo.wideArt), h('div.over', h('div.name', s.player))));
    out.push(h('h2', 'Équipement', h('span.muted', `${ownedSkins.length} skins possédés`)));
    out.push(h('div.grid', cat.weapons.map((w) => {
      const e = equipped[w.id.toLowerCase()];
      const skin = e && cat.skin[e.SkinID];
      const pic = (e && cat.chroma[(e.ChromaID || '').toLowerCase()]) || (skin && skin.tierId ? skin.image : w.image);
      const color = skin && tierOf(cat, skin).color;
      return h('button.tile', { style: color ? { boxShadow: `inset 0 -3px 0 ${color}` } : null, onclick: () => weaponSheet(cat, w, ownedSkins, chromas, e) },
        h('div.pic', img(pic)),
        h('div.meta', h('div.name.ellipsis', skin && skin.tierId ? skin.name : w.name), h('div.sub', w.name)));
    })));
    const cosmetics = await lockerCosmetics(s, loadout, owned).catch(() => []);
    if (cosmetics.length) {
      out.push(h('h2', 'Cosmétiques'), h('div.grid', cosmetics.map((c) => {
        const first = c.items[0];
        return h('button.tile', { onclick: () => cosmeticSheet(c) },
          h('div.pic', first.image ? img(first.image) : h('b', { style: { padding: '0 10px', textAlign: 'center' } }, first.name)),
          first.on ? h('span.badge', 'Équipé') : null,
          h('div.meta', h('div.name.ellipsis', c.label), h('div.sub', `${c.items.length} possédés`)));
      })));
    }
    return out;
  });
}

// Cartes, tags, titres, porte-bonheurs, flex possédés ; les objets équipés d'abord.
const COSMETICS = [
  ['3f296c07-64c3-494c-923b-fe692a4fa1bd', 'Cartes de joueur', 'playercards', (d) => d.largeArt || d.displayIcon],
  ['d5f120f8-ff8c-4aac-92ea-f2b5acbe9475', 'Tags', 'sprays', (d) => d.fullTransparentIcon || d.displayIcon],
  ['de7caa6b-adf7-4588-bbd1-143831e786c6', 'Titres', 'playertitles', null],
  ['dd3bf334-87f3-40bd-b043-682a57a8dc3a', 'Porte-bonheurs', 'buddies', (d) => d.displayIcon],
  ['03a572de-4234-31ed-d344-ababa488f981', 'Flex', 'flex', (d) => d.displayIcon],
];
async function lockerCosmetics(s, loadout, owned) {
  const lo = loadout || {};
  const ident = lo.Identity || {};
  const equipped = new Set([ident.PlayerCardID, ident.PlayerTitleID,
    ...(lo.ActiveExpressions || []).map((x) => x.AssetID),
    ...((lo.Sprays && lo.Sprays.SpraySelections) || []).map((x) => x.SprayID),
    ...(lo.Guns || []).flatMap((g) => [g.CharmID, g.CharmLevelID])].filter(Boolean).map((x) => x.toLowerCase()));
  const groups = await Promise.all(COSMETICS.map(async ([type, label, path, pic]) => {
    const [mine, list] = await Promise.all([owned(type).catch(() => new Set()), vapiCached(`val-${path}.json`, `/v1/${path}?language=${V.lang}`).catch(() => [])]);
    if (!mine.size) return null;
    const items = [];
    for (const d of list) {
      // Porte-bonheurs : Riot donne l'id du niveau, valorant-api le range sous le porte-bonheur.
      const ids = [d.uuid, ...(d.levels || []).map((l) => l.uuid)].map((x) => x.toLowerCase());
      if (!ids.some((x) => mine.has(x))) continue;
      const name = d.titleText || d.displayName;
      if (!name) continue;
      items.push({ name, image: pic ? pic(d) : null, on: ids.some((x) => equipped.has(x)) });
    }
    items.sort((a, b) => b.on - a.on || a.name.localeCompare(b.name));
    return items.length ? { label, items, text: !pic } : null;
  }));
  return groups.filter(Boolean);
}

function cosmeticSheet(c) {
  openSheet(h('h3', c.label), c.text
    ? h('div.chips', { style: { gap: '6px' } }, c.items.map((i) => h('span', { style: { fontSize: '13px', padding: '4px 10px', outline: i.on ? '2px solid var(--accent)' : null } }, i.name)))
    : h('div.grid3', c.items.map((i) => h('div.tile', h('div.pic', img(i.image)), i.on ? h('span.badge', 'Équipé') : null,
      h('div.meta', h('div.name.ellipsis', { style: { fontSize: '12px' } }, i.name))))));
}

function weaponSheet(cat, weapon, ownedSkins, chromas, equipped) {
  const mine = ownedSkins.filter((s) => s.weaponId === weapon.id)
    .sort((a, b) => (tierOf(cat, b).rank || 0) - (tierOf(cat, a).rank || 0) || a.name.localeCompare(b.name));
  const tiles = mine.map((sk) => {
    const tier = tierOf(cat, sk);
    const chromaCount = 1 + sk.chromas.slice(1).filter((c) => chromas.has(c.uuid.toLowerCase())).length;
    const on = equipped && equipped.SkinID === sk.id;
    return h('button.tile', { style: tier.color ? { boxShadow: `inset 0 -3px 0 ${tier.color}` } : null, onclick: () => skinSheet(sk) },
      h('div.pic', img(sk.image)), on ? h('span.badge', 'Équipé') : null,
      h('div.meta', h('div.name.ellipsis', sk.name),
        h('div.sub', sk.chromas.length > 1 ? `${chromaCount}/${sk.chromas.length} variantes` : '')));
  });
  openSheet(h('h3', weapon.name), tiles.length ? h('div.grid', tiles) : h('p.muted', 'Seulement le skin standard.'));
}

// ======================= Carrière =======================
let cCat = null;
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
  for (const m of maps) if (m.mapUrl) c.map[m.mapUrl] = { name: m.displayName, image: m.listViewIcon || m.splash };
  for (const a of agents) {
    c.agent[a.uuid.toLowerCase()] = { name: a.displayName, icon: a.displayIconSmall || a.displayIcon };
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
    result, ours, enemy: dm ? null : enemy, placement, players: players.length,
    kills: st.kills || 0, deaths: st.deaths || 0, assists: st.assists || 0,
    acs: Math.round((st.score || 0) / rounds), adr: Math.round(damage / rounds),
    hs: head + body + legs ? Math.round(100 * head / (head + body + legs)) : 0, rr: null,
  };
}

async function renderCareer(ctx) {
  return withRiot(ctx, async (s) => {
    const c = await careerCatalog();
    // PC ou console : même compte, historique et rangs séparés chez Riot (choisis par l'en-tête de plateforme).
    const onConsole = localStorage.getItem('val-platform') === 'console';
    const ph = onConsole ? { headers: { 'X-Riot-ClientPlatform': V.console } } : {};
    V.careerHeaders = ph.headers || {};
    const file = `val-career-${s.puuid}${onConsole ? '-console' : ''}.json`;
    const saved = (await readJson(file)) || { matches: [] };
    const known = Object.fromEntries(saved.matches.map((m) => [m.id, m]));

    const mmr = await Riot.get(`${s.pd}/mmr/v1/players/${s.puuid}`, ph);
    const rank = rankInfo(mmr, c);
    const [xp, mastery] = await Promise.all([
      Riot.get(`${s.pd}/account-xp/v1/players/${s.puuid}`).catch(() => null),
      Riot.get(`${s.pd}/bloomline/v0/players/${s.puuid}`).catch(() => null),
    ]);
    const level = xp && xp.Progress ? xp.Progress.Level : 0;

    const loadMatches = async (startIndex) => {
      const hist = await Riot.get(`${s.pd}/match-history/v1/history/${s.puuid}?startIndex=${startIndex}&endIndex=${startIndex + 20}`, ph);
      const compStart = saved.matches.filter((m) => /competitive/.test(m.queue)).length * (startIndex ? 1 : 0);
      const updates = await Riot.get(`${s.pd}/mmr/v1/players/${s.puuid}/competitiveupdates?startIndex=${compStart}&endIndex=${compStart + 20}${onConsole ? '' : '&queue=competitive'}`, ph).catch(() => null);
      const rr = {};
      for (const u of (updates && updates.Matches) || []) if (u.TierAfterUpdate > 0) rr[u.MatchID] = u.RankedRatingEarned;
      const todo = (hist.History || []).map((x) => x.MatchID).filter((id) => !known[id]);
      let limited = false;
      // 4 à la fois ; Riot limite le débit : on s'arrête au premier 429.
      const worker = async () => {
        while (todo.length && !limited) {
          const id = todo.shift();
          const r = await Riot.req(`${s.pd}/match-details/v1/matches/${id}`, ph).catch(() => null);
          if (!r) continue;
          if (r.status === 429) { limited = true; break; }
          if (r.status !== 200) continue;
          writeFile(`val-match-${id}.json`, r.text); // détail manche par manche, sans redemander à Riot
          const m = parseMatch(JSON.parse(r.text), s.puuid, c);
          if (m) known[id] = m;
        }
      };
      await Promise.all([worker(), worker(), worker(), worker()]);
      for (const [id, earned] of Object.entries(rr)) if (known[id] && known[id].rr == null) known[id].rr = earned;
      saved.matches = Object.values(known).sort((a, b) => b.start - a.start).slice(0, 100);
      saved.total = Math.max(hist.Total || 0, saved.matches.length);
      await writeJson(file, saved);
      return limited;
    };
    const limited = await loadMatches(0);

    const cur = c.tier(c.currentAct, rank.tier);
    const peak = c.tier(rank.peak.season, rank.peak.tier);
    const platform = (value, label) => h('button' + (onConsole === (value === 'console') ? '.on' : ''), {
      onclick: () => { localStorage.setItem('val-platform', value); refresh(); },
    }, label);
    const out = [
      h('div.seg', { style: { marginBottom: '10px' } }, platform('pc', 'PC'), platform('console', 'Console')),
      h('div.card.pad',
        h('div.rank', img(cur.icon),
          h('div.grow',
            h('div', { style: { fontSize: '20px', fontWeight: 750, color: cur.color || 'inherit' } }, cur.name),
            rank.tier >= 3 ? h('div', h('div.small.muted', `${rank.rr} RR`), h('div.bar', h('div', { style: { width: Math.min(100, rank.rr) + '%' } }))) : null,
            h('div.small.muted', c.currentAct ? c.act(c.currentAct) : ''))),
        h('div.grid', { style: { marginTop: '12px' } },
          h('div.stat', h('div.k', 'Pic'), h('div.row', img(peak.icon, 'mini'), h('div.v', { style: { fontSize: '15px' } }, rank.peak.tier ? peak.name : '—'))),
          h('div.stat', h('div.k', 'Niveau'), h('div.v', level || '—')),
          h('div.stat', h('div.k', 'Victoires (acte)'), h('div.v', rank.info.NumberOfWinsWithPlacements || rank.info.NumberOfWins || 0)),
          h('div.stat', h('div.k', 'Parties (acte)'), h('div.v', rank.info.NumberOfGames || 0)))),
    ];
    // Rang de chaque acte joué, du plus récent au plus ancien.
    // Maîtrise des agents (bloomline : BonsaiID = id de l'agent, Flourish.LongLevel = niveau de maîtrise).
    const masteries = ((mastery && mastery.Bonsais) || [])
      .map((b) => ({ agent: c.agent[(b.BonsaiID || '').toLowerCase()], level: (b.Flourish || {}).LongLevel || 0, points: (b.Flourish || {}).Points || 0 }))
      .filter((m) => m.agent && m.level > 0).sort((a, b) => b.level - a.level || b.points - a.points);
    if (masteries.length) {
      out.push(h('h2', 'Maîtrise des agents'), h('div.mastery', masteries.map((m) => h('div.stat',
        img(m.agent.icon), h('div.grow', h('b.ellipsis', { style: { display: 'block' } }, m.agent.name),
          h('div.k', `Maîtrise ${m.level}`), m.points ? h('div.k', `${fmt(m.points)} pts`) : null)))));
    }
    const seasons = compSeasons(mmr);
    const acts = Object.entries(seasons).map(([k, v]) => ({ id: v.SeasonID || k, ...v }))
      .filter((a) => a.NumberOfGames > 0 || a.CompetitiveTier > 0)
      .sort((a, b) => ((c.season[b.id] || {}).start || 0) - ((c.season[a.id] || {}).start || 0));
    if (acts.length) {
      out.push(h('h2', 'Rang par acte'), h('div.acts', acts.map((a) => {
        const t = c.tier(a.id, a.CompetitiveTier || 0);
        return h('div.stat.center', img(t.icon, 'act'), h('div.small', { style: { color: t.color || 'inherit', fontWeight: 650 } }, t.name),
          h('div.k', c.act(a.id)), h('div.k', `${a.NumberOfWinsWithPlacements || a.NumberOfWins || 0} V · ${a.NumberOfGames} parties`));
      })));
    }
    if (limited) out.push(h('div.error', 'Riot limite le nombre de demandes : le reste de l\'historique sera lu au prochain ↻.'));

    const list = h('div.list');
    const fill = () => list.replaceChildren(...saved.matches.map((m) => matchRow(m, c, s.puuid)));
    fill();
    out.push(h('h2', 'Dernières parties', h('span.muted', `${saved.matches.length}/${saved.total || saved.matches.length}`)), list);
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
  });
}

function matchRow(m, c, puuid) {
  const agent = c.agent[m.agentId] || {};
  const map = c.map[m.mapId] || {};
  const cls = m.result > 0 ? '.win' : m.result < 0 ? '.loss' : '';
  return h('button.match' + cls, { style: { width: '100%', textAlign: 'left' }, onclick: () => matchSheet(m.id, puuid) },
    img(agent.icon, 'agent'),
    h('div.grow',
      h('div.row', h('span.score', m.enemy == null ? `#${m.placement}` : `${m.ours}-${m.enemy}`),
        h('span.ellipsis', map.name || ''), m.rr != null ? h('span.small' + (m.rr >= 0 ? '.win-t' : '.loss-t'), `${m.rr >= 0 ? '+' : ''}${m.rr} RR`) : null),
      h('div.small.muted.ellipsis', `${c.queueName(m.queue)} · ${new Date(m.start).toLocaleDateString(LOCALE, { day: 'numeric', month: 'short' })}`)),
    h('div.small', { style: { textAlign: 'right' } },
      h('div', h('b', `${m.kills}/${m.deaths}/${m.assists}`)),
      h('div.muted', `ACS ${m.acs} · HS ${m.hs}%`)));
}

// ======================= Partie en cours =======================
const liveRanks = {};
async function renderLive(ctx) {
  return withRiot(ctx, async (s) => {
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
      return h('div.empty', h('div', { style: { fontSize: '40px' } }, '🎮'),
        h('p', 'Tu n\'es ni en sélection d\'agents ni en partie.'),
        h('button.btn.ghost', { onclick: () => refresh(true) }, 'Actualiser'));
    }
    const match = await Riot.get(`${s.glz}/${inGame ? 'core-game' : 'pregame'}/v1/matches/${id}`);
    const raw = inGame
      ? (() => {
        const ps = match.Players || [];
        const myTeam = (ps.find((p) => p.Subject === s.puuid) || {}).TeamID;
        return ps.map((p) => ({ p, ally: p.TeamID === myTeam }));
      })()
      : ((match.AllyTeam || {}).Players || []).map((p) => ({ p, ally: true }));
    const ids = raw.map((x) => x.p.Subject);
    const names = {};
    try {
      for (const n of await Riot.get(`${s.pd}/name-service/v2/players`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(ids) })) {
        if (n.GameName) names[n.Subject] = n.TagLine ? `${n.GameName}#${n.TagLine}` : n.GameName;
      }
    } catch { /* noms facultatifs */ }
    // Rangs : 3 demandes à la fois, gardés 10 min.
    const queue = [...ids];
    const rankWorker = async () => {
      while (queue.length) {
        const p = queue.shift();
        if (liveRanks[p] && Date.now() - liveRanks[p].at < 600e3) continue;
        const mmr = await Riot.get(`${s.pd}/mmr/v1/players/${p}`).catch(() => null);
        if (mmr) liveRanks[p] = { at: Date.now(), ...rankInfo(mmr, c) };
      }
    };
    await Promise.all([rankWorker(), rankWorker(), rankWorker()]);

    const map = c.map[match.MapID] || {};
    const queueId = inGame ? (match.MatchmakingData || {}).QueueID : match.QueueID;
    const row = ({ p }) => {
      const me = p.Subject === s.puuid;
      const ident = p.PlayerIdentity || {};
      const rk = liveRanks[p.Subject];
      const t = c.tier(c.currentAct, rk ? rk.tier : 0);
      const agent = c.agent[(p.CharacterID || '').toLowerCase()] || {};
      const name = ident.Incognito && !me ? 'Joueur caché' : names[p.Subject] || '…';
      return h('div.player' + (me ? '.me' : ''),
        img(agent.icon, 'agent'),
        h('div.grow',
          h('div.ellipsis', { style: { fontWeight: 650 } }, name),
          h('div.small.muted', [agent.name || 'Agent', ident.HideAccountLevel && !me ? null : `niv. ${ident.AccountLevel || 0}`].filter(Boolean).join(' · '))),
        h('div', { style: { textAlign: 'right' } },
          h('div.row', { style: { justifyContent: 'flex-end' } }, img(t.icon, 'tier')),
          h('div.small', { style: { color: t.color || 'inherit' } }, t.name + (rk && rk.tier >= 24 ? ` · ${rk.rr} RR` : ''))));
    };
    const allies = raw.filter((x) => x.ally), enemies = raw.filter((x) => !x.ally);
    return [
      h('div.hero', img(map.image), h('div.over', h('div.name', map.name || 'Carte'),
        h('div.small', `${c.queueName(queueId)} · ${inGame ? 'en partie' : 'sélection d\'agents'}`))),
      h('h2', 'Ton équipe'), h('div.list', allies.map(row)),
      enemies.length ? [h('h2', 'Adversaires'), h('div.list', enemies.map(row))] : null,
    ];
  });
}

GAMES.push({
  id: 'valorant', name: 'Valorant', label: 'Valorant', zoom: 0.75,
  tabs: [
    { id: 'store', label: 'Boutique', render: renderStore },
    { id: 'locker', label: 'Casier', render: renderLocker },
    { id: 'career', label: 'Carrière', render: renderCareer },
    { id: 'live', label: 'En partie', render: renderLive },
  ],
});
