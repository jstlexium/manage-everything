'use strict';
// PC (app Rust) : Carrière et Tracker Live Valorant dessinés comme l'ancienne app WinUI
// (Controls/ValorantCareerView.xaml, ValorantLiveView.xaml du commit 948c6e8). Données lues par valorant.js.

const VC = { win: '#3dd68c', loss: '#ff4655', draw: '#9a9aa8' };
const vRatio = (x) => x.toLocaleString(LOCALE, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const vPct = (x) => `${Math.round(x)} %`;
const vResultCol = (r) => (r > 0 ? VC.win : r < 0 ? VC.loss : VC.draw);

/** « il y a 25 min », « il y a 3 h », « hier », « il y a 4 j », puis la date (CareerFormat.Ago). */
function vAgo(t) {
  const age = Date.now() - t;
  if (age < 3600e3) return `il y a ${Math.max(1, Math.floor(age / 60e3))} min`;
  if (age < DAY) return `il y a ${Math.floor(age / 3600e3)} h`;
  const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(t).setHours(0, 0, 0, 0)) / DAY);
  if (days <= 1) return 'hier';
  if (days < 7) return `il y a ${days} j`;
  return new Date(t).toLocaleDateString(LOCALE, { day: 'numeric', month: 'short' });
}

const vStats = {
  kd: (m) => m.reduce((t, x) => t + x.kills, 0) / Math.max(1, m.reduce((t, x) => t + x.deaths, 0)),
  win: (m) => (m.length ? 100 * m.filter((x) => x.result > 0).length / m.length : 0),
  acs: (m) => m.reduce((t, x) => t + (x.score || 0), 0) / Math.max(1, m.reduce((t, x) => t + (x.rounds || 0), 0)),
  adr: (m) => m.reduce((t, x) => t + x.adr * (x.rounds || 0), 0) / Math.max(1, m.reduce((t, x) => t + (x.rounds || 0), 0)),
  hs: (m) => 100 * m.reduce((t, x) => t + (x.head || 0), 0) / Math.max(1, m.reduce((t, x) => t + (x.shots || 0), 0)),
};
const isDm = (m) => m.enemy == null;
const cell = (label, value, color) => h('div.vcell', h('div.k', label), h('div.v', { style: color ? { color } : null }, value));

/** Carte et titre du joueur : son loadout (v3, puis v2) ; autre joueur (403) : lus dans sa dernière partie gardée. */
async function vIdentity(s, me, saved) {
  let card = null, title = null;
  if (me === s.puuid) {
    for (const v of ['v3', 'v2']) {
      try {
        const id = (await Riot.get(`${s.pd}/personalization/${v}/players/${me}/playerloadout`)).Identity || {};
        card = id.PlayerCardID; title = id.PlayerTitleID;
        break;
      } catch { /* version suivante */ }
    }
  }
  if (!card && saved.matches[0]) {
    const root = await readJson(`val-match-${saved.matches[0].id}.json`);
    const self = root && (root.players || []).find((p) => p.subject === me);
    if (self) { card = self.playerCard; title = self.playerTitle; }
  }
  let titleText = '';
  if (title && title !== '00000000-0000-0000-0000-000000000000') {
    titleText = await vapiCached(`val-title-${title}.json`, `/v1/playertitles/${title}?language=${V.lang}`).then((t) => t.titleText || '').catch(() => '');
  }
  return { card: card ? `https://media.valorant-api.com/playercards/${card}/wideart.png` : null, title: titleText };
}

