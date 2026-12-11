'use strict';
// Détail d'une partie (façon tracker), porté de l'app PC (Games/ValorantMatchReport.cs) :
// notes Performance et Tracker Score sur 10, chiffres clés, frise des manches, analyse, camps, économie,
// armes, duels, manche par manche, tableau des scores. JSON match-details gardé par la carrière (val-match-{id}.json).

// Repères des notes : en dessous de la 1re valeur 0, au-dessus de la 2e le maximum.
// ACS, K/D, ADR, KAST %, impact par manche, HS %.
const MATCH_SCALE = [[100, 330, 0.30], [0.5, 1.8, 0.15], [60, 200, 0.15], [50, 90, 0.20], [-0.15, 0.25, 0.10], [8, 35, 0.10]];
const clamp = (v, a, b) => Math.min(b, Math.max(a, v));

function matchMetrics(a, kills, deaths, score) {
  const r = Math.max(1, a.rounds);
  const shots = a.head + a.body + a.legs;
  return [score / r, kills / Math.max(1, deaths), a.damage / r, 100 * a.kast / r,
    (a.firstKills - a.firstDeaths + a.multi[3] + a.multi[4] + a.multi[5] + a.clutchesWon) / r, shots ? 100 * a.head / shots : 0];
}
const matchPerformance = (m) => 10 * m.reduce((t, v, i) => t + MATCH_SCALE[i][2] * clamp((v - MATCH_SCALE[i][0]) / (MATCH_SCALE[i][1] - MATCH_SCALE[i][0]), 0, 1), 0);
/** 60 % la place face aux autres joueurs (stat par stat), 40 % la performance, ± 0,3 selon le résultat. */
function matchTracker(mine, lobby, perf, result) {
  const others = lobby.length - 1;
  const relative = others <= 0 ? 0.5 : mine.reduce((t, v, i) => {
    const below = lobby.filter((o) => o[i] < v).length, same = lobby.filter((o) => o[i] === v).length - 1;
    return t + MATCH_SCALE[i][2] * (below + same / 2) / others;
  }, 0);
  return clamp(10 * (0.6 * relative + 0.04 * perf) + 0.3 * result, 0, 10);
}

