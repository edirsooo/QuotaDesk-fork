import { closeSync, constants, fstatSync, openSync, readSync } from 'node:fs';
import { join } from 'node:path';

export function readOpenBot(home: string) {
  let fd;
  try {
    fd = openSync(join(home,'.quotadesk','openbot.json'), constants.O_RDONLY | constants.O_NOFOLLOW | constants.O_NONBLOCK);
    const file = fstatSync(fd);
    if (!file.isFile() || file.size < 1 || file.size > 32768) return null;
    const content = Buffer.alloc(file.size);
    if (readSync(fd, content, 0, file.size, 0) !== file.size) return null;
    const feed = JSON.parse(content.toString('utf8'));
    const at = feed.at;
    const now = Date.now();
    if (feed.version !== 1 || !Number.isSafeInteger(at) || at > now + 5000 || at < now - 45000 ||
        !Array.isArray(feed.agents) || feed.agents.length > 64) return null;
    const agents = [];
    for (const { id, provider, state, started } of feed.agents) {
      if (typeof id !== 'string' || !/^[0-9a-f]{16}$/.test(id) ||
          !['claude','codex','antigravity','other'].includes(provider) ||
          !['working','waiting','idle'].includes(state) ||
          !Number.isSafeInteger(started) || started <= 0 || started > at) return null;
      agents.push({ id, provider, state, started });
    }
    return { version: 1, at, agents };
  } catch {
    return null;
  } finally {
    if (fd !== undefined) closeSync(fd);
  }
}
