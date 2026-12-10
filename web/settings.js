'use strict';
// Réglages de l'app : comptes connectés (Riot, Epic), langue (français / anglais) et thème (sombre / clair). Valeurs dans PREFS (core.js).

/** Comptes d'une plateforme : compte ouvert marqué, « Utiliser » / « Retirer » sur chacun, « Ajouter un compte ».
 *  `list` : [{id, name, expired}] ; `actions` : {use(id), add(), remove(id)}. Après chaque action : fiche fermée, page redessinée. */
function accountSwitcher(list, active, actions, addLabel = 'Ajouter un compte') {
  const act = (fn) => async (e) => {
    e.currentTarget.disabled = true;
    try { await fn(); } catch (err) { if (err.message !== 'cancel' && err.message !== 'login') alert(errorText(err)); }
    closeSheet();
    refresh();
  };
  return h('div.list', { style: { marginBottom: '8px' } },
    list.map((x) => h('div.card.pad.row',
      h('div.grow', h('b.ellipsis', x.name || 'Compte'),
        h('div.small.muted', x.expired ? 'Session expirée' : x.id === active ? 'Compte ouvert' : '')),
      x.id === active && !x.expired ? null
        : h('button.btn.small', { onclick: act(() => actions.use(x.id)) }, x.expired ? 'Se reconnecter' : 'Utiliser'),
      h('button.btn.small.ghost', { onclick: act(() => actions.remove(x.id)) }, 'Retirer'))),
    h('button.btn' + (list.length ? '.ghost' : ''), { onclick: act(actions.add) }, addLabel));
}

const DISCORD_INVITE = 'https://discord.gg/u7thkYxHq4';
const openUrl = (url) => call('open', { url }).catch(() => window.open(url, '_blank'));
const joinDiscord = () => openUrl(DISCORD_INVITE);
// Nos réseaux : comptes officiels Track Anything (Réglages PC et téléphone).
const X_URL = 'https://x.com/trackanyything';