function analyzeMatch(root, me, c) {
  const info = root.matchInfo || {};
  const queue = info.queueID || info.queueId || '';
  const players = (root.players || []).filter((p) => p.subject);
  const self = players.find((p) => p.subject === me);
  if (!self) throw new Error('Ce compte ne figure pas dans cette partie.');
  const team = Object.fromEntries(players.map((p) => [p.subject, p.teamId || '']));
  const myTeam = team[me];
  const teams = root.teams || [];
  const enemyTeam = (teams.find((t) => t.teamId && t.teamId !== myTeam) || {}).teamId || Object.values(team).find((t) => t !== myTeam) || '';
  const other = (t) => t === myTeam ? enemyTeam : myTeam;
  const dm = teams.length > 2 || queue === 'deathmatch';
  const half = { swiftplay: 4, spikerush: 3 }[queue] || 12;
  const acc = Object.fromEntries(players.map((p) => [p.subject, {
    rounds: 0, damage: 0, taken: 0, head: 0, body: 0, legs: 0, firstKills: 0, firstDeaths: 0, kast: 0, survived: 0,
    clutchesWon: 0, clutchesPlayed: 0, plants: 0, defuses: 0, multi: [0, 0, 0, 0, 0, 0],
  }]));
  const charOf = Object.fromEntries(players.map((p) => [p.subject, (p.characterId || '').toLowerCase()]));
  const agentOf = (id) => c.agent[charOf[id]] || { name: 'Agent' };
  const nameOf = Object.fromEntries(players.map((p) => [p.subject, p.gameName || '']));

  const parseKill = (k) => {
    const fd = k.finishingDamage || {};
    const item = fd.damageItem || '';
    let gun = c.weapon[item.toLowerCase()];
    // Kill à la capacité : nom et icône de la capacité de l'agent du tueur.
    if (!gun && fd.damageType === 'Ability') gun = c.ability[`${charOf[k.killer]}/${item === 'GrenadeAbility' ? 'Grenade' : item}`];
    const weapon = gun ? gun.name : { Bomb: 'Spike', Melee: 'Couteau', Fall: 'Chute', Ability: item === 'Ultimate' ? 'Ultime' : 'Capacité' }[fd.damageType] || 'Autre';
    const assists = (k.assistants || []).map((a) => typeof a === 'string' ? a : a.assistant || a.puuid).filter(Boolean);
    return { time: k.roundTime > 0 ? k.roundTime : k.timeSinceRoundStartMillis || 0, killer: k.killer || '', victim: k.victim || '', assists, weapon, icon: gun && gun.icon };
  };

  const rounds = [];
  let ally = 0, enemy = 0;
  const tally = (name, icon, detail) => ({ name, icon, detail, count: 0, won: 0, kills: 0, deaths: 0, damage: 0 });
  const add = (t, won, kills, deaths, damage) => { t.count++; t.won += won ? 1 : 0; t.kills += kills; t.deaths += deaths; t.damage += damage; };
  const sides = [tally('Attaque'), tally('Défense')];
  const buys = {}, weapons = {}, duels = {};
  const duel = (id) => duels[id] || (duels[id] = tally(nameOf[id] || agentOf(id).name, agentOf(id).icon, nameOf[id] ? agentOf(id).name : null));

  const roundList = dm ? [] : [...(root.roundResults || [])].sort((a, b) => a.roundNum - b.roundNum);
  for (const r of roundList) {
    const n = r.roundNum || 0;
    const winner = r.winningTeam || '';
    const won = winner === myTeam;
    if (won) ally++; else if (winner) enemy++;
    const stats = (r.playerStats || []).filter((ps) => acc[ps.subject]);
    const kills = stats.flatMap((ps) => (ps.kills || []).map(parseKill)).filter((k) => acc[k.victim]).sort((a, b) => a.time - b.time);
    const real = kills.filter((k) => k.killer !== k.victim && acc[k.killer]); // pas le spike ni une chute

    // Camp attaquant : rôle du gagnant, sinon équipe du poseur de spike, sinon règle des mi-temps (Rouge attaque d'abord).
    const role = r.winningTeamRole, planter = r.bombPlanter || '';
    const attackers = (role === 'Attacker' || role === 'Defender') && winner ? (role === 'Attacker' ? winner : other(winner))
      : team[planter] ? team[planter]
        : (n < 2 * half ? Math.floor(n / half) % 2 === 0 : (n - 2 * half) % 2 === 0) ? 'Red' : 'Blue';
    const attacking = attackers === myTeam;

    const damage = {}, loadout = {};
    for (const ps of stats) {
      const a = acc[ps.subject];
      a.rounds++;
      loadout[ps.subject] = (ps.economy || {}).loadoutValue || 0;
      for (const d of ps.damage || []) {
        a.damage += d.damage || 0; a.head += d.headshots || 0; a.body += d.bodyshots || 0; a.legs += d.legshots || 0;
        damage[ps.subject] = (damage[ps.subject] || 0) + (d.damage || 0);
        if (acc[d.receiver]) acc[d.receiver].taken += d.damage || 0;
      }
    }
    // Multi-kills, ouverture, KAST (kill, assist, survie ou mort échangée dans les 5 s).
    const killsBy = {};
    for (const k of real) killsBy[k.killer] = (killsBy[k.killer] || 0) + 1;
    for (const [id, cnt] of Object.entries(killsBy)) acc[id].multi[Math.min(cnt, 5)]++;
    const first = real[0];
    if (first) { acc[first.killer].firstKills++; acc[first.victim].firstDeaths++; }
    const dead = new Set(kills.map((k) => k.victim));
    const traded = new Set(kills.filter((k) => real.some((t) => t.victim === k.killer && t.time >= k.time && t.time - k.time <= 5000
      && team[t.killer] === team[k.victim])).map((k) => k.victim));
    const assisted = new Set(real.flatMap((k) => k.assists));
    const kast = new Set();
    for (const ps of stats) {
      const id = ps.subject;
      if (!dead.has(id)) acc[id].survived++;
      if (killsBy[id] || assisted.has(id) || !dead.has(id) || traded.has(id)) { acc[id].kast++; kast.add(id); }
    }
    // Clutch : premier moment où une équipe n'a plus qu'un joueur en vie face à au moins un ennemi.
    const alive = {};
    for (const ps of stats) (alive[team[ps.subject]] || (alive[team[ps.subject]] = new Set())).add(ps.subject);
    const clutch = {};
    for (const k of kills) {
      if (alive[team[k.victim]]) alive[team[k.victim]].delete(k.victim);
      for (const [t, set] of Object.entries(alive)) {
        if (!clutch[t] && set.size === 1 && alive[other(t)] && alive[other(t)].size > 0) clutch[t] = { player: [...set][0], versus: alive[other(t)].size };
      }
    }
    for (const [t, cl] of Object.entries(clutch)) { acc[cl.player].clutchesPlayed++; if (winner === t) acc[cl.player].clutchesWon++; }
    if (acc[planter]) acc[planter].plants++;
    if (acc[r.bombDefuser]) acc[r.bombDefuser].defuses++;

    // Vue du joueur.
    const mine = real.filter((k) => k.killer === me);
    const death = kills.find((k) => k.victim === me);
    const myClutch = clutch[myTeam] && clutch[myTeam].player === me ? clutch[myTeam] : null;
    const buy = (t) => {
      if (n === 0 || n === half) return 'Pistolet';
      const total = Object.entries(loadout).filter(([id]) => team[id] === t).reduce((s, [, v]) => s + v, 0);
      return total < 5000 ? 'Éco' : total < 10000 ? 'Semi-éco' : total < 20000 ? 'Semi-achat' : 'Achat complet';
    };
    const allyBuy = buy(myTeam);
    const myDamage = damage[me] || 0;
    add(sides[attacking ? 0 : 1], won, mine.length, death ? 1 : 0, myDamage);
    add(buys[allyBuy] || (buys[allyBuy] = tally(allyBuy)), won, mine.length, death ? 1 : 0, myDamage);
    for (const k of mine) {
      (weapons[k.weapon] || (weapons[k.weapon] = tally(k.weapon, k.icon))).kills++;
      duel(k.victim).kills++;
    }
    if (death && death.killer !== me && acc[death.killer]) duel(death.killer).deaths++;
    const my = stats.find((ps) => ps.subject === me) || {};
    const gun = c.weapon[((my.economy || {}).weapon || '').toLowerCase()];
    rounds.push({
      number: n + 1, won, attacking, outcome: roundOutcome(r), ally, enemy,
      kills: mine.map((k) => ({ time: k.time, agent: agentOf(k.victim).name, icon: agentOf(k.victim).icon, player: nameOf[k.victim], weapon: k.weapon })),
      death: !death ? null : death.killer === me || !acc[death.killer] ? { time: death.time, agent: '', player: '', weapon: death.weapon }
        : { time: death.time, agent: agentOf(death.killer).name, icon: agentOf(death.killer).icon, player: nameOf[death.killer], weapon: death.weapon },
      damage: myDamage, firstKill: first && first.killer === me, firstDeath: first && first.victim === me, kast: kast.has(me),
      clutch: myClutch ? `1v${myClutch.versus}` : null, clutchWon: !!myClutch && won,
      loadout: (my.economy || {}).loadoutValue || 0, weapon: gun ? gun.name : null, weaponIcon: gun ? gun.icon : null,
      allyBuy, enemyBuy: buy(enemyTeam), planted: planter === me, defused: r.bombDefuser === me,
    });
  }

  // Joueurs : stats, puis notes (le Tracker Score compare chacun aux autres).
  const mineT = teams.find((t) => t.teamId === myTeam);
  const result = mineT && mineT.won ? 1 : teams.some((t) => t.teamId !== myTeam && t.won) ? -1 : Math.sign(ally - enemy);
  const metrics = {};
  for (const p of players) {
    const st = p.stats || {};
    if (!acc[p.subject].rounds) acc[p.subject].rounds = st.roundsPlayed || 0;
    metrics[p.subject] = matchMetrics(acc[p.subject], st.kills || 0, st.deaths || 0, st.score || 0);
  }
  const lobby = Object.values(metrics);
  const hasRounds = rounds.length > 0;
  let reports = players.map((p) => {
    const id = p.subject, st = p.stats || {}, a = acc[id];
    const perf = hasRounds ? matchPerformance(metrics[id]) : 0;
    const tier = c.tier(info.seasonId || '', p.competitiveTier || 0);
    const shots = a.head + a.body + a.legs;
    const r = Math.max(1, a.rounds);
    return {
      id, name: nameOf[id], tag: p.tagLine || '', isMe: id === me, isAlly: team[id] === myTeam,
      agent: agentOf(id).name, agentIcon: agentOf(id).icon, tierName: tier.name, tierIcon: tier.icon,
      kills: st.kills || 0, deaths: st.deaths || 0, assists: st.assists || 0, score: st.score || 0, rounds: a.rounds,
      damage: a.damage, taken: a.taken, head: a.head, body: a.body, legs: a.legs, firstKills: a.firstKills, firstDeaths: a.firstDeaths,
      kastRounds: a.kast, survived: a.survived, two: a.multi[2], three: a.multi[3], four: a.multi[4], aces: a.multi[5],
      clutchesWon: a.clutchesWon, clutchesPlayed: a.clutchesPlayed, plants: a.plants, defuses: a.defuses,
      acs: (st.score || 0) / r, adr: a.damage / r, kd: (st.kills || 0) / Math.max(1, st.deaths || 0),
      kast: 100 * a.kast / r, hs: shots ? 100 * a.head / shots : 0,
      performance: Math.round(perf * 10) / 10,
      tracker: hasRounds ? Math.round(matchTracker(metrics[id], lobby, perf, team[id] === myTeam ? result : -result) * 10) / 10 : 0,
    };
  });
  const ranked = [...reports].sort((a, b) => b.tracker - a.tracker || b.score - a.score);
  reports.forEach((p) => { p.trackerRank = ranked.indexOf(p) + 1; });
  reports = reports.sort((a, b) => b.isAlly - a.isAlly || b.score - a.score);
  const meR = reports.find((p) => p.isMe);
  if (dm) [ally, enemy] = [meR.kills, 0];
  const buyOrder = ['Pistolet', 'Éco', 'Semi-éco', 'Semi-achat', 'Achat complet'];
  const report = {
    map: c.map[info.mapId] || {}, queue: c.queueName(queue), start: info.gameStartMillis || 0, duration: Math.round((info.gameLengthMillis || 0) / 1000),
    result: dm ? (ranked[0].isMe ? 1 : -1) : result, ally, enemy, hasRounds, startedAttack: hasRounds && rounds[0].attacking,
    me: meR, players: reports, rounds,
    sides: sides.filter((t) => t.count),
    economy: Object.values(buys).sort((a, b) => buyOrder.indexOf(a.name) - buyOrder.indexOf(b.name)),
    weapons: Object.values(weapons).sort((a, b) => b.kills - a.kills),
    duels: Object.values(duels).sort((a, b) => (b.kills - b.deaths) - (a.kills - a.deaths) || b.kills - a.kills),
  };
  report.insights = matchInsights(report);
  return report;
}

