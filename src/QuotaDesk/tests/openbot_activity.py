import json
from pathlib import Path
import runpy
import sqlite3
import sys
from types import SimpleNamespace

# Run in a fresh QA directory given as argument.
root=Path(sys.argv[1])
root.mkdir(parents=True,exist_ok=False)
db=root/'sample.db'
c=sqlite3.connect(db)
c.executescript("""
CREATE TABLE projection_agents(agent_id TEXT, agent_json TEXT, updated_at TEXT, sort_order INTEGER);
CREATE TABLE projection_threads(thread_id TEXT, agent_id TEXT, active_turn_id TEXT);
CREATE TABLE projection_turns(turn_id TEXT,thread_id TEXT,started_at TEXT,status TEXT,completed_at TEXT);
CREATE TABLE agent_waits(agent_id TEXT,created_at TEXT,woken_at TEXT);
CREATE TABLE projection_routine_runs(agent_id TEXT,created_at TEXT,status TEXT);
INSERT INTO projection_agents VALUES('private-id','{"provider":"codex","name":"private-name"}',datetime('now'),0);
INSERT INTO projection_threads VALUES('private-thread','private-id','private-turn');
INSERT INTO projection_turns VALUES('private-turn','private-thread',datetime('now'),'running',NULL);
""")
c.commit()
m=runpy.run_path(str(Path(__file__).resolve().parents[1]/'integrations/openbot.py'))
def check(state):
    c.commit()
    before=db.read_bytes()
    out=m['export'](SimpleNamespace(ssh=None,database=db))
    assert db.read_bytes()==before
    assert b'private' not in out
    rows=json.loads(out)['agents']
    assert len(rows)==1 and rows[0]['state']==state
    assert set(rows[0])=={'state','started','id','provider'}
    assert rows[0]['provider']=='codex'
    m['write'](root/'sample.json',out)
    assert (root/'sample.json').read_bytes()==out
check('working')
c.execute("UPDATE projection_turns SET status='pending_approval'")
check('waiting')
c.execute("UPDATE projection_turns SET completed_at=datetime('now')")
check('idle')
c.execute("INSERT INTO agent_waits VALUES('private-id',datetime('now'),NULL)")
check('waiting')
c.execute("UPDATE agent_waits SET woken_at=datetime('now')")
check('idle')
c.execute("INSERT INTO projection_routine_runs VALUES('private-id',datetime('now'),'running')")
check('working')
c.close()
print('OpenBot · 6 estados verificados')
