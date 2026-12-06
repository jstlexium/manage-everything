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

async function renderSettings() {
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
  return [
    h('h2', img('icons/valorant.png', 'mini'), 'Valorant'),
    accountSwitcher(riotA.list.map((x) => ({ id: x.puuid, name: x.player, expired: x.puuid === riotA.active && !riot })), riotA.active,
      { use: (id) => Riot.use(id), add: () => Riot.add(), remove: (id) => Riot.remove(id) }, 'Ajouter un compte Riot'),
    h('h2', img('icons/epic.png', 'mini'), 'Epic Games'),
    accountSwitcher(epicA.list.map((x) => ({ id: x.accountId, name: x.name })), epicA.active,
      { use: epicUse, add: epicConnect, remove: epicDisconnect }, 'Ajouter un compte Epic'),
    h('p.small.muted', 'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.'),
    window.android ? discordSection() : null,
    window.android ? await appSection() : null,
    h('h2', 'Jeux affichés'),
    h('div.seg', GAMES.filter((g) => g.id !== 'settings').map((g) =>
      h('button' + (PREFS.games.includes(g.id) ? '.on' : ''), {
        onclick: () => {
          setPref('games', PREFS.games.includes(g.id) ? PREFS.games.filter((x) => x !== g.id) : [...PREFS.games, g.id]);
          renderTabs();
          refresh();
        },
      }, g.label))),
    h('p.small.muted', 'Seuls les jeux choisis apparaissent en bas de l\'écran.'),
    h('h2', 'Langue'),
    choice('lang', [['fr', 'Français'], ['en', 'English']]),
    h('p.small.muted', 'Les noms des skins, cartes et objets suivent aussi la langue choisie.'),
    h('h2', 'Thème'),
    h('p.small.muted', 'Sombre'),
    themes(false),
    h('p.small.muted', 'Clair'),
    themes(true),
  ];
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
  return [h('h2', 'Application'), h('p.small.muted', `Version installée : ${version || '?'}`), btn];
}

/** Favoris Valorant en boutique : la notification part toujours ; ici, en plus, un MP du bot Discord (compte lié par un code). */
function discordSection() {
  const d = discordLink();
  const status = h('p.small.muted', d.token
    ? `Lié (ID ${d.id}) : le bot t'envoie aussi un MP quand un favori Valorant est en boutique.`
    : 'Ton téléphone te prévient quand un favori Valorant arrive en boutique. En plus, le bot Discord peut t\'envoyer un MP : il faut être sur le serveur Discord Manage Everything. ID : Discord → Paramètres → Avancés → Mode développeur, puis appui long sur ton profil → Copier l\'identifiant.');
  const done = async (msg) => { await syncWatch(); refresh(); if (msg) alert(tr(msg)); };
  if (d.token) {
    return [h('h2', 'Discord'), status,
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
  return [h('h2', 'Discord'), status, id,
    h('div.actions',
      h('button.btn.ghost', { onclick: run(async () => {
        await relay('/link', { discordId: id.value.trim() });
        localStorage.setItem('discord', JSON.stringify({ id: id.value.trim() }));
        alert(tr('Code envoyé en MP par le bot Manage Everything : tape-le ci-dessous.'));
      }) }, 'Recevoir le code')),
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
const GH_HEADERS = { headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'ManageEverything-Android' } };
// Premier lancement d'une nouvelle version : nouveautés (notes de sa release GitHub, une ligne = un point), une seule fois.
async function showChangelog(current) {
  if (localStorage.getItem('last-version') === current) return;
  const rel = parseOk(await http(`https://api.github.com/repos/jstlexium/manage-everything/releases/tags/android-v${current}`, GH_HEADERS));
  const notes = (rel.body || '').split('\n').map((l) => l.trim().replace(/^[-*•]\s*/, '')).filter(Boolean);
  localStorage.setItem('last-version', current);
  if (!notes.length) return;
  openSheet(h('h3', `Nouveautés de la version ${current}`),
    h('ul.changelog', notes.map((n) => h('li', n))),
    h('button.btn', { onclick: closeSheet }, 'OK'));
  return true;
}
// manual : bouton des Réglages ; dit aussi « à jour », et les erreurs remontent à l'appelant.
async function checkAndroidUpdate(manual = false) {
  const current = await call('version').catch(() => null);
  if (!current || !/^\d/.test(current)) { // build local « dev » : rien à comparer
    if (manual) alert(tr('Version de développement : pas de mise à jour.'));
    return;
  }
  if (!manual && await showChangelog(current).catch(() => false)) return; // hors ligne : réessayé au prochain lancement
  const releases = parseOk(await http('https://api.github.com/repos/jstlexium/manage-everything/releases?per_page=20', GH_HEADERS));
  const last = releases.find((r) => (r.tag_name || '').startsWith('android-v'));
  const apk = last && (last.assets || []).find((a) => a.name.endsWith('.apk'));
  const latest = last && last.tag_name.slice('android-v'.length);
  if (!apk || !newer(latest, current)) {
    if (manual) alert(tr('Tu as déjà la dernière version.'));
    return;
  }
  const btn = h('button.btn', {
    onclick: async () => {
      btn.disabled = true;
      btn.textContent = tr('Téléchargement…');
      try {
        await call('installApk', { url: apk.browser_download_url });
        btn.textContent = tr('Confirme l\'installation');
      } catch (e) {
        btn.disabled = false;
        btn.textContent = tr('Mettre à jour');
        if (e.message === 'permission') alert(tr('Autorise « Manage Everything » à installer des applications, puis appuie à nouveau sur Mettre à jour.'));
        else alert(errorText(e));
      }
    },
  }, 'Mettre à jour');
  openSheet(h('h3', 'Mise à jour disponible'), h('p.muted', `Version ${latest} (installée : ${current})`), btn);
}
if (window.android) setTimeout(() => checkAndroidUpdate().catch(() => {}), 2000);