function roundOutcome(r) {
  const t = `${r.roundResultCode}|${r.roundResult}`.toLowerCase();
  return t.includes('deton') ? 'Spike explosé' : t.includes('defus') ? 'Spike désamorcé' : t.includes('surrender') ? 'Abandon'
    : t.includes('timer') ? 'Temps écoulé' : 'Élimination';
}

const pct = (v) => `${Math.round(v)} %`;
const dec = (v, n = 2) => v.toFixed(n).replace('.', ',');

function matchInsights(r) {
  const list = [];
  const me = r.me;
  if (!r.hasRounds || !me.rounds) return list;
  const add = (positive, text) => list.push({ positive, text });
  add(me.trackerRank <= 3, `Tracker Score ${dec(me.tracker, 1)}/10 : classé n° ${me.trackerRank} sur les ${r.players.length} joueurs de la partie.`);
  const team = r.players.filter((p) => p.isAlly);
  if (team.length > 1 && Math.max(...team.map((p) => p.acs)) === me.acs) add(true, `Meilleur ACS de ton équipe (${Math.round(me.acs)}).`);
  else if (team.length > 1 && Math.min(...team.map((p) => p.acs)) === me.acs) add(false, 'ACS le plus bas de ton équipe : cherche plus de dégâts et d\'impact par manche.');
  for (const s of r.sides) {
    add(s.won * 2 >= s.count, `${s.name} : ${s.won}/${s.count} manches gagnées, K/D ${dec(s.kills / Math.max(1, s.deaths))}, ${Math.round(s.damage / s.count)} dégâts par manche.`);
  }
  // Côté faible : au moins 25 points de victoires de moins que l'autre, et sous 50 %.
  if (r.sides.length === 2) {
    const rate = (s) => 100 * s.won / s.count;
    const [weak, strong] = [...r.sides].sort((a, b) => rate(a) - rate(b));
    if (rate(strong) - rate(weak) >= 25 && rate(weak) < 50) add(false, `Côté à travailler : ${weak.name.toLowerCase()} (${pct(rate(weak))} de manches gagnées contre ${pct(rate(strong))}).`);
  }
  if (me.firstKills + me.firstDeaths > 0) add(me.firstKills >= me.firstDeaths, `Duels d'ouverture : ${me.firstKills} gagnés, ${me.firstDeaths} perdus.`);
  if (me.firstDeaths >= 4 && me.firstDeaths > me.firstKills) add(false, `Tu meurs en premier dans ${me.firstDeaths} manches : évite de prendre le premier duel sans soutien.`);
  add(me.kast >= 70, `KAST ${pct(me.kast)} : impact (kill, assist, survie ou mort échangée) dans ${me.kastRounds} manches sur ${me.rounds}.`);
  add(me.survived * 3 >= me.rounds, `Survie : ${pct(100 * me.survived / me.rounds)} des manches.`);
  add(me.damage >= me.taken, `Dégâts : ${me.damage} infligés pour ${me.taken} reçus.`);
  if (me.hs) add(me.hs >= 22, me.hs >= 22 ? `Bonne visée : ${pct(me.hs)} de tirs à la tête.` : `Seulement ${pct(me.hs)} de tirs à la tête : garde le viseur à hauteur de tête.`);
  const multi = me.three + me.four + me.aces;
  if (multi) add(true, me.aces ? `${multi} manches à 3 kills ou plus, dont ${me.aces} ACE.` : `${multi} manches à 3 kills ou plus.`);
  if (me.clutchesPlayed) add(me.clutchesWon > 0, `Clutchs : ${me.clutchesWon} gagnés sur ${me.clutchesPlayed}.`);
  const best = [...r.rounds].sort((a, b) => b.kills.length - a.kills.length || b.damage - a.damage)[0];
  if (best && best.kills.length >= 2) add(true, `Meilleure manche : n° ${best.number}, ${best.kills.length} kills et ${best.damage} dégâts.`);
  const pistol = r.economy.find((e) => e.name === 'Pistolet');
  if (pistol) add(pistol.won * 2 >= pistol.count, `Manches pistolet : ${pistol.won}/${pistol.count} gagnées.`);
  const eco = r.economy.find((e) => e.name === 'Éco');
  if (eco && eco.won) add(true, `${eco.won} manches gagnées en éco.`);
  if (r.weapons[0]) add(true, `Arme principale : ${r.weapons[0].name} (${r.weapons[0].kills} kills).`);
  const lostOpen = r.rounds.filter((x) => x.firstDeath && !x.won).length;
  if (lostOpen >= 3) add(false, `${lostOpen} manches perdues après ta mort en ouverture.`);
  return list.sort((a, b) => b.positive - a.positive);
}

