// node test.mjs : teste worker.js avec un faux KV et un faux fetch (Discord + valorant-api).
import assert from 'node:assert';
const worker = (await import('./worker.js')).default;

const kv = new Map();
const env = { DISCORD_TOKEN: 'x', LINK_SECRET: 'secret', LIMITS: { get: async (k) => kv.get(k) ?? null, put: async (k, v) => kv.set(k, v) } };
const sent = [];
globalThis.fetch = async (url, init) => {
  url = String(url);
  if (url.endsWith('/users/@me/channels')) return new Response(JSON.stringify({ id: '42' }));
  if (url.includes('/channels/42/messages')) { sent.push(JSON.parse(init.body)); return new Response('{}'); }
  if (url.includes('/cosmetics/br/')) return new Response(JSON.stringify({ data: { name: 'Écumeuse renégate', type: { displayValue: 'Tenue' }, images: { smallIcon: 'https://x/f.png' } } }));
  if (url.includes('skinlevels/')) return new Response(JSON.stringify({ data: { displayName: 'Vandal Prime', displayIcon: 'https://x/i.png' } }));
  throw new Error('fetch inattendu ' + url);
};
const call = async (path, body) => { const r = await worker.fetch(new Request('https://w' + path, { method: 'POST', body: JSON.stringify(body) }), env); return [r.status, await r.json()]; };
const ID = '123456789012345678';

assert.equal((await call('/link', { discordId: 'abc' }))[0], 400);
assert.deepEqual(await call('/link', { discordId: ID }), [200, { ok: true }]);
const code = sent.at(-1).content.match(/\*\*(\d{6})\*\*/)[1];
assert.equal((await call('/link', { discordId: ID }))[0], 429, 'limite 2 min');
assert.equal((await call('/verify', { discordId: ID, code: '000000' === code ? '111111' : '000000' }))[0], 403);
const [s, { token }] = await call('/verify', { discordId: ID, code });
assert.equal(s, 200);
assert.equal((await call('/notify', { discordId: ID, token: 'faux', levelIds: ['e8df3725-40de-b8ec-77bd-62a989685a85'] }))[0], 403);
assert.equal((await call('/notify', { discordId: ID, token, levelIds: ['pas-un-uuid'] }))[0], 400);
assert.deepEqual(await call('/notify', { discordId: ID, token, player: 'Joueur#0000', levelIds: ['e8df3725-40de-b8ec-77bd-62a989685a85'] }), [200, { ok: true }]);
assert.match(sent.at(-1).content, /Joueur#0000/);
assert.equal(sent.at(-1).embeds[0].title, 'Vandal Prime');
await call('/notify', { discordId: ID, token, player: '@everyone', levelIds: ['e8df3725-40de-b8ec-77bd-62a989685a85'] });
assert.doesNotMatch(sent.at(-1).content, /everyone/, 'pseudo filtré');
assert.equal((await call('/notify', { discordId: ID, token: 'faux', game: 'fortnite', cosmeticIds: ['cid_028_athena_commando_f'] }))[0], 403);
assert.equal((await call('/notify', { discordId: ID, token, game: 'fortnite', cosmeticIds: ['../x?y'] }))[0], 400, 'id filtré');
assert.deepEqual(await call('/notify', { discordId: ID, token, game: 'fortnite', cosmeticIds: ['cid_028_athena_commando_f'] }), [200, { ok: true }]);
assert.match(sent.at(-1).content, /Fortnite/);
assert.equal(sent.at(-1).embeds[0].title, 'Écumeuse renégate');
for (let i = 0; i < 3; i++) await call('/verify', { discordId: ID, code: '999999' });
assert.equal((await call('/verify', { discordId: ID, code }))[0], 429, '5 essais max');

// Présences : vrai SQLite (node:sqlite) derrière l'API ctx.storage.sql des Durable Objects.
const { DatabaseSync } = await import('node:sqlite');
const db = new DatabaseSync(':memory:');
const sql = { exec: (q, ...args) => { const rows = db.prepare(q).all(...args); return { one: () => rows[0], toArray: () => rows }; } };
const { Presence } = await import('./worker.js');
const presence = new Presence({ storage: { sql } });
env.PRESENCE = { idFromName: () => 'all', get: () => presence };
env.STATS_KEY = 'admin';
const req = (path, body) => worker.fetch(new Request('https://w' + path, body ? { method: 'POST', body: JSON.stringify(body) } : {}), env);
const U1 = crypto.randomUUID(), U2 = crypto.randomUUID();
assert.equal((await req('/ping', { id: 'x', v: '1', p: 'pc' })).status, 400, 'id filtré');
for (const [id, p] of [[U1, 'pc'], [U1, 'pc'], [U2, 'android']]) assert.equal((await req('/ping', { id, v: '2.3.0', p })).status, 200);
await req('/ping', { id: crypto.randomUUID(), v: '<b>', p: 'mac' });
db.prepare('UPDATE seen SET t = ? WHERE id = ?').run(Date.now() - 864e5 * 2, U2); // vu il y a 2 jours
assert.equal((await req('/stats?key=faux')).status, 403);
assert.equal((await req('/stats')).status, 403);
const st = await (await req('/stats?key=admin')).json();
assert.equal(st.maintenant, 2);
assert.equal(st['7j'], 3);
assert.deepEqual(st.maintenantParPlateforme, { pc: 1, '?': 1 });
assert.equal(st['7jParVersion']['2.3.0'], 2);
const page = await (await worker.fetch(new Request('https://w/stats?key=admin', { headers: { Accept: 'text/html' } }), env)).text();
assert.match(page, /<b>2<\/b>/, 'page HTML : 2 en ligne');
if (process.env.PAGE) (await import('node:fs')).writeFileSync(process.env.PAGE, page);
console.log('worker : tous les tests OK');

