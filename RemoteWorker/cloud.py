"""YoloHelper job protocol. Runs under the selected interpreter, without a server daemon."""
import hashlib
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path

PREFIX = "YOLOHELPER_JOB="
EVENT = "YOLO_STUDIO_EVENT "
OUTPUTS = ("trained/weights/best.pt", "trained/results.csv", "trained/args.yaml",
           "train.log", "trained/weights/last.pt")
TERMINAL = ("completed", "stopped", "failed")


def digest(path):
    sha = hashlib.sha256()
    with path.open("rb") as file:
        for block in iter(lambda: file.read(1024 * 1024), b""):
            sha.update(block)
    return sha.hexdigest().upper()


def write(path, data):
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(data, allow_nan=False), encoding="utf8")
    for attempt in range(10):
        try:
            temp.replace(path)
            return
        except PermissionError:
            if attempt == 9:
                raise
            time.sleep(.02)


def read(path):
    return json.loads(path.read_text(encoding="utf8"))


def directory(root, key):
    if not re.fullmatch("[0-9a-f]{32}", key) or not root.is_absolute() or root == Path("/"):
        raise ValueError("invalid job")
    path = root / "jobs" / key
    if path.resolve() != path:
        raise ValueError("linked job")
    return path


def prepare(folder, key, archive_hash, size):
    archive = folder / "input.zip"
    if (folder / "status.json").exists():
        raise FileExistsError()
    if digest(archive) != archive_hash:
        raise ValueError("archive digest")
    if shutil.disk_usage(folder).free < size + 512 * 1024 ** 2:
        raise OSError(28, "disk full")
    with zipfile.ZipFile(archive) as z:
        names = set()
        for item in z.infolist():
            name = item.filename
            if name not in {"runner.py", "auto_annotation.py", "cloud.py", "job.json", "dataset/data.yaml"} and not re.fullmatch(
                    r"dataset/(images/(train|val)/[\w-]+\.png|labels/(train|val)/[\w-]+\.txt)|weights/[\w-]+\.pt", name):
                raise ValueError("invalid member")
            size -= item.file_size
            if size < 0 or name in names:
                raise ValueError("invalid length")
            names.add(name)
            dest = folder / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            if dest.resolve() != dest:
                raise ValueError("invalid destination")
            with z.open(item) as src, dest.open("xb") as out:
                shutil.copyfileobj(src, out, 1024 * 1024)
    job = read(folder / "job.json")
    if size or job["Id"] != key or digest(folder / "weights" / job["Weight"]) != job["Hash"]:
        raise ValueError("invalid job")
    write(folder / "status.json", dict(Id=key, State="ready", Epoch=0))
    archive.unlink()


def verify_inputs(folder, job):
    for name, expected in job["Inputs"].items():
        path = folder / name
        if folder not in path.resolve().parents or path.resolve() != path or digest(path) != expected:
            raise ValueError("input changed")


def launch(folder, key, device):
    status = read(folder / "status.json")
    if status["Id"] != key or status["State"] != "ready":
        return status
    if not device.isdigit():
        raise ValueError("GPU required")
    # Exclusive creation survives a lost SSH response and a second launch request.
    try:
        (folder / "started").touch(exist_ok=False)
    except FileExistsError:
        return dict(Id=key, State="starting")
    status.update(State="starting", Heartbeat=time.time())
    write(folder / "status.json", status)
    try:
        subprocess.Popen([sys.executable, "-I", "cloud.py", "run", key, device], cwd=folder,
                         stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                         start_new_session=True, close_fds=True)
    except Exception:
        status.update(State="failed", Error="launch")
        write(folder / "status.json", status)
    return status


