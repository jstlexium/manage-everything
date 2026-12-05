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

// ---- Mise à jour Android : la dernière release « android-v<version> » de GitHub, téléchargée et installée dans l'app ----
// Android demande toujours confirmation ; la 1re fois, il faut autoriser l'app à installer des applications.
const newer = (a, b) => {
  const x = a.split('.').map(Number), y = b.split('.').map(Number);
  for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0);
  return false;
};
async function checkAndroidUpdate() {
  const current = await call('version').catch(() => null);
  if (!current || !/^\d/.test(current)) return; // build local « dev » : rien à comparer
  const releases = parseOk(await http('https://api.github.com/repos/jstlexium/manage-everything/releases?per_page=20',
    { headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'ManageEverything-Android' } }));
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
