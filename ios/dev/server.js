// Serveur de test sur PC : sert web/ et imite le pont natif de l'app iOS (sans connexion Riot / Epic).
// node ios/dev/server.js puis http://localhost:8765
const http = require('http');
const fs = require('fs');
const path = require('path');
const os = require('os');

const web = path.join(__dirname, '..', 'App', 'web');
const data = fs.mkdtempSync(path.join(os.tmpdir(), 'games-dev-'));
const secrets = {};
const types = { '.html': 'text/html', '.css': 'text/css', '.js': 'text/javascript' };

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
}).listen(8765, () => console.log('http://localhost:8765'));
