"""Voz da Central do QuotaDesk: lê em voz alta as respostas dos agentes na conversa por voz.

Fica aberto enquanto a conversa por voz está ligada. Lê uma linha JSON por pedido na entrada
({"id", "text", "voice", "rate"}) e responde uma linha JSON na saída ({"id", "mp3": base64} ou {"id", "error"}).
Usa o edge-tts já instalado no Python do usuário (a voz do Edge); o texto vai para o serviço de voz da
Microsoft, o mesmo do Edge. Sem o edge-tts, responde {"ready": false} e a página usa a voz do Windows.
"""
import asyncio
import base64
import json
import sys


def main():
    try:
        import edge_tts
    except Exception:
        print(json.dumps({"ready": False}), flush=True)
        return
    print(json.dumps({"ready": True}), flush=True)
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
        except ValueError:
            continue
        rid = req.get("id")
        try:
            async def make():
                com = edge_tts.Communicate(req.get("text", ""), req.get("voice") or "pt-BR-AntonioNeural",
                                           rate=req.get("rate") or "+10%")
                chunks = []
                async for part in com.stream():
                    if part.get("type") == "audio":
                        chunks.append(part["data"])
                return b"".join(chunks)
            audio = asyncio.run(asyncio.wait_for(make(), timeout=25))
            if not audio:
                raise RuntimeError("o serviço de voz não devolveu áudio")
            print(json.dumps({"id": rid, "mp3": base64.b64encode(audio).decode("ascii")}), flush=True)
        except Exception as e:  # noqa: BLE001 - qualquer falha vira resposta, o processo segue
            print(json.dumps({"id": rid, "error": str(e) or e.__class__.__name__}), flush=True)


if __name__ == "__main__":
    main()