// ======================= Affichage =======================
const clock = (ms) => `${Math.floor(ms / 60000)}:${String(Math.floor(ms / 1000) % 60).padStart(2, '0')}`;
const grade = (v) => v >= 8.5 ? 'Exceptionnel' : v >= 7 ? 'Très bon' : v >= 5.5 ? 'Bon' : v >= 4 ? 'Moyen' : 'Difficile';
const gradeColor =(v) => v >= 7 ? 'var(--good)' : v >= 4 ? '#facc15' : 'var(--bad)';

async function matchSheet(id, puuid) {
  const body = openSheet(spinner());
  body.parentElement.classList.add('wide'); // fiche de partie : un peu plus large sur PC (pc.css)
  try {
    const c = await careerCatalog();
    let file = await readFile(`val-match-${id}.json`);
    let text = file && file.text;
    if (!text) {
      const s = await Riot.session();
      const r = await Riot.req(`${s.pd}/match-details/v1/matches/${id}`, { headers: V.careerHeaders || {} }); // console : en-tête choisi par la carrière
      if (r.status === 429) throw new Error('Riot limite le nombre de demandes : réessaie dans une minute.');
      text = parseOk(r) && r.text;
      writeFile(`val-match-${id}.json`, text);
    }
    const r = analyzeMatch(JSON.parse(text), puuid, c);
    // Riot masque les pseudos dans le détail : Riot ID de tout le lobby relu d'un coup par name-service.
    const hidden = r.players.filter((p) => !p.name);
    if (hidden.length) {
      try {
        const s = await Riot.session();
        const got = await Riot.get(`${s.pd}/name-service/v2/players`, { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(hidden.map((p) => p.id)) });
        for (const n of got || []) {
          const p = hidden.find((x) => x.id === n.Subject);
          if (p && n.GameName) { p.name = n.GameName; p.tag = n.TagLine || ''; }
        }
      } catch { /* noms facultatifs : nom de l'agent */ }
    }
    body.replaceChildren(...renderMatch(r).flat().filter(Boolean));
  } catch (e) {
    body.replaceChildren(errorBox(e));
  }
}