// Téléphone : réglages en groupes (jeux, comptes, Discord, apparence, application), façon Réglages iOS / Android.
async function renderSettings(ctx) {
  if (window.PC) return renderSettingsPc(ctx);
  const riot = await Riot.session().catch(() => null);
  const riotA = await Riot.accounts();
  const epicA = await epicAccounts().catch(() => ({ active: null, list: [] }));
  const all = GAMES.filter((g) => g.id !== 'settings' && !g.pc && !g.always);
  const group = (title, ...rows) => [h('div.set-h', title), h('div.set-card', ...rows)];
  const row = (icon, title, sub, ...right) => h('div.set-row',
    icon ? h('span.ico', typeof icon === 'string' ? img(icon) : icon) : null,
    h('div.t', h('b.ellipsis', title), sub ? h('small', sub) : null), ...right);
  const act = (fn) => async (e) => {
    e.currentTarget.disabled = true;
    try { await fn(); } catch (err) { if (err.message !== 'cancel' && err.message !== 'login') alert(errorText(err)); }
    refresh();
  };
  // Comptes d'une plateforme : une ligne par compte, puis « + Ajouter ».
  const accounts = (icon, list, active, a, addLabel) => [
    ...list.map((x) => row(icon, x.name || 'Compte', x.expired ? 'Session expirée' : x.id === active ? 'Compte ouvert' : 'Pas utilisé',
      x.id === active && !x.expired ? h('span.dot.w') : h('button.btn.small', { onclick: act(() => a.use(x.id)) }, x.expired ? 'Se reconnecter' : 'Utiliser'),
      h('button.btn.small.ghost', { 'aria-label': tr('Retirer'), onclick: act(() => a.remove(x.id)) }, '✕'))),
    h('button.set-row.add', { onclick: act(a.add) }, h('span.ico', '+'), h('div.t', h('b', addLabel)))];
  const choice = (key, options) => h('div.seg', options.map(([value, label]) =>
    h('button' + (PREFS[key] === value ? '.on' : ''), { onclick: () => { setPref(key, value); location.reload(); } }, label)));
  const version = NATIVE ? await call('version').catch(() => null) : null;
  const upd = h('button.btn.small.ghost', {
    onclick: async () => {
      upd.disabled = true;
      try { await checkAndroidUpdate(true); } catch (e) { alert(errorText(e)); }
      upd.disabled = false;
    },
  }, 'Vérifier');
  const shown = PREFS.games.filter((id) => all.some((g) => g.id === id)).length;
  return [
    // Jeux : grandes tuiles, touche = ajouter / retirer de la barre du bas.
    h('div.set-h', `Mes jeux · ${shown} / ${all.length}`),
    h('div.gamepick', all.map((g) => {
      const on = PREFS.games.includes(g.id);
      return h('button' + (on ? '.on' : ''), {
        onclick: () => {
          setPref('games', on ? PREFS.games.filter((x) => x !== g.id) : [...PREFS.games, g.id]);
          renderTabs();
          refresh();
        },
      }, img('icons/' + g.id + '.png'), h('b', g.label), h('small', on ? '✓ Dans la barre' : '+ Ajouter'));
    })),
    h('p.set-note', 'Touche un jeu pour l\'ajouter ou le retirer de la barre du bas. Appui long sur un onglet pour changer l\'ordre.'),
    // Discord : la communauté d'abord, les alertes en MP ensuite.
    h('div.dcard',
      h('img', { src: 'icons/discord.svg', alt: '' }),
      h('div', h('b', 'Rejoins le Discord Track Anything'), h('small', 'Nouveautés, aide, bons plans et alertes boutique en MP.')),
      h('button', { onclick: joinDiscord }, 'Rejoindre')),
    window.android ? h('details.set-card.alerts', h('summary', h('b', 'Alertes Discord en MP'),
      h('small', discordLink().token ? '● Activé' : '○ Pas lié')), discordSection().slice(1)) : null,
    ...group('Nos réseaux',
      row('icons/x.svg', 'X (Twitter)', '@trackanyything', h('button.btn.small', { onclick: () => openUrl(X_URL) }, 'Suivre'))),
    ...group('Comptes',
      ...accounts('icons/valorant.png', riotA.list.map((x) => ({ id: x.puuid, name: x.player, expired: x.puuid === riotA.active && !riot })), riotA.active,
        { use: (id) => Riot.use(id), add: () => Riot.add(), remove: (id) => Riot.remove(id) }, 'Ajouter un compte Riot'),
      ...accounts('icons/epic.png', epicA.list.map((x) => ({ id: x.accountId, name: x.name })), epicA.active,
        { use: epicUse, add: epicConnect, remove: epicDisconnect }, 'Ajouter un compte Epic')),
    h('p.set-note', 'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.'),
    ...group('Apparence',
      row(null, 'Langue', null, choice('lang', [['fr', 'FR'], ['en', 'EN']])),
      h('div.swatches', PALETTES.map((p) => h('button' + (PREFS.theme === p.id ? '.on' : ''), {
        onclick: () => { setPref('theme', p.id); applyTheme(p.id); refresh(); },
      }, h('span', { style: { background: p.accent, borderColor: p.bg } }), p.name)))),
    NATIVE ? group('Application', row(null, 'Version', version || '?', upd),
      row(null, 'Statistiques anonymes', 'Compte les utilisateurs actifs, rien d\'autre', statsBox())) : null,
  ];
}

