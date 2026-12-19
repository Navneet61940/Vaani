"""Build-Payload.py - the OFFLINE voicemic payload for the Vaani installer (called by installer\\Build-Installer.ps1).

    python -I Build-Payload.py --venv <voicemic venv> --out <stage>\\voicemic-setup\\payload --shruti <shruti.cact>
                               [--vcredist <...\\Microsoft.VC143.CRT>]

Writes into --out (nothing is downloaded, everything is taken from this PC):
  python-runtime.zip     the base CPython the venv was made from (pyvenv.cfg "home"): interpreter, DLLs, standard library
                         (no site-packages, tests, IDLE, Tk, docs, headers, __pycache__) + the app-local Visual C++ runtime
                         (msvcp140*.dll / vcruntime140*.dll from the Visual Studio redist folder, when --vcredist is given)
  site-packages.zip      the venv's Lib\\site-packages (voicemic[all], cactus-compute, onnxruntime, sounddevice, numpy, huggingface_hub,
                         websockets, ...), every file checked against its package's RECORD sha256 first; no __pycache__
  shruti.cact            the Shruti model
  libcactus.dll          the cactus engine library, from the exact cache folder cactus-compute uses (engine_cache_dir())
  voicemic-payload.json  sizes + sha256 of the four files, Python / package versions, engine version + revision, longest path inside
Exit 0 = written; anything else prints "PAYLOAD FAILED: <reason>" and exits 1.
"""
import argparse
import base64
import csv
import hashlib
import json
import os
import shutil
import subprocess
import sys
import zipfile

CHUNK = 1 << 20


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        while True:
            b = f.read(CHUNK)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def fail(msg):
    print("PAYLOAD FAILED: " + msg)
    sys.exit(1)


def read_cfg(venv):
    cfg = {}
    with open(os.path.join(venv, "pyvenv.cfg"), encoding="utf-8") as f:
        for line in f:
            if "=" in line:
                k, v = line.split("=", 1)
                cfg[k.strip()] = v.strip()
    return cfg


# ---------------------------------------------------------------- python runtime ----------------------------------------------------------------
LIB_SKIP_DIRS = {"site-packages", "test", "idlelib", "tkinter", "turtledemo", "ensurepip", "__pycache__"}
DLL_SKIP = {"_tkinter.pyd", "tcl86t.dll", "tk86t.dll"}
ROOT_FILES = ["python.exe", "pythonw.exe", "python3.dll", "python312.dll", "vcruntime140.dll", "vcruntime140_1.dll", "LICENSE.txt"]
CRT_FILES = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll"]


