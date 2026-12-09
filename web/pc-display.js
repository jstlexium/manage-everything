'use strict';
// PC (app Rust) : page Écran = port de Pages/DisplayPage + ViewModels/DisplayViewModel + MonitorItem.cs.
if (window.PC) (() => {
  const ORIENT = ['Paysage', 'Portrait', 'Paysage (retourné)', 'Portrait (retourné)'];
  const S = { sel: null }; // écran choisi (nom GDI), gardé d'une visite à l'autre
  const ddc = {}; // par écran : 'loading' | null (pas de DDC/CI) | {brightness, contrast}

  /** « Garder ces paramètres d'affichage ? » ; sans réponse en 15 s : on rétablit, comme Windows. */
  const confirmKeep = () => new Promise((ok) => {
    let left = 15;
    const msg = h('p', '');
    const tick = () => { msg.textContent = `${tr('Retour aux paramètres précédents dans')} ${left} s.`; };
    const done = (v) => { clearInterval(t); closeSheet(); ok(v); };
    const t = setInterval(() => { left--; tick(); if (left <= 0) done(false); }, 1000);
    tick();
    openSheet(h('h2', 'Garder ces paramètres d\'affichage ?'), msg,
      h('div.row', h('button.btn', { onclick: () => done(true) }, 'Garder'), h('button.btn.ghost', { onclick: () => done(false) }, 'Rétablir')));
    sheet.querySelector('.sheet-close').addEventListener('click', () => done(false), { once: true });
  });

  async function render({ live }) {
    let list = await call('disp.list');
    let changing = false, dragging = false;
    if (!list.some((d) => d.gdi === S.sel)) S.sel = list[0] && list[0].gdi;
    const cur = () => list.find((d) => d.gdi === S.sel);
    const layout = h('div', { style: { position: 'relative', height: '260px' } });
    const props = h('div');
    const image = h('div');

    /** Applique, relit, puis demande confirmation ; « Rétablir » ou pas de réponse : on remet l'état d'avant. */
    async function withConfirm(apply, revert) {
      if (changing) return;
      changing = true;
      try {
        const ok = await apply();
        await reload();
        if (ok && !await confirmKeep()) { await revert(); await reload(); }
      } finally { changing = false; }
    }

    function drawLayout() {
      const ms = list.filter((d) => d.bounds);
      layout.replaceChildren();
      if (!ms.length) return;
      const W = layout.clientWidth || 800, H = 260, M = 36, G = 6;
      const minX = Math.min(...ms.map((d) => d.bounds[0])), minY = Math.min(...ms.map((d) => d.bounds[1]));
      const tw = Math.max(...ms.map((d) => d.bounds[0] + d.bounds[2])) - minX, th = Math.max(...ms.map((d) => d.bounds[1] + d.bounds[3])) - minY;
      const k = Math.min((W - 2 * M) / tw, (H - 2 * M) / th);
      const ox = (W - tw * k) / 2, oy = (H - th * k) / 2;
      ms.forEach((d) => {
        const n = list.indexOf(d) + 1, on = d.gdi === S.sel;
        const w = Math.max(d.bounds[2] * k - G, 40), ht = Math.max(d.bounds[3] * k - G, 30);
        const summary = d.current ? `${d.current[0]} × ${d.current[1]} · ${d.current[2]} Hz` : '';
        layout.append(h('button', {
          title: `${d.name} · ${summary}`, onclick: () => { S.sel = d.gdi; drawAll(); },
          style: { position: 'absolute', left: ox + (d.bounds[0] - minX) * k + G / 2 + 'px', top: oy + (d.bounds[1] - minY) * k + G / 2 + 'px',
            width: w + 'px', height: ht + 'px', borderRadius: '8px', background: on ? 'var(--panel2)' : 'var(--bg)',
            border: on ? '2px solid var(--accent)' : '1px solid var(--line)', display: 'grid', placeItems: 'center' },
        }, h('div.center',
          h('div', { style: { fontSize: Math.min(44, Math.max(18, ht * 0.28)) + 'px', fontWeight: 650, color: on ? 'var(--accent)' : 'var(--text)' } }, String(n)),
          ht > 80 && w > 120 ? [h('div.small', d.name), h('div.small.muted', summary)] : null),
        // L'écran principal porte la barre des tâches, comme dans Windows.
        d.primary ? h('i', { style: { position: 'absolute', bottom: '6px', left: '30%', right: '30%', height: '4px', borderRadius: '2px',
          background: on ? 'var(--accent)' : 'var(--dim)' } }) : null));
      });
    }

    function drawProps() {
      const d = cur();
      if (!d) return props.replaceChildren(h('p.muted', 'Aucun écran.'));
      const [cw, ch, chz] = d.current || [0, 0, 0];
      const native = d.modes.reduce((a, m) => (m[0] * m[1] > a[0] * a[1] ? m : a), [0, 0]);
      const res = [...new Map(d.modes.map((m) => [m[0] + 'x' + m[1], m])).values()]
        .sort((a, b) => b[0] * b[1] - a[0] * a[1] || b[0] - a[0]);
      const ratesFor = (w, ht) => [...new Set(d.modes.filter((m) => m[0] === w && m[1] === ht).map((m) => m[2]))].sort((a, b) => b - a);
      const setMode = (w, ht, hz) => withConfirm(() => call('disp.mode', { id: d.gdi, w, h: ht, hz }), () => call('disp.mode', { id: d.gdi, w: cw, h: ch, hz: chz }));
      const row = (label, cap, control) => h('div.pc-row', h('div.grow', h('div', label), cap ? h('div.small.muted', cap) : null), control);
      const sc = d.scale;
      props.replaceChildren(
        h('div.row', h('span', { style: { fontSize: '20px', fontWeight: 650 } }, String(list.indexOf(d) + 1)),
          h('div.grow', h('div', { style: { fontWeight: 650 } }, d.name, d.primary ? h('span.chip', { style: { marginLeft: '8px' } }, 'Principal') : null),
            h('div.small.muted', d.current ? `${cw} × ${ch} · ${chz} Hz` : ''))),
        h('div.cap', { style: { marginTop: '14px' } }, 'AFFICHAGE'),
        row('Résolution', null, h('select', { onchange: (e) => {
          const [w, ht] = e.target.value.split('x').map(Number);
          const rates = ratesFor(w, ht);
          // Garder la fréquence actuelle si la nouvelle résolution la propose, sinon prendre la plus haute.
          setMode(w, ht, rates.includes(chz) ? chz : rates[0]);
        } }, res.map((m) => h('option', { value: m[0] + 'x' + m[1], selected: m[0] === cw && m[1] === ch },
          m[0] === native[0] && m[1] === native[1] ? `${m[0]} × ${m[1]}  (${tr('native')})` : `${m[0]} × ${m[1]}`)))),
        row('Fréquence', null, h('select', { onchange: (e) => setMode(cw, ch, +e.target.value) },
          ratesFor(cw, ch).map((hz) => h('option', { value: hz, selected: hz === chz }, `${hz} Hz`)))),
        row('Orientation', 'Paysage ou portrait', h('select', { onchange: (e) => {
          const before = d.orientation;
          withConfirm(() => call('disp.orientation', { id: d.gdi, o: +e.target.value }), () => call('disp.orientation', { id: d.gdi, o: before }));
        } }, ORIENT.map((o, i) => h('option', { value: i, selected: i === d.orientation }, o)))),
        // Comme dans Paramètres : appliqué tout de suite, sans confirmation.
        row('Échelle', 'Taille du texte et des applis', h('select', { disabled: !sc, onchange: (e) => call('disp.scale', { id: d.gdi, percent: +e.target.value }).then(reload) },
          (sc ? sc.steps : []).map((s) => h('option', { value: s, selected: s === sc.current }, s === sc.recommended ? `${s} % (${tr('recommandé')})` : `${s} %`)))),
        h('div.cap', { style: { marginTop: '14px' } }, 'COULEUR'),
        row('HDR', d.hdr.supported ? 'Couleurs et luminosité étendues.' : 'Cet écran ne gère pas le HDR.',
          h('input', { type: 'checkbox', disabled: !d.hdr.supported, checked: d.hdr.enabled,
            // Windows met un instant à basculer : on relit l'état réel ensuite.
            onchange: async (e) => { await call('disp.hdr', { id: d.gdi, on: e.target.checked }); setTimeout(reload, 800); } })),
        h('div.cap', { style: { marginTop: '14px' } }, 'BUREAU'),
        row('Écran principal', d.primary ? 'C\'est l\'écran principal.' : 'Barre des tâches et nouvelles fenêtres s\'ouvrent sur l\'écran principal.',
          h('button.btn.small', { disabled: d.primary, onclick: () => {
            const before = (list.find((x) => x.primary) || {}).gdi;
            withConfirm(() => call('disp.primary', { id: d.gdi }), () => before ? call('disp.primary', { id: before }) : false);
          } }, 'Définir')));
    }

    const slider = (label, cap, min, value, onInput) => {
      const out = h('span', { style: { width: '32px', textAlign: 'right' } }, String(value));
      return h('div.pc-row', h('div', { style: { width: '160px' } }, h('div', label), cap ? h('div.small.muted', cap) : null),
        h('input.grow', { type: 'range', min, max: 100, value,
          onpointerdown: () => { dragging = true; }, onpointerup: () => { dragging = false; },
          oninput: (e) => { out.textContent = e.target.value; onInput(+e.target.value); } }), out);
    };
    function drawImage() {
      const d = cur();
      if (!d) return image.replaceChildren();
      const st = ddc[d.gdi];
      image.replaceChildren(...[h('div.cap', 'IMAGE', h('span.muted', { style: { marginLeft: '8px', fontWeight: 400 } }, d.name)),
        st === 'loading' || st === undefined ? h('div.row.muted', spinner(), 'Lecture des réglages de l\'écran…')
          : st === null ? slider('Atténuation', 'Voile logiciel · sans DDC/CI', 10, d.soft, (v) => { d.soft = v; call('disp.soft', { id: d.gdi, value: v }); })
            : [slider('Luminosité', null, 0, st.brightness, (v) => { st.brightness = v; call('disp.ddcWrite', { id: d.gdi, which: 0, value: v }); }),
              st.contrast != null ? slider('Contraste', null, 0, st.contrast, (v) => { st.contrast = v; call('disp.ddcWrite', { id: d.gdi, which: 1, value: v }); }) : null]]
        .flat().filter(Boolean));
      if (st === undefined) {
        ddc[d.gdi] = 'loading';
        call('disp.ddcRead', { id: d.gdi }).catch(() => null).then((r) => { ddc[d.gdi] = r; if (cur() === d || cur()?.gdi === d.gdi) drawImage(); });
      }
    }

    const drawAll = () => { drawLayout(); drawProps(); drawImage(); };
    async function reload() { list = await call('disp.list'); if (!list.some((d) => d.gdi === S.sel)) S.sel = list[0] && list[0].gdi; drawLayout(); drawProps(); }

    // Résolution, orientation, échelle et disposition peuvent changer ailleurs (Paramètres, panneau NVIDIA, jeu) : on relit chaque seconde.
    let sig = JSON.stringify(list);
    const timer = setInterval(async () => {
      if (!live()) return clearInterval(timer);
      if (changing || dragging || document.activeElement?.tagName === 'SELECT') return;
      const next = await call('disp.list');
      const s = JSON.stringify(next);
      if (s !== sig) { sig = s; list = next; drawLayout(); drawProps(); }
    }, 1000);
    window.addEventListener('resize', () => live() && drawLayout());

    setTimeout(drawAll, 0); // la disposition a besoin de la largeur réelle : une fois la page posée
    return [
      h('div.row', h('p.muted.grow', 'Disposition, résolution, fréquence, HDR et luminosité'),
        h('button.btn.ghost.small', { onclick: () => call('settings', { page: 'display' }) }, 'Paramètres d\'affichage')),
      h('div.pc-card', h('div.row', h('div.cap.grow', 'DISPOSITION'), h('span.small.muted', 'Clique sur un écran pour le régler')), layout),
      h('div.pc-card', image),
      h('div.pc-card', h('div.cap', 'PROPRIÉTÉS'), props),
    ];
  }

  GAMES.push({ id: 'display', pc: true, name: 'Écran', label: 'Écran', glyph: '🖥', tabs: [{ id: 'main', label: 'Écran', render }] });
})();
