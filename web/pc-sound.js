'use strict';
// PC (app Rust) : page Son = port de Pages/SoundPage + SoundViewModel (sortie par défaut, volume général, mélangeur, vu-mètres).
if (window.PC) (() => {
  const DECAY = 0.86; // retombée du vu-mètre par image (~30 i/s) : monte d'un coup, redescend en douceur
  const ICONS = new Map();
  const iconOf = (exe, glyph) => {
    const box = h('div', { style: { width: '32px', height: '32px', display: 'grid', placeItems: 'center', fontSize: '20px' } }, glyph);
    if (!exe) return box;
    if (!ICONS.has(exe)) ICONS.set(exe, call('apps.icon', { path: exe }).catch(() => null));
    ICONS.get(exe).then((u) => { if (u) box.replaceChildren(h('img', { src: u, alt: '', style: { width: '32px', height: '32px', objectFit: 'contain' } })); });
    return box;
  };

  async function render({ live }) {
    let st = await call('snd.state');
    let horizontal = localStorage.getItem('soundLayout') === 'horizontal';
    let dragging = 0;
    const chans = new Map(); // key → { el, slider, val, mute, meter, peak, muted }
    const output = h('select', { title: tr('Sortie par défaut de Windows'), onchange: async (e) => {
      try { await call('snd.default', { id: e.target.value }); } catch { /* refusé : on revient à la sortie réelle au prochain passage */ }
      await sync();
    } });
    const mixer = h('div');
    const summary = h('span.small.muted');

    function channel(key, name, glyph, exe) {
      const c = { peak: 0, muted: false };
      c.val = h('span.small', { style: { minWidth: '28px', textAlign: 'center' } });
      c.slider = h('input', { type: 'range', min: 0, max: 100, step: 1,
        onpointerdown: () => { dragging++; }, onpointerup: () => { dragging = Math.max(0, dragging - 1); },
        oninput: (e) => { c.val.textContent = e.target.value; call('snd.set', { key, volume: +e.target.value }).catch(() => {}); } });
      c.mute = h('button.btn.ghost.small', { title: tr('Sourdine'), onclick: () => { c.muted = !c.muted; paint(c); call('snd.set', { key, mute: c.muted }).catch(() => {}); } });
      c.meter = h('i', { style: { display: 'block', background: 'var(--accent)', borderRadius: '3px' } });
      const bar = h('div.bar', horizontal ? {} : { style: { width: '6px', height: '160px', display: 'flex', alignItems: 'flex-end' } }, c.meter);
      const label = h('div.small', { style: { fontWeight: 650, textAlign: horizontal ? 'left' : 'center', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: horizontal ? 'normal' : 'nowrap', maxWidth: horizontal ? 'none' : '96px' }, title: name }, name);
      if (horizontal) {
        c.slider.style.flex = '1';
        c.meter.style.height = '100%';
        c.el = h('div.pc-row', iconOf(exe, glyph), h('div', { style: { width: '180px' } }, label, bar), c.slider, c.val, c.mute);
      } else {
        // Table de mixage : curseur vertical.
        Object.assign(c.slider.style, { writingMode: 'vertical-lr', direction: 'rtl', height: '160px', width: '28px' });
        c.meter.style.width = '100%';
        c.el = h('div', { style: { display: 'flex', flexDirection: 'column', alignItems: 'center', gap: '8px', width: '104px', padding: '10px 4px', background: 'var(--panel2)', borderRadius: '12px' } },
          iconOf(exe, glyph), label, h('div.row', { style: { gap: '6px', alignItems: 'flex-end' } }, c.slider, bar), c.val, c.mute);
      }
      return c;
    }
    function paint(c) {
      c.mute.textContent = c.muted ? '🔇' : '🔊';
      c.el.style.opacity = c.muted ? 0.55 : 1;
    }
    function setValues(c, v) {
      if (!dragging && document.activeElement !== c.slider) { c.slider.value = v.volume; c.val.textContent = v.volume; }
      if (c.muted !== v.muted) { c.muted = v.muted; }
      paint(c);
    }

    // Ordre alphabétique, sons système toujours en dernier.
    const ordered = () => [...st.apps].sort((a, b) => (a.key === 'system') - (b.key === 'system') || a.name.localeCompare(b.name, LOCALE, { sensitivity: 'base' }));
    let shape = '';
    function draw() {
      output.replaceChildren(...st.outputs.map((o) => h('option', { value: o.id, selected: o.id === st.default }, o.name)));
      const apps = ordered();
      summary.textContent = apps.length === 0 ? tr('Aucune application ne joue de son') : apps.length === 1 ? tr('1 application') : `${apps.length} ${tr('applications')}`;
      const now = JSON.stringify([horizontal, !!st.master, apps.map((a) => a.key)]);
      if (now !== shape) {
        // Les tranches changent (app lancée ou fermée, disposition) : on reconstruit.
        shape = now;
        chans.clear();
        const list = [];
        if (st.master) { const c = channel('master', tr('Général'), '🔊', null); chans.set('master', c); list.push(c.el); }
        for (const a of apps) { const c = channel(a.key, a.key === 'system' ? tr('Sons système') : a.name, a.key === 'system' ? '🔔' : '🎵', a.exe); chans.set(a.key, c); list.push(c.el); }
        const empty = apps.length ? null : h('div', h('p.muted', 'Aucune application ne joue de son pour l\'instant.'), h('p.small.muted', 'Lance une vidéo ou de la musique : sa tranche apparaîtra ici.'));
        mixer.replaceChildren(...(horizontal ? [...list, empty] : [h('div', { style: { display: 'flex', gap: '10px', flexWrap: 'wrap' } }, ...list), empty]).filter(Boolean));
      }
      if (st.master) setValues(chans.get('master'), st.master);
      for (const a of apps) setValues(chans.get(a.key), a);
    }
    async function sync() {
      try { st = await call('snd.state'); draw(); } catch { /* service audio occupé : on réessaie à la seconde suivante */ }
    }

    // Une seule horloge par vitesse : vu-mètres ~30 i/s, sorties / applications / volumes chaque seconde.
    const slow = setInterval(() => { if (!live()) clearInterval(slow); else sync(); }, 1000);
    let busy = false;
    const fast = setInterval(async () => {
      if (!live()) return clearInterval(fast);
      if (busy) return;
      busy = true;
      try {
        const p = await call('snd.peaks');
        for (const [key, c] of chans) {
          const target = c.muted ? 0 : key === 'master' ? p.master : (p.apps[key] || 0);
          c.peak = target >= c.peak ? target : Math.max(target, c.peak * DECAY);
          if (c.peak < 0.005) c.peak = 0;
          c.meter.style[horizontal ? 'width' : 'height'] = `${Math.round(c.peak * 100)}%`;
        }
      } catch { /* sortie disparue : le prochain passage lent corrige */ }
      busy = false;
    }, 33);

    const layoutBtn = (h2, glyph, tip) => h('button.btn.ghost.small' + (horizontal === h2 ? '.on' : ''), { title: tr(tip), onclick: () => {
      horizontal = h2; localStorage.setItem('soundLayout', h2 ? 'horizontal' : 'vertical');
      layout.replaceChildren(layoutBtn(false, '▥', 'Curseurs verticaux (table de mixage)'), layoutBtn(true, '☰', 'Curseurs horizontaux (une ligne par application)'));
      shape = ''; draw();
    } }, glyph);
    const layout = h('div.row', { style: { gap: '4px' } }, layoutBtn(false, '▥', 'Curseurs verticaux (table de mixage)'), layoutBtn(true, '☰', 'Curseurs horizontaux (une ligne par application)'));
    draw();
    return [
      h('div.row', { style: { flexWrap: 'wrap' } }, h('p.muted.grow', 'Sortie par défaut, volume général et mélangeur par application'), output, layout,
        h('button.btn.ghost.small', { title: tr('Ouvre le mélangeur de volume des Paramètres Windows'), onclick: () => call('settings', { page: 'volume' }) }, 'Mélangeur Windows')),
      h('div.pc-card', h('div.row', h('span.cap.grow', 'MÉLANGEUR'), h('span.chip', 'En direct'), summary), mixer),
    ];
  }

  GAMES.push({ id: 'sound', pc: true, name: 'Son', label: 'Son', glyph: '🔊', tabs: [{ id: 'main', label: 'Son', render }] });
})();
