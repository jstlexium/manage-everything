'use strict';
// Convertisseur de sensibilité (PC et téléphone) : même distance souris pour un tour complet (cm/360) d'un jeu à l'autre.
// Yaw = degrés tournés par « count » de souris à la sensi 1 ; valeurs communautaires courantes (mouse-sensitivity & co).
const SENS_GAMES = [
  ['valorant', 'Valorant', 0.07],
  ['cs2', 'Counter-Strike 2', 0.022],
  ['csgo', 'CS:GO', 0.022],
  ['apex', 'Apex Legends', 0.022],
  ['fortnite', 'Fortnite (%)', 0.005555],
  ['cod', 'Call of Duty (MW, BO6, Warzone)', 0.0066],
  ['ow2', 'Overwatch 2', 0.0066],
  ['rivals', 'Marvel Rivals', 0.0175],
  ['r6', 'Rainbow Six Siege', 0.00572958],
  ['finals', 'The Finals', 0.001],
  ['destiny2', 'Destiny 2', 0.0066],
  ['deadlock', 'Deadlock', 0.044],
  ['rust', 'Rust', 0.1125],
  ['titanfall2', 'Titanfall 2', 0.022],
  ['tf2', 'Team Fortress 2', 0.022],
  ['quake', 'Quake Champions', 0.022],
].sort((a, b) => a[1].localeCompare(b[1]));

/** Sensi du jeu `to` à `dpiTo` qui donne le même cm/360 que `sens` dans `from` à `dpiFrom`. */
const convertSens = (sens, dpiFrom, from, dpiTo, to) => sens * dpiFrom * from / (dpiTo * to);
console.assert(Math.abs(convertSens(0.16, 1600, 0.07, 1600, 0.022) - 0.50909) < 1e-4, 'convertSens');

/** game : onglet « Sensi » d'un jeu (téléphone) : ce jeu en « De ». */
function renderSens(game) {
  let s = {};
  try { s = JSON.parse(localStorage.getItem('sens')) || {}; } catch { /* défaut */ }
  s = { from: 'valorant', to: 'apex', sens: '0.16', dpi: '1600', dpiTo: '1600', ...s };
  if (typeof game === 'string' && game !== s.from) { if (s.to === game) s.to = s.from; s.from = game; }
  const num = (v) => parseFloat(String(v).replace(',', '.'));
  const yaw = (id) => SENS_GAMES.find((g) => g[0] === id)[2];
  const pick = (key) => h('select', { onchange: (e) => { s[key] = e.target.value; draw(); } },
    SENS_GAMES.map(([id, name]) => h('option', { value: id, selected: s[key] === id }, name)));
  const field = (key) => h('input', { type: 'text', inputmode: 'decimal', value: s[key], oninput: (e) => { s[key] = e.target.value; draw(); } });
  const out = h('div.sens-out');
  const info = h('p.small.muted');
  const lbl = (t, el) => h('label.sens-f', h('span.small.muted', t), el);
  function draw() {
    try { localStorage.setItem('sens', JSON.stringify(s)); } catch { /* sans stockage */ }
    const v = num(s.sens), d = num(s.dpi), d2 = num(s.dpiTo);
    if (!(v > 0 && d > 0 && d2 > 0)) { out.textContent = '—'; info.textContent = tr('Entre une sensi et des DPI valides.'); return; }
    const r = convertSens(v, d, yaw(s.from), d2, yaw(s.to));
    out.textContent = String(+r.toFixed(r < 1 ? 4 : 3));
    const cm = 360 / (v * yaw(s.from) * d) * 2.54;
    info.textContent = `${cm.toFixed(1)} cm / 360° · eDPI ${Math.round(v * d)} → ${Math.round(r * d2)}`;
  }
  const swap = h('button.btn.ghost.small', { title: tr('Inverser'), onclick: () => {
    [s.from, s.to, s.dpi, s.dpiTo] = [s.to, s.from, s.dpiTo, s.dpi];
    s.sens = out.textContent === '—' ? s.sens : out.textContent;
    localStorage.setItem('sens', JSON.stringify(s));
    refresh();
  } }, '⇅ Inverser');
  // PC : sensi lue dans les fichiers du jeu (rust/src/gamecfg.rs sens) ; le jeu « De » choisi d'abord, sinon l'autre trouvé.
  const imp = window.PC && h('button.btn.ghost.small', { onclick: async () => {
    const found = await call('gc.sens').catch(() => ({}));
    const id = found[s.from] ? s.from : ['valorant', 'apex'].find((g) => found[g]);
    if (!id) return alert(tr('Aucune sensi trouvée sur ce PC (Valorant et Apex seulement).'));
    s.from = id;
    s.sens = String(+(+found[id]).toFixed(4));
    localStorage.setItem('sens', JSON.stringify(s));
    refresh();
  } }, '⤓ Importer depuis le jeu');
  draw();
  return [
    h('p.muted', 'Garde la même visée d\'un jeu à l\'autre : même distance de souris pour faire un tour complet.'),
    h('div.pc-card.sens',
      h('div.cap', 'DE'), h('div.sens-row', lbl(tr('Jeu'), pick('from')), lbl(tr('Sensi'), field('sens')), lbl('DPI', field('dpi'))),
      h('div.center', imp || '', swap),
      h('div.cap', 'VERS'), h('div.sens-row', lbl(tr('Jeu'), pick('to')), lbl('DPI', field('dpiTo'))),
      h('div.sens-res', h('span.small.muted', 'Nouvelle sensi'), out, info)),
    h('p.small.muted', 'Calcul au cm/360 avec les valeurs de la communauté. Fortnite = curseur en %. Garde le même champ de vision pour un ressenti identique.'),
  ];
}

// Téléphone : pas de page à part, le convertisseur est un onglet « Sensi » de Valorant et Fortnite.
if (window.PC) GAMES.push({ id: 'sens', always: true, name: 'Convertisseur de sensi', label: 'Sensi', glyph: '🎯', fluent: 0xE962,
  tabs: [{ id: 'main', label: 'Convertisseur', render: renderSens }] });
