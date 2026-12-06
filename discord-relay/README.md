# Relais Discord (Cloudflare Worker)

MP du bot Manage Everything quand un favori Valorant arrive en boutique. Le token du bot reste ici, jamais dans l'app.

## Mise en ligne (une fois)

```powershell
cd discord-relay
npx.cmd wrangler login
npx.cmd wrangler kv namespace create LIMITS   # copier l'id affiché dans wrangler.toml
npx.cmd wrangler secret put DISCORD_TOKEN     # token du bot (discord-server\.env)
npx.cmd wrangler secret put LINK_SECRET       # longue chaîne aléatoire ; la changer délie tout le monde
npx.cmd wrangler deploy                       # affiche l'URL https://manage-everything-discord.<sous-domaine>.workers.dev
```

Puis mettre cette URL dans `src/AppBureau/Games/DiscordAlerts.cs` (`Relay`).

## Test

`node test.mjs` (faux Discord, faux KV).
