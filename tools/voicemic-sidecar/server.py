"""Vaani's voicemic sidecar: live speech-to-text for one speaker over a LOOPBACK WebSocket.

Vaani (C#) starts this file as a child process, keeps capturing the microphone itself and streams
16 kHz mono 16-bit PCM to it. Based on voicemic's examples/03_websocket_server.py, written with the
plain `websockets` package (no FastAPI / uvicorn needed).

    python server.py --port 0 --model %USERPROFILE%\\.voicemic\\shruti.cact --keywords "Vaani,Hi Vaani"

Protocol (one speaker at a time; a second connection is refused with close code 1013):
    connect   ws://127.0.0.1:<port>/voice?rate=16000[&language=hi|en]   (no / auto / unknown language = hi:
              Hinglish, Vaani's default; the engine never auto-detects the language)
    client -> binary frames: 16-bit little-endian mono PCM at `rate`
    client -> text: "stop"   finish the sentence, send the rest, then {"type":"stopped",...} and close
                    "pause"  ignore sound (a sentence in progress is finished), answers {"type":"paused"}
                    "resume" hear again, answers {"type":"resumed"}
                    "ping"   answers {"type":"pong"}
    server -> JSON text: ready{load_ms,engine}, speech_started, partial{committed,pending,text,language,
              pass_ms,lag_ms,audio_seconds}, final{text,raw_text,language,start,end,reason,finalize_ms},
              speech_ended, error{message,fatal}, paused, resumed, stopped{stats}

Startup: after the model is loaded ONE line is printed on stdout:
    {"type":"ready","port":<bound port>,"load_ms":<ms>,"engine":"cactus"|"fake","pid":<pid>}
A failure prints {"type":"fatal","message":...} and exits with a non-zero code.

Privacy: audio stays in RAM (voicemic never writes it to disk), the server binds 127.0.0.1 / ::1
only (any other --host is refused), the engine's telemetry is off and Hugging Face is put offline
(HF_HUB_OFFLINE=1): the cached engine library is used, nothing is downloaded.
With --parent-pid the process ends by itself as soon as Vaani has ended (also when Vaani was
killed); Vaani also puts it in a Windows job object that is closed on exit: no orphan.
"""
from __future__ import annotations

import argparse
import asyncio
import dataclasses
import json
import os
import re
import sys
import threading
import time
from urllib.parse import parse_qs, urlsplit

LOOPBACK_HOSTS = ("127.0.0.1", "::1", "localhost")


def _emit_line(obj) -> None:
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()


def _fatal(message: str, code: int = 2) -> None:
    _emit_line({"type": "fatal", "message": message})
    sys.exit(code)


def parse_args(argv=None):
    p = argparse.ArgumentParser(description="Vaani voicemic sidecar (loopback WebSocket)")
    p.add_argument("--host", default=os.environ.get("VOICEMIC_HOST", "127.0.0.1"))
    p.add_argument("--port", type=int, default=int(os.environ.get("VOICEMIC_PORT", "0")),
                   help="0 = any free port (the bound port is printed in the ready line)")
    p.add_argument("--model", default=os.environ.get("VOICEMIC_MODEL"))
    p.add_argument("--engine", choices=["cactus", "fake"], default=os.environ.get("VOICEMIC_ENGINE", "cactus"))
    p.add_argument("--keywords", default=os.environ.get("VOICEMIC_KEYWORDS", ""))
    p.add_argument("--threads", type=int, default=int(os.environ.get("VOICEMIC_THREADS", "2")))
    p.add_argument("--language", default=os.environ.get("VOICEMIC_LANGUAGE") or None)
    p.add_argument("--end-silence-ms", dest="end_silence_ms", type=int,
                   default=int(os.environ.get("VOICEMIC_END_SILENCE_MS", "600")))
    p.add_argument("--parent-pid", dest="parent_pid", type=int, default=0,
                   help="exit as soon as this process (Vaani) has ended. 0 = no watch (manual runs)")
    return p.parse_args(argv)


