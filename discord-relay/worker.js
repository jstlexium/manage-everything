// Relais Discord de Track Anything (Cloudflare Worker).
// Le token du bot reste ici (secret DISCORD_TOKEN) : il ne doit jamais être dans l'app distribuée.
//
// POST /link   { discordId }            → le bot envoie en MP un code à 6 chiffres (1 demande / 2 min par ID)
// POST /verify { discordId, code }       → { token } si le code est bon (valable l'heure en cours et la précédente)
// POST /notify { discordId, token, player, levelIds[] } → MP « favori en boutique » (Valorant)
// POST /notify { discordId, token, game: 'fortnite', cosmeticIds[] } → MP « favori en boutique » (Fortnite)
//
// Le token de liaison = HMAC(LINK_SECRET, id) : seul le propriétaire du compte Discord (qui a reçu le code)
// peut l'obtenir, donc personne ne peut faire écrire le bot à quelqu'un d'autre.
// Le texte du MP vient de valorant-api / fortnite-api (noms des cosmétiques), jamais du client.
//
// POST /ping  { id, v, p }   → présence anonyme (id = UUID tiré au hasard par l'app, v = version, p = pc/android/ios).
//                              Ni IP, ni compte, ni pseudo gardés. Désactivable dans les Réglages de l'app.
// GET  /stats?key=STATS_KEY  → utilisateurs actifs (maintenant, 24 h, 7 j, 30 j) par plateforme et version.

const API = 'https://discord.com/api/v10';
const UA = 'DiscordBot (https://github.com/jstlexium/track-anything, 1.0)';

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname === '/stats' || url.pathname === '/ping') {
      // Toutes les présences dans un seul Durable Object (SQLite) : KV gratuit = 1 000 écritures / jour, trop peu.
      if (url.pathname === '/stats' && !(env.STATS_KEY && url.searchParams.get('key') === env.STATS_KEY)) return json({ error: 'clé' }, 403);
      return env.PRESENCE.get(env.PRESENCE.idFromName('all')).fetch(request);
    }
    if (request.method !== 'POST') return json({ error: 'POST seulement' }, 405);
    let body;
    try { body = await request.json(); } catch { return json({ error: 'JSON invalide' }, 400); }
    const id = String(body.discordId || '');
    if (!/^\d{17,20}$/.test(id)) return json({ error: 'ID Discord invalide' }, 400);
    const path = new URL(request.url).pathname;
    try {
      if (path === '/link') return await link(env, id);
      if (path === '/verify') return await verify(env, id, String(body.code || ''));
      if (path === '/notify') return await notify(env, id, body);
      return json({ error: 'inconnu' }, 404);
    } catch (e) {
      return json({ error: String(e.message || e) }, 502);
    }
  },
  // Cron (wrangler.toml, toutes les 2 h) : rappel /bump Disboard au rôle 🌷・Notif Bump dans 🌍・Bump.
  // shortcut: horaire fixe, pas calé sur le dernier /bump réel ; lire les messages de DISBOARD si ça décale trop.
  async scheduled(_event, env) {
    const res = await fetch(`${API}/channels/${BUMP_CHANNEL}/messages`, {
      method: 'POST',
      headers: { Authorization: `Bot ${env.DISCORD_TOKEN}`, 'Content-Type': 'application/json', 'User-Agent': UA },
      body: JSON.stringify({
        content: `<@&${BUMP_ROLE}> ⏰ C'est l'heure de bump ! Tape \`/bump\` (DISBOARD) 🌷`,
        allowed_mentions: { roles: [BUMP_ROLE] },
      }),
    });
    if (!res.ok) throw new Error(`bump ${res.status} ${await res.text()}`);
  },
};

// Présences : une ligne par installation (dernier ping), effacée après 30 jours sans nouvelles.
export class Presence {
  constructor(ctx) {
    this.sql = ctx.storage.sql;
    this.sql.exec('CREATE TABLE IF NOT EXISTS seen (id TEXT PRIMARY KEY, t INTEGER, v TEXT, p TEXT)');
  }

  async fetch(request) {
    const now = Date.now();
    if (new URL(request.url).pathname === '/ping') {
      if (request.method !== 'POST') return json({ error: 'POST seulement' }, 405);
      let b;
      try { b = await request.json(); } catch { return json({ error: 'JSON invalide' }, 400); }
      const id = String(b.id || '').toLowerCase();
      if (!/^[0-9a-f-]{36}$/.test(id)) return json({ error: 'id' }, 400);
      const p = ['pc', 'android', 'ios'].includes(b.p) ? b.p : '?';
      const v = /^[\w.+-]{1,32}$/.test(String(b.v || '')) ? String(b.v) : '?';
      this.sql.exec('INSERT OR REPLACE INTO seen VALUES (?, ?, ?, ?)', id, now, v, p);
      return json({ ok: true });
    }
    this.sql.exec('DELETE FROM seen WHERE t < ?', now - 30 * 864e5);
    // L'app pingue toutes les 10 min : vu depuis moins de 15 min = app ouverte (ou dans la zone de notification).
    const count = (ms) => this.sql.exec('SELECT COUNT(*) AS n FROM seen WHERE t >= ?', now - ms).one().n;
    const by = (col, ms) => Object.fromEntries(this.sql.exec(
      `SELECT ${col} AS k, COUNT(*) AS n FROM seen WHERE t >= ? GROUP BY ${col} ORDER BY n DESC`, now - ms).toArray().map((r) => [r.k, r.n]));
    return json({
      maintenant: count(15 * 6e4), '24h': count(864e5), '7j': count(7 * 864e5), '30j': count(30 * 864e5),
      maintenantParPlateforme: by('p', 15 * 6e4), '7jParPlateforme': by('p', 7 * 864e5), '7jParVersion': by('v', 7 * 864e5),
    });
  }
}