// ======================= Carrière =======================
async function pcCareer({ s, me, c, saved, mmr, rank, mastery, limited, loadMatches, onConsole }) {
  const ident = await vIdentity(s, me, saved);
  const cur = c.tier(c.currentAct, rank.tier);
  const peak = c.tier(rank.peak.season, rank.peak.tier);
  const name = me === s.puuid ? s.player : (JSON.parse(localStorage.getItem('val-tracker') || '{}').player || '');
  const out = [];

  // ---- Profil : carte du joueur en fond, rang actuel et pic à droite ----
  out.push(h('div.vhero', ident.card ? img(ident.card, 'bg') : null,
    h('div.who',
      h('div.nm', name),
      ident.title ? h('div.ttl', ident.title) : null,
      h('div.lv', saved.level ? h('span.pill', `Niveau ${saved.level}`) : null, h('span', c.currentAct ? c.act(c.currentAct) : '')),
      h('div.upd', `Mis à jour ${vAgo(Date.now())} · ${saved.matches.length} parties lues`)),
    h('div.rk', img(cur.icon, 'ic'),
      h('div', h('div.cap', 'RANG ACTUEL'), h('div.tn', { style: { color: cur.color || '#8b7cf6' } }, cur.name),
        rank.tier >= 3 ? [h('div.rr', `${rank.rr} RR`), h('div.bar', h('i', { style: { width: Math.min(100, rank.rr) + '%', background: cur.color || '#8b7cf6' } }))] : null)),
    rank.peak.tier ? h('div.pk', h('div.cap', 'PIC'), img(peak.icon), h('div.tn', { style: { color: peak.color || '#8b7cf6' } }, peak.name),
      h('div.act', c.act(rank.peak.season))) : null));

  // ---- Rang par acte ----
  const acts = Object.entries(compSeasons(mmr)).map(([k, v]) => ({ id: v.SeasonID || k, ...v }))
    .filter((a) => a.NumberOfGames > 0 || a.CompetitiveTier > 0)
    .sort((a, b) => ((c.season[b.id] || {}).start || 0) - ((c.season[a.id] || {}).start || 0));
  if (acts.length) {
    out.push(h('div.vsec', 'RANG PAR ACTE'), h('div.vacts', acts.map((a) => {
      const t = c.tier(a.id, a.CompetitiveTier || 0);
      const start = (c.season[a.id] || {}).start;
      const wins = a.NumberOfWinsWithPlacements || a.NumberOfWins || 0;
      return h('div.vact', { style: { borderColor: t.color || '#8b7cf6' } }, img(t.icon),
        h('div', h('div.k', c.act(a.id) + (start ? ` · ${new Date(start).getFullYear()}` : '')),
          h('div.tn', { style: { color: t.color || '#8b7cf6' } }, t.name),
          a.NumberOfGames ? h('div.r', `${wins} V · ${a.NumberOfGames} parties`) : null));
    })));
  }

  // ---- Maîtrise des agents : grande carte du 1er, lignes pour les suivants (top 5) ----
  const masteries = ((mastery && mastery.Bonsais) || [])
    .map((b) => ({ agent: c.agent[(b.BonsaiID || '').toLowerCase()], level: (b.Flourish || {}).LongLevel || 0, points: (b.Flourish || {}).Points || 0 }))
    .filter((m) => m.agent && m.level > 0).sort((a, b) => b.level - a.level || b.points - a.points).slice(0, 5);
  if (masteries.length) {
    const [top, ...rest] = masteries;
    const [c1 = '#7c5cff', c2 = '#2a1d4f'] = top.agent.colors || [];
    // 10 segments : un par niveau (Riot ne donne pas le seuil de MP du niveau suivant).
    const pips = (n, on) => h('div.vpips', Array.from({ length: 10 }, (_, i) => h('i', { style: i < n ? { background: on } : null })));
    out.push(h('div.vsec', 'MAÎTRISE DES AGENTS'),
      h('div.vmtop', { style: { background: `linear-gradient(135deg, ${c1}, ${c2})` } },
        top.agent.background ? img(top.agent.background, 'bg') : null,
        top.agent.portrait ? img(top.agent.portrait, 'pt') : null,
        h('div.tx', h('span.lvl', String(top.level)), h('div.nm', top.agent.name.toUpperCase()),
          h('div.ms', `Maîtrise ${top.level}`), top.points ? h('div.mp', `${fmt(top.points)} MP`) : null),
        h('div.ft', pips(top.level, '#fff'), h('b', String(top.level)))),
      rest.map((m) => h('div.vmrow',
        h('div.ico', img(m.agent.icon), h('span', String(m.level).padStart(2, '0'))),
        h('div.grow', h('div.hd', h('b', m.agent.name), h('span', `Maîtrise ${m.level}`)),
          pips(m.level, '#ff4655'), m.points ? h('div.mp', `${fmt(m.points)} MP`) : null))));
  }

  // ---- Statistiques : plateforme, période, mode ----
  const actStart = (c.season[c.currentAct] || {}).start || 0;
  const lifetime = () => localStorage.getItem('val-career-period') === 'all';
  const queueOf = () => localStorage.getItem('val-career-queue') || 'ranked';
  const ranked = (m) => /competitive/.test(m.queue);
  const select = (opts, value, change) => {
    const el = h('select', { onchange: () => change(el.value) }, opts.map(([v, l]) => h('option', { value: v }, l)));
    el.value = value;
    return el;
  };
  const queues = [...new Set(saved.matches.map((m) => m.queue))];
  const avgText = h('div.avg');
  const tiles = h('div.vtiles');
  const split = h('div.vsplit');
  const days = h('div.vdays');
  const draw = () => {
    const q = queueOf();
    const matches = saved.matches.filter((m) => (lifetime() || m.start >= actStart)
      && (q === 'all' || (q === 'ranked' ? ranked(m) : q === 'unrated' ? !ranked(m) : m.queue === q)));
    // Le deathmatch fausse victoires et ACS : compté seulement s'il est choisi exprès.
    const counted = q === 'all' ? matches.filter((m) => !isDm(m)) : matches;
    const rounds = counted.filter((m) => !isDm(m));
    const n = counted.length;
    let games = String(n), record = `${counted.filter((m) => m.result > 0).length} V · ${counted.filter((m) => m.result < 0).length} D`;
    let wr = vStats.win(counted);
    let avg = n ? `${(counted.reduce((t, m) => t + m.kills, 0) / n).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} / ${(counted.reduce((t, m) => t + m.deaths, 0) / n).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} / ${(counted.reduce((t, m) => t + m.assists, 0) / n).toLocaleString(LOCALE, { maximumFractionDigits: 1 })} en moyenne` : '';
    // Classé : parties et victoires comptées par Riot pour chaque acte (au-delà des 100 parties lues).
    const rows = Object.entries(compSeasons(mmr)).filter(([k, v]) => lifetime() || (v.SeasonID || k) === c.currentAct).map(([, v]) => v);
    const actGames = rows.reduce((t, v) => t + (v.NumberOfGames || 0), 0);
    if (q === 'ranked' && actGames > n) {
      const actWins = rows.reduce((t, v) => t + (v.NumberOfWinsWithPlacements || v.NumberOfWins || 0), 0);
      games = String(actGames); record = `${actWins} V · ${actGames - actWins} D`; wr = 100 * actWins / actGames;
      avg = (avg ? avg + ' · ' : '') + `${n} parties lues`;
    }
    avgText.textContent = tr(avg);
    const tile = (label, value, extra, tip) => h('div.vtile', tip ? { title: tr(tip) } : null, h('div.k', label), h('div.v', value), extra);
    tiles.replaceChildren(
      tile('PARTIES', games, h('div.r', record)),
      tile('VICTOIRES', n || actGames ? vPct(wr) : '—', h('div.bar', h('i', { style: { width: wr + '%' } }))),
      tile('K/D', n ? vRatio(vStats.kd(counted)) : '—'),
      tile('ACS', rounds.length ? Math.round(vStats.acs(rounds)) : '—', null, 'Score de combat moyen par manche'),
      tile('ADR', rounds.length ? Math.round(vStats.adr(rounds)) : '—', null, 'Dégâts moyens par manche'),
      tile('TIRS À LA TÊTE', counted.some((m) => m.shots) ? vPct(vStats.hs(counted)) : '—', null, 'Part des tirs touchés à la tête'));

    // Agents les plus joués et cartes
    const group = (list, key) => Object.values(list.reduce((o, m) => ((o[m[key]] = o[m[key]] || []).push(m), o), {})).sort((a, b) => b.length - a.length);
    const byAgent = group(counted, 'agentId').slice(0, 6);
    const most = byAgent.length ? byAgent[0].length : 1;
    const byMap = group(rounds, 'mapId').slice(0, 8);
    split.replaceChildren(
      h('div.vbox', h('div.k', 'AGENTS LES PLUS JOUÉS'), byAgent.length ? byAgent.map((g) => {
        const a = c.agent[g[0].agentId] || {};
        const w = vStats.win(g);
        return h('div.vline', h('div.th', img(a.icon)),
          h('div.grow', h('div.hd', h('b', a.name || '?'), h('span', `${g.length} partie${g.length > 1 ? 's' : ''}`)),
            h('div.bar', h('i', { style: { width: (100 * g.length / most) + '%' } }))),
          h('div.rt', h('b', { style: { color: w >= 50 ? VC.win : VC.loss } }, vPct(w)),
            h('span', `K/D ${vRatio(vStats.kd(g))} · ACS ${Math.round(vStats.acs(g.filter((m) => !isDm(m))) || 0)}`)));
      }) : h('p.muted.small', 'Aucune partie.')),
      h('div.vbox', h('div.k', 'CARTES'), byMap.length ? byMap.map((g) => {
        const mp = c.map[g[0].mapId] || {};
        const w = vStats.win(g);
        const col = w >= 50 ? VC.win : VC.loss;
        return h('div.vline', h('div.th.map', img(mp.image)),
          h('div.grow', h('div.hd', h('b', mp.name || '?'), h('span', `${g.filter((m) => m.result > 0).length} V · ${g.filter((m) => m.result < 0).length} D`)),
            h('div.bar', h('i', { style: { width: w + '%', background: col } }))),
          h('div.rt', h('b', { style: { color: col } }, vPct(w))));
      }) : h('p.muted.small', 'Aucune partie.')));

    // Historique groupé par jour, totaux du jour alignés sur les colonnes des lignes.
    const byDay = [];
    for (const m of matches) {
      const d = new Date(m.start).setHours(0, 0, 0, 0);
      if (!byDay.length || byDay[byDay.length - 1].d !== d) byDay.push({ d, list: [] });
      byDay[byDay.length - 1].list.push(m);
    }
    const today = new Date().setHours(0, 0, 0, 0);
    days.replaceChildren(...(byDay.length ? byDay.map(({ d, list }) => {
      const ago = Math.round((today - d) / DAY);
      const label = ago === 0 ? "Aujourd'hui" : ago === 1 ? 'Hier' : new Date(d).toLocaleDateString(LOCALE, { day: 'numeric', month: 'short' });
      const r = list.filter((m) => !isDm(m));
      const kd = vStats.kd(list);
      const sum = (k) => list.reduce((t, m) => t + m[k], 0);
      return h('div.vday',
        h('div.vdh', h('b.dt', label), h('span.cnt', String(list.length)),
          h('span.wl', h('em', { style: { color: VC.win } }, `${list.filter((m) => m.result > 0).length} V`), h('i', '  //  '),
            h('em', { style: { color: VC.loss } }, `${list.filter((m) => m.result < 0).length} D`)),
          cell('K/D', vRatio(kd), kd >= 1 ? VC.win : VC.loss), h('div.vcell.kda', h('div.k', 'K / D / A'), h('div.v', `${sum('kills')} / ${sum('deaths')} / ${sum('assists')}`)),
          cell('ADR', r.length ? Math.round(vStats.adr(r)) : '—'), cell('HS', list.some((m) => m.shots) ? vPct(vStats.hs(list)) : '—'),
          cell('ACS', r.length ? Math.round(vStats.acs(r)) : '—')),
        list.map((m) => pcMatchRow(m, c, me)));
    }) : [h('p.muted.small', 'Aucune partie pour ce mode.')]));
  };
  const loading = h('div.load');
  out.push(h('div.vstathd', h('div.vsec', 'STATISTIQUES'),
    select([['pc', 'PC'], ['console', 'Console']], onConsole ? 'console' : 'pc', (v) => { localStorage.setItem('val-platform', v); refresh(); }),
    select([['act', c.currentAct ? `Acte actuel · ${c.act(c.currentAct)}` : 'Acte actuel'], ['all', 'Tous les actes']], lifetime() ? 'all' : 'act',
      (v) => { localStorage.setItem('val-career-period', v); draw(); }),
    select([['ranked', 'Classé'], ['unrated', 'Non classé (tous les autres modes)'], ...queues.map((x) => [x, c.queueName(x)]), ['all', 'Tous les modes']],
      queueOf(), (v) => { localStorage.setItem('val-career-queue', v); draw(); }),
    loading, avgText), tiles, split);
  if (limited) out.push(h('div.error', 'Riot limite le nombre de demandes : le reste de l\'historique sera lu au prochain ↻.'));
  out.push(h('div.vsec', 'HISTORIQUE DES PARTIES'), days);
  if ((saved.total || 0) > saved.matches.length && saved.matches.length < 100) {
    const more = h('button.btn.ghost.vmore', {
      onclick: async () => {
        more.disabled = true;
        loading.textContent = tr('Chargement…');
        try { await loadMatches(saved.matches.length); draw(); loading.textContent = ''; } catch (e) { loading.textContent = errorText(e); }
        more.disabled = false;
        if (saved.matches.length >= Math.min(saved.total || 0, 100)) more.remove();
      },
    }, 'Charger plus de parties');
    out.push(more);
  }
  out.push(h('p.small.muted.vfoot', 'Lue en lecture seule à travers le Riot Client de ce PC (API non officielle du jeu) ; noms et images : valorant-api.com. Riot ne garde qu\'environ 100 parties d\'historique. Statistiques calculées sur les parties lues ; le deathmatch n\'est compté que si tu le choisis dans le filtre.'));
  draw();
  return h('div.vcareer', out);
}