async function renderSettingsPc({ extra }) {
  // Comptes : Riot par les cookies de chaque compte (trousseau), Epic par la « deviceAuth » de chaque compte (trousseau).
  // Session d'abord : elle enregistre le compte ouvert d'une ancienne version (un seul compte, pas encore dans la liste).
  const riot = await Riot.session().catch(() => null);
  const riotA = await Riot.accounts();
  const epicA = await epicAccounts().catch(() => ({ active: null, list: [] }));
  // Changer de langue recharge la page : catalogues et noms d'objets sont relus dans la nouvelle langue.
  const choice = (key, options) => h('div.seg', options.map(([value, label]) =>
    h('button' + (PREFS[key] === value ? '.on' : ''), { onclick: () => { setPref(key, value); location.reload(); } }, label)));
  // Thèmes du PC : sombres puis clairs ; pastille = fond (bord) + accent (centre).
  const themes = (light) => h('div.themes', PALETTES.filter((p) => !p.light === !light).map((p) =>
    h('button' + (PREFS.theme === p.id ? '.on' : ''), {
      onclick: () => { setPref('theme', p.id); applyTheme(p.id); refresh(); },
    }, h('span.sw', { style: { background: p.accent, borderColor: p.bg } }), p.name)));
  const all = GAMES.filter((g) => g.id !== 'settings' && !g.pc && !g.always);
  return [
    // Jeux en premier : sinon on croit qu'il n'y a que ceux des onglets du bas.
    h('h2', 'Mes jeux', h('span.small.muted', { style: { marginLeft: '8px', fontWeight: 400 } },
      `${PREFS.games.filter((id) => all.some((g) => g.id === id)).length} / ${all.length}`)),
    h('p.small.muted', window.PC ? 'Clique sur un jeu pour l\'ajouter ou le retirer du menu. Tu peux en suivre plusieurs.'
      : 'Touche un jeu pour l\'ajouter ou le retirer des onglets du bas. Tu peux en suivre plusieurs.'),
    h('div.seg', { style: { flexWrap: 'wrap' } }, all.map((g) =>
      h('button' + (PREFS.games.includes(g.id) ? '.on' : ''), {
        onclick: () => {
          setPref('games', PREFS.games.includes(g.id) ? PREFS.games.filter((x) => x !== g.id) : [...PREFS.games, g.id]);
          renderTabs();
          refresh();
        },
      }, (PREFS.games.includes(g.id) ? '✓ ' : '+ ') + g.label))),
    h('h2', img('icons/valorant.png', 'mini'), 'Valorant'),
    accountSwitcher(riotA.list.map((x) => ({ id: x.puuid, name: x.player, expired: x.puuid === riotA.active && !riot })), riotA.active,
      { use: (id) => Riot.use(id), add: () => Riot.add(), remove: (id) => Riot.remove(id) }, 'Ajouter un compte Riot'),
    h('h2', img('icons/epic.png', 'mini'), 'Epic Games'),
    accountSwitcher(epicA.list.map((x) => ({ id: x.accountId, name: x.name })), epicA.active,
      { use: epicUse, add: epicConnect, remove: epicDisconnect }, 'Ajouter un compte Epic'),
    h('p.small.muted', 'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.'),
    h('h2', 'Nos réseaux'),
    h('div.seg', { style: { flexWrap: 'wrap' } },
      h('button', { onclick: joinDiscord }, 'Discord'),
      h('button', { onclick: () => openUrl(X_URL) }, 'X (Twitter) · @trackanyything')),
    window.android || window.PC ? discordSection() : null,
    window.PC ? await overlaySection() : null,
    h('h2', 'Langue'),
    choice('lang', [['fr', 'Français'], ['en', 'English']]),
    h('p.small.muted', 'Les noms des skins, cartes et objets suivent aussi la langue choisie.'),
    h('h2', 'Thème'),
    h('p.small.muted', 'Sombre'),
    themes(false),
    h('p.small.muted', 'Clair'),
    themes(true),
    NATIVE ? await appSection() : null, // Android, iPhone et PC
    window.PC ? h('button.btn.ghost', { style: { marginTop: '10px' }, title: tr('Ouvre les Paramètres Windows'), onclick: () => call('settings', { page: 'windows' }) }, 'Paramètres Windows') : null,
  ];
}