// Détail d'un joueur sous son nom : visée, impact, multi-kills, clutchs, objectifs.
function playerDetails(p) {
  const shots = p.head + p.body + p.legs;
  const part = (n) => Math.round(100 * n / shots);
  const multi = [[p.two, '2K'], [p.three, '3K'], [p.four, '4K'], [p.aces, 'ACE']].filter(([n]) => n).map(([n, k]) => `${n}×${k}`).join(' ');
  return [
    shots ? `${tr('Tête')} ${part(p.head)} % · ${tr('corps')} ${part(p.body)} % · ${tr('jambes')} ${part(p.legs)} %` : null,
    `K/D ${dec(p.kd)}`, `KAST ${Math.round(p.kast)} %`,
    `${tr('1ers kills')} ${p.firstKills}/${p.firstDeaths}`,
    `${tr('Dégâts')} ${p.damage} / ${p.taken}`,
    multi || null,
    p.clutchesPlayed ? `${tr('Clutchs')} ${p.clutchesWon}/${p.clutchesPlayed}` : null,
    p.plants ? `${tr('Plants')} ${p.plants}` : null, p.defuses ? `${tr('Désamorçages')} ${p.defuses}` : null,
    p.rounds ? `${tr('Survie')} ${Math.round(100 * p.survived / p.rounds)} %` : null,
  ].filter(Boolean).join(' · ');
}