/** Une partie : fond teinté du résultat + carte en fond, bande à gauche, colonnes alignées sur l'en-tête du jour. */
function pcMatchRow(m, c, me) {
  const agent = c.agent[m.agentId] || {};
  const map = c.map[m.mapId] || {};
  const col = vResultCol(m.result);
  const dm = isDm(m);
  const badge = dm ? null : m.placement === 1 ? ['MVP', '#f5d547'] : m.teamMvp ? ['MVP équipe', '#c9bfff'] : [`${m.placement}e`, VC.draw];
  const kd = m.kills / Math.max(1, m.deaths);
  return h('button.vmatch', {
    style: { '--rc': col }, title: new Date(m.start).toLocaleString(LOCALE, { dateStyle: 'full', timeStyle: 'short' }),
    onclick: () => matchSheet(m.id, me),
  },
  map.splash || map.image ? img(map.splash || map.image, 'bg') : null,
  h('div.ag', { title: agent.name || '' }, img(agent.icon)),
  h('div.tx', h('div.sub', `${vAgo(m.start)} // ${c.queueName(m.queue)}`),
    h('div.mp', h('b', map.name || ''), badge ? h('span.bd', { style: { color: badge[1], borderColor: badge[1] } }, badge[0]) : null)),
  h('div.vcell.sc', h('div.k', 'Score'), h('div.v', { style: { color: col } }, dm ? (m.result > 0 ? 'Victoire' : `${m.placement}e`) : `${m.ours} : ${m.enemy}`)),
  h('div.rr', { style: { color: m.rr > 0 ? VC.win : m.rr < 0 ? VC.loss : VC.draw } }, m.rr != null ? `${m.rr > 0 ? '+' : ''}${m.rr} RR` : ''),
  cell('K/D', vRatio(kd), m.kills >= m.deaths ? VC.win : VC.loss),
  h('div.vcell.kda', h('div.k', 'K / D / A'), h('div.v', `${m.kills} / ${m.deaths} / ${m.assists}`)),
  cell('ADR', !dm && m.adr ? m.adr : '—'), cell('HS', m.shots ? `${m.hs} %` : '—'), cell('ACS', dm ? '—' : m.acs),
  h('i.ic-f.chev', '\uE76C'));
}