/** PC : overlay en jeu (rust/src/overlay.rs, web/overlay.html) : un raccourci global ouvre le Tracker Live par-dessus le jeu. */
async function overlaySection() {
  let key = await call('overlay.key').catch(() => 'Alt+T');
  const btn = h('button.btn.ghost', { title: tr('Change le raccourci') }, key);
  const msg = h('p.small.muted', 'Clique sur le raccourci puis appuie sur la nouvelle combinaison.');
  btn.onclick = () => {
    btn.textContent = tr('Appuie sur les touches…');
    const onKey = async (e) => {
      e.preventDefault();
      if (['Control', 'Alt', 'Shift', 'Meta'].includes(e.key)) return; // attend la touche principale
      removeEventListener('keydown', onKey, true);
      const name = e.code.replace(/^Key|^Digit/, '');
      const mods = [e.ctrlKey && 'Ctrl', e.altKey && 'Alt', e.shiftKey && 'Shift'].filter(Boolean);
      // Une lettre seule serait prise partout (chat du jeu compris) : modificateur obligatoire, sauf F1-F12.
      if (e.key !== 'Escape' && !mods.length && !/^F\d+$/.test(name)) msg.textContent = tr('Ajoute Ctrl, Alt ou Maj (ou prends une touche F1 à F12).');
      else if (e.key !== 'Escape') {
        try {
          await call('overlay.setKey', { key: [...mods, name].join('+') });
          key = [...mods, name].join('+');
          msg.textContent = tr('Raccourci enregistré.');
        } catch (err) { msg.textContent = errorText(err); }
      }
      btn.textContent = key;
    };
    addEventListener('keydown', onKey, true);
  };
  return [h('h2', 'Overlay en jeu'),
    h('p.small.muted', 'Le Tracker Live Valorant (rangs, K/D, groupes) par-dessus ton jeu. Le raccourci l\'ouvre et le ferme ; la souris passe au travers. Mets le jeu en « Plein écran fenêtré » pour qu\'il s\'affiche.'),
    h('div.row', { style: { gap: '8px' } }, btn, h('button.btn.ghost', { onclick: () => call('overlay.toggle') }, 'Afficher / masquer')),
    msg];
}

/** Android : version installée et recherche de mise à jour à la main (même chemin que la vérification au lancement). */
async function appSection() {
  const version = await call('version').catch(() => null);
  const btn = h('button.btn.ghost', {
    onclick: async () => {
      btn.disabled = true;
      btn.textContent = tr('Recherche…');
      try { await checkAndroidUpdate(true); } catch (e) { alert(errorText(e)); }
      btn.disabled = false;
      btn.textContent = tr('Rechercher une mise à jour');
    },
  }, 'Rechercher une mise à jour');
  return [h('h2', 'Application'), h('p.small.muted', `Version installée : ${version || '?'}`), btn,
    h('label.row', { style: { gap: '8px', marginTop: '10px' } }, statsBox(), 'Envoyer des statistiques anonymes'),
    h('p.small.muted', STATS_NOTE)];
}

const STATS_NOTE = 'Un identifiant tiré au hasard, la version et la plateforme, toutes les 10 minutes : sert seulement à compter les utilisateurs actifs. Ni compte, ni pseudo, ni adresse IP gardés.';
const statsBox = () => h('input', { type: 'checkbox', checked: PREFS.stats, title: tr(STATS_NOTE), onchange: (e) => setPref('stats', e.target.checked) });

