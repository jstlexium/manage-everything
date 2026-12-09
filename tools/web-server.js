// Serveur de test sur PC : sert web/ et imite le pont natif de l'app mobile (sans connexion Riot / Epic).
// node tools/web-server.js puis http://localhost:8765
const http = require('http');
const fs = require('fs');
const path = require('path');
const os = require('os');

const web = path.join(__dirname, '..', 'web');
const data = fs.mkdtempSync(path.join(os.tmpdir(), 'games-dev-'));
const secrets = {};
const types = { '.html': 'text/html', '.css': 'text/css', '.js': 'text/javascript', '.svg': 'image/svg+xml' };

// Sur PC : jetons du compte connecté dans le Riot Client (API locale, comme l'app Windows), à la place de la page Riot.
function riotLocal(port, password, route) {
  return new Promise((resolve, reject) => {
    require('https').get({
      host: '127.0.0.1', port, path: route, rejectUnauthorized: false, // certificat auto-signé du Riot Client
      headers: { Authorization: 'Basic ' + Buffer.from('riot:' + password).toString('base64') },
    }, (r) => {
      let t = '';
      r.on('data', (c) => (t += c));
      r.on('end', () => (r.statusCode === 200 ? resolve(JSON.parse(t)) : reject(new Error('login'))));
    }).on('error', () => reject(new Error('login')));
  });
}

async function riotClientSession() {
  const lockfile = path.join(process.env.LOCALAPPDATA, 'Riot Games', 'Riot Client', 'Config', 'lockfile');
  if (!fs.existsSync(lockfile)) throw new Error('login');
  const [, , port, password] = fs.readFileSync(lockfile, 'utf8').trim().split(':');
  const tokens = await riotLocal(port, password, '/entitlements/v1/token');
  const locale = await riotLocal(port, password, '/riotclient/region-locale').catch(() => ({}));
  const region = { na: 'na', latam: 'latam', br: 'br', eu: 'eu', ap: 'ap', kr: 'kr' }[(locale.region || '').toLowerCase()] || 'eu';
  return { access_token: tokens.accessToken, id_token: null, expires_in: 1800, region };
}

async function native(m) {
  switch (m.action) {
    case 'http': {
      const r = await fetch(m.url, { method: m.method, headers: m.headers, body: m.body || undefined });
      return { status: r.status, text: await r.text() };
    }
    case 'read': {
      const f = path.join(data, m.name.replace(/\//g, '_'));
      if (!fs.existsSync(f)) return null;
      return { text: fs.readFileSync(f, 'utf8'), age: Date.now() - fs.statSync(f).mtimeMs };
    }
    case 'write':
      fs.writeFileSync(path.join(data, m.name.replace(/\//g, '_')), m.text);
      return true;
    case 'secretGet': return secrets[m.key] || null;
    case 'secretSet': secrets[m.key] = m.value; return true;
    case 'open': console.log('open', m.url); return true;
    case 'logout': return true;
    case 'riotAuth': return riotClientSession();
    case 'riotCookies': return 'set' in m ? true : '[]'; // pas de cookies sur PC : compte du Riot Client
    default: throw new Error('login'); // riotAuth / epicLogin : impossibles hors iPhone
  }
}

http.createServer(async (req, res) => {
  if (req.method === 'POST' && req.url === '/native') {
    let body = '';
    for await (const c of req) body += c;
    try {
      res.end(JSON.stringify({ result: await native(JSON.parse(body)) }));
    } catch (e) {
      res.end(JSON.stringify({ error: e.message }));
    }
    return;
  }
  const file = path.join(web, req.url === '/' ? 'index.html' : decodeURIComponent(req.url.split('?')[0]));
  if (!file.startsWith(web) || !fs.existsSync(file)) { res.statusCode = 404; return res.end(); }
  res.setHeader('Content-Type', types[path.extname(file)] || 'application/octet-stream');
  fs.createReadStream(file).pipe(res);
}).listen(process.env.PORT || 8765, () => console.log('http://localhost:' + (process.env.PORT || 8765)));
