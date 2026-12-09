'use strict';
// PC (app Rust) : page Profils = port de Pages/ProfilesPage + ProfilesViewModel, Profiles/ProfileStore, ProfileApplier, BuiltInPresets.
// Même fichier que l'app C# : %LOCALAPPDATA%\ManageEverything\profiles.json. Les valeurs viennent toujours de l'état réel du PC.
if (window.PC) (() => {
  const ICON_FONT = "'Segoe Fluent Icons','Segoe MDL2 Assets'";
  const G = { sound: '', display: '', wallpaper: '', power: '', apps: '' };
  const GLYPHS = ['', '', '', '', '', '', '', '', '', '', '', '', '', '', '', ''];
  const RETIRED = ['work', 'movie', 'evening', 'eco'];
  const HIGH = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c';
  const PLANS = { '381b4222-f694-41f0-9685-ff5bb260df2e': 'Utilisation normale', [HIGH]: 'Performances élevées',
    'a1841308-3541-4fab-bc81-f71556f20b4a': 'Économie d\'énergie', 'e9a42b02-d5df-448d-aa00-03f14749eb61': 'Performances optimales' };
  const glyph = (g, size = 18) => h('span', { style: { fontFamily: ICON_FONT, fontSize: size + 'px', lineHeight: 1 } }, g);
  const fileName = (p) => (p || '').split('\\').pop();
  const same = (a, b) => (a || '').toLowerCase() === (b || '').toLowerCase();

  const blank = () => ({
    Id: crypto.randomUUID().replace(/-/g, ''), Name: '', Glyph: GLYPHS[0], Description: '', IsBuiltIn: false, BuiltInKey: null, LastApplied: null,
    Sound: { Include: false, OutputId: null, OutputName: null, SetVolume: false, Volume: 50, MuteMode: 0, AppVolumes: [] },
    Display: { Include: false, RefreshRule: 0, HdrRule: 0, SetBrightness: false, Brightness: 100, Monitors: [] },
    Wallpaper: { Include: false, Slots: [], Playback: 0, Audio: 0, Icons: 0 },
    Power: { Include: false, PlanGuid: null, PlanName: null },
    Apps: { Include: false, Launch: [], Close: [] },
  });
  // Preset fourni avec l'app : un seul, « Jeu ». Des règles (« fréquence la plus haute ») plutôt que des valeurs exactes.
  const gamePreset = () => Object.assign(blank(), { BuiltInKey: 'game', IsBuiltIn: true, Name: 'Jeu', Glyph: '',
    Power: { Include: true, PlanGuid: HIGH, PlanName: 'High performance' },
    Display: { Include: true, RefreshRule: 1, HdrRule: 0, SetBrightness: false, Brightness: 100, Monitors: [] },
    Wallpaper: { Include: true, Slots: [], Playback: 2, Audio: 0, Icons: 0 } });
  /** Complète un profil lu sur le disque (anciens fichiers, champs absents). */
  const fill = (p) => { const b = blank(); for (const k of ['Sound', 'Display', 'Wallpaper', 'Power', 'Apps']) p[k] = Object.assign(b[k], p[k] || {}); return Object.assign(b, p); };

  async function loadStore() {
    const raw = await call('prof.load');
    const store = Object.assign({ Profiles: [], ActiveId: null, SeededPresets: [] }, raw || {});
    store.Profiles = (store.Profiles || []).map(fill);
    let changed = !raw;
    // Anciens presets (Bureau, Film, Soirée, Économie) : retirés.
    const before = store.Profiles.length;
    store.Profiles = store.Profiles.filter((p) => !(p.IsBuiltIn && RETIRED.includes(p.BuiltInKey)));
    changed ||= store.Profiles.length !== before;
    const preset = gamePreset();
    const existing = store.Profiles.find((p) => p.BuiltInKey === 'game');
    if (!store.SeededPresets.includes('game')) {
      store.SeededPresets.push('game');
      if (!existing) store.Profiles.unshift(preset);
      changed = true;
    } else if (!store.SeededPresets.includes('game-v2') && existing) {
      // Ancien « Jeu » (luminosité, son…) : remplacé par la version simple, au même endroit.
      preset.Id = existing.Id;
      store.Profiles[store.Profiles.indexOf(existing)] = preset;
      changed = true;
    }
    if (!store.SeededPresets.includes('game-v2')) { store.SeededPresets.push('game-v2'); changed = true; }
    if (store.ActiveId && !store.Profiles.some((p) => p.Id === store.ActiveId)) store.ActiveId = null;
    if (changed) await call('prof.save', { data: store });
    return store;
  }

  // ======================= Descriptions =======================
  const displayName = (p) => p.IsBuiltIn ? tr(p.Name) : (p.Name.trim() ? p.Name : tr('Sans nom'));
  const D = {
    sound: (p) => {
      const s = p.Sound, parts = [];
      if (s.OutputName) parts.push(s.OutputName);
      if (s.MuteMode === 2) parts.push(tr('muet')); else if (s.SetVolume) parts.push(`${Math.round(s.Volume)} %`);
      return parts.join(' · ');
    },
    display: (p) => {
      const d = p.Display, parts = d.Monitors.filter((m) => m.Width > 0).map((m) => `${m.Width}×${m.Height} ${m.Hz} Hz`);
      if (d.RefreshRule === 1) parts.push(tr('Fréquence la plus haute')); else if (d.RefreshRule === 2) parts.push('60 Hz');
      if (d.HdrRule === 1 || d.Monitors.some((m) => m.HdrMode === 1)) parts.push('HDR');
      const dim = d.SetBrightness ? d.Brightness : Math.min(100, ...d.Monitors.filter((m) => m.SetBrightness).map((m) => m.Brightness));
      if (dim < 99.5) parts.push(`${tr('luminosité')} ${Math.round(dim)} %`);
      return parts.join(' · ');
    },
    wallpaper: (p) => {
      const w = p.Wallpaper, parts = [...new Set(w.Slots.map((s) => s.Title).filter(Boolean))];
      // Sans fond précis, la ligne dit de quoi elle parle : « Fond d'écran en pause ».
      const named = parts.length > 0;
      if (w.Playback === 2) parts.push(tr(named ? 'en pause' : 'Fond d\'écran en pause'));
      else if (w.Playback === 3) parts.push(tr(named ? 'arrêté' : 'Fond d\'écran arrêté'));
      if (w.Audio === 2) parts.push(tr(parts.length ? 'sans son' : 'Fond d\'écran sans son'));
      return parts.join(' · ');
    },
    power: (p) => p.Power.PlanGuid ? tr(PLANS[p.Power.PlanGuid.toLowerCase()] || p.Power.PlanName || p.Power.PlanGuid) : '',
    apps: (p) => p.Apps.Launch.length ? `${tr('Ouvre')} ${p.Apps.Launch.map((a) => a.Name).join(', ')}` : '',
  };
  const PARTS = [['power', 'Power', 'Alimentation'], ['display', 'Display', 'Écrans'], ['sound', 'Sound', 'Son'], ['wallpaper', 'Wallpaper', 'Fond d\'écran'], ['apps', 'Apps', 'Ouvrir des applications']];
  const lines = (p) => PARTS.filter(([k, part]) => p[part].Include && D[k](p)).map(([k]) => [G[k], D[k](p)]);

  // ======================= Photographie =======================
  async function capture(p) {
    const st = await call('snd.state');
    const s = p.Sound;
    s.OutputId = st.default; s.OutputName = st.outputs.find((o) => o.id === st.default)?.name || null;
    if (st.master) { s.SetVolume = true; s.Volume = st.master.volume; s.MuteMode = st.master.muted ? 2 : 1; }
    s.AppVolumes = [];
    for (const a of st.apps) {
      if (a.key === 'system' || !a.exe || s.AppVolumes.some((x) => same(x.Exe, fileName(a.exe)))) continue;
      s.AppVolumes.push({ Exe: fileName(a.exe), Name: a.name, Volume: a.volume, Muted: a.muted });
    }
    s.Include = true;

    const d = p.Display;
    Object.assign(d, { RefreshRule: 0, HdrRule: 0, SetBrightness: false });
    d.Monitors = (await call('disp.list')).map((m) => ({ Name: m.name, GdiName: m.gdi, Width: m.current?.[0] || 0, Height: m.current?.[1] || 0, Hz: m.current?.[2] || 0,
      HdrMode: m.hdr.supported ? (m.hdr.enabled ? 1 : 2) : 0, SetBrightness: true, Brightness: m.soft }));
    d.Include = d.Monitors.length > 0;

    const w = p.Wallpaper;
    Object.assign(w, { Slots: [], Playback: 0, Audio: 0, Icons: 0 });
    const ws = await call('wp.state');
    if (ws.installed) {
      const lib = (await call('wp.library')).items || [];
      w.Slots = Object.entries(ws.current).sort((a, b) => a[0] - b[0]).map(([mon, key]) => {
        const it = lib.find((i) => i.key === key);
        return { Monitor: +mon, ProjectJson: it ? it.project : key + '\\project.json', Title: it ? it.title : fileName(key) };
      });
    }
    w.Include = w.Slots.length > 0;

    const pw = await call('prof.power');
    Object.assign(p.Power, { PlanGuid: pw.active, PlanName: null, Include: !!pw.active });
  }

  // ======================= Application =======================
  async function apply(p) {
    const done = [], problems = [];
    const step = async (part, fn) => { try { await fn(); } catch (e) { problems.push(`${tr(part)} : ${e.message}`); } };

    await step('Alimentation', async () => {
      const guid = (p.Power.PlanGuid || '').toLowerCase();
      if (!p.Power.Include || !guid) return;
      const pw = await call('prof.power');
      const name = D.power(p);
      if (!pw.plans.includes(guid)) return problems.push(`${tr('Le mode d\'alimentation')} « ${name} » ${tr('n\'existe pas sur ce PC.')}`);
      if (pw.active === guid) return;
      if (await call('prof.setPower', { id: guid })) done.push(`${tr('Alimentation :')} ${name}`);
      else problems.push(`${tr('Windows a refusé le mode d\'alimentation')} « ${name} ».`);
    });

    await step('Applications', async () => {
      const a = p.Apps;
      if (!a.Include || a.Launch.length + a.Close.length === 0) return;
      const running = await call('apps.scan');
      for (const e of a.Close) {
        const targets = running.filter((r) => same(fileName(r.exe), fileName(e.Path)));
        if (!targets.length) continue;
        // Une fenêtre reçoit « fermer » (elle peut demander d'enregistrer) ; le reste est arrêté.
        for (const t of targets) if (!(t.kind === 'window' && await call('apps.close', { procs: t.procs }) > 0)) await call('apps.kill', { procs: t.procs });
        done.push(`${tr('Fermé :')} ${e.Name}`);
      }
      for (const e of a.Launch) {
        if (running.some((r) => same(r.exe, e.Path))) continue;
        try { await call('prof.launch', { path: e.Path }); done.push(`${tr('Lancé :')} ${e.Name}`); }
        catch { problems.push(`${tr('Introuvable :')} ${e.Path}`); }
      }
    });

    await step('Écran', async () => {
      const d = p.Display;
      if (!d.Include) return;
      const list = await call('disp.list');
      // Retrouve l'écran : par son nom (EDID) s'il est unique, sinon par son nom GDI.
      const match = (s, info) => list.filter((x) => x.name === info.name).length === 1 ? s.Name === info.name : s.Name === info.name && same(s.GdiName, info.gdi);
      for (const info of list) {
        const snap = d.Monitors.find((s) => match(s, info));
        const cur = info.current;
        // Mode : celui enregistré pour cet écran, sinon la règle « tous les écrans ».
        let target = null;
        if (snap && snap.Width > 0) target = [snap.Width, snap.Height, snap.Hz];
        else if (d.RefreshRule && cur) {
          const rates = [...new Set(info.modes.filter((m) => m[0] === cur[0] && m[1] === cur[1]).map((m) => m[2]))];
          if (rates.length) {
            const hz = d.RefreshRule === 1 ? Math.max(...rates) : rates.sort((x, y) => Math.abs(x - 60) - Math.abs(y - 60) || y - x)[0];
            target = [cur[0], cur[1], hz];
          }
        }
        if (target && (!cur || target.some((v, i) => v !== cur[i]))) {
          const txt = `${target[0]} × ${target[1]} ${tr('à')} ${target[2]} Hz`;
          if (await call('disp.mode', { id: info.gdi, w: target[0], h: target[1], hz: target[2] })) done.push(`${info.name} : ${txt}`);
          else problems.push(`${info.name} : ${tr('Windows a refusé')} ${txt}.`);
        }
        const want = snap && snap.HdrMode ? snap.HdrMode : d.HdrRule;
        if (want && info.hdr.supported && info.hdr.enabled !== (want === 1)) {
          const on = want === 1;
          if (await call('disp.hdr', { id: info.gdi, on }).catch(() => false)) done.push(`${info.name} : ${tr(on ? 'HDR activé' : 'HDR désactivé')}`);
          else problems.push(`${info.name} : ${tr('Windows a refusé de changer le HDR.')}`);
        }
        const level = snap && snap.SetBrightness ? snap.Brightness : d.SetBrightness ? d.Brightness : null;
        if (level != null && Math.abs(info.soft - level) > 0.5) {
          await call('disp.soft', { id: info.gdi, value: level });
          done.push(`${info.name} : ${tr('luminosité')} ${Math.round(level)} %`);
        }
      }
      for (const s of d.Monitors) if (!list.some((info) => match(s, info))) problems.push(`${tr('Écran non branché :')} ${s.Name}`);
    });

    await step('Son', async () => {
      const s = p.Sound;
      if (!s.Include) return;
      let st = await call('snd.state');
      if (s.OutputId) {
        const out = st.outputs.find((o) => o.id === s.OutputId) || st.outputs.find((o) => o.name === s.OutputName);
        if (!out) problems.push(`${tr('Sortie audio absente :')} ${s.OutputName || s.OutputId}`);
        else if (st.default !== out.id) { await call('snd.default', { id: out.id }); done.push(`${tr('Sortie audio :')} ${out.name}`); st = await call('snd.state'); }
      }
      if (st.master) {
        if (s.SetVolume) { await call('snd.set', { key: 'master', volume: s.Volume }); done.push(`${tr('Volume général :')} ${Math.round(s.Volume)} %`); }
        if (s.MuteMode && st.master.muted !== (s.MuteMode === 2)) {
          await call('snd.set', { key: 'master', mute: s.MuteMode === 2 });
          done.push(tr(s.MuteMode === 2 ? 'Son coupé' : 'Son rétabli'));
        }
      }
      const changed = new Set();
      for (const a of st.apps) {
        const v = a.exe && a.key !== 'system' && s.AppVolumes.find((x) => same(x.Exe, fileName(a.exe)));
        if (!v) continue;
        await call('snd.set', { key: a.key, volume: v.Volume, mute: v.Muted });
        changed.add(v.Name);
      }
      if (changed.size) done.push(`${tr('Volume des applications :')} ${[...changed].join(', ')}`);
    });

    await step('Fond d\'écran', async () => {
      const w = p.Wallpaper;
      if (!w.Include || (!w.Slots.length && w.Playback + w.Audio + w.Icons === 0)) return;
      const ws = await call('wp.state');
      if (!ws.installed) return problems.push(tr('Wallpaper Engine n\'est pas installé.'));
      // Rien à afficher et Wallpaper Engine fermé : inutile de le lancer pour le mettre en pause.
      if (!w.Slots.length && !ws.running) return;
      for (const slot of w.Slots) {
        try { await call('wp.command', { command: 'openWallpaper', file: slot.ProjectJson, monitor: slot.Monitor }); done.push(`${tr('Fond d\'écran')} ${slot.Monitor + 1} : ${slot.Title}`); }
        catch { problems.push(`${tr('Fond d\'écran introuvable :')} ${slot.Title}`); }
      }
      const pb = { 1: 'play', 2: 'pause', 3: 'stop' }[w.Playback];
      if (pb) { await call('wp.command', { command: pb }); done.push(tr({ 1: 'Fond d\'écran : lecture', 2: 'Fond d\'écran : en pause', 3: 'Fond d\'écran : arrêté' }[w.Playback])); }
      if (w.Audio) { await call('wp.command', { command: w.Audio === 2 ? 'mute' : 'unmute' }); done.push(tr(w.Audio === 2 ? 'Fond d\'écran : sans son' : 'Fond d\'écran : avec son')); }
      if (w.Icons) { await call('wp.command', { command: w.Icons === 2 ? 'hideIcons' : 'showIcons' }); done.push(tr(w.Icons === 2 ? 'Icônes du bureau masquées' : 'Icônes du bureau affichées')); }
    });
    return { done, problems };
  }

  // ======================= Page =======================
  async function render() {
    const store = await loadStore();
    let busy = false;
    const save = () => call('prof.save', { data: store });
    const status = h('div');
    const setStatus = (text, error) => status.replaceChildren(text ? h('div.pc-card', { style: { borderLeft: `4px solid ${error ? 'var(--gold, #e8a33d)' : 'var(--good, #3ecf8e)'}`, padding: '10px 14px' } },
      h('div.row', h('span.grow', text), h('button.btn.ghost.small', { onclick: () => status.replaceChildren() }, '✕'))) : '');
    const cards = h('div.grid', { style: { gridTemplateColumns: 'repeat(auto-fill, minmax(280px, 1fr))' } });
    const hint = h('div');

    function draw() {
      hint.replaceChildren(...(store.Profiles.every((p) => p.IsBuiltIn) ? [h('div.pc-card', h('div.cap', 'Comment ça marche'),
        h('p.small', '1. Règle ton PC comme tu l\'aimes (son, écrans, fond d\'écran…).  2. « Enregistrer ma config actuelle » et donne-lui un nom.  3. Plus tard, « Appliquer » remet tout comme ça.'))] : []));
      cards.replaceChildren(...store.Profiles.map((p) => {
        const ls = lines(p);
        return h('div.pc-card', { style: { marginBottom: 0, display: 'flex', flexDirection: 'column', gap: '8px', outline: p.Id === store.ActiveId ? '2px solid var(--accent)' : 'none' } },
          h('div.row', glyph(p.Glyph || GLYPHS[0], 22), h('b.grow', displayName(p)), p.Id === store.ActiveId ? h('span.chip', 'Actif') : null,
            h('button.btn.ghost.small', { title: tr('Plus d\'options'), onclick: (e) => window.pcMenu(e, [['Modifier', () => edit(p)], ['Supprimer', () => remove(p)]]) }, '⋯')),
          ls.length ? h('div', ls.map(([g, t]) => h('div.row.small', { style: { gap: '8px', margin: '3px 0' } }, glyph(g, 14), h('span.muted', t))))
            : h('p.small.muted', 'Ne change rien pour l\'instant : « Modifier » pour choisir quoi appliquer.'),
          h('div.grow'),
          h('button.btn', { disabled: busy, onclick: () => applyProfile(p) }, 'Appliquer'));
      }));
    }

    async function applyProfile(p) {
      if (busy) return;
      busy = true; draw();
      setStatus(`${tr('Application de')} « ${displayName(p)} »…`, false);
      try {
        const r = await apply(p);
        store.ActiveId = p.Id; p.LastApplied = new Date().toISOString();
        await save();
        if (r.problems.length) setStatus(`« ${displayName(p)} » ${tr('appliqué, sauf :')} ${r.problems.join(' · ')}`, true);
        else setStatus(`« ${displayName(p)} » ${tr('appliqué.')}`, false);
      } catch (e) { setStatus(`${tr('Impossible d\'appliquer')} « ${displayName(p)} » : ${e.message}`, true); }
      busy = false; draw();
    }

    function remove(p) {
      const done = async (yes) => {
        closeSheet();
        if (!yes) return;
        store.Profiles = store.Profiles.filter((x) => x !== p);
        if (store.ActiveId === p.Id) store.ActiveId = null;
        await save(); draw();
        setStatus(`« ${displayName(p)} » ${tr('supprimé.')}`, false);
      };
      openSheet(h('h2', `${tr('Supprimer')} « ${displayName(p)} » ?`), h('p', 'Les réglages du PC ne changent pas.'),
        h('div.row', h('button.btn', { onclick: () => done(true) }, 'Supprimer'), h('button.btn.ghost', { onclick: () => done(false) }, 'Annuler')));
    }

    async function captureInto(p, keep) {
      if (busy) return false;
      busy = true;
      try {
        const choices = [p.Sound.Include, p.Display.Include, p.Wallpaper.Include, p.Power.Include];
        await capture(p);
        // Une partie décochée le reste ; une partie cochée reste cochée si on a pu la lire.
        if (keep) [p.Sound, p.Display, p.Wallpaper, p.Power].forEach((part, i) => { part.Include = part.Include && choices[i]; });
        return true;
      } catch (e) { setStatus(`${tr('Impossible de lire les réglages actuels :')} ${e.message}`, true); return false; }
      finally { busy = false; }
    }

    async function create() {
      const p = blank();
      let n = 1, name = tr('Mon profil');
      while (store.Profiles.some((x) => x.Name === name) && ++n < 1000) name = `${tr('Mon profil')} ${n}`;
      p.Name = name;
      if (await captureInto(p, false)) editor(p, true);
    }
    const edit = (p) => editor(JSON.parse(JSON.stringify(p)), false);

    /** Dialogue : nom, icône, ce que le profil change. Rien n'est enregistré avant « Enregistrer ». */
    function editor(draft, isNew) {
      const body = h('div');
      const drawEditor = () => {
        const name = h('input', { value: draft.Name, style: { flex: 1 }, oninput: (e) => { draft.Name = e.target.value; } });
        const iconBtn = h('button.btn.ghost', { title: tr('Changer l\'icône') }, glyph(draft.Glyph || GLYPHS[0], 20));
        const icons = h('div', { hidden: true, style: { display: 'grid', gridTemplateColumns: 'repeat(8, 36px)', gap: '4px', margin: '6px 0' } },
          GLYPHS.map((g) => h('button.btn.ghost.small', { onclick: () => { draft.Glyph = g; drawEditor(); } }, glyph(g, 16))));
        iconBtn.onclick = () => { icons.hidden = !icons.hidden; icons.style.display = icons.hidden ? 'none' : 'grid'; };
        icons.style.display = 'none';
        const part = (key, prop, label) => {
          const text = D[key](draft);
          if (!text) return null;
          return h('label.row', { style: { margin: '6px 0', alignItems: 'flex-start' } },
            h('input', { type: 'checkbox', checked: draft[prop].Include, onchange: (e) => { draft[prop].Include = e.target.checked; } }),
            glyph(G[key], 16), h('div', h('div', label), h('div.small.muted', text)));
        };
        const apps = h('div', draft.Apps.Launch.map((a) => h('div.row.small', { style: { margin: '3px 0 3px 28px' } }, h('span.grow', a.Name, h('span.muted', ` · ${a.Path}`)),
          h('button.btn.ghost.small', { title: tr('Retirer'), onclick: () => { draft.Apps.Launch = draft.Apps.Launch.filter((x) => x !== a); drawEditor(); } }, '✕'))));
        const addApp = (path, label) => {
          if (draft.Apps.Launch.some((a) => same(a.Path, path))) return;
          draft.Apps.Launch.push({ Path: path, Name: label });
          draft.Apps.Include = true;
          drawEditor();
        };
        // Menu « Ajouter une application » : parcourir, ou un programme ouvert.
        const addBtn = h('button.btn.ghost.small', { style: { marginLeft: '28px' }, onclick: async (e) => {
          const running = (await call('apps.scan')).filter((a) => a.kind !== 'background')
            .filter((a, i, all) => all.findIndex((b) => same(b.exe, a.exe)) === i).sort((a, b) => a.name.localeCompare(b.name, LOCALE, { sensitivity: 'base' }));
          window.pcMenu(e, [['Parcourir…', async () => { const f = await call('prof.pick'); if (f) addApp(f, fileName(f).replace(/\.[^.]+$/, '')); }],
            ...(running.length ? [null, ...running.map((a) => [a.name, () => addApp(a.exe, a.name)])] : [])]);
        } }, '+ Ajouter une application');
        body.replaceChildren(...[
          h('h2', isNew ? 'Nouveau profil' : 'Modifier le profil'),
          h('div.row', iconBtn, name), icons,
          h('div.cap', { style: { marginTop: '12px' } }, 'QUAND JE L\'APPLIQUE, ÇA CHANGE'),
          ...PARTS.slice(0, 4).map(([k, prop, label]) => part(k, prop, label)).filter(Boolean),
          h('label.row', { style: { margin: '6px 0' } }, h('input', { type: 'checkbox', checked: draft.Apps.Include, onchange: (e) => { draft.Apps.Include = e.target.checked; } }),
            glyph(G.apps, 16), h('span', 'Ouvrir des applications')),
          apps, addBtn,
          isNew ? null : h('div', { style: { marginTop: '10px' } }, h('button.btn.ghost.small', { onclick: async () => { if (await captureInto(draft, true)) drawEditor(); } }, 'Remplacer par ma config actuelle')),
          h('div.row', { style: { marginTop: '14px' } },
            h('button.btn', { onclick: async () => {
              const i = store.Profiles.findIndex((p) => p.Id === draft.Id);
              if (i >= 0) store.Profiles[i] = draft; else store.Profiles.push(draft);
              closeSheet(); await save(); draw();
            } }, isNew ? 'Enregistrer' : 'Enregistrer les changements'),
            h('button.btn.ghost', { onclick: closeSheet }, 'Annuler'))].filter(Boolean));
        if (isNew) setTimeout(() => { name.focus(); name.select(); }, 50);
      };
      drawEditor();
      openSheet(body);
    }

    draw();
    return [h('div.row', h('p.muted.grow', 'Enregistre ta config du moment, remets-la en un clic'), h('button.btn', { onclick: create }, 'Enregistrer ma config actuelle')),
      status, hint, cards];
  }

  // Profil choisi dans le menu de l'icône de la zone de notification : appliqué sans ouvrir la fenêtre.
  window.TAURI.event.listen('tray-profile', async ({ payload }) => {
    const store = await loadStore();
    const p = store.Profiles.find((x) => x.Id === payload);
    if (!p) return;
    await apply(p);
    store.ActiveId = p.Id; p.LastApplied = new Date().toISOString();
    await call('prof.save', { data: store });
    if (state.game && state.game.id === 'profiles') refresh();
  });

  GAMES.push({ id: 'profiles', pc: true, name: 'Profils', label: 'Profils', glyph: '🎛', tabs: [{ id: 'main', label: 'Profils', render }] });
})();
