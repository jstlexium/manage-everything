'use strict';
// Réglages de l'app : langue (français / anglais) et thème (sombre / clair). Valeurs dans PREFS (core.js).

function renderSettings() {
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
    h('h2', 'Langue'),
    choice('lang', [['fr', 'Français'], ['en', 'English']], true),
    h('p.small.muted', 'Les noms des skins, cartes et objets suivent aussi la langue choisie.'),
    h('h2', 'Thème'),
    choice('theme', [['dark', 'Sombre'], ['light', 'Clair']], false),
  ];
}

GAMES.push({ id: 'settings', name: 'Réglages', label: 'Réglages', glyph: '⚙', tabs: [{ id: 'main', label: 'Réglages', render: renderSettings }] });
