#!/usr/bin/env python3
"""Adapt a separate Habblaud 1.0.3 source tree for a loopback-only, read-only viewer."""
import argparse
from pathlib import Path
import json

here = Path(__file__).resolve().parent
parser = argparse.ArgumentParser()
parser.add_argument('directory', type=Path)
root = parser.parse_args().directory.resolve()
pkg = json.loads((root/'package.json').read_text())
if pkg.get('name') != 'habblaud' or pkg.get('version') != '1.0.3':
    raise SystemExit('Use uma cópia do Habblaud 1.0.3.')
server = root/'server/index.ts'
index = root/'client/index.html'
client = root/'client/public/qd-openbot.js'
module = root/'server/qd-openbot.ts'
src = server.read_text(encoding='utf-8')
html = index.read_text(encoding='utf-8')
hook = '    if (guard(req, res)) return;\n    if (!api(req, res, url)) fallback(req, res, url);'
entry = 'const config = loadConfig();'
if any(p.exists() for p in [module,client]) or src.count(hook)!=1 or src.count(entry)!=1 or html.count('</body>')!=1:
    raise SystemExit('Cópia já adaptada ou incompatível. Nenhum arquivo foi alterado.')
src = src.replace(entry, '''import { readOpenBot } from './qd-openbot';
const config = loadConfig();
if (config.host !== '127.0.0.1' || config.inDocker || Boolean(config.remote) || config.dev ||
    config.demo || config.terminal || config.messages || config.world.enabled || config.updateCheck ||
    config.timeline || config.allowedHosts.size || isTruthy(process.env.HABBLAUD_PTY))
    throw new Error('Habblaud local · consulte as opções de inicialização do QuotaDesk.');''')
src = src.replace(hook, '''    if (guard(req, res)) return;
    // Same guard as upstream, then stricter local-only access for this dedicated viewer.
    const source = req.headers.origin;
    const site = req.headers['sec-fetch-site'];
    if ((source && source !== 'http://' + req.headers.host) ||
        (site && site !== 'same-origin' && site !== 'none') ||
        req.socket.remoteAddress !== '127.0.0.1' || !isLoopbackHost(req.headers.host) ||
        (req.method !== 'GET' && req.method !== 'HEAD')) {
      req.resume();
      return sendJson(res, 403, {});
    }
    if (url.pathname === '/api/qd-openbot') {
      if (req.headers['sec-fetch-site'] !== 'same-origin' || req.headers['x-qd-office'] !== '1')
        return sendJson(res, 403, {});
      return sendJson(res, 200, readOpenBot(config.home));
    }
    if (url.pathname.startsWith('/api/') && !['/api/health','/api/snapshot','/api/stream'].includes(url.pathname))
      return sendJson(res, 404, {});
    if (!api(req, res, url)) fallback(req, res, url);''')
html=html.replace('</body>', '  <script defer src="/qd-openbot.js"></script>\n  </body>')
js=(here.parent.parent/'assets/habblaud/office.js').read_text(encoding='utf-8')
adapter=(here/'client.js').read_text(encoding='utf-8').replace('/*OFFICE*/', js)
ts=(here/'server.ts').read_text(encoding='utf-8')
module.write_text(ts,encoding='utf-8')
client.write_text(adapter,encoding='utf-8')
server.write_text(src,encoding='utf-8')
index.write_text(html,encoding='utf-8')
