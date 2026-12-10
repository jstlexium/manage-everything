'use strict';
// PC (app Rust) : recherche en haut du menu (port de Shell/SearchEntry.cs) : pages de l'app et pages des Paramètres Windows.
// Ctrl+K ou Ctrl+F ; chaque mot tapé doit se retrouver quelque part (accents et casse ignorés).
if (window.PC) (() => {
  // [titre, description, catégorie, page de l'app ou ms-settings:…, mots-clés]
  const ENTRIES = [
    ['Profils', 'Presets Jeu, Bureau, Film… et tes réglages enregistrés', 'Page', 'profiles', 'preset sauvegarde mode jeu bureau film soirée économie'],
    ['Son', 'Sortie, volume général et mélangeur par application', 'Page', 'sound', 'audio volume'],
    ['Sortie audio', 'Choisir la sortie par défaut de Windows', 'Son', 'sound', 'casque haut-parleurs enceintes périphérique'],
    ['Mélangeur', 'Volume de chaque application', 'Son', 'sound', 'application volume sourdine muet'],
    ['Écran', 'Disposition, résolution, fréquence, HDR', 'Page', 'display', 'moniteur affichage'],
    ['Résolution', 'Définition de chaque écran', 'Écran', 'display', 'taille pixels'],
    ['Fréquence de rafraîchissement', 'Hz de chaque écran', 'Écran', 'display', 'hz taux'],
    ['Luminosité et contraste', 'DDC/CI, ou voile logiciel', 'Écran', 'display', 'brightness atténuation'],
    ['HDR', 'Couleurs et luminosité étendues', 'Écran', 'display', ''],
    ['Échelle et orientation', 'Taille du texte, paysage ou portrait', 'Écran', 'display', 'zoom portrait paysage rotation'],
    ['Écran principal', "Choisir l'écran principal", 'Écran', 'display', 'principal'],
    ['Réseau', 'Wi-Fi, connexion actuelle et test de débit', 'Page', 'network', 'internet'],
    ['Wi-Fi', 'Réseaux enregistrés et à proximité', 'Réseau', 'network', 'wifi sans fil connexion mot de passe'],
    ['Test de débit', 'Speedtest by Ookla : ping, descendant, montant', 'Réseau', 'network', 'speedtest vitesse ping débit'],
    ["Fond d'écran", 'Bibliothèque Wallpaper Engine', 'Page', 'wallpaper', 'wallpaper engine animé'],
    ['Workshop Steam', 'Trouver de nouveaux fonds', "Fond d'écran", 'wallpaper', 'steam télécharger abonner'],
    ['Applications', 'Programmes en cours, zone de notification, démarrage', 'Page', 'apps', 'gestionnaire tâches processus fermer'],
    ['Zone de notification', 'Fermer les programmes cachés derrière la flèche', 'Applications', 'apps', 'tray icônes cachées quitter'],
    ['Programmes au démarrage', "Activer ou désactiver le lancement à l'ouverture de session", 'Applications', 'apps', 'startup démarrage automatique'],
    ['Optimisation', 'Profils performance et réseau, avec sauvegarde', 'Page', 'optimize', 'optimiser fps latence animations nvidia boost'],
    ['Convertisseur de sensi', 'Convertir ta sensibilité souris d\'un jeu à l\'autre', 'Jeux', 'sens', 'sensibilité sensitivity converter dpi edpi cm/360 valorant cs apex fortnite cod overwatch'],
    ['Réglages en jeu', 'Meilleurs graphismes et touches par jeu, en profils', 'Jeux', 'gcfg', 'settings graphismes graphics bloom fps profil compétitif qualité touches keybinds valorant fortnite apex cs2 overwatch'],
    ["Paramètres de l'application", 'Comptes connectés, langue et thème', 'Page', 'settings', 'paramètres réglages settings jeux games ajouter discord alerte notification compte riot epic connexion langue anglais english thème couleur'],
    ['Applications de démarrage de Windows', 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:startupapps', 'startup démarrage'],
    ['Boutique Fortnite', 'Toute la boutique du jour, mise à jour à minuit UTC', 'Jeux', 'fortnite', 'fortnite shop skins vbucks v-bucks'],
    ['Boutique Valorant', 'Tes 4 skins du jour, packs et marché nocturne', 'Jeux', 'valorant', 'valorant riot shop skins vp marché nocturne night market'],
    ['Paramètres son de Windows', 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:sound', 'audio'],
    ['Mélangeur de volume de Windows', 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:apps-volume', 'audio'],
    ["Paramètres d'affichage de Windows", 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:display', 'écran'],
    ['Paramètres réseau de Windows', 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:network-status', 'wifi internet'],
    ['Personnalisation de Windows', 'Ouvre les Paramètres Windows', 'Windows', 'ms-settings:personalization-background', "fond d'écran"],
  ];
  const loose = (s) => s.normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
  // En anglais, les mots français restent cherchables : « son » comme « sound » trouvent la page.
  const all = () => ENTRIES.map(([title, desc, cat, target, kw]) => ({
    title: tr(title), desc: tr(desc), cat: tr(cat), target, hay: loose([title, desc, cat, kw, tr(title), tr(desc), tr(cat)].join(' ')),
  })).filter((e) => e.target.startsWith('ms-settings:') || shownGames().some((g) => g.id === e.target));

  const input = h('input', { type: 'search', placeholder: tr('Rechercher un réglage…   Ctrl+K') });
  const list = h('div', { id: 'pcresults', hidden: true });
  const box = h('div', { id: 'pcsearch' }, input, list);
  document.getElementById('pcsearchslot').append(box); // barre de titre (pc-shell.js)
  let results = [], sel = 0;
  const glyph = (e) => String.fromCharCode(e.target.startsWith('ms-settings:') ? 0xE713 : (window.PC_GLYPH || {})[e.target] || 0xE7FC);

  function open(e) {
    input.value = ''; list.hidden = true; input.blur();
    if (e.target.startsWith('ms-settings:')) call('settings', { page: e.target });
    else go(e.target);
  }
  function draw() {
    const q = loose(input.value.trim());
    results = q ? all().filter((e) => q.split(/\s+/).every((w) => e.hay.includes(w))) : all().filter((e) => e.cat === tr('Page'));
    sel = Math.min(sel, Math.max(0, results.length - 1));
    list.replaceChildren(...(results.length ? results.map((e, i) => h('button' + (i === sel ? '.on' : ''), {
      onmousedown: (ev) => { ev.preventDefault(); open(e); },
    }, h('span.g', glyph(e)), h('div', { style: { minWidth: 0 } }, h('div.t', e.title), h('div.d', e.desc)), h('span.c', e.cat)))
      : [h('div.small.muted', { style: { padding: '8px 10px' } }, `${tr('Rien ne correspond à')} « ${input.value.trim()} »`)]));
    list.hidden = false;
  }
  input.addEventListener('input', () => { sel = 0; draw(); });
  input.addEventListener('focus', draw);
  input.addEventListener('blur', () => { list.hidden = true; });
  input.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); sel = (sel + (e.key === 'ArrowDown' ? 1 : -1) + results.length) % Math.max(1, results.length); draw(); }
    else if (e.key === 'Enter' && results[sel]) open(results[sel]);
    else if (e.key === 'Escape') input.blur();
  });
  addEventListener('keydown', (e) => {
    if (e.ctrlKey && (e.key === 'k' || e.key === 'f')) { e.preventDefault(); input.focus(); input.select(); }
  });
})();