DEFAULT_LANGUAGE = "hi"  # Hinglish, Vaani's default language, is decoded as Hindi


def resolve_language(requested, fallback=None) -> str:
    """The decode language: "en" for English, "hi" for Hindi and Hinglish. Never None.

    Owner decision 2026-12-13: language auto-detect is removed. A missing / empty / "auto" / unknown
    query value falls back to --language, and then to Hinglish ("hi"); the engine is never asked to detect.
    """
    for value in (requested, fallback):
        v = (value or "").strip().lower()
        if v.startswith("en"):
            return "en"
        if v.startswith("hi"):  # hi, hindi, hinglish
            return "hi"
    return DEFAULT_LANGUAGE


def split_keywords(raw: str):
    return [k.strip() for k in (raw or "").replace("\n", ",").split(",") if k.strip()]


def _prepare_environment() -> None:
    os.environ.setdefault("CACTUS_TELEMETRY", "0")
    os.environ.setdefault("HF_HUB_OFFLINE", "1")          # never download at run time
    os.environ.setdefault("HF_HUB_DISABLE_TELEMETRY", "1")
    if os.environ.get("CACTUS_LIB_PATH"):
        return
    try:  # the engine library that `voicemic check` already fetched once: use it directly, no network call
        from cactus.agent import fetch  # type: ignore
        cached = os.path.join(fetch.engine_cache_dir(), fetch.lib_name())
        if os.path.isfile(cached):
            os.environ["CACTUS_LIB_PATH"] = cached
    except Exception:  # noqa: BLE001 - the engine then reports its own error when it loads
        pass


def _watch_parent(pid: int) -> None:
    """Leave at once when the process that started us (Vaani) has ended, however it ended.

    The process id is passed explicitly because a venv's python.exe is a launcher: our own parent
    is that launcher, not Vaani. (A blocking read on stdin is not used: on Windows it stalls the
    other threads' first writes to stdout.)
    """
    if sys.platform == "win32":
        import ctypes
        from ctypes import wintypes

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.OpenProcess.restype = wintypes.HANDLE
        kernel32.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
        kernel32.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
        synchronize = 0x00100000
        handle = kernel32.OpenProcess(synchronize, False, pid)
        if not handle:
            os._exit(0)  # the parent is already gone
        kernel32.WaitForSingleObject(handle, 0xFFFFFFFF)
        os._exit(0)
    while True:
        try:
            os.kill(pid, 0)  # POSIX only: signal 0 just checks that the process exists
        except OSError:
            os._exit(0)
        time.sleep(1.0)


def to_json(event) -> str:
    data = dataclasses.asdict(event)
    data.pop("exception", None)
    data["type"] = event.type
    if event.type == "partial":
        data["text"] = event.text
    return json.dumps(data, ensure_ascii=False)


