"""Opt-in Launcher bridge. Only the Launcher parent runs attach()."""
import argparse
import base64
from collections import deque
import getpass
import json
import os
from pathlib import Path
import random
import ssl
import sys
import threading
import time
import subprocess
import urllib.parse
import urllib.error
import urllib.request

SERVICE = "Fuzzy Remote"
USER_AGENT = "Fuzzy-Remote-Launcher/0.7.4"
API = "https://api.fuzzymacro.com"
LOCAL = "http://127.0.0.1:8787"
STATES = {0: "stopping", 1: "starting", 2: "running", 3: "ready",
          4: "disconnected", 6: "paused"}


def account(path):
    return os.path.normcase(str(Path(path).resolve()))


def vault():
    if sys.platform == "darwin":
        from keyring.backends.macOS import Keyring
    elif sys.platform == "win32":
        from keyring.backends.Windows import WinVaultKeyring as Keyring
    else:
        raise RuntimeError("Launcher requires Windows or macOS")
    return Keyring()


def post(url, **fields):
    import certifi
    req = urllib.request.Request(url, json.dumps(fields).encode(),
                                 {"Content-Type": "application/json", "User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=10, context=ssl.create_default_context(cafile=certifi.where())) as response:
        return json.load(response)


def encode(data):
    return base64.b64encode(data).decode()


def pair(base, code, name, host=False):
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat
    key = ec.generate_private_key(ec.SECP256R1())
    pub = key.public_key().public_bytes(Encoding.X962, PublicFormat.UncompressedPoint)
    extra = {"host": "yes"} if host else {}
    result = post(base + "/api/device/pair", name=name, code=code, pub=encode(pub), **extra)
    return dict(base=base, id=result["id"], secret=hex(key.private_numbers().private_value))


def instance_credentials(instance):
    """Sign this instance in with the computer's key and return its connection record."""
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import ec, utils
    store = vault()
    raw = store.get_password(SERVICE, account(instance.parent))
    if not raw:
        return None
    record = json.loads(raw)
    try:
        name = json.loads((instance / "instance.json").read_text(encoding="utf-8-sig")).get("name") or instance.name
    except (OSError, ValueError, AttributeError):
        name = instance.name
    name, key_name, stamp = str(name).strip()[:48] or instance.name[:48], instance.name[:64], str(int(time.time() * 1000))
    key = ec.derive_private_key(int(record["secret"], 16), ec.SECP256R1())
    sig = key.sign(f"fuzzy-v1:instance:{record['id']}:{key_name}:{name}:{stamp}".encode(), ec.ECDSA(hashes.SHA256()))
    proof = encode(b"".join(n.to_bytes(32, "big") for n in utils.decode_dss_signature(sig)))
    try:
        result = post(f"{record['base']}/api/device/host/{record['id']}/instance",
                      instance=key_name, name=name, ts=stamp, proof=proof)
    except urllib.error.HTTPError as error:
        if error.code == 403:
            try:
                store.delete_password(SERVICE, account(instance.parent))
            except Exception:
                pass
            return None
        raise
    return dict(base=record["base"], id=result["id"], secret=record["secret"])


def connect(base, id, secret):
    import websocket
    import certifi
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import ec, utils
    if base not in (API, LOCAL):
        raise ValueError("Invalid host")
    url = f"{base}/api/device/{id}"
    nonce = post(url + "/challenge")["nonce"]
    key = ec.derive_private_key(int(secret, 16), ec.SECP256R1())
    sig = key.sign(f"fuzzy-v1:{id}:{nonce}".encode(), ec.ECDSA(hashes.SHA256()))
    proof = encode(b"".join(n.to_bytes(32, "big") for n in utils.decode_dss_signature(sig)))
    return websocket.create_connection(url.replace("http", "ws", 1) + "/connect",
                                       header={"User-Agent": USER_AGENT, "X-Nonce": nonce, "X-Proof": proof},
                                       sslopt={"ca_certs": certifi.where()}, timeout=10, redirect_limit=0)


def execute(gui, msg, seen):
    request = msg["request"]
    now = time.time() * 1000
    if request in seen or not now < msg["expires"] <= now + 30000:
        return False
    seen.append(request)
    if msg["action"] == "close":
        path = os.environ.get("FUZZY_RUN_STATE_FILE")
        if not path:
            return False
        folder = Path(path).parent.name
        url = "fuzzylauncher://close?folder=" + urllib.parse.quote(folder, safe="")
        if sys.platform == "darwin":
            subprocess.check_call(["/usr/bin/open", url])
        else:
            os.startfile(url)
        return True
    if msg["action"] == "stream-rotate":
        if getattr(gui, "remoteProtocol", 0) < 2:
            return False
        gui.remoteStreamControl.put({"action": "rotate"})
        return True
    if msg["action"] in ("stream-start", "stream-stop"):
        control = getattr(gui, "remoteStreamControl", None)
        if control is None:
            return False
        from modules.misc import settingsManager
        enabled = msg["action"] == "stream-start"
        settingsManager.saveGeneralSetting("enable_stream", enabled)
        control.put({"action": "enable" if enabled else "disable", "requested_at": time.time()})
        return True
    fn = {"start": gui.start, "stop": gui.stop, "pause": gui.pause,
          "resume": gui.resume}.get(msg["action"])
    return bool(fn and (fn() or {}).get("ok"))


def stream_url():
    try:
        url = Path("stream_url.txt").read_text().strip()
        if len(url) < 256 and url.startswith("https://") and ".trycloudflare.com" in url:
            return url
    except (OSError, ValueError):
        pass


def access(instance):
    import re
    defaults = dict(controls=True, stream=True, reports=True, activity=False, shareReports=False, viewers=[])
    if not instance:
        return defaults
    try:
        data = json.loads((instance.parent / "remote-access.json").read_text(encoding="utf-8-sig"))
        viewers = data["viewers"]
        if not isinstance(viewers, list) or len(viewers) > 5 or not all(re.fullmatch(r"[0-9]{15,22}", v) for v in viewers):
            raise ValueError()
        return dict({k: data.get(k) in (True, 1) for k in defaults if k != "viewers"}, viewers=viewers)
    except FileNotFoundError:
        return defaults
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        return dict(controls=False, stream=False, reports=False, activity=False, shareReports=False, viewers=[])


def recent_rows(gui):
    import re

    def clean(value):
        return re.sub(r"(?i)https?://\S+|[A-Za-z0-9_.-]{32,}", "[hidden]", str(value))[:240]

    logs = getattr(gui, "getRecentLogs", lambda: [])()
    return [{key: clean(row.get(key, "")) for key in ("title", "desc", "time", "color")}
            for row in logs[-20:] if isinstance(row, dict)]


def summary(data):
    session = data.get("reports", {}).get("session")
    if data.get("hasData") and session:
        return {key: session.get(key, 0) for key in ("earned", "perHour", "sessionTime")}
    return None


def log_changes(previous, rows):
    if previous == rows:
        return {}
    if previous:
        for n in range(min(len(previous), len(rows)), 0, -1):
            if previous[-n:] == rows[:n]:
                return {"logs": rows[n:]}
    return {"logs": rows, "reset": True}


class LiveUpdates:
    def __init__(self):
        self.rows = self.revision = None
        self.check_logs = self.check_stats = 0

    def collect(self, gui, policy, now):
        update = {}
        if policy["activity"] and now >= self.check_logs:
            self.check_logs = now + 5
            rows = recent_rows(gui)
            update.update(log_changes(self.rows, rows))
            self.rows = rows
        if policy["reports"] and now >= self.check_stats:
            self.check_stats = now + 30
            try:
                from modules.reports import interactive
                data = interactive.buildReportPayload()
                history = interactive.listHistory()
                revision = ",".join(str(int(stamp)) for stamp in (
                    data.get("updated", 0) * 1000,
                    *[next((entry["start"] for entry in history[key]), 0) for key in ("hours", "sessions")]))
                if revision != self.revision:
                    update.update(summary=summary(data), revision=revision)
                    self.revision = revision
            except Exception:
                pass
        return update


def remote_reply(gui, msg, policy):
    if msg.get("path") == "activity":
        if policy["activity"] and not msg.get("viewer"):
            return json.dumps({"report": msg["report"], "payload": recent_rows(gui)})
    elif policy["reports"] and (not msg.get("viewer") or
            (policy["shareReports"] and msg["viewer"] in policy["viewers"])):
        return report_reply(msg)
    return json.dumps({"report": msg["report"], "payload": None})


def report_reply(msg):
    import re
    reply = {"report": msg["report"], "payload": None}
    try:
        from modules.reports import interactive
        path = msg.get("path", "")
        if path == "data":
            reply["payload"] = interactive.buildReportPayload()
        elif path == "summary":
            reply["payload"] = summary(interactive.buildReportPayload())
        elif path == "history":
            reply["payload"] = interactive.listHistory()
        elif re.fullmatch(r"history/(hourly|session)-[0-9]{1,20}", path):
            reply["payload"] = interactive.loadEntry(path.split("/")[1])
        data = json.dumps(reply, allow_nan=False, separators=(",", ":"))
        if len(data) <= 2000000:
            return data
    except Exception:
        pass
    return json.dumps({"report": msg["report"], "payload": None})


def computer_name():
    import socket
    name = socket.gethostname().split(".")[0]
    if sys.platform == "darwin":
        try:
            name = subprocess.check_output(["/usr/sbin/scutil", "--get", "ComputerName"],
                                           timeout=2).decode().strip() or name
        except (OSError, ValueError, subprocess.SubprocessError):
            pass
    return name[:48]


def computer_info(instance):
    import uuid
    if not instance:
        return {}
    try:
        path = instance.parent / "remote-computer-id"
        if not path.exists():
            try:
                with path.open("x", encoding="ascii") as output:
                    output.write(uuid.uuid4().hex)
            except FileExistsError:
                pass
        identity = uuid.UUID(hex=path.read_text(encoding="ascii")).hex
        return {"machine": identity, "computer": computer_name()}
    except (OSError, ValueError):
        return {}


def metadata(gui=None):
    info = {"launcher": "0.7.4", "platform": sys.platform, "update": True}
    if gui:
        info.update(protocol=getattr(gui, "remoteProtocol", 1),
                    video=hasattr(gui, "remoteStreamControl"),
                    charts=Path("modules/reports/interactive.py").is_file())
        try:
            info["macro"] = Path("webapp/version.txt").read_text().strip()[:24]
        except OSError:
            pass
    return info


def task_info(gui):
    try:
        presence = str(gui.remotePresence.value or "")
        data = json.loads(presence[3:]) if presence.startswith("rp:") else {}
        key = str(gui.remoteStatus.value or "")
        task = data.get("task") or data.get("activity") or key.replace("_", " ").capitalize()
        return {"task": str(task)[:60], "field": str(data.get("field") or "")[:48]}
    except Exception:
        return {}


def serve(gui, sock, seen, instance=None):
    info = computer_info(instance)
    import websocket
    sock.settimeout(1)
    last_policy = None
    previous = None
    sent = 0
    received = time.monotonic()
    result = {}
    updates = None
    last_stream = None
    details = metadata(gui)
    activity = {}
    checked = 0
    while time.monotonic() - received < 100:
        state = STATES.get(gui.run.value, "unknown")
        policy = access(instance)
        stream = stream_url() if policy["stream"] else None
        if policy != last_policy and updates:
            updates = LiveUpdates()
        changed = False
        if time.monotonic() >= checked or policy != last_policy:
            checked = time.monotonic() + 5
            current = task_info(gui) if policy["activity"] else {}
            changed = activity != current
            activity = current
        if changed or result or policy != last_policy or stream != last_stream or previous != state or time.monotonic() - sent >= (50 if state in ("ready", "paused") else 25):
            last_policy = policy
            last_stream = stream
            frame = dict(state=state, policy=policy, live=True, stream=stream, details={**details, **activity}, **result)
            if previous is None and len(json.dumps(dict(frame, **info))) <= 1536:
                frame.update(info)
            sock.send(json.dumps(frame))
            previous, sent, result = state, time.monotonic(), {}
        if updates:
            try:
                update = updates.collect(gui, policy, time.monotonic())
                encoded = json.dumps({"update": update}, allow_nan=False, ensure_ascii=False)
            except Exception:
                update = None
            if update and len(encoded.encode()) <= 65536:
                sock.send(encoded)
        try:
            data = sock.recv()
        except websocket.WebSocketTimeoutException:
            continue
        if not data:
            return
        received = time.monotonic()
        msg = json.loads(data)
        if "watch" in msg:
            if not msg["watch"]:
                updates = None
            elif not updates or not msg.get("ack"):
                updates = LiveUpdates()
        if "report" in msg:
            sock.send(remote_reply(gui, msg, access(instance)))
        elif "request" in msg:
            policy = access(instance)
            allowed = policy["controls"] and (policy["stream"] or not msg["action"].startswith("stream-"))
            result = dict(request=msg["request"], ok=allowed and execute(gui, msg, seen))


def worker(path):
    while not hasattr(getattr(sys.modules.get("gui"), "run", None), "value"):
        time.sleep(1)
    gui = sys.modules["gui"]
    seen = deque(maxlen=128)
    delay = 2
    while True:
        try:
            record = instance_credentials(Path(path).parent)
            if not record:
                return
            sock = connect(**record)
            try:
                delay = 2
                serve(gui, sock, seen, Path(path).parent)
            finally:
                sock.close()
        except Exception as exc:
            if getattr(exc, "code", None) == 403:
                return
            print("Fuzzy Remote disconnected", type(exc).__name__)
        time.sleep(delay + random.random())
        delay = min(120, delay * 2)


def alive(pid):
    try:
        if sys.platform == "win32":
            import ctypes
            from ctypes import wintypes
            kernel = ctypes.WinDLL("kernel32", use_last_error=True)
            kernel.OpenProcess.restype = wintypes.HANDLE
            kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
            kernel.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
            kernel.CloseHandle.argtypes = [wintypes.HANDLE]
            handle = kernel.OpenProcess(0x1000, False, int(pid))
            if not handle:
                return False
            try:
                code = wintypes.DWORD()
                return bool(kernel.GetExitCodeProcess(handle, ctypes.byref(code))) and code.value == 259
            finally:
                kernel.CloseHandle(handle)
        os.kill(int(pid), 0)
        return True
    except (OSError, ValueError, TypeError):
        return False


def monitor_instance(instance, parent):
    seen = deque(maxlen=128)
    delay = 2
    while alive(parent) and instance.is_dir():
        try:
            pidfile = instance / "remote-macro.pid"
            if pidfile.exists() and alive(pidfile.read_text().strip()):
                time.sleep(2)
                continue
            record = instance_credentials(instance)
            if not record:
                time.sleep(10)
                continue
            sock = connect(**record)
            try:
                sock.settimeout(2)
                sent = 0
                last_policy = None
                while alive(parent):
                    policy = access(instance)
                    if last_policy != policy or time.monotonic() - sent > 25:
                        last_policy = policy
                        sock.send(json.dumps(dict(state="closed", details=metadata(), policy=policy, **(computer_info(instance) if not sent else {}))))
                        sent = time.monotonic()
                    try:
                        data = sock.recv()
                    except __import__("websocket").WebSocketTimeoutException:
                        continue
                    if not data:
                        break
                    msg = json.loads(data)
                    if "request" not in msg:
                        continue
                    now = time.time() * 1000
                    ok = (access(instance)["controls"] and msg.get("action") in ("launch", "update-launcher") and msg["request"] not in seen
                          and now < msg.get("expires", 0) <= now + 30000)
                    busy = False
                    if ok:
                        for sibling in instance.parent.glob("*/remote-macro.pid"):
                            try:
                                if sibling.parent != instance and alive(sibling.read_text().strip()):
                                    busy = True
                                    ok = False
                                    break
                            except OSError:
                                continue
                    if ok:
                        seen.append(msg["request"])
                        name = json.loads((instance / "instance.json").read_text()).get("name", instance.name)
                        url = ("fuzzylauncher://update-launcher" if msg["action"] == "update-launcher"
                               else "fuzzylauncher://launch?instance=" + urllib.parse.quote(name, safe=""))
                        if sys.platform == "darwin":
                            subprocess.check_call(["/usr/bin/open", url])
                        else:
                            os.startfile(url)
                    sock.send(json.dumps(dict(state="closed", details=metadata(), policy=access(instance), request=msg["request"], busy=busy, ok=ok)))
                    if ok:
                        break
            finally:
                sock.close()
            delay = 2
            time.sleep(15)
        except Exception:
            time.sleep(delay)
            delay = min(120, delay * 2)


def monitor(root, parent):
    subprocess.check_call([sys.executable, "-s", str(Path(__file__).with_name("install.py"))])
    threads = {}
    for instance in root.iterdir():
        try:
            vault().delete_password(SERVICE, account(instance / "run_state"))
        except Exception:
            pass
    while alive(parent):
        for instance in root.iterdir():
            if instance.is_dir() and (instance not in threads or not threads[instance].is_alive()):
                thread = threading.Thread(target=monitor_instance, args=(instance, parent), daemon=True)
                threads[instance] = thread
                thread.start()
        time.sleep(3)


def attach():
    path = os.environ.get("FUZZY_RUN_STATE_FILE")
    if path:
        Path(path).with_name("remote-macro.pid").write_text(str(os.getpid()))
        threading.Thread(target=worker, args=(path,), daemon=True, name="fuzzy-remote").start()


def launcher_pair(root):
    try:
        data = json.loads(sys.stdin.buffer.read(4096).decode("utf-8"))
        code = data["code"].strip()
        name = (data.get("name") or "").strip() or computer_name()
        if not name or len(name) > 48 or len(code) != 32 or any(c not in "0123456789abcdef" for c in code):
            return "Enter the 32-character code from Pair computer."
        store = vault()
        slot = account(root)
        record = pair(API, code, name, host=True)
    except urllib.error.HTTPError as error:
        if error.code == 409:
            return "Device limit reached. Revoke an unused computer and get a new code."
        if error.code == 429:
            return "Too many attempts. Wait a minute and get a new code."
        if error.code == 503:
            return "Remote access is disabled."
        return "Pairing failed. Get a new code from your own dashboard and try again."
    except (OSError, ValueError, KeyError):
        return "Could not reach Fuzzy Remote. Check your connection and try again."
    try:
        store.set_password(SERVICE, slot, json.dumps(record))
    except Exception:
        return "Could not save the key. Revoke the new device on the dashboard and try again."
    return None


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("instance", type=Path, help="Launcher instances folder")
    parser.add_argument("--monitor", type=int)
    parser.add_argument("--local", action="store_true")
    parser.add_argument("--launcher-pair", action="store_true", help=argparse.SUPPRESS)
    parser.add_argument("--forget", action="store_true")
    args = parser.parse_args()
    if not args.instance.is_dir():
        parser.error("Instance folder does not exist")
    if args.launcher_pair:
        error = launcher_pair(args.instance)
        if error:
            print(error)
        sys.exit(1 if error else 0)
    if args.monitor:
        monitor(args.instance, args.monitor)
        sys.exit(0)
    store = vault()
    slot = account(args.instance)
    if args.forget:
        store.delete_password(SERVICE, slot)
    else:
        name = input("Computer name: ").strip() or computer_name()
        record = pair(LOCAL if args.local else API, getpass.getpass("Pairing code: ").strip(), name, host=True)
        store.set_password(SERVICE, slot, json.dumps(record))
        print("Paired. Every instance on this computer now appears on the dashboard.")
