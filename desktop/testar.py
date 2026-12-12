"""Teste local do painel e do leitor com dados sintéticos. Não precisa de uma conta ou de uma tela."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent


def record(path, *rows):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("".join(json.dumps(row, separators=(",", ":")) + "\n" for row in rows), encoding="utf-8")


def samples(home):
    record(home / "quotadesk-exemplo.json", {
        "agora": "2026-12-01T15:00:00Z",
        "estados": {"codex": "trabalhando", "claude": "aguardando", "antigravity": "ocioso"},
    })
    sessions = home / ".codex/sessions/2026/12/01"
    record(sessions / "rollout-2026-12-01T14-40-00-00000000-0000-4000-8000-000000000001.jsonl",
           {"timestamp": "2026-12-01T14:40:00.000Z", "type": "session_meta",
            "payload": {"originator": "codex_cli_rs", "cwd": "/home/exemplo"}},
           {"timestamp": "2026-12-01T14:58:30.000Z", "type": "event_msg",
            "payload": {"type": "token_count", "rate_limits": {
                "limit_id": "codex", "plan_type": "plus",
                "primary": {"used_percent": 31, "window_minutes": 300, "resets_at": 1796146800},
                "secondary": {"used_percent": 46, "window_minutes": 10080, "resets_at": 1796374800},
            }}})
    record(home / ".t3/caches/claudeAgent.json", {"usageLimits": {
        "checkedAt": "2026-12-01T14:55:00Z",
        "windows": [{"id": "five_hour", "usedPercent": 12, "resetsAt": "2026-12-01T18:00:00Z"},
                    {"id": "seven_day", "usedPercent": 84, "resetsAt": "2026-12-03T08:00:00Z"}],
    }})
    data = home / ("Library/Application Support" if sys.platform == "darwin" else ".local/share")
    record(data / "AIUsageMonitor/antigravity-limits.json", {
        "Name": "Antigravity", "Source": "Exemplo", "UpdatedAt": "2026-12-01T14:50:00Z",
        "Windows": [{"Label": "Gemini", "UsedPercent": 22, "Kind": 2,
                     "Group": "Gemini", "ResetsAt": "2026-12-04T14:57:00Z"}],
    })


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--app", type=Path, help="Executável já extraído do pacote a testar")
    parser.add_argument("--saida", type=Path, default=ROOT / "artefatos")
    args = parser.parse_args()
    args.saida.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="teste-", dir=args.saida.resolve()))
    print("Relatório e prévia em", work, flush=True)
    home = work / "amostra"
    samples(home)
    env = {k: v for k, v in os.environ.items() if k not in
           ("CLAUDE_CONFIG_DIR", "T3CODE_HOME", "CODEX_HOME", "QUOTADESK_TEST_SCREENSHOTS",
            "XDG_DATA_HOME", "XDG_CONFIG_HOME")}
    env.update(HOME=str(home), TMPDIR=str(work))
    build = work / "build"
    programs = {}
    for project in ("QuotaDesk.Core.Probe", "QuotaDesk.Desktop"):
        if args.app and project == "QuotaDesk.Desktop":
            programs[project] = [args.app.resolve()]
            continue
        subprocess.run(["dotnet", "build", ROOT / project, "-c", "Release",
                        f"-p:ArtifactsPath={build}"], check=True)
        name = "QuotaDesk" if project == "QuotaDesk.Desktop" else project
        programs[project] = ["dotnet", build / "bin" / project / "release" / (name + ".dll")]
    with_sample = ["--home", home]
    result = subprocess.check_output(programs["QuotaDesk.Core.Probe"] + with_sample, env=env)
    read = json.loads(result)
    quotas = {s["id"]: sorted(w["usedPercent"] for w in s["windows"]) for s in read["sources"]}
    if read["errors"] or quotas != {"codex": [31, 46], "claude": [12, 84], "antigravity": [22]}:
        raise SystemExit("Leituras divergentes no exemplo: " + str(quotas))
    print("Cotas de exemplo conferidas", quotas, flush=True)
    app = programs["QuotaDesk.Desktop"]
    subprocess.run(app + with_sample + ["--selftest", work / "relatorio.txt"], env=env, check=True)
    variant = "sem-gpu" if sys.platform == "darwin" else "livre"
    subprocess.run(app + with_sample + ["--preview-modulo", "computador", work / "painel.png",
                                       "--variante", variant, "--scale", "2"], env=env, check=True)


if __name__ == "__main__":
    main()