/** Favoris Valorant / Fortnite en boutique : la notification part toujours ; ici, en plus, un MP du bot Discord (compte lié par un code). */
function discordSection() {
  const d = discordLink();
  const status = h('p.small.muted', d.token
    ? `Lié (ID ${d.id}) : le bot t'envoie aussi un MP quand un favori Valorant ou Fortnite est en boutique.`
    : window.PC ? 'Une notification Windows te prévient quand un skin Valorant ou Fortnite que tu trackes arrive en boutique. Le bot Discord peut aussi t\'envoyer un MP : suis les 4 étapes.'
    : 'Ton téléphone te prévient quand un skin Valorant ou Fortnite que tu trackes arrive en boutique. Le bot Discord peut aussi t\'envoyer un MP : suis les 4 étapes.');
  const title = h('h2', 'Alertes Discord', h('span.small', { style: { marginLeft: '8px', fontWeight: 400, color: d.token ? 'var(--accent)' : 'var(--dim)' } },
    d.token ? '● Activé' : '○ Pas lié'));
  // Liaison changée : les deux tâches de fond (Valorant, Fortnite) relisent l'ID et le jeton.
  const done = async (msg) => { await syncWatch(); await syncFnWatch(); refresh(); if (msg) alert(tr(msg)); };
  if (d.token) {
    return [title, status,
      h('button.btn.ghost', { onclick: () => { localStorage.removeItem('discord'); done(); } }, 'Délier')];
  }
  const id = h('input.search', { type: 'text', inputMode: 'numeric', placeholder: tr('Ton ID Discord'), value: d.id || '' });
  const code = h('input.search', { type: 'text', inputMode: 'numeric', maxLength: 6, placeholder: tr('Code') });
  const run = (fn) => async (e) => {
    const btn = e.currentTarget; // null après un await : le garder avant
    btn.disabled = true;
    try { await fn(); } catch (err) { alert(errorText(err)); }
    btn.disabled = false;
  };
  const step = (text) => h('p.small', text);
  return [title, status,
    step('1. Tracke des skins : Boutique Valorant ou Fortnite › « Tracker un skin », puis l\'étoile ★ sur ceux que tu veux.'),
    step('2. Rejoins le serveur Discord Track Anything : le bot ne peut t\'écrire qu\'aux membres.'),
    h('button.btn', { style: { background: '#5865F2', color: '#fff' }, onclick: joinDiscord }, 'Rejoindre le serveur Discord'),
    step(window.PC ? '3. Copie ton ID Discord (Paramètres Discord › Avancés › Mode développeur, puis clic droit sur ton profil › Copier l\'identifiant) et colle-le ici :'
      : '3. Copie ton ID Discord (Paramètres Discord › Avancés › Mode développeur, puis appui long sur ton profil › Copier l\'identifiant) et colle-le ici :'),
    id,
    h('div.actions',
      h('button.btn.ghost', { onclick: run(async () => {
        await relay('/link', { discordId: id.value.trim() });
        localStorage.setItem('discord', JSON.stringify({ id: id.value.trim() }));
        alert(tr('Code envoyé en MP par le bot Track Anything : tape-le ci-dessous.'));
      }) }, 'Recevoir le code')),
    step('4. Le bot t\'envoie un code à 6 chiffres en MP : tape-le et valide.'),
    code,
    h('button.btn', { onclick: run(async () => {
      const x = await relay('/verify', { discordId: id.value.trim(), code: code.value.trim() });
      localStorage.setItem('discord', JSON.stringify({ id: id.value.trim(), token: x.token }));
      await done();
    }) }, 'Valider')];
}

GAMES.push({ id: 'settings', name: 'Réglages', label: 'Réglages', glyph: '⚙', tabs: [{ id: 'main', label: 'Réglages', render: renderSettings }] });