const BUMP_CHANNEL = '1579098284012863518';
const BUMP_ROLE = '1579097185277186118';

async function link(env, id) {
  const key = `link:${id}`;
  if (await env.LIMITS.get(key)) return json({ error: 'Attends 2 minutes avant de redemander un code.' }, 429);
  await env.LIMITS.put(key, '1', { expirationTtl: 120 });
  const code = await codeFor(env, id, hour());
  await dm(env, id, { content: `Ton code Track Anything : **${code}**\nTape-le dans Paramètres → Discord. Si tu n'as rien demandé, ignore ce message.` });
  return json({ ok: true });
}

async function verify(env, id, code) {
  // 5 essais par heure et par ID : sinon le code à 6 chiffres se devinerait.
  const key = `try:${id}`;
  const tries = Number(await env.LIMITS.get(key)) || 0;
  if (tries >= 5) return json({ error: 'Trop d\'essais : réessaie dans une heure.' }, 429);
  await env.LIMITS.put(key, String(tries + 1), { expirationTtl: 3600 });
  const h = hour();
  if (code !== await codeFor(env, id, h) && code !== await codeFor(env, id, h - 1)) return json({ error: 'Code incorrect ou expiré.' }, 403);
  return json({ token: await hmac(env, `tok:${id}`) });
}

async function notify(env, id, body) {
  if (String(body.token || '') !== await hmac(env, `tok:${id}`)) return json({ error: 'Compte Discord pas lié.' }, 403);
  if (body.game === 'fortnite') return notifyFortnite(env, id, body);
  const levels = (Array.isArray(body.levelIds) ? body.levelIds : []).map(String).filter((x) => /^[0-9a-f-]{36}$/i.test(x)).slice(0, 8);
  if (!levels.length) return json({ error: 'Aucun skin.' }, 400);
  const skins = (await Promise.all(levels.map((l) => fetch(`https://valorant-api.com/v1/weapons/skinlevels/${l}?language=fr-FR`)
    .then((r) => (r.ok ? r.json() : null)).then((x) => x && x.data).catch(() => null)))).filter(Boolean);
  if (!skins.length) return json({ error: 'Skins inconnus.' }, 400);
  // Pseudo Riot : affiché seulement s'il ressemble à un Riot ID (texte court, sans mise en forme Discord).
  const player = /^[^@#*_`~|<>]{1,16}(#[A-Za-z0-9]{2,5})?$/.test(String(body.player || '')) ? String(body.player) : '';
  await dm(env, id, {
    content: `⭐ **Un de tes favoris est dans ta boutique Valorant**${player ? ` (${player})` : ''}`,
    embeds: skins.map((s) => ({ title: s.displayName, color: 0xf5d27a, thumbnail: s.displayIcon ? { url: s.displayIcon } : undefined })),
  });
  return json({ ok: true });
}

// Boutique Fortnite commune à tous : pas de pseudo, juste les cosmétiques trackés (« CID_… », « Character_… »).
async function notifyFortnite(env, id, body) {
  const ids = (Array.isArray(body.cosmeticIds) ? body.cosmeticIds : []).map(String).filter((x) => /^[A-Za-z0-9_-]{3,80}$/.test(x)).slice(0, 8);
  if (!ids.length) return json({ error: 'Aucun cosmétique.' }, 400);
  const items = (await Promise.all(ids.map((c) => fetch(`https://fortnite-api.com/v2/cosmetics/br/${c}?language=fr`)
    .then((r) => (r.ok ? r.json() : null)).then((x) => x && x.data).catch(() => null)))).filter(Boolean);
  if (!items.length) return json({ error: 'Cosmétiques inconnus.' }, 400);
  await dm(env, id, {
    content: '⭐ **Un de tes favoris est dans la boutique Fortnite**',
    embeds: items.map((c) => {
      const icon = (c.images || {}).smallIcon || (c.images || {}).icon;
      return { title: c.name, description: (c.type || {}).displayValue || undefined, color: 0xf5d27a, thumbnail: icon ? { url: icon } : undefined };
    }),
  });
  return json({ ok: true });
}

async function dm(env, id, message) {
  const headers = { Authorization: `Bot ${env.DISCORD_TOKEN}`, 'Content-Type': 'application/json', 'User-Agent': UA };
  const ch = await fetch(`${API}/users/@me/channels`, { method: 'POST', headers, body: JSON.stringify({ recipient_id: id }) });
  if (!ch.ok) throw new Error(`Discord ${ch.status}`);
  const { id: channel } = await ch.json();
  const r = await fetch(`${API}/channels/${channel}/messages`, { method: 'POST', headers, body: JSON.stringify(message) });
  // 50007 : MP fermés (paramètres de confidentialité) ou pas sur le serveur du bot.
  if (!r.ok) throw new Error(r.status === 403 ? 'MP refusé : rejoins le serveur Discord et autorise les MP de ses membres.' : `Discord ${r.status}`);
}

const hour = () => Math.floor(Date.now() / 3600000);

async function codeFor(env, id, h) {
  const n = parseInt((await hmac(env, `code:${id}:${h}`)).slice(0, 8), 16) % 1000000;
  return String(n).padStart(6, '0');
}

async function hmac(env, text) {
  const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(env.LINK_SECRET), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  const sig = await crypto.subtle.sign('HMAC', key, new TextEncoder().encode(text));
  return [...new Uint8Array(sig)].map((b) => b.toString(16).padStart(2, '0')).join('');
}

const json = (data, status = 200) => new Response(JSON.stringify(data), { status, headers: { 'Content-Type': 'application/json' } });