def python_runtime(home, vcredist, out_zip):
    names = []
    with zipfile.ZipFile(out_zip, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for f in ROOT_FILES:
            src = os.path.join(home, f)
            if not os.path.isfile(src):
                fail("the base Python has no " + f + " (" + home + ")")
            if vcredist and f in CRT_FILES:
                continue
            z.write(src, f)
            names.append(f)
        if vcredist:
            for f in CRT_FILES:
                src = os.path.join(vcredist, f)
                if not os.path.isfile(src):
                    fail("the Visual C++ redist folder has no " + f + " (" + vcredist + ")")
                z.write(src, f)
                names.append(f)
        for r, dirs, files in os.walk(os.path.join(home, "DLLs")):
            dirs[:] = [d for d in dirs if d != "__pycache__"]
            for n in files:
                if n in DLL_SKIP:
                    continue
                p = os.path.join(r, n)
                rel = os.path.relpath(p, home)
                z.write(p, rel)
                names.append(rel)
        lib = os.path.join(home, "Lib")
        for r, dirs, files in os.walk(lib):
            if os.path.normcase(r) == os.path.normcase(lib):
                dirs[:] = [d for d in dirs if d not in LIB_SKIP_DIRS]
            else:
                dirs[:] = [d for d in dirs if d != "__pycache__"]
            for n in files:
                if n.endswith((".pyc", ".pyo")):
                    continue
                p = os.path.join(r, n)
                rel = os.path.relpath(p, home)
                z.write(p, rel)
                names.append(rel)
        # an empty site-packages folder (the base stays clean; packages live in the venv)
        z.writestr("Lib/site-packages/README.txt", "This folder is intentionally empty: Vaani's voicemic packages live in the venv next to it.\n")
        names.append("Lib\\site-packages\\README.txt")
    return names


# ---------------------------------------------------------------- site-packages ----------------------------------------------------------------
def check_records(sp):
    """Every file listed with a sha256 in a dist-info RECORD must match it. Returns (packages, files checked)."""
    pk, checked, bad = [], 0, []
    for d in sorted(os.listdir(sp)):
        if not d.endswith(".dist-info"):
            continue
        rec = os.path.join(sp, d, "RECORD")
        if not os.path.isfile(rec):
            fail("no RECORD in " + d)
        pk.append(d[:-len(".dist-info")])
        with open(rec, newline="", encoding="utf-8") as f:
            for row in csv.reader(f):
                if len(row) < 2 or not row[1].startswith("sha256="):
                    continue
                rel = row[0]
                if rel.startswith(".."):
                    continue  # scripts outside site-packages (venv Scripts\\*.exe, not shipped)
                p = os.path.join(sp, rel.replace("/", os.sep))
                if not os.path.isfile(p):
                    bad.append("missing " + rel)
                    continue
                want = row[1][len("sha256="):]
                with open(p, "rb") as fh:
                    got = base64.urlsafe_b64encode(hashlib.sha256(fh.read()).digest()).rstrip(b"=").decode()
                checked += 1
                if got != want:
                    bad.append("changed " + rel)
    if bad:
        fail("site-packages does not match the installed packages' RECORD: " + "; ".join(bad[:10]))
    return pk, checked


def site_packages(sp, out_zip):
    names = []
    with zipfile.ZipFile(out_zip, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for r, dirs, files in os.walk(sp):
            dirs[:] = [d for d in dirs if d != "__pycache__"]
            for n in files:
                if n.endswith((".pyc", ".pyo")):
                    continue
                p = os.path.join(r, n)
                rel = os.path.relpath(p, sp)
                z.write(p, rel)
                names.append(rel)
    return names


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--venv", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--shruti", required=True)
    ap.add_argument("--shruti-bytes", type=int, default=29546527)
    ap.add_argument("--vcredist", default="")
    a = ap.parse_args()

    cfg = read_cfg(a.venv)
    home = cfg.get("home", "")
    if not os.path.isfile(os.path.join(home, "python.exe")):
        fail("pyvenv.cfg home has no python.exe: " + home)
    venv_py = os.path.join(a.venv, "Scripts", "python.exe")
    sp = os.path.join(a.venv, "Lib", "site-packages")

    # engine library: ask cactus-compute itself where it caches it (the same code the sidecar runs), offline
    env = dict(os.environ, HF_HUB_OFFLINE="1", CACTUS_TELEMETRY="0", HF_HUB_DISABLE_TELEMETRY="1")
    code = ("import json; from cactus.agent import fetch; import voicemic, onnxruntime, numpy, sounddevice, websockets, huggingface_hub; "
            "print(json.dumps({'dir': fetch.engine_cache_dir(), 'lib': fetch.lib_name(), 'engine_version': fetch.ENGINE_VERSION, "
            "'engine_revision': fetch.ENGINE_REVISION, 'voicemic': voicemic.__version__, 'onnxruntime': onnxruntime.__version__, "
            "'numpy': numpy.__version__, 'sounddevice': sounddevice.__version__, 'websockets': websockets.__version__, "
            "'huggingface_hub': huggingface_hub.__version__}))")
    r = subprocess.run([venv_py, "-I", "-c", code], capture_output=True, text=True, env=env, timeout=120)
    if r.returncode != 0:
        fail("the venv cannot import its packages: " + (r.stderr.strip().splitlines() or ["?"])[-1])
    info = json.loads(r.stdout.strip().splitlines()[-1])
    lib_src = os.path.join(info["dir"], info["lib"])
    if not os.path.isfile(lib_src):
        fail("the cactus engine library is not cached on this PC: " + lib_src)

    if not os.path.isfile(a.shruti) or os.path.getsize(a.shruti) != a.shruti_bytes:
        fail("the Shruti model is missing or has the wrong size: " + a.shruti)

    pk, checked = check_records(sp)

    if os.path.isdir(a.out):
        shutil.rmtree(a.out)
    os.makedirs(a.out)
    py_zip = os.path.join(a.out, "python-runtime.zip")
    sp_zip = os.path.join(a.out, "site-packages.zip")
    py_names = python_runtime(home, a.vcredist, py_zip)
    sp_names = site_packages(sp, sp_zip)
    shutil.copyfile(a.shruti, os.path.join(a.out, "shruti.cact"))
    shutil.copyfile(lib_src, os.path.join(a.out, "libcactus.dll"))
    if sha256(a.shruti) != sha256(os.path.join(a.out, "shruti.cact")) or sha256(lib_src) != sha256(os.path.join(a.out, "libcactus.dll")):
        fail("a copied file differs from its source")

    pyv = subprocess.run([os.path.join(home, "python.exe"), "-I", "-c", "import sys; print('%d.%d.%d' % sys.version_info[:3])"],
                         capture_output=True, text=True, timeout=60).stdout.strip()
    longest_py = max(len("python312\\" + n) for n in py_names)
    longest_sp = max(len("venv\\Lib\\site-packages\\" + n) for n in sp_names)
    files = {}
    for n in ("python-runtime.zip", "site-packages.zip", "shruti.cact", "libcactus.dll"):
        p = os.path.join(a.out, n)
        files[n] = {"bytes": os.path.getsize(p), "sha256": sha256(p)}
    manifest = {
        "schema": 1,
        "python_version": pyv,
        "python_runtime_files": len(py_names),
        "site_packages_files": len(sp_names),
        "record_files_checked": checked,
        "packages": pk,
        "vc_runtime_app_local": bool(a.vcredist),
        "engine_version": info["engine_version"],
        "engine_revision": info["engine_revision"],
        "engine_library": info["lib"],
        "versions": {k: info[k] for k in ("voicemic", "onnxruntime", "numpy", "sounddevice", "websockets", "huggingface_hub")},
        "longest_relative_path_under_voicemic_root": max(longest_py, longest_sp),
        "files": files,
    }
    with open(os.path.join(a.out, "voicemic-payload.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=1)
    print("PAYLOAD OK python %s (%d files), site-packages %d files from %d packages (%d RECORD hashes checked), engine %s/%s, longest relative path %d"
          % (pyv, len(py_names), len(sp_names), len(pk), checked, info["engine_version"], info["engine_revision"][:8], manifest["longest_relative_path_under_voicemic_root"]))
    for n, v in files.items():
        print("  %-20s %12d  %s" % (n, v["bytes"], v["sha256"]))


if __name__ == "__main__":
    main()