// ======================= Casier =======================
/** Casier comme dans le jeu (LockerGroupTemplate) : 4 colonnes de catégories, une carte par arme avec son skin équipé. */
function pcLockerColumns(cat, st, allSkins, owned, draw) {
  const titles = { Sidearm: 'ARMES DE POING', SMG: 'PISTOLETS-MITRAILLEURS', Shotgun: 'FUSILS À POMPE', Rifle: 'FUSILS', Sniper: 'FUSILS DE PRÉCISION', Heavy: 'MITRAILLEUSES', Melee: 'MÊLÉE' };
  const column = { Sidearm: 0, SMG: 1, Shotgun: 1, Rifle: 2, Melee: 2 };
  const cols = [[], [], [], []];
  const groups = {};
  for (const w of cat.weapons) { // déjà triées par catégorie puis prix, comme le jeu
    if (!groups[w.category]) cols[column[w.category] ?? 3].push(groups[w.category] = h('div.vlgrp', h('div.k', titles[w.category] || w.category.toUpperCase())));
    const e = gunOf(st, w.id);
    const skin = e && cat.skin[e.SkinID];
    const real = skin && skin.tierId;
    const pic = (e && cat.chroma[(e.ChromaID || '').toLowerCase()]) || (real ? skin.image : w.image);
    const n = 1 + owned.filter((sk) => sk.weaponId === w.id && sk.id !== w.defaultSkin).length;
    groups[w.category].append(h('button.vlweap', {
      style: real && tierOf(cat, skin).color ? { '--tc': tierOf(cat, skin).color } : null, title: real ? skin.name : w.name,
      onclick: () => skinBrowser(cat, st, w.name, allSkins.filter((sk) => sk.weaponId === w.id), draw),
    }, img(pic), h('b', w.name), h('span.n', `${n} skin${n > 1 ? 's' : ''}`), h('span.sk', real ? skin.name : 'Standard')));
  }
  return h('div.vlcols', cols.map((c) => h('div', c)));
}

