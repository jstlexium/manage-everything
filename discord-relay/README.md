# Relais Discord (Cloudflare Worker)

MP du bot Track Anything quand un favori Valorant arrive en boutique. Le token du bot reste ici, jamais dans l'app.

## Mise en ligne (une fois)

```powershell
cd discord-relay
npx.cmd wrangler login
npx.cmd wrangler kv namespace create LIMITS   # copier l'id affiché dans wrangler.toml
npx.cmd wrangler secret put DISCORD_TOKEN     # token du bot (discord-server\.env)
npx.cmd wrangler secret put LINK_SECRET       # longue chaîne aléatoire ; la changer délie tout le monde
npx.cmd wrangler deploy                       # affiche l'URL https://manage-everything-discord.<sous-domaine>.workers.dev
```

Puis mettre cette URL dans `web/valorant.js` (`RELAY`).

## Utilisateurs actifs (stats anonymes)

L'app envoie toutes les 10 min `POST /ping { id aléatoire, version, plateforme }` (coupable dans Réglages). Rien d'autre n'est gardé.
Mise en ligne : `npx.cmd wrangler secret put STATS_KEY` (mot de passe admin), puis `npx.cmd wrangler deploy` (crée le Durable Object `Presence`).
Consulter : `https://manage-everything-discord.manageeverything.workers.dev/stats?key=<STATS_KEY>` (actifs maintenant, 24 h, 7 j, 30 j, par plateforme et version).

## Test

`node test.mjs` (faux Discord, faux KV).