class Sidecar:
    def __init__(self, args, keywords):
        from voicemic import CactusEngine, FakeEngine  # imported after the environment is prepared
        from voicemic.vad import make_vad

        self.args = args
        self.keywords = keywords
        if args.engine == "fake":
            self.engine = FakeEngine()
        else:
            if not args.model or not os.path.isfile(args.model):
                _fatal("model file not found: %s" % (args.model or "(none given)"), 3)
            self.engine = CactusEngine(args.model, threads=max(1, args.threads))
        began = time.perf_counter()
        self.engine.load()
        self.vad = make_vad("auto")
        self.load_ms = round((time.perf_counter() - began) * 1000.0, 1)
        self.busy = asyncio.Lock()

    def settings(self, language):
        return dict(keywords=list(self.keywords), language=language,
                    end_silence_ms=max(100, int(self.args.end_silence_ms)), engine_threads=max(1, self.args.threads))

    async def handle(self, conn) -> None:
        from voicemic import PushSource, VoiceMic

        url = urlsplit(conn.request.path)
        if url.path != "/voice":
            await conn.close(1008, "unknown path")
            return
        query = parse_qs(url.query)
        try:
            rate = int(query.get("rate", ["16000"])[0])
        except ValueError:
            rate = -1
        if not 8000 <= rate <= 48000:
            await conn.close(1008, "rate must be 8000..48000")
            return
        language = resolve_language(query.get("language", [""])[0], self.args.language)
        if self.busy.locked():
            await conn.close(1013, "another speaker is using this worker")
            return
        async with self.busy:
            loop = asyncio.get_running_loop()
            await conn.send(json.dumps({"type": "ready", "load_ms": self.load_ms, "engine": self.args.engine}))
            mic = VoiceMic(engine=self.engine, source=PushSource(sample_rate=rate), vad=self.vad,
                           queue_events=True, **self.settings(language))
            await loop.run_in_executor(None, mic.start)

            async def send_events():
                async for event in mic.aevents():
                    await conn.send(to_json(event))

            sender = asyncio.ensure_future(send_events())
            try:
                async for message in conn:
                    if isinstance(message, (bytes, bytearray)):
                        if message:
                            mic.feed(bytes(message))
                        continue
                    command = message.strip().lower()
                    if command == "stop":
                        break
                    if command == "pause":
                        mic.pause()
                        await conn.send(json.dumps({"type": "paused"}))
                    elif command == "resume":
                        mic.resume()
                        await conn.send(json.dumps({"type": "resumed"}))
                    elif command == "ping":
                        await conn.send(json.dumps({"type": "pong"}))
                    else:
                        await conn.send(json.dumps({"type": "error", "message": "unknown command", "fatal": False}))
            except Exception:  # noqa: BLE001 - the client went away; still finish cleanly below
                pass
            finally:
                await loop.run_in_executor(None, mic.stop)
                try:
                    await asyncio.wait_for(sender, timeout=15)
                except Exception:  # noqa: BLE001
                    sender.cancel()
                stats = mic.stats
                try:
                    await conn.send(json.dumps({"type": "stopped", "stats": {
                        "audio_seconds": round(stats.audio_seconds, 3), "speech_seconds": round(stats.speech_seconds, 3),
                        "engine_passes": stats.engine_passes, "mean_pass_ms": round(stats.mean_pass_ms, 1),
                        "max_pass_ms": round(stats.max_pass_ms, 1), "realtime_factor": round(stats.realtime_factor, 2),
                        "dropped_samples": stats.dropped_samples}}))
                    await conn.close()
                except Exception:  # noqa: BLE001 - the client has already gone
                    pass


async def amain(args) -> None:
    from websockets.asyncio.server import serve

    keywords = split_keywords(args.keywords)
    sidecar = Sidecar(args, keywords)
    # compression off: PCM does not compress and the loopback link is free; max_size bounds one message
    async with serve(sidecar.handle, args.host, args.port, compression=None, max_size=1 << 20,
                     ping_interval=None) as server:
        port = None
        for sock in server.sockets:
            port = sock.getsockname()[1]
            break
        _emit_line({"type": "ready", "port": port, "load_ms": sidecar.load_ms, "engine": args.engine, "pid": os.getpid()})
        await asyncio.Future()  # until the process is ended


def main(argv=None) -> None:
    args = parse_args(argv)
    if args.host not in LOOPBACK_HOSTS:
        _fatal("refused: the sidecar listens on the loopback address only (127.0.0.1 or ::1), not %r" % args.host)
    if args.host == "localhost":
        args.host = "127.0.0.1"
    keywords = split_keywords(args.keywords)
    if not 0 <= args.port <= 65535:
        _fatal("port must be 0..65535")
    _prepare_environment()
    if args.parent_pid > 0:
        threading.Thread(target=_watch_parent, args=(args.parent_pid,), name="parent-watch", daemon=True).start()
    try:
        asyncio.run(amain(args))
    except SystemExit:
        raise
    except KeyboardInterrupt:
        pass
    except Exception as exc:  # noqa: BLE001
        _fatal("%s: %s" % (type(exc).__name__, exc), 1)


if __name__ == "__main__":
    main()