// ======================= Tracker Live =======================
/** Partie en cours : carte en bandeau, puis une ligne par joueur (rang, pic, victoires de l'acte, stats, 5 dernières, skins). */
function pcLive({ s, c, cat, match, map, inGame, id, raw, party, key, names, queueId, onConsole, ph }) {
  const row = ({ p, ally }) => {
    const me = p.Subject === s.puuid;
    const ident = p.PlayerIdentity || {};
    const rk = liveRanks[key(p.Subject)];
    const t = c.tier(c.currentAct, rk ? rk.tier : 0);
    const peak = rk && rk.peak.tier ? c.tier(rk.peak.season, rk.peak.tier) : null;
    const agent = c.agent[(p.CharacterID || '').toLowerCase()] || {};
    const locked = inGame || p.CharacterSelectionState === 'locked';
    const hidden = ident.Incognito && !me;
    const nameText = names[p.Subject] || (hidden && agent.name ? agent.name : 'Nom caché');
    let sub = !agent.name ? 'Choix en cours' : locked ? agent.name : `${agent.name} (pas verrouillé)`;
    if (hidden) sub = locked ? 'Nom caché' : 'Pas verrouillé';
    if (!(ident.HideAccountLevel && !me) && ident.AccountLevel) sub += ` · Niveau ${ident.AccountLevel}`;
    const info = (rk && rk.info) || {};
    const games = info.NumberOfGames || 0, wins = info.NumberOfWinsWithPlacements || info.NumberOfWins || 0;
    const { label, col } = party[p.Subject];
    const kd = h('div.v', '…'), acs = h('div.v', '…'), hs = h('div.v', '…'), dots = h('div.dots');
    const gamesText = h('div.k', games ? `${games} partie${games > 1 ? 's' : ''}` : '0 partie');
    const skins = h('div.skins');
    const open = async () => {
      skins.replaceChildren(spinner());
      try { skins.replaceChildren(playerSkins(cat, (await liveLoadouts(s, inGame, id))[p.Subject] || {})); } catch (e) { skins.replaceChildren(errorBox(e)); }
    };
    const toggle = () => {
      if (liveOpen.has(p.Subject)) { liveOpen.delete(p.Subject); skins.replaceChildren(); el.classList.remove('open'); }
      else { liveOpen.add(p.Subject); el.classList.add('open'); open(); }
    };
    const el = h('div.vplayer', { style: col ? { '--pc': col } : null },
      h('div.line',
        h('div.ag', { title: agent.name || '' }, img(agent.icon, locked ? null : 'dim')),
        h('div.who',
          h('div', names[p.Subject] && !hidden
            ? h('button.nm', { title: tr('Ouvrir sa carrière dans le Tracker'), onclick: () => { localStorage.setItem('val-tracker', JSON.stringify({ puuid: p.Subject, player: nameText })); go('valorant', 'tracker'); } }, nameText)
            : h('span.nm', nameText),
          h('div.sub', sub)),
          label ? h('span.party', { style: { color: col, borderColor: col, background: `${col}2e` } }, label) : null),
        h('div.rank', img(t.icon), h('div', h('b', { style: { color: t.color || '#8b7cf6' } }, t.name), h('div.k', rk && rk.tier > 0 ? `${rk.rr} RR` : ''))),
        h('div.peak', { title: tr('Pic de rang') }, peak ? [img(peak.icon), h('div', h('div.k', 'Pic'), h('b', { style: { color: peak.color || '#8b7cf6' } }, peak.name))] : null),
        h('div.wr', { title: tr('Victoires en compétition cet acte') },
          h('b', { style: { color: !games ? VC.draw : 2 * wins >= games ? VC.win : VC.loss } }, games ? vPct(100 * wins / games) : '—'), gamesText),
        h('div.st', { title: tr("Moyenne de ses 20 dernières parties compétitives de l'acte (tous agents)") },
          h('div', kd, h('div.k', 'K/D')), h('div', acs, h('div.k', 'ACS')), h('div', hs, h('div.k', 'HS %')),
          h('div', dots, h('div.k', '5 DERNIÈRES'))),
        h('button.btn.ghost.small.sk', { title: tr('Voir ses skins équipés'), onclick: toggle }, 'Skins', h('i.ic-f', '\uE70D'))),
      skins);
    if (liveOpen.has(p.Subject)) { el.classList.add('open'); open(); }
    // Favoris : allié (pas toi) avec un skin en favori équipé.
    const want = wishlist();
    if (ally && !me && want.size) {
      liveLoadouts(s, inGame, id).then((all) => {
        const items = all[p.Subject] || {};
        const hits = cat.weapons.map((w) => (((items[w.id.toLowerCase()] || {}).Sockets || {})[SOCKET_SKIN] || {}).Item)
          .map((it) => it && cat.skin[it.ID]).filter((sk) => sk && want.has(sk.id)).map((sk) => sk.name);
        if (hits.length) el.insertBefore(h('div.fav', { title: tr('Skin de tes favoris : demande-lui de te le prêter en partie') }, h('i.ic-f', '\uE735'), `${tr('Skin favori :')} ${hits.join(', ')}`), skins);
      }).catch(() => { /* réessayé à l'actualisation suivante */ });
    }
    statsFor(s, c, p.Subject, ph).then((x) => {
      if (!x.complete && x.total) gamesText.textContent = `${x.games}/${x.total} parties`;
      kd.textContent = x.games ? vRatio(x.kd) : '—';
      kd.style.color = !x.games ? '' : x.kd >= 1.2 ? VC.win : x.kd < 0.8 ? VC.loss : VC.draw;
      acs.textContent = x.games ? x.acs : '—';
      hs.textContent = x.games ? `${x.hs} %` : '—';
      dots.replaceChildren(...x.last.map((r) => h('i', { style: { background: vResultCol(r) } })));
    }, () => { for (const v of [kd, acs, hs]) if (v.textContent === '…') v.textContent = '—'; });
    return el;
  };
  const allies = raw.filter((x) => x.ally), enemies = raw.filter((x) => !x.ally);
  return [
    h('div.vlhero', img(map.splash || map.image, 'bg'),
      h('div.tx', h('span.state', h('i'), inGame ? 'Partie en cours' : 'Sélection des agents'),
        h('div.nm', map.name || 'Carte'), h('span.q', c.queueName(queueId) + (onConsole ? ' · console' : '')))),
    h('div.vsec.ally', 'TON ÉQUIPE'), h('div.vplayers', allies.map(row)),
    h('div.vsec.enemy', 'ENNEMIS'),
    enemies.length ? h('div.vplayers', enemies.map(row)) : h('p.small.muted', "L'équipe adverse apparaît dès que la partie démarre."),
    h('p.small.muted.vfoot', "Lu en lecture seule à travers le Riot Client de ce PC (API non officielle du jeu). Les joueurs qui cachent leur nom restent anonymes : leur agent s'affiche à la place. Clique sur un nom pour ouvrir sa carrière dans le Tracker, sur Skins pour voir ses skins équipés."),
  ];
}

