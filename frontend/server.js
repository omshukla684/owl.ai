import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const publicDir = path.join(__dirname, 'public');

const PORT = Number(process.env.FRONTEND_PORT || 5173);
const BACKEND_URL = (process.env.BACKEND_URL || 'http://127.0.0.1:4000').replace(/\/$/, '');

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.ico': 'image/x-icon'
};

export function createFrontendServer({ backendUrl = BACKEND_URL } = {}) {
  return http.createServer(async (req, res) => {
    try {
      const url = new URL(req.url, `http://${req.headers.host || 'localhost'}`);

      // Proxy /api/* to Node.js backend
      if (url.pathname.startsWith('/api/')) {
        const target = `${backendUrl}${url.pathname}${url.search}`;
        const chunks = [];
        for await (const c of req) chunks.push(c);
        const body = chunks.length > 0 ? Buffer.concat(chunks) : undefined;

        const headers = {};
        if (req.headers['content-type']) headers['content-type'] = req.headers['content-type'];
        if (req.headers.authorization) headers.authorization = req.headers.authorization;

        const upstream = await fetch(target, {
          method: req.method,
          headers,
          body: req.method === 'GET' || req.method === 'HEAD' ? undefined : body,
          redirect: 'manual'
        });

        const respHeaders = {};
        for (const [k, v] of upstream.headers.entries()) {
          if (k.toLowerCase() !== 'transfer-encoding') respHeaders[k] = v;
        }
        res.writeHead(upstream.status, respHeaders);
        if (upstream.body) {
          const reader = upstream.body.getReader();
          while (true) {
            const { done, value } = await reader.read();
            if (done) break;
            res.write(value);
          }
        }
        res.end();
        return;
      }

      const relPath = url.pathname === '/' ? 'index.html' : url.pathname.replace(/^\/+/, '');
      const fullPath = path.normalize(path.join(publicDir, relPath));
      if (!fullPath.startsWith(publicDir) || !fs.existsSync(fullPath) || fs.statSync(fullPath).isDirectory()) {
        const indexHtml = fs.readFileSync(path.join(publicDir, 'index.html'));
        res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' });
        res.end(indexHtml);
        return;
      }

      const ext = path.extname(fullPath).toLowerCase();
      res.writeHead(200, { 'Content-Type': MIME[ext] || 'application/octet-stream' });
      fs.createReadStream(fullPath).pipe(res);
    } catch (err) {
      res.writeHead(502, { 'Content-Type': 'application/json' });
      res.end(JSON.stringify({ error: `Frontend proxy error: ${err.message}` }));
    }
  });
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const server = createFrontendServer();
  server.listen(PORT, () => {
    console.log(`Owl AI Web Portal running at http://localhost:${PORT} (API -> ${BACKEND_URL})`);
  });
}

