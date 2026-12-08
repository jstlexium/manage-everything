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
assert.deepEqual(await call('/notify', { discordId: ID, token, player: 'Cute Catboy#2804', levelIds: ['e8df3725-40de-b8ec-77bd-62a989685a85'] }), [200, { ok: true }]);
assert.match(sent.at(-1).content, /Cute Catboy#2804/);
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
console.log('worker : tous les tests OK');