// ======================= Barre du compte (GamesPage.xaml + ValorantAccountPicker.xaml) =======================
// Compte ouvert (avatar, pseudo, état) avec la liste des comptes en menu, oublier le compte, amis, porte-monnaie à droite.
const vbar = h('div', { id: 'vbar', hidden: true });
const vWallet = {};
addEventListener('click', (e) => { const m = vbar.querySelector('.vmenu'); if (m && !m.contains(e.target)) m.hidden = true; });
const vAvatarCol = (puuid) => {
  const pal = ['#ff4655', '#8b5cf6', '#22c55e', '#f59e0b', '#06b6d4', '#ec4899', '#3b82f6', '#f97316'];
  let x = 0;
  for (const ch of puuid || '') x = (x * 31 + ch.charCodeAt(0)) | 0;
  return pal[(x & 0x7fffffff) % pal.length];
};
const vAvatar = (puuid, name, dot) => h('span.av', { style: { background: vAvatarCol(puuid) } }, (name || '?')[0].toUpperCase(), dot ? h('i', { style: { background: dot } }) : null);
const vNameTag = (player) => { const [n, t] = (player || '').split('#'); return [h('b', n || 'Compte Riot'), t ? h('span.tag', '#' + t) : null]; };

if (window.PC) {
  // Barre visible sur les onglets Valorant seulement.
  const base = refresh;
  // eslint-disable-next-line no-global-assign
  refresh = function (...a) {
    if (!vbar.isConnected) $('sub').before(vbar);
    vbar.hidden = !state.game || state.game.id !== 'valorant';
    return base(...a);
  };
}

