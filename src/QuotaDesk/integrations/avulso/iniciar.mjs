// Run from a dedicated, already adapted Habblaud copy.
import { pathToFileURL } from 'node:url';
import { resolve } from 'node:path';
import { homedir } from 'node:os';

for (const key of Object.keys(process.env)) {
  if (key.startsWith('HABBLAUD_')) delete process.env[key];
}
Object.assign(process.env, {
  HABBLAUD_HOST: '127.0.0.1',
  HABBLAUD_PORT: '4747',
  HABBLAUD_TERMINAL: '0',
  HABBLAUD_MENSAGENS: '0',
  HABBLAUD_PTY: '0',
  HABBLAUD_TIMELINE: '0',
  HABBLAUD_UPDATE_CHECK: '0',
  HABBLAUD_WORLD: '0',
  HABBLAUD_DATA_DIR: resolve(homedir(), '.quotadesk', 'habblaud-local')
});
await import(pathToFileURL(resolve('dist/server/index.js')).href);