function renderMatch(r) {
  const me = r.me;
  const resultText = r.result > 0 ? 'Victoire' : r.result < 0 ? 'Défaite' : 'Égalité';
  const resCls = r.result > 0 ? '.win-t' : r.result < 0 ? '.loss-t' : '';
  const tile = (k, v, sub) => h('div.stat', h('div.k', k), h('div.v', v), sub ? h('div.k', sub) : null);
  const note = (label, v, sub) => h('div.stat.center',
    h('div.k', label), h('div', { style: { fontSize: '30px', fontWeight: 800, color: gradeColor(v) } }, dec(v, 1)),
    h('div.small', grade(v)), sub ? h('div.k', sub) : null);
  const tallyRow = (t, right) => h('div.trow', img(t.icon, 'ticon'),
    h('div.grow', h('div.ellipsis', { style: { fontWeight: 650 } }, t.name), t.detail ? h('div.k', t.detail) : null), right);

  const board = (list, title) => [h('h2', title), h('div.card', list.map((p) => h('div.trow' + (p.isMe ? '.me' : ''),
    img(p.agentIcon, 'ticon'),
    // Touche le nom → son tracker (comme dans Tracker Live). Pseudos déjà relus par name-service (matchSheet).
    h('div.grow', h('button.pname.link.ellipsis', { style: { fontWeight: 650, display: 'block', maxWidth: '100%' }, onclick: () => {
      closeSheet(); openTracker(p.id, p.name ? `${p.name}${p.tag ? '#' + p.tag : ''}` : p.agent);
    } }, p.name ? `${p.name}${p.tag ? '#' + p.tag : ''}` : p.agent),
      h('div.k.row', img(p.tierIcon, 'tiericon'), `${p.tierName} · ACS ${Math.round(p.acs)} · ADR ${Math.round(p.adr)}`),
      h('div.k', playerDetails(p))),
    h('div.small', { style: { textAlign: 'right' } }, h('b', `${p.kills}/${p.deaths}/${p.assists}`),
      r.hasRounds ? h('div.k', `TS ${dec(p.tracker, 1)} · n° ${p.trackerRank}`) : null))))];
  const out = [
    h('div.hero', img(r.map.splash || r.map.image), h('div.over',
      h('div.name', h('span' + resCls, `${resultText} ${r.ally}-${r.enemy}`), ` · ${r.map.name || ''}`),
      h('div.small', `${r.queue} · ${fmtDate(r.start)} · ${Math.round(r.duration / 60)} min`
        + (r.hasRounds ? ` · début en ${r.startedAttack ? 'attaque' : 'défense'}` : '')))),
  ];
  if (r.hasRounds) {
    out.push(h('div.grid', { style: { marginTop: '10px' } },
      note('Performance', me.performance, 'sur 10'),
      note('Tracker Score', me.tracker, `n° ${me.trackerRank} / ${r.players.length}`)));
  }
  out.push(h('div.grid3', { style: { marginTop: '10px' } },
    tile('K / D / A', `${me.kills}/${me.deaths}/${me.assists}`, `K/D ${dec(me.kd)}`),
    tile('ACS', Math.round(me.acs)), tile('ADR', Math.round(me.adr)),
    tile('HS', pct(me.hs)), tile('KAST', pct(me.kast)),
    tile('1ers kills / morts', `${me.firstKills} / ${me.firstDeaths}`),
    tile('Clutchs', `${me.clutchesWon} / ${me.clutchesPlayed}`),
    tile('2K · 3K · 4K · ACE', `${me.two} · ${me.three} · ${me.four} · ${me.aces}`),
    tile('Dégâts ±', `${me.damage - me.taken >= 0 ? '+' : ''}${me.damage - me.taken}`, `${me.damage} / ${me.taken}`)));

  if (r.hasRounds) {
    // Frise (comme sur PC) : titre de mi-temps, case verte / rouge avec tes kills, numéro dessous ; écart avant chaque mi-temps.
    const half = (x, i) => x.number === 25 ? 'Prolongations'
      : x.number < 25 && (i === 0 || x.attacking !== r.rounds[i - 1].attacking) ? (x.attacking ? 'Attaque' : 'Défense') : '';
    out.push(h('h2', 'Déroulé'), h('div.card.tlbox',
      h('div.timeline', r.rounds.map((x, i) => {
        const label = half(x, i);
        return h('div.tl' + (x.won ? '.won' : '.lost') + (label && i > 0 ? '.half' : ''), { title: `Manche ${x.number}` },
          h('span.th', { style: { color: x.number >= 25 ? '#f5d547' : x.attacking ? '#ff8f4d' : '#4db8ff' } }, label),
          h('div.box', x.kills.length ? h('b', x.kills.length) : null),
          h('span.n', x.number));
      })),
      h('div.legend', h('span', h('i.won'), 'Manche gagnée'), h('span', h('i.lost'), 'Manche perdue'), h('span', 'Chiffre : tes kills'))));
  }
  if (r.insights.length) {
    out.push(h('h2', 'Analyse'), h('div.list', r.insights.map((i) => h('div.insight' + (i.positive ? '.pos' : '.neg'),
      h('span.arrow', i.positive ? '▲' : '▼'), h('div.grow', i.text), h('span.k', i.positive ? 'Point fort' : 'À travailler')))));
  }
  const winPct = (t) => Math.round(100 * t.won / Math.max(1, t.count));
  const rateColor = (p) => p >= 55 ? 'var(--good)' : p >= 45 ? '#facc15' : 'var(--bad)';
  const fill = (p) => h('div.bar', h('div', { style: { width: p + '%', background: rateColor(p) } }));
  const sideCard = (s, cls = '') => {
    const p = winPct(s);
    return h('div.side' + cls, h('div.k', s.name),
      h('div.row', h('span.big', { style: { color: rateColor(p) } }, p + ' %'), h('span.grow'), h('b', `${s.won}/${s.count}`)),
      fill(p),
      h('div.chips', h('span', `K/D ${dec(s.kills / Math.max(1, s.deaths))}`), h('span', `ADR ${Math.round(s.damage / Math.max(1, s.count))}`)));
  };
  out.push(board(r.players.filter((p) => p.isAlly), 'Ton équipe'), board(r.players.filter((p) => !p.isAlly), 'Adversaires'));
  if (r.sides.length) out.push(h('h2', 'Attaque / Défense'), h('div.sides', r.sides.map((s) => sideCard(s, s.name === 'Attaque' ? '.atk' : '.def'))));
  if (r.economy.length) {
    out.push(h('h2', 'Économie de l\'équipe'), h('p.k', 'Manches gagnées selon l\'achat de ton équipe.'),
      h('div.sides', r.economy.map((s) => sideCard(s, '.eco'))));
  }
  if (r.weapons.length) out.push(h('h2', 'Kills par arme'), h('div.card', r.weapons.map((w) => tallyRow(w, h('b', `${w.kills} kill${w.kills > 1 ? 's' : ''}`)))));
  if (r.duels.length) {
    out.push(h('h2', 'Duels'), h('div.card', r.duels.map((d) => tallyRow(d, h('div.small', { style: { textAlign: 'right' } },
      h('b' + (d.kills > d.deaths ? '.win-t' : d.kills < d.deaths ? '.loss-t' : ''), `${d.kills} – ${d.deaths}`),
      h('div.k', d.kills > d.deaths ? 'Dominé' : d.kills < d.deaths ? 'Dominé par lui' : 'Égalité'))))));
  }
  if (r.hasRounds) {
    // Une carte par manche (façon tracker) : score, arme, camp, fin de manche, chiffres clés, faits marquants.
    const MULTI = ['', '', '2K', '3K', '4K', 'ACE'];
    out.push(h('h2', 'Manche par manche'), h('div.rounds', r.rounds.map((x) => {
      const d = x.death;
      const col = (label, ...value) => h('span.rcol', value, h('span.k', label));
      const tags = [
        x.kills.length >= 2 && h('span.rtag', MULTI[Math.min(x.kills.length, 5)]),
        x.firstKill && h('span.rtag', 'Premier kill'),
        x.firstDeath && h('span.rtag.bad', 'Première mort'),
        x.clutch && h('span.rtag' + (x.clutchWon ? '' : '.bad'), `${x.clutch} Clutch${x.clutchWon ? '' : ' perdu'}`),
        x.planted && h('span.rtag', 'Spike posé'),
        x.defused && h('span.rtag', 'Désamorçage'),
      ].filter(Boolean);
      return h('div.rcard' + (x.won ? '.won' : '.lost'),
        h('div.rtop',
          h('span.k', `M${x.number}`),
          h('b.rscore', h('span.win-t', x.ally), ':', h('span.loss-t', x.enemy)),
          h('span.rgun', { title: x.weapon || '' }, img(x.weaponIcon, 'gun') || h('span.k', x.weapon || '')),
          h('span.grow'),
          h('span.k', `${x.attacking ? 'Attaque' : 'Défense'} · `, h('b', x.outcome))),
        h('div.rstats',
          h('span.rcol', h('b', x.kills.length), h('span.k', x.kills.length > 1 ? 'kills' : 'kill'), x.kills.map((k) => img(k.icon, 'vic'))),
          col('dmg', h('b', x.damage)),
          d ? h('span.rcol', h('span.k', 'tué par'), img(d.icon, 'vic.killer') || h('b.loss-t', 'Mort')) : h('b.win-t', 'Survie'),
          h('span.k', x.allyBuy),
          tags));
    })));
  }
  return out;
}
