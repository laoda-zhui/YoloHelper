"""Run under Invoke-DevTask.ps1 with Python 3.10+. No network or training environment required."""
import hashlib
import json
import sys
import tempfile
import time
import uuid
import zipfile
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "RemoteWorker"))
import cloud

FAKE = """
from pathlib import Path
import time
with Path("launches").open("a") as f:
    f.write("1")
Path("trained/weights").mkdir(parents=True)
for file in ("trained/weights/best.pt", "trained/weights/last.pt", "trained/args.yaml", "trained/results.csv"):
    Path(file).write_bytes(b"simulated")
print('YOLO_STUDIO_EVENT {"kind":"epoch","done":1,"seconds":0.1}')
time.sleep(DELAY)
print('YOLO_STUDIO_EVENT {"kind":"complete","completed":1}')
"""


def job(root, runner, broken=False):
    key = uuid.uuid4().hex
    cloud.main("create", root, key)
    folder = cloud.directory(root, key)
    items = {"runner.py": runner.encode(), "weights/custom.pt": b"mock", "dataset/data.yaml": b"example",
             "cloud.py": Path(cloud.__file__).read_bytes()}
    if broken:
        items["../invalid"] = b""
    hashes = {k: hashlib.sha256(v).hexdigest().upper() for k, v in items.items()}
    items["job.json"] = json.dumps(dict(Id=key, Weight="custom.pt", Hash=hashes["weights/custom.pt"],
                                        Language="en", Inputs=hashes, Imported=True, Arguments=[])).encode()
    with zipfile.ZipFile(folder / "input.zip", "w") as z:
        for k, v in items.items():
            z.writestr(k, v)
    return folder, key, (cloud.digest(folder / "input.zip"), str(sum(map(len, items.values()))))


def wait(root, key):
    for _ in range(150):
        info = cloud.main("status", root, key)
        if info["State"] in cloud.TERMINAL:
            return info
        time.sleep(.1)
    raise TimeoutError()


def exercise(root):
    folder, key, args = job(root, FAKE.replace("DELAY", ".4"))
    try:
        cloud.main("prepare", root, key, "0" * 64, args[1])
        raise AssertionError("accepted damaged archive")
    except ValueError:
        pass
    assert cloud.main("prepare", root, key, *args)["State"] == "ready"
    with ThreadPoolExecutor(6) as pool:
        list(pool.map(lambda _: cloud.main("start", root, key, "0"), range(100)))
    result = wait(root, key)
    assert result["State"] == "completed", result
    assert len(result["Files"]) == 5 and result["Epoch"] == 1
    assert (folder / "launches").read_text() == "1"
    assert cloud.main("start", root, key, "0")["State"] == "completed"
    cloud.main("clean", root, key)
    assert not folder.exists()
    folder, key, args = job(root, FAKE.replace("DELAY", "30"))
    cloud.main("prepare", root, key, *args)
    cloud.main("start", root, key, "0")
    cloud.main("stop", root, key)
    assert wait(root, key)["State"] == "stopped"
    folder, key, args = job(root, "raise SystemExit(9)")
    cloud.main("prepare", root, key, *args)
    cloud.main("start", root, key, "0")
    assert wait(root, key)["State"] == "failed"
    folder, key, args = job(root, "", True)
    try:
        cloud.main("prepare", root, key, *args)
        raise AssertionError("accepted invalid member")
    except ValueError:
        pass


if __name__ == "__main__":
    for _ in range(3):
        with tempfile.TemporaryDirectory() as root:
            exercise(Path(root).resolve())
    print("PASS: 3 rounds of lost replies, duplicate launch, recovery, stop, failure, cleanup and invalid input")