// ---- Mise à jour Android : la dernière release « android-v<version> » de GitHub, téléchargée et installée dans l'app ----
// Android demande toujours confirmation ; la 1re fois, il faut autoriser l'app à installer des applications.
const newer = (a, b) => {
  const x = a.split('.').map(Number), y = b.split('.').map(Number);
  for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0);
  return false;
};
// Releases de la plateforme : android-v2.2 (APK) ou ios-v2.2 (IPA).
// Releases GitHub : android-v…, ios-v…, et v… pour le PC.
const TAG = window.android ? 'android-v' : window.PC ? 'v' : 'ios-v';
const GH_HEADERS = { headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'ManageEverything-Android' } };
// Premier lancement d'une nouvelle version : nouveautés (notes de sa release GitHub, une ligne = un point), une seule fois.
async function showChangelog(current) {
  if (localStorage.getItem('last-version') === current) return;
  const rel = parseOk(await http(`https://api.github.com/repos/jstlexium/track-anything/releases/tags/${TAG}${current}`, GH_HEADERS));
  const notes = (rel.body || '').split('\n').map((l) => l.trim().replace(/^[-*•]\s*/, '')).filter(Boolean);
  localStorage.setItem('last-version', current);
  if (!notes.length) return;
  openSheet(h('div.news-hd', h('div.news-ring', h('img', { src: 'icons/logo.png', alt: '' })),
      h('span.news-pill', 'Nouveautés'), h('div.news-ver', `Version ${current}`)),
    h('ol.changelog', notes.map((n, i) => h('li', h('span.news-n', String(i + 1)), h('span', n)))),
    h('div.news-foot', h('button.btn', { onclick: closeSheet }, "C'est parti")));
  return true;
}
// manual : bouton des Réglages ; dit aussi « à jour », et les erreurs remontent à l'appelant.
// quiet : revérification périodique, allume seulement le bouton « Mise à jour » de la barre du haut.
async function checkAndroidUpdate(manual = false, quiet = false) {
  const current = await call('version').catch(() => null);
  if (!current || !/^\d/.test(current)) { // build local « dev » : rien à comparer
    if (manual) alert(tr('Version de développement : pas de mise à jour.'));
    return;
  }
  if (!manual && await showChangelog(current).catch(() => false)) return; // hors ligne : réessayé au prochain lancement
  const releases = parseOk(await http('https://api.github.com/repos/jstlexium/track-anything/releases?per_page=20', GH_HEADERS));
  const last = releases.find((r) => (r.tag_name || '').startsWith(TAG));
  const apk = last && (last.assets || []).find((a) => a.name.endsWith(window.android ? '.apk' : window.PC ? '-Setup.exe' : '.ipa'));
  const latest = last && last.tag_name.slice(TAG.length);
  if (!apk || !newer(latest, current)) {
    if (manual) alert(tr('Tu as déjà la dernière version.'));
    return;
  }
  const btn = h('button.btn', {
    onclick: async () => {
      // iPhone : l'IPA s'ouvre dans Safari, à installer avec ton app d'installation d'IPA.
      if (!window.android && !window.PC) return call('open', { url: apk.browser_download_url });
      btn.disabled = true;
      btn.textContent = tr('Téléchargement…');
      try {
        // PC : l'app télécharge le setup, se ferme, l'installe en silencieux puis se relance.
        await call(window.PC ? 'installSetup' : 'installApk', { url: apk.browser_download_url });
        btn.textContent = tr('Confirme l\'installation');
      } catch (e) {
        btn.disabled = false;
        btn.textContent = tr('Mettre à jour');
        if (e.message === 'permission') alert(tr('Autorise « Track Anything » à installer des applications, puis appuie à nouveau sur Mettre à jour.'));
        else alert(errorText(e));
      }
    },
  }, 'Mettre à jour');
  const show = () => openSheet(h('h3', 'Mise à jour disponible'), h('p.muted', `Version ${latest} (installée : ${current})`), btn);
  // Bouton toujours visible en haut (menu principal) tant que la mise à jour n'est pas faite : peu de gens vont dans les Réglages.
  const upd = $('upd');
  upd.hidden = false;
  upd.lastChild.textContent = tr('Mise à jour');
  upd.title = `${tr('Mise à jour disponible')} : ${latest}`;
  upd.onclick = show;
  if (!quiet) show();
}
if (NATIVE) {
  setTimeout(() => checkAndroidUpdate().catch(() => {}), 2000);
  // PC : l'app reste des jours dans la zone de notification ; revérifiée toutes les 6 h (sans rouvrir la fiche).
  setInterval(() => checkAndroidUpdate(false, true).catch(() => {}), 6 * 3600e3);
}
