"""Ditado da Central do QuotaDesk: transforma em texto, neste computador, o áudio gravado no chat.

Fica aberto enquanto a Central usa o microfone. Lê uma linha JSON por pedido na entrada ({"id", "path", "language"})
e responde uma linha JSON na saída ({"id", "text"} ou {"id", "error"}). Usa o faster-whisper já instalado no Python
do usuário, com os modelos que ele já tem em cache; nada é enviado para fora.
"""
import json
import os
import sys
import time


def cached(name):
    hub = os.path.join(os.path.expanduser("~"), ".cache", "huggingface", "hub")
    return os.path.isdir(os.path.join(hub, "models--Systran--faster-whisper-" + name))


def free_vram():
    """Memória livre da placa NVIDIA, em MB (0 quando não dá para saber)."""
    try:
        import subprocess
        out = subprocess.run(["nvidia-smi", "--query-gpu=memory.free", "--format=csv,noheader,nounits"],
                             capture_output=True, text=True, timeout=6, creationflags=0x08000000).stdout
        return int(out.strip().splitlines()[0])
    except Exception:
        return 0


def torch_dlls():
    """O faster-whisper na placa de vídeo precisa das bibliotecas CUDA; as do PyTorch instalado servem."""
    try:
        import importlib.util
        spec = importlib.util.find_spec("torch")
        if not spec or not spec.origin:
            return
        lib = os.path.join(os.path.dirname(spec.origin), "lib")
        if os.path.isdir(lib):
            os.add_dll_directory(lib)
            os.environ["PATH"] = lib + os.pathsep + os.environ.get("PATH", "")
    except Exception:
        pass


def read_wav(path):
    """WAV de 16 bits em qualquer taxa -> mono, 16 kHz, de -1 a 1 (é o que a página do chat grava)."""
    import wave
    import numpy as np
    with wave.open(path, "rb") as w:
        channels, width, rate = w.getnchannels(), w.getsampwidth(), w.getframerate()
        raw = w.readframes(w.getnframes())
    if width != 2:
        raise ValueError("WAV fora de 16 bits")
    data = np.frombuffer(raw, dtype="<i2").astype(np.float32) / 32768.0
    if channels > 1:
        data = data.reshape(-1, channels).mean(axis=1)
    if rate != 16000 and len(data) > 1:
        size = int(len(data) * 16000 / rate)
        data = np.interp(np.linspace(0, len(data) - 1, size), np.arange(len(data)), data).astype(np.float32)
    return data


def load_audio(path):
    if path.lower().endswith(".wav"):
        try:
            return read_wav(path)
        except Exception:
            pass
    try:
        from faster_whisper.audio import decode_audio
        return decode_audio(path, sampling_rate=16000)
    except Exception:
        # O leitor do faster-whisper (PyAV) pode não combinar com a versão instalada: o ffmpeg resolve.
        import shutil
        import subprocess
        import numpy as np
        exe = shutil.which("ffmpeg")
        if not exe:
            import imageio_ffmpeg
            exe = imageio_ffmpeg.get_ffmpeg_exe()
        raw = subprocess.run([exe, "-nostdin", "-v", "error", "-i", path, "-f", "f32le", "-ac", "1", "-ar", "16000", "-"],
                             capture_output=True, check=True, creationflags=0x08000000).stdout
        return np.frombuffer(raw, np.float32)


class Engine:
    def __init__(self):
        self.model = None
        self.name = self.device = ""

    def load(self, gpu=True):
        from faster_whisper import WhisperModel
        import ctranslate2
        attempts = []
        # A placa só entra quando tem memória sobrando: ela é dividida com renders e outros programas, e um modelo
        # carregado sem espaço trava em vez de falhar.
        if gpu and "--cpu" not in sys.argv and ctranslate2.get_cuda_device_count() > 0:
            free = free_vram()
            for name, need in (("medium", 2600), ("small", 1500)):
                if free >= need and cached(name):
                    attempts.append((name, "cuda", "float16"))
                    break
        for name in ("small", "base", "medium"):
            if cached(name):
                attempts.append((name, "cpu", "int8"))
                break
        if not attempts:
            attempts.append(("small", "cpu", "int8"))       # primeira vez: o faster-whisper baixa o modelo pequeno
        last = None
        for name, device, compute in attempts:
            try:
                self.model = WhisperModel(name, device=device, compute_type=compute, local_files_only=cached(name))
                self.name, self.device = name, device
                return
            except Exception as error:                       # sem CUDA utilizável: segue para o processador
                last = error
        raise last

    def transcribe(self, path, language, fast=False):
        if self.model is None:
            self.load()
        try:
            return self.run(path, language, fast)
        except Exception:
            if self.device != "cuda":
                raise
            self.load(gpu=False)                             # a placa falhou no meio: repete no processador
            return self.run(path, language, fast)

    def run(self, path, language, fast=False):
        # Conversa por voz (fast): busca simples e sem marcas de tempo, para a resposta sair antes.
        segments, _ = self.model.transcribe(load_audio(path), language=language or None, vad_filter=True,
                                            beam_size=1 if fast or self.device != "cuda" else 5,
                                            without_timestamps=fast,
                                            condition_on_previous_text=False)
        return " ".join(s.text.strip() for s in segments).strip()


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    torch_dlls()
    try:
        import faster_whisper  # noqa: F401
    except Exception as error:
        print(json.dumps({"ready": False, "error": "faster-whisper não está instalado: " + str(error)}), flush=True)
        return
    print(json.dumps({"ready": True}), flush=True)
    engine = Engine()
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request = {}
        try:
            request = json.loads(line)
            started = time.time()
            if request.get("warm"):                          # só carregar o modelo, antes da primeira fala
                if engine.model is None:
                    engine.load()
                print(json.dumps({"id": request.get("id"), "warm": True, "model": engine.name, "device": engine.device,
                                  "seconds": round(time.time() - started, 2)}), flush=True)
                continue
            text = engine.transcribe(request["path"], request.get("language", "pt"), bool(request.get("fast")))
            print(json.dumps({"id": request.get("id"), "text": text, "model": engine.name, "device": engine.device,
                              "seconds": round(time.time() - started, 2)}, ensure_ascii=False), flush=True)
        except Exception as error:
            print(json.dumps({"id": request.get("id"), "error": str(error)[:400]}, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
