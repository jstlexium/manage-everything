'use strict';
// PC (app Rust) : page Optimisation = port de Pages/OptimizationPage (profils Performance / Réseau, sauvegarde, compteur de FPS).
if (window.PC) (() => {
  async function render() {
    const data = await call('opt.load');
    let backup = data.backup, busy = false;
    const status = h('p.small', { style: { color: 'var(--accent)', minHeight: '18px' } });
    const backupText = h('span.small.muted');
    const restoreBtn = h('button.btn.ghost.small', { title: tr('Remet tous les réglages comme au moment de la sauvegarde'), onclick: restore }, '↺ Restaurer la sauvegarde');
    const applyBtns = [];
    const sync = () => {
      backupText.textContent = backup ? tr(`Sauvegarde du ${new Date(backup).toLocaleString(LOCALE, { dateStyle: 'short', timeStyle: 'short' })}`) : tr('Aucune sauvegarde');
      restoreBtn.disabled = busy || !backup;
      applyBtns.forEach((b) => { b.disabled = busy; });
    };
    async function run(fn) {
      if (busy) return;
      busy = true; sync();
      try { await fn(); } catch (e) { status.textContent = e.message; }
      busy = false; sync();
    }

    // Pas de sauvegarde : on l'impose avant toute optimisation (pas de bouton pour refuser).
    const ensureBackup = () => backup ? Promise.resolve() : new Promise((res) => openSheet(
      h('h2', 'Sauvegarder tes réglages actuels'),
      h('p', 'Avant d\'optimiser, l\'app enregistre l\'état actuel de tous les réglages touchés par les profils. Si le résultat ne te plaît pas, « Restaurer la sauvegarde » remet tout comme avant.'),
      h('button.btn', { onclick: async (e) => {
        e.currentTarget.disabled = true;
        backup = await call('opt.backup', { date: new Date().toISOString() });
        status.textContent = tr('Sauvegarde enregistrée.');
        closeSheet(); sync(); res();
      } }, 'Enregistrer la sauvegarde')));

    async function applyProfile(id, name) {
      await ensureBackup();
      run(async () => {
        status.textContent = `${tr('Application du profil')} ${tr(name)}…`;
        const r = await call('opt.apply', { profile: id });
        status.textContent = r.done === r.total
          ? `${tr('Profil')} ${tr(name)} ${tr('appliqué')} (${r.total} ${tr('réglages')}).`
          : `${tr('Profil')} ${tr(name)} : ${r.done} ${tr('réglages sur')} ${r.total} ${tr('appliqués (invite administrateur refusée ou réglage bloqué).')}`;
      });
    }
    function restore() {
      run(async () => {
        const r = await call('opt.restore');
        status.textContent = r.done === r.total ? tr('Réglages d\'origine restaurés.')
          : `${r.done} ${tr('réglages sur')} ${r.total} ${tr('restaurés (invite administrateur refusée ou réglage bloqué), réessaie.')}`;
      });
    }

    const profile = (id, title, name, intro, labels) => {
      const body = h('div', { hidden: true }, h('p.small.muted', intro), h('ul.small.muted', labels.map((l) => h('li', l))));
      const arrow = h('span', '▸');
      const btn = h('button.btn.small', { onclick: () => applyProfile(id, name) }, 'Appliquer');
      applyBtns.push(btn);
      return h('div.pc-card',
        h('div.row', h('button.row.grow', { title: tr('Afficher ou masquer le détail'), style: { textAlign: 'left' },
          onclick: () => { body.hidden = !body.hidden; arrow.textContent = body.hidden ? '▸' : '▾'; } }, arrow, h('span.cap', title)), btn),
        body);
    };

    // Le compteur survit à la page.
    const fps = h('input', { type: 'checkbox', checked: await call('opt.fpsState'), onchange: async (e) => {
      const on = e.target.checked;
      const ok = await call('opt.fps', { on });
      if (on && !ok) {
        e.target.checked = false;
        status.textContent = tr('Compteur de FPS non lancé : l\'autorisation administrateur a été refusée.');
      }
    } });

    sync();
    if (!backup) setTimeout(() => ensureBackup().then(sync), 0);
    return [
      h('div.row', h('p.muted.grow', 'Deux profils pour tirer le maximum du PC, avec retour arrière à tout moment'), backupText, restoreBtn),
      status,
      h('div.pc-card', h('div.row', h('span.cap.grow', 'AFFICHER LES FPS'), fps),
        h('p.small.muted', 'Petit compteur en haut à droite du jeu au premier plan. Demande une autorisation administrateur. Marche avec DirectX, OpenGL et Vulkan, en fenêtré ou plein écran fenêtré (un plein écran exclusif peut passer devant).')),
      profile('performance', 'PERFORMANCE', 'Performance', 'Coupe les animations et effets de Windows, active le mode Jeu, passe l\'alimentation et la carte graphique NVIDIA en performances maximales.', data.performance),
      profile('network', 'RÉSEAU', 'Réseau', 'Réduit la latence en jeu et empêche Windows de brider ou de partager ta connexion.', data.network),
      h('p.small.muted', 'Les réglages système demandent une autorisation administrateur (une seule invite). Certains ne prennent effet qu\'après une déconnexion ou un redémarrage. Les réglages de la carte graphique AMD ne sont pas pilotables : passe par le logiciel AMD.'),
    ];
  }

  GAMES.push({ id: 'optimize', pc: true, name: 'Optimisation', label: 'Optimisation', glyph: '🚀', tabs: [{ id: 'main', label: 'Optimisation', render }] });
})();
