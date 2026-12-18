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
import urllib.error
import urllib.request

SERVICE = "Fuzzy Remote"
USER_AGENT = "Fuzzy-Remote-Launcher/0.1.0"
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


def pair(base, code, name):
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat
    key = ec.generate_private_key(ec.SECP256R1())
    pub = key.public_key().public_bytes(Encoding.X962, PublicFormat.UncompressedPoint)
    result = post(base + "/api/device/pair", name=name, code=code, pub=encode(pub))
    return dict(base=base, id=result["id"], secret=hex(key.private_numbers().private_value))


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
    fn = {"start": gui.start, "stop": gui.stop, "pause": gui.pause,
          "resume": gui.resume}.get(msg["action"])
    return bool(fn and (fn() or {}).get("ok"))


def serve(gui, sock, seen):
    import websocket
    sock.settimeout(1)
    previous = None
    sent = 0
    received = time.monotonic()
    result = {}
    while time.monotonic() - received < 65:
        state = STATES.get(gui.run.value, "unknown")
        if result or previous != state or time.monotonic() - sent >= 25:
            sock.send(json.dumps(dict(state=state, **result)))
            previous, sent, result = state, time.monotonic(), {}
        try:
            data = sock.recv()
        except websocket.WebSocketTimeoutException:
            continue
        if not data:
            return
        received = time.monotonic()
        msg = json.loads(data)
        if "request" in msg:
            result = dict(request=msg["request"], ok=execute(gui, msg, seen))


def worker(path):
    while not hasattr(getattr(sys.modules.get("gui"), "run", None), "value"):
        time.sleep(1)
    gui = sys.modules["gui"]
    seen = deque(maxlen=128)
    delay = 2
    while True:
        try:
            raw = vault().get_password(SERVICE, account(path))
            if not raw:
                return
            sock = connect(**json.loads(raw))
            try:
                delay = 2
                serve(gui, sock, seen)
            finally:
                sock.close()
        except Exception as exc:
            if getattr(exc, "code", None) == 403:
                return
            print("Fuzzy Remote disconnected", type(exc).__name__)
        time.sleep(delay + random.random())
        delay = min(120, delay * 2)


def attach():
    path = os.environ.get("FUZZY_RUN_STATE_FILE")
    if path:
        threading.Thread(target=worker, args=(path,), daemon=True, name="fuzzy-remote").start()


def launcher_pair(instance):
    try:
        data = json.loads(sys.stdin.buffer.read(4096).decode("utf-8"))
        name, code = data["name"].strip(), data["code"].strip()
        if not name or len(name) > 48 or len(code) != 32 or any(c not in "0123456789abcdef" for c in code):
            return "Enter a device name and the 32-character code from Pair device."
        store = vault()
        slot = account(instance / "run_state")
        record = pair(API, code, name)
    except urllib.error.HTTPError as error:
        if error.code == 409:
            return "Device limit reached. Revoke an unused device and get a new code."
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
    parser.add_argument("instance", type=Path, help="Launcher instance folder containing run_state")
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
    store = vault()
    slot = account(args.instance / "run_state")
    if args.forget:
        store.delete_password(SERVICE, slot)
    else:
        name = input("Device name: ").strip()
        record = pair(LOCAL if args.local else API, getpass.getpass("Pairing code: ").strip(), name)
        store.set_password(SERVICE, slot, json.dumps(record))
        print("Paired. Relaunch the instance from Launcher.")
