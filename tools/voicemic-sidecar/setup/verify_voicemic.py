"""Offline check after the voicemic setup, run with the venv's python:
    python -I verify_voicemic.py <model.cact> [--import-only] [--wav <16 kHz 16-bit mono WAV>] [--language en|hi]

Does exactly what Vaani's sidecar (tools/voicemic-sidecar/server.py) does at start, with Hugging Face OFFLINE: finds the cached
speech engine library, imports voicemic, cactus and websockets and loads the Shruti model once. With --wav it then runs the WAV
through the same pipeline as the microphone and needs the FIRST PARTIAL TEXT (live words) to appear. Prints one line
"VERIFY OK ..." and exits 0, or prints "VERIFY FAILED <step>: <reason>" and exits 1. Nothing is downloaded, no audio is recorded.
"""
import os
import sys
import time


def _arg(name, default=None):
    argv = sys.argv[1:]
    if name in argv:
        i = argv.index(name)
        if i + 1 < len(argv):
            return argv[i + 1]
    return default


def main() -> int:
    argv = sys.argv[1:]
    args = []
    skip = False
    for a in argv:
        if skip:
            skip = False
            continue
        if a in ("--wav", "--language"):
            skip = True
            continue
        if not a.startswith("--"):
            args.append(a)
    import_only = "--import-only" in argv
    wav = _arg("--wav")
    language = _arg("--language", "en")
    for k, v in (("HF_HUB_OFFLINE", "1"), ("TRANSFORMERS_OFFLINE", "1"), ("HF_HUB_DISABLE_TELEMETRY", "1"), ("CACTUS_TELEMETRY", "0"), ("PIP_NO_INDEX", "1")):
        os.environ[k] = v
    try:
        import voicemic  # noqa: F401
        import websockets  # noqa: F401
        import cactus  # noqa: F401
    except Exception as exc:  # noqa: BLE001
        print("VERIFY FAILED import: %s: %s" % (type(exc).__name__, exc))
        return 1
    if import_only:
        print("VERIFY OK import voicemic %s, websockets %s" % (voicemic.__version__, websockets.__version__))
        return 0
    try:
        from cactus.agent import fetch
        lib = os.path.join(fetch.engine_cache_dir(), fetch.lib_name())
    except Exception as exc:  # noqa: BLE001
        print("VERIFY FAILED engine: %s: %s" % (type(exc).__name__, exc))
        return 1
    if not os.path.isfile(lib):
        print("VERIFY FAILED engine: the speech engine library is not cached (%s)" % lib)
        return 1
    os.environ["CACTUS_LIB_PATH"] = lib
    if not args or not os.path.isfile(args[0]):
        print("VERIFY FAILED model: the model file was not found (%s)" % (args[0] if args else "no path given"))
        return 1
    model = args[0]
    try:
        from voicemic import CactusEngine
        began = time.perf_counter()
        engine = CactusEngine(model, threads=2)
        engine.load()
        load_ms = (time.perf_counter() - began) * 1000.0
        engine.close()
    except Exception as exc:  # noqa: BLE001
        print("VERIFY FAILED load: %s: %s" % (type(exc).__name__, exc))
        return 1
    if not wav:
        print("VERIFY OK voicemic %s, engine library %s (%d bytes), model loaded offline in %.0f ms"
              % (voicemic.__version__, os.path.basename(lib), os.path.getsize(lib), load_ms))
        return 0
    if not os.path.isfile(wav):
        print("VERIFY FAILED wav: the test WAV was not found (%s)" % wav)
        return 1
    try:
        from voicemic import PartialText, run_wav
        first = {}
        began = time.perf_counter()

        def on_event(e):
            if isinstance(e, PartialText) and "text" not in first:
                t = (e.committed + " " + e.pending).strip()
                if t:
                    first["text"] = t
                    first["ms"] = (time.perf_counter() - began) * 1000.0

        res = run_wav(wav, model, language=language, on_event=on_event, engine_threads=2)
    except Exception as exc:  # noqa: BLE001
        print("VERIFY FAILED wav: %s: %s" % (type(exc).__name__, exc))
        return 1
    if "text" not in first:
        print("VERIFY FAILED wav: no partial text came from the test WAV (final text: %r)" % res.text[:80])
        return 1
    print("VERIFY OK voicemic %s, engine library %s (%d bytes), model loaded offline in %.0f ms, first partial text after %.0f ms: %r, final: %r"
          % (voicemic.__version__, os.path.basename(lib), os.path.getsize(lib), load_ms, first["ms"], first["text"][:60], res.text[:80]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
