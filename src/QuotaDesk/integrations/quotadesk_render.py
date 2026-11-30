"""Informa ao QuotaDesk o progresso de uma renderização.

O QuotaDesk reconhece sozinho que há um render rodando (ffmpeg, Blender, Chrome headless).
O que ele não tem como saber é quanto falta. Este módulo grava esse dado em
%LOCALAPPDATA%\\AIUsageMonitor\\render-status\\<id>.json, que o QuotaDesk lê a cada leitura.

Uso em um script de render:

    from quotadesk_render import Render

    with Render("Projeto 33 · Exemplo") as r:
        for i, quadro in enumerate(quadros):
            renderizar(quadro)
            r.update((i + 1) / len(quadros))

Para um ffmpeg com duração conhecida:

    from quotadesk_render import run_ffmpeg
    run_ffmpeg(["ffmpeg", "-y", "-i", "entrada.mp4", "saida.mp4"], total_seconds=92.5, title="Projeto 33 · final")

Sem dependências além da biblioteca padrão. Se a pasta não puder ser gravada, nada quebra:
o render segue e o painel apenas não mostra o progresso.
"""
from __future__ import annotations

import json
import os
import re
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path

_FOLDER = Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "AIUsageMonitor" / "render-status"


def _now() -> str:
    return datetime.now(timezone.utc).astimezone().isoformat()


class Render:
    """Uma renderização em andamento. `update(0..1)` a cada passo; sair do `with` marca concluída ou falha."""

    def __init__(self, title: str, tool: str | None = None, job_id: str | None = None):
        self.title = title[:40]
        self.tool = tool
        self.id = re.sub(r"[^A-Za-z0-9_-]", "-", job_id or f"{title}-{os.getpid()}")[:60] or "render"
        self.started = _now()
        self._last = 0.0

    def _write(self, progress: float, state: str, eta_seconds: float | None) -> None:
        data = {
            "title": self.title, "tool": self.tool, "progress": max(0.0, min(1.0, float(progress))),
            "etaSeconds": eta_seconds, "state": state, "startedAt": self.started, "updatedAt": _now(),
        }
        try:
            _FOLDER.mkdir(parents=True, exist_ok=True)
            tmp = _FOLDER / f"{self.id}.tmp"
            tmp.write_text(json.dumps(data, ensure_ascii=False), encoding="utf-8")
            tmp.replace(_FOLDER / f"{self.id}.json")
        except OSError:
            pass

    def update(self, progress: float, eta_seconds: float | None = None, force: bool = False) -> None:
        """progress de 0 a 1. Grava no máximo uma vez por segundo."""
        if not force and time.monotonic() - self._last < 1.0:
            return
        self._last = time.monotonic()
        self._write(progress, "running", eta_seconds)

    def done(self) -> None:
        self._write(1.0, "done", None)

    def failed(self) -> None:
        self._write(0.0, "failed", None)

    def __enter__(self) -> "Render":
        self.update(0.0, force=True)
        return self

    def __exit__(self, exc_type, exc, tb) -> bool:
        self.failed() if exc_type else self.done()
        return False


def run_ffmpeg(command: list[str], total_seconds: float, title: str, **popen_args) -> int:
    """Roda o ffmpeg e informa o progresso a partir do `-progress` dele (tempo já codificado ÷ duração total)."""
    args = list(command)
    args[1:1] = ["-progress", "pipe:1", "-nostats"]
    with Render(title, tool="ffmpeg") as render:
        process = subprocess.Popen(args, stdout=subprocess.PIPE, text=True, encoding="utf-8", errors="replace", **popen_args)
        assert process.stdout is not None
        for line in process.stdout:
            key, _, value = line.strip().partition("=")
            if key in ("out_time_us", "out_time_ms") and value.isdigit() and total_seconds > 0:
                render.update(int(value) / 1_000_000 / total_seconds)
        code = process.wait()
        if code != 0:
            raise subprocess.CalledProcessError(code, args)
    return code