/** Remplit la barre : `s` = session Riot, null = pas connecté. */
async function pcValBar(s, force) {
  const act = async (fn) => {
    try { await fn(); } catch (err) { if (err.message !== 'cancel' && err.message !== 'login') alert(errorText(err)); }
    refresh();
  };
  const menu = h('div.vmenu', { hidden: true });
  const fillMenu = async () => {
    const a = await Riot.accounts();
    menu.replaceChildren(...[h('div.mh', h('span', 'COMPTES RIOT'), h('span', `${a.list.length} compte${a.list.length > 1 ? 's' : ''}`)),
      a.list.length ? a.list.map((x) => {
        const on = s && x.puuid === s.puuid;
        const col = on ? '#22c55e' : x.cookies || x.client ? '#8b5cf6' : '#80808c';
        return h('button.acc', { onclick: () => { menu.hidden = true; if (!on) act(() => Riot.use(x.puuid)); } },
          vAvatar(x.puuid, x.player, col), h('div.grow', h('div.nm', vNameTag(x.player)), h('div.sub', on ? 'Compte ouvert' : 'Un clic pour y passer')),
          h('span.st', { style: { color: col, borderColor: col } }, on ? 'Connecté' : x.client ? 'Via Riot Client' : x.cookies ? 'Bascule 1 clic' : 'Session expirée'));
      }) : h('p.small.muted', "Aucun compte pour l'instant : connecte-toi, il s'ajoutera ici."),
      h('button.btn.add', { onclick: () => { menu.hidden = true; act(() => Riot.add()); } }, h('i.ic-f', ''), 'Ajouter un compte'),
      h('p.hint', 'Coche « Rester connecté » à la connexion : ensuite, un clic sur le compte suffit pour y revenir.')].flat());
  };
  const line = h('div.sub', s ? 'Connecté' : 'Connecte-toi à ton compte Riot');
  const picker = h('button.vpick', { title: tr('Changer de compte Riot'), onclick: (e) => {
    e.stopPropagation();
    menu.hidden = !menu.hidden;
    if (!menu.hidden) fillMenu();
  } }, s ? vAvatar(s.puuid, s.player, '#22c55e') : h('span.av', { style: { background: '#ff4655' } }, '?'),
  h('div.grow', h('div.nm', vNameTag(s && s.player)), line), h('i.ic-f', ''));
  const forget = s ? h('button.ic', {
    title: tr('Oublier ce compte (sa session gardée est effacée)'),
    onclick: () => { if (confirm(tr(`Oublier le compte ${s.player} ? Il faudra te reconnecter pour y revenir.`))) act(() => Riot.remove(s.puuid)); },
  }, h('i.ic-f', '')) : null;
  const wallet = h('div.vwallet', { hidden: true });
  vbar.replaceChildren(h('div.pk', picker, menu), forget, h('div', { id: 'vbarfriends' }), wallet);
  if (!s) return;
  const w = vWallet[s.puuid];
  let bal = w && !force && Date.now() - w.at < 60e3 ? w.bal : null;
  if (!bal) {
    bal = await Riot.get(`${s.pd}/store/v1/wallet/${s.puuid}`).then((r) => r.Balances || null).catch(() => null);
    if (bal) vWallet[s.puuid] = { at: Date.now(), bal };
  }
  line.textContent = tr(`Connecté · Région ${s.pd.split('.')[1].toUpperCase()}`) + (bal ? ` · ${fmt(bal[V.vp])} VP` : '');
  if (!bal) return;
  const cur = (id, label, col, tip) => h('div.cur', { title: tr(tip) },
    h('span.ti', { style: { background: `linear-gradient(135deg, ${col}cc, ${col}40)` } }, img(currencyIcon(id))),
    h('div', h('b', fmt(bal[id])), h('small', { style: { color: col } }, label)));
  wallet.replaceChildren(cur(V.vp, 'VP', '#ff4655', 'Valorant Points'), h('i.sep'),
    cur(V.rad, 'RADIANITE', '#3dd6c8', 'Points de Radianite'), h('i.sep'), cur(V.kc, 'KINGDOM', '#f5d547', 'Crédits Kingdom'));
  wallet.hidden = false;
}
