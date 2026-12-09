'use strict';
// PC (app Rust) : amis Riot et chat privé dans l'en-tête de Valorant (port de Controls/RiotFriendsButton.xaml.cs et Games/RiotFriends.cs).
// Lu à travers le chat du Riot Client de ce PC : il faut le client ouvert et connecté. Rien n'est gardé.
if (window.PC) (() => {
  const local = (path, body) => call('riotLocal', body ? { path, body } : { path });
  let me = null;

  // « Valorant · en partie » etc. : la présence Valorant est un JSON en base64 (champ private).
  function status(p) {
    const away = p.state === 'away' || p.state === 'dnd' ? ' · ' + tr('absent') : '';
    if (p.product !== 'valorant') return (p.product ? tr('En ligne ({0})').replace('{0}', p.product) : tr('En ligne')) + away;
    try {
      const d = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(p.private || ''), (c) => c.charCodeAt(0))));
      const loop = d.sessionLoopState || (d.matchPresenceData || {}).sessionLoopState || '';
      return 'Valorant · ' + tr(loop === 'INGAME' ? 'en partie' : loop === 'PREGAME' ? 'sélection des agents' : 'dans les menus') + away;
    } catch { return 'Valorant' + away; }
  }

  /** Amis, en ligne d'abord. */
  async function friends() {
    if (!me) me = (await local('/chat/v1/session').catch(() => ({}))).puuid || null;
    const [f, p] = await Promise.all([local('/chat/v4/friends'), local('/chat/v4/presences')]);
    // Seuls chat / away / dnd sont en ligne : « mobile » (et le reste) = hors ligne, même si Riot laisse product league_of_legends.
    const online = new Map((p.presences || []).filter((x) => x.puuid && ['chat', 'away', 'dnd'].includes(x.state)).map((x) => [x.puuid, x]));
    return (f.friends || []).filter((x) => x.puuid && x.pid).map((x) => {
      const pr = online.get(x.puuid);
      return { puuid: x.puuid, pid: x.pid, name: x.game_name || '?', tag: x.game_tag || '', online: !!pr, state: pr ? pr.state : 'offline', status: pr ? status(pr) : tr('Hors ligne') };
    }).sort((a, b) => b.online - a.online || a.name.localeCompare(b.name, LOCALE, { sensitivity: 'base' }));
  }

  const count = h('span', '—');
  const button = h('button.chip', { title: tr('Amis Riot'), onclick: () => openChat() }, '👥 ', count);
  async function updateCount() {
    try { count.textContent = (await friends()).filter((f) => f.online).length; } catch { count.textContent = '—'; }
  }

  function openChat() {
    let chat = null, shown = '', busy = false;
    const list = h('div', { style: { display: 'flex', flexDirection: 'column', gap: '2px', overflowY: 'auto', maxHeight: '60vh', minWidth: '220px' } });
    const title = h('b', tr('Choisis un ami pour discuter.'));
    const messages = h('div', { style: { display: 'flex', flexDirection: 'column', gap: '8px', overflowY: 'auto', height: '45vh', padding: '8px 0' } });
    const input = h('input.search', { placeholder: tr('Message'), disabled: true });
    const send = h('button.btn', { disabled: true, onclick: () => submit() }, 'Envoyer');
    input.addEventListener('keydown', (e) => { if (e.key === 'Enter') submit(); });
    const root = h('div', { style: { display: 'flex', gap: '16px', minWidth: 'min(760px, 80vw)' } },
      h('div', h('div.k', { style: { marginBottom: '6px' } }, tr('AMIS')), list),
      h('div', { style: { flex: 1, display: 'flex', flexDirection: 'column', minWidth: 0 } }, title, messages,
        h('div.row', { style: { gap: '8px' } }, input, send)));
    openSheet(root);
    const open = () => root.isConnected && !root.closest('[hidden]');

    async function loadMessages() {
      if (!chat) return;
      const f = chat;
      const r = await local(`/chat/v6/messages?cid=${encodeURIComponent(f.pid)}`);
      if (chat !== f) return;
      const ms = (r.messages || []).filter((m) => !m.cid || m.cid.toLowerCase() === f.pid.toLowerCase())
        .sort((a, b) => Number(a.time) - Number(b.time)).slice(-60);
      if (messages.childElementCount === ms.length) return;
      messages.replaceChildren(...ms.map((m) => h('div',
        h('div.small', h('b', { style: { color: m.puuid === me ? 'gold' : 'var(--win, #3fc17a)' } }, m.game_name || ''),
          h('span.muted', '  ' + (m.time ? new Date(Number(m.time)).toLocaleTimeString(LOCALE, { hour: '2-digit', minute: '2-digit' }) : ''))),
        h('div', { style: { userSelect: 'text', whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' } }, m.body || ''))));
      messages.scrollTop = messages.scrollHeight;
    }

    async function load() {
      if (busy || !open()) return;
      busy = true;
      try {
        const fs = await friends();
        count.textContent = fs.filter((f) => f.online).length;
        const key = JSON.stringify(fs);
        if (key !== shown) {
          shown = key;
          list.replaceChildren(...fs.map((f) => h('button', {
            style: { display: 'block', textAlign: 'left', padding: '6px 8px', borderRadius: '8px', opacity: f.online ? 1 : 0.5, background: chat && chat.puuid === f.puuid ? 'var(--panel2)' : 'none' },
            onclick: () => pick(f),
          }, h('div', h('span', { style: { color: f.state === 'chat' ? '#3fc17a' : f.state === 'away' || f.state === 'dnd' ? 'orange' : '#6b6b7a' } }, '● '),
            h('b', f.name), h('span.muted', f.tag ? ' #' + f.tag : '')), h('div.small.muted', f.status))));
        }
        await loadMessages();
      } catch (e) {
        count.textContent = '—';
        title.textContent = errorText(e);
      } finally { busy = false; }
    }

    function pick(f) {
      if (chat && chat.puuid === f.puuid) return;
      chat = f;
      shown = ''; // redessine la liste pour la sélection
      title.textContent = `${f.name}${f.tag ? ' #' + f.tag : ''} · ${f.status}`;
      input.disabled = send.disabled = false;
      messages.replaceChildren();
      load();
      input.focus();
    }

    async function submit() {
      const text = input.value.trim();
      if (!chat || !text) return;
      send.disabled = true;
      try {
        await local('/chat/v6/messages', { cid: chat.pid, message: text, type: 'chat' });
        input.value = '';
        await loadMessages();
      } catch (e) { title.textContent = errorText(e); } finally { send.disabled = false; }
    }

    // Toutes les 8 s tant que la fiche est ouverte.
    (function tick() { if (open()) { load(); setTimeout(tick, 8000); } })();
  }

  // Bouton dans l'en-tête de chaque onglet Valorant ; nombre d'amis en ligne relu toutes les minutes.
  const game = GAMES.find((g) => g.id === 'valorant');
  if (game) for (const tab of game.tabs) {
    const render = tab.render;
    tab.render = async (ctx) => {
      const out = await render(ctx);
      if (ctx.live()) ($('vbarfriends') || ctx.extra).append(button); // PC : dans la barre du compte (pc-valorant.js)
      return out;
    };
  }
  setInterval(() => { if (!document.hidden && button.isConnected) updateCount(); }, 60000);
  updateCount();
})();
