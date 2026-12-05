'use strict';
// Réglages de l'app : comptes connectés (Riot, Epic), langue (français / anglais) et thème (sombre / clair). Valeurs dans PREFS (core.js).

/** Une ligne de compte : état + bouton se connecter / se déconnecter. */
function accountRow(name, icon, state, connect, disconnect) {
  const btn = (label, fn, ghost) => {
    const b = h('button.btn.small' + (ghost ? '.ghost' : ''), {
      onclick: async () => {
        b.disabled = true;
        try { await fn(); } catch (e) { if (e.message !== 'cancel' && e.message !== 'login') alert(errorText(e)); }
        refresh();
      },
    }, label);
    return b;
  };
  return h('div.card.pad.row', { style: { marginBottom: '8px' } },
    img(icon, 'mini'),
    h('div.grow', h('b', name), h('div.small.muted.ellipsis', state || 'Non connecté')),
    state ? btn('Se déconnecter', disconnect, true) : btn('Se connecter', connect));
}

async function renderSettings() {
  // Comptes : Riot par la session gardée dans l'app (cookies), Epic par la « deviceAuth » du trousseau.
  const riot = await Riot.session().catch(() => null);
  const epic = await epicDevice().catch(() => null);
  // Changer de langue recharge la page : catalogues et noms d'objets sont relus dans la nouvelle langue.
  const choice = (key, options, reload) => h('div.seg', options.map(([value, label]) =>
    h('button' + (PREFS[key] === value ? '.on' : ''), {
      onclick: () => {
        setPref(key, value);
        if (reload) location.reload();
        else { document.documentElement.dataset.theme = value; refresh(); }
      },
    }, label)));
  return [
    h('h2', 'Connexions'),
    accountRow('Riot Games', 'icons/valorant.png', riot && (riot.player || 'Connecté'), () => Riot.session(true), () => Riot.logout()),
    accountRow('Epic Games', 'icons/fortnite.png', epic && (epic.name || 'Connecté'), () => epicConnect(), () => epicDisconnect()),
    h('p.small.muted', 'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.'),
    h('h2', 'Langue'),
    choice('lang', [['fr', 'Français'], ['en', 'English']], true),
    h('p.small.muted', 'Les noms des skins, cartes et objets suivent aussi la langue choisie.'),
    h('h2', 'Thème'),
    choice('theme', [['dark', 'Sombre'], ['light', 'Clair']], false),
  ];
}

GAMES.push({ id: 'settings', name: 'Réglages', label: 'Réglages', glyph: '⚙', tabs: [{ id: 'main', label: 'Réglages', render: renderSettings }] });