def monitor(folder, key, device):
    state = folder / "status.json"
    info = dict(Id=key, State="running", Epoch=0, Heartbeat=time.time(), Started=time.time())
    proc = None
    try:
        write(state, info)
        job = read(folder / "job.json")
        if job["Id"] != key:
            raise ValueError("job mismatch")
        verify_inputs(folder, job)
        env = dict(os.environ, YOLO_CONFIG_DIR=str(folder / "settings"), YOLO_OFFLINE="true",
                   YOLO_AUTOINSTALL="false", ULTRALYTICS_SAFE_LOAD="1", PYTHONUTF8="1",
                   YOLOHELPER_LANGUAGE=job["Language"], MPLCONFIGDIR=str(folder / "mpl"))
        env.pop("PYTHONPATH", None)
        env.pop("PYTHONHOME", None)
        env["PYTHONNOUSERSITE"] = "1"
        args = [sys.executable, "-u", "runner.py", "train", "--task", "detect",
                "--device", device, "--output", str(folder / "trained"),
                "--data", str(folder / "dataset/data.yaml"),
                "--initial" if job["Imported"] else "--pretrained", str(folder / "weights" / job["Weight"]),
                *job["Arguments"]]
        completed = None
        stopping = None
        with (folder / "train.log").open("xb") as log, (folder / "train.log").open("rb") as lines:
            proc = subprocess.Popen(args, cwd=folder, env=env, stdin=subprocess.DEVNULL,
                                    stdout=log, stderr=subprocess.STDOUT)
            while True:
                code = proc.poll()
                while True:
                    offset = lines.tell()
                    line = lines.readline()
                    if not line.endswith(b"\n"):
                        lines.seek(offset)
                        break
                    if line.startswith(EVENT.encode()):
                        event = json.loads(line[len(EVENT):])
                        if event["kind"] == "epoch":
                            info.update(Epoch=event["done"], Seconds=event["seconds"])
                        elif event["kind"] == "complete":
                            completed = event
                if code is not None:
                    break
                if (folder / "stop").exists():
                    if stopping is None:
                        proc.terminate()
                        stopping = time.monotonic()
                        info["State"] = "stopping"
                    elif time.monotonic() - stopping > 20:
                        proc.kill()
                info["Heartbeat"] = time.time()
                write(state, info)
                time.sleep(1)
        info["Exit"] = code
        if stopping is not None:
            info["State"] = "stopped"
        elif code or completed is None:
            info["State"] = "failed"
        else:
            files = {}
            for name in OUTPUTS:
                path = folder / name
                if not path.exists() and name == OUTPUTS[-1]:
                    continue
                if path.resolve() != path or not path.is_file() or not path.stat().st_size:
                    raise ValueError("invalid result")
                files[name] = dict(Size=path.stat().st_size, Hash=digest(path))
            info.update(State="completed", Files=files, Epoch=completed["completed"],
                        Best=completed.get("bestMetrics"))
    except Exception as exc:
        if proc is not None and proc.poll() is None:
            proc.kill()
            proc.wait()
        info.update(State="failed", Error=type(exc).__name__)
    info.update(Heartbeat=time.time(), Finished=time.time())
    write(state, info)


def snapshot(folder, key, action):
    state = folder / "status.json"
    if not state.is_file():
        return dict(Id=key, State="incomplete")
    info = read(state)
    if info["Id"] != key:
        raise ValueError("wrong job")
    if info["State"] == "ready" and (folder / "started").exists():
        info["State"] = "unknown"
    if info["State"] in ("running", "starting", "stopping"):
        if time.time() - info["Heartbeat"] > 60:
            info["State"] = "unknown"
        elif action == "stop":
            (folder / "stop").touch()
    if info["State"] == "running" and shutil.which("nvidia-smi"):
        try:
            result = subprocess.run(["nvidia-smi", "--query-gpu=utilization.gpu,memory.used,memory.total",
                                     "--format=csv,noheader,nounits"], timeout=2, capture_output=True, text=True)
            if len(result.stdout.splitlines()) == 1:
                load, used, total = map(int, result.stdout.split(","))
                info["Gpu"] = f"GPU {load}% · {used}/{total} MiB"
        except (ValueError, OSError, subprocess.TimeoutExpired):
            pass
    path = folder / "train.log"
    if path.is_file():
        with path.open("rb") as log:
            log.seek(max(0, path.stat().st_size - 32768))
            info["Log"] = log.read(32768).decode("utf8", "replace")
    info["Elapsed"] = max(0, int(info.get("Finished", time.time()) - info.get("Started", time.time())))
    return info


def main(action, root, key="", *args):
    os.umask(0o077)
    root = Path(root)
    if action == "inspect":
        base = root
        while not base.exists() and base != base.parent:
            base = base.parent
        if not root.is_absolute() or root.resolve() != root or not os.access(base, os.W_OK | os.X_OK):
            raise PermissionError()
        return dict(Free=shutil.disk_usage(base).free, Python=sys.version.split()[0])
    if action == "install":
        import venv
        from importlib.metadata import version
        pins = [f"{pkg}=={version(pkg)}" for pkg in ("torch", "torchvision")]
        root.mkdir(parents=True, exist_ok=True)
        target = Path(tempfile.mkdtemp(prefix="env-", dir=root))
        venv.EnvBuilder(system_site_packages=True, with_pip=True).create(target)
        python = str(target / "bin/python")
        subprocess.run([python, "-m", "pip", "--isolated", "install", "--no-input", "--no-cache-dir",
                        "--disable-pip-version-check", *pins, "ultralytics==" + key],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=600)
        return dict(Python=python)
    folder = directory(root, key)
    if action == "create":
        folder.mkdir(parents=True, exist_ok=False)
        (folder / ".yolohelper").write_text(key)
        return dict(Id=key)
    if not folder.is_dir() or (folder / ".yolohelper").read_text() != key:
        raise FileNotFoundError()
    if action == "prepare":
        prepare(folder, key, args[0], int(args[1]))
    if action == "start":
        return launch(folder, key, args[0])
    if action == "clean":
        state = snapshot(folder, key, action)["State"]
        if state == "ready":
            (folder / "started").touch(exist_ok=False)
        if state not in (*TERMINAL, "ready", "incomplete"):
            raise ValueError("active")
        shutil.rmtree(folder)
        return dict(Id=key)
    return snapshot(folder, key, action)


if __name__ == "__main__":
    if sys.argv[1] == "run":
        monitor(Path.cwd(), sys.argv[2], sys.argv[3])
    else:
        try:
            result = main(*sys.argv[1:])
        except Exception as error:
            result = {"Problem": "disk" if getattr(error, "errno", None) == 28 else type(error).__name__}
        print(PREFIX + json.dumps(result))
