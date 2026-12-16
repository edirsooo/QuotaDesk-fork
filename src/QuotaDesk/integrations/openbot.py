#!/usr/bin/env python3
"""Optional local-only OpenBot activity feed. See OpenBot.md for setup."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

# Only these projected fields cross SSH. Never retrieve the agent JSON, prompts,
# workspaces, names, account identifiers, session IDs or conversation content.
COLLECTOR = r"""
import hashlib, json, sqlite3, time
from pathlib import Path
def collect(database):
    connection = sqlite3.connect(Path(database).resolve().as_uri() + '?mode=ro', uri=True, timeout=1)
    try:
        connection.execute('PRAGMA query_only=ON')
        connection.execute('PRAGMA trusted_schema=OFF')
        rows = connection.execute('''
        WITH active AS (
          SELECT t.agent_id,
            CASE WHEN lower(r.status) IN ('waiting','blocked','pending_approval','awaiting_input') THEN 'waiting'
                 ELSE 'working' END AS state,
            CAST(strftime('%s', r.started_at) AS INTEGER) * 1000 AS since
          FROM projection_threads t
          JOIN projection_turns r ON r.turn_id=t.active_turn_id AND r.thread_id=t.thread_id
          WHERE r.completed_at IS NULL AND lower(r.status) NOT IN ('completed','failed','cancelled','canceled','interrupted')
          UNION ALL
          SELECT agent_id, 'working', CAST(strftime('%s',created_at) AS INTEGER) * 1000
          FROM projection_routine_runs WHERE lower(status) IN ('running','started','in_progress')
          UNION ALL
          SELECT agent_id, 'waiting', CAST(strftime('%s',created_at) AS INTEGER) * 1000
          FROM agent_waits WHERE woken_at IS NULL
        ), states AS (
          SELECT agent_id, state, MIN(since) AS since FROM active GROUP BY agent_id, state
        )
        SELECT a.agent_id,
          CASE lower(json_extract(a.agent_json,'$.provider'))
            WHEN 'claude' THEN 'claude' WHEN 'codex' THEN 'codex'
            WHEN 'antigravity' THEN 'antigravity' ELSE 'other' END,
          coalesce(w.state,p.state,'idle'),
          coalesce(w.since,p.since,CAST(strftime('%s',a.updated_at) AS INTEGER) * 1000)
        FROM projection_agents a
        LEFT JOIN states w ON w.agent_id=a.agent_id AND w.state='working'
        LEFT JOIN states p ON p.agent_id=a.agent_id AND p.state='waiting'
        ORDER BY w.state IS NULL, p.state IS NULL, a.sort_order, a.agent_id LIMIT 64
        ''').fetchall()
        now = int(time.time()*1000)
        return dict(version=1, at=now, agents=[
          dict(id=hashlib.sha256(('quotadesk-openbot:'+str(agent)).encode()).hexdigest()[:16],
               provider=provider, state=state, started=min(since or now,now))
          for agent,provider,state,since in rows])
    finally:
        connection.close()
"""

def export(args):
    if args.ssh:
        if not re.fullmatch('[A-Za-z0-9][A-Za-z0-9._-]{0,127}',args.ssh):
            raise ValueError('invalid alias')
        # Fixed remote command. No user-supplied arguments interpolated in a shell.
        script = COLLECTOR + "\nprint(json.dumps(collect(Path.home()/'.config/OpenBot/openbot.db')))"
        cmd = ['ssh','-T','-o','BatchMode=yes','-o','StrictHostKeyChecking=yes',
               '-o','ClearAllForwardings=yes','-o','ConnectTimeout=5',args.ssh]
        if args.as_openbot:
            cmd.extend(['sudo','-n','-H','-u','openbot'])
        cmd.extend(['python3','-I','-'])
        result = subprocess.run(cmd,input=script.encode(),stdout=subprocess.PIPE,
                                stderr=subprocess.DEVNULL,check=True,timeout=12)
        if len(result.stdout)>32768:
            raise ValueError('invalid response')
        feed=json.loads(result.stdout)
    else:
        scope={}
        exec(COLLECTOR,scope)
        feed=scope['collect'](args.database)
    # Whitelist and reconstruct even the SSH result before sharing a snapshot.
    if (feed['version'] != 1 or type(feed['at']) is not int or
        abs(time.time()*1000-feed['at'])>30000 or len(feed['agents'])>64):
        raise ValueError('invalid feed')
    agents=[]
    for a in feed['agents']:
        if (not re.fullmatch('[0-9a-f]{16}',a['id']) or
            a['provider'] not in ('claude','codex','antigravity','other') or
            a['state'] not in ('working','waiting','idle') or
            type(a['started']) is not int or not 0 < a['started'] <= feed['at']):
            raise ValueError('invalid agent')
        agents.append({k:a[k] for k in ('id','provider','state','started')})
    return json.dumps(dict(version=1,at=feed['at'],agents=agents),separators=(',',':')).encode()

def write(path, data):
    with tempfile.NamedTemporaryFile(prefix='.activity-',dir=path.parent,delete=False) as tmp:
        tmp.write(data)
    os.replace(tmp.name, path)

def main():
    parser=argparse.ArgumentParser()
    mode=parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--ssh',help='Existing SSH config alias of the OpenBot host')
    mode.add_argument('--database',type=Path,help='Local OpenBot database for read-only access')
    parser.add_argument('--as-openbot',action='store_true',help='Use the remote openbot service user via sudo -n')
    parser.add_argument('--mirror',type=Path,help='Existing private shared directory for a second copy')
    args=parser.parse_args()
    try:
        data=export(args)
        home=Path.home()/'.quotadesk'
        home.mkdir(mode=0o700,exist_ok=True)
        write(home/'openbot.json',data)
        if args.mirror:
            write(args.mirror/'openbot.json',data)
    except Exception:
        print('OpenBot indisponível. Confira o acesso, a versão e a pasta de destino.',file=sys.stderr)
        return 1
    return 0

if __name__ == '__main__':
    sys.exit(main())
