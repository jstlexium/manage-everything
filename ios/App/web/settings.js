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
    h('h2', img('icons/valorant.png', 'mini'), 'Riot Games'),
    accountSwitcher(riotA.list.map((x) => ({ id: x.puuid, name: x.player, expired: x.puuid === riotA.active && !riot })), riotA.active,
      { use: (id) => Riot.use(id), add: () => Riot.add(), remove: (id) => Riot.remove(id) }, 'Ajouter un compte Riot'),
    h('h2', img('icons/fortnite.png', 'mini'), 'Epic Games'),
    accountSwitcher(epicA.list.map((x) => ({ id: x.accountId, name: x.name })), epicA.active,
      { use: epicUse, add: epicConnect, remove: epicDisconnect }, 'Ajouter un compte Epic'),
    h('p.small.muted', 'Les connexions se font sur les pages officielles : l\'app ne voit jamais tes mots de passe.'),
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
async function checkAndroidUpdate() {
  const current = await call('version').catch(() => null);
  if (!current || !/^\d/.test(current)) return; // build local « dev » : rien à comparer
  if (await showChangelog(current).catch(() => false)) return; // hors ligne : réessayé au prochain lancement
  const releases = parseOk(await http('https://api.github.com/repos/jstlexium/manage-everything/releases?per_page=20', GH_HEADERS));
  const last = releases.find((r) => (r.tag_name || '').startsWith('android-v'));
  const apk = last && (last.assets || []).find((a) => a.name.endsWith('.apk'));
  const latest = last && last.tag_name.slice('android-v'.length);
  if (!apk || !newer(latest, current)) return;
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
