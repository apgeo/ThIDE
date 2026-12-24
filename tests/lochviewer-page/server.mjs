// A loopback server with the asset host's layout (ThIDE/Services/Caveview3DAssetHost.cs), serving the
// files from the repository: the host page from ThIDE/Assets/lochviewer/, the vendored library under
// /lochviewer/lib/, and models under /model/ from fixtures/ (invented samples only). The C# tests check
// that the real host maps the same paths with the same types; this spec checks the page in browsers.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');
export const pageDir = path.join(repo, 'ThIDE', 'Assets', 'lochviewer');
export const libDir = path.join(repo, 'ThIDE', 'Vendor', 'lochviewer', 'lib');
export const fixturesDir = path.join(here, 'fixtures');

export const CSP = "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self' blob: data:; "
  + "worker-src 'self'; connect-src 'self' blob:";

const TYPES = {
  '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '.png': 'image/png', '.webp': 'image/webp', '.woff2': 'font/woff2', '.txt': 'text/plain; charset=utf-8',
};
const PAGE_FILES = ['lochviewer.html', 'lochviewer-host.js', 'lochviewer-host.css', 'lochviewer-full.html', 'lochviewer-full.js'];

function resolve(urlPath) {
  const rel = decodeURIComponent(urlPath).replace(/^\/+/, '');
  if (rel.includes('..') || rel.includes('\\') || rel.includes(':')) return null;
  if (PAGE_FILES.includes(rel)) return path.join(pageDir, rel);
  if (rel.startsWith('lochviewer/lib/')) return path.join(libDir, rel.slice('lochviewer/lib/'.length));
  if (rel.startsWith('model/')) return path.join(fixturesDir, path.basename(rel));
  return null;
}

/** Starts the server; `requests` records every path asked for. */
export async function startServer() {
  const requests = [];
  const server = createServer(async (req, res) => {
    const url = new URL(req.url, 'http://127.0.0.1');
    requests.push(url.pathname);
    const file = resolve(url.pathname);
    try {
      if (!file) throw new Error('not served');
      const body = await readFile(file);
      const type = url.pathname.startsWith('/model/') ? 'application/octet-stream'
        : TYPES[path.extname(file)] ?? 'application/octet-stream';
      const headers = { 'Content-Type': type, 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff' };
      if (file.endsWith('.html')) headers['Content-Security-Policy'] = CSP;
      res.writeHead(200, headers);
      res.end(body);
    } catch {
      res.writeHead(404);
      res.end();
    }
  });
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  const { port } = server.address();
  return { origin: `http://127.0.0.1:${port}`, requests, close: () => new Promise((r) => server.close(r)) };
}
