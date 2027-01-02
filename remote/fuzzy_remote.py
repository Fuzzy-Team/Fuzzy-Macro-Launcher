"""Opt-in Launcher bridge. Only the Launcher parent runs attach()."""
import argparse
import base64
from collections import deque
from contextlib import contextmanager
import getpass
import hashlib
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
USER_AGENT = "Fuzzy-Remote-Launcher/0.11.3"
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
        from keyring.backends.SecretService import Keyring
    return Keyring()


def post(url, **fields):
    import certifi
    req = urllib.request.Request(url, json.dumps(fields).encode(),
                                 {"Content-Type": "application/json", "User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=10, context=ssl.create_default_context(cafile=certifi.where())) as response:
        return json.load(response)


def encode(data):
    return base64.b64encode(data).decode()


def pair(base, code, name, host=False, machine=None):
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat
    key = ec.generate_private_key(ec.SECP256R1())
    pub = key.public_key().public_bytes(Encoding.X962, PublicFormat.UncompressedPoint)
    extra = {"host": "yes"} if host else {}
    if machine:
        extra["machine"] = machine
    result = post(base + "/api/device/pair", name=name, code=code, pub=encode(pub), **extra)
    return dict(base=base, id=result["id"], secret=hex(key.private_numbers().private_value))


class PairingError(Exception):
    pass


def try_lock(file):
    try:
        if sys.platform == "win32":
            import msvcrt
            file.seek(1024)
            msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(file, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return True
    except OSError:
        return False


def lock_pairing(file):
    if not try_lock(file):
        raise PairingError("Another pairing is already running. Wait for it to finish and try again.")


def pair_computer(base, code, name, root, store):
    """Pair this computer and save its key.

    Launcher treats remote-computer-id as a sign that the computer is paired, so a new ID
    stays in remote-pairing until the key is saved. A retry reuses it.
    """
    import uuid
    path = root / "remote-computer-id"
    with (root / "remote-pairing").open("a+", encoding="ascii") as pending:
        lock_pairing(pending)
        try:
            pending.seek(0)
            source = path.read_text(encoding="ascii") if path.exists() else pending.read(64)
            machine = uuid.UUID(hex=source).hex
        except (OSError, ValueError):
            machine = None
        if not machine and not path.exists():
            machine = uuid.uuid4().hex
            pending.seek(0)
            pending.truncate()
            pending.write(machine)
            pending.flush()
        record = pair(base, code, name, host=True, machine=machine)
        try:
            store.set_password(SERVICE, account(root), json.dumps(record))
        except Exception:
            raise PairingError("Could not save the key. Get a new code and try again.")
        try:
            with path.open("x", encoding="ascii") as output:
                output.write(machine or "")
        except OSError:
            pass
        pending.seek(0)
        pending.truncate()


def instance_credentials(instance, record=None):
    """Sign this instance in with the computer's key and return its connection record."""
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import ec, utils
    if not record:
        raw = vault().get_password(SERVICE, account(instance.parent))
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
    result = post(f"{record['base']}/api/device/host/{record['id']}/instance",
                  instance=key_name, name=name, ts=stamp, proof=proof)
    return dict(base=record["base"], id=result["id"], secret=record["secret"])


def folders(root):
    return sorted(p for p in root.iterdir() if p.is_dir() and (p / "instance.json").is_file())


def computer_socket(root, instances, active=None):
    from keyring.errors import InitError
    try:
        raw = vault().get_password(SERVICE, account(root))
    except InitError:
        # A Linux desktop without a keyring can't have been paired.
        return None, {}
    if not raw or not instances:
        return None, {}
    record = json.loads(raw)
    base, host = record["base"], record["id"]
    if base not in (API, LOCAL):
        raise ValueError("Invalid host")
    url = f"{base}/api/device/host/{host}"
    start = time.monotonic()
    try:
        challenge = post(url + "/challenge")
    except urllib.error.HTTPError as error:
        if error.code == 403 and vault().get_password(SERVICE, account(root)) == raw:
            vault().delete_password(SERVICE, account(root))
            return None, {}
        raise
    known = set(challenge["registered"])
    profiles = {}
    ordered = ([active] if active else []) + [p for p in instances if p != active]
    for instance in ordered:
        device = hashlib.sha256(f"{host}:{instance.name[:64]}".encode()).hexdigest()[:32]
        if device in profiles:
            raise ValueError("Duplicate profile identifier")
        if device not in known:
            if len(known) >= 24:
                continue
            try:
                registered = instance_credentials(instance, record)
            except urllib.error.HTTPError as error:
                if error.code == 409:
                    continue
                raise
            if registered["id"] != device:
                raise ValueError("Unexpected profile registration")
            known.add(device)
        profiles[device] = instance
    if not profiles or (active and active not in profiles.values()):
        raise ValueError("Profile limit reached")
    if time.monotonic() - start > 20:
        challenge = post(url + "/challenge")
    return connect(**record, profiles=",".join(profiles), nonce=challenge["nonce"]), profiles


def connect(base, id, secret, profiles=None, nonce=None):
    import websocket
    import certifi
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import ec, utils
    if base not in (API, LOCAL):
        raise ValueError("Invalid host")
    url = f"{base}/api/device/{'host/' if profiles else ''}{id}"
    nonce = nonce or post(url + "/challenge")["nonce"]
    key = ec.derive_private_key(int(secret, 16), ec.SECP256R1())
    message = f"fuzzy-host-v1:{id}:{nonce}:{profiles}" if profiles else f"fuzzy-v1:{id}:{nonce}"
    sig = key.sign(message.encode(), ec.ECDSA(hashes.SHA256()))
    proof = encode(b"".join(n.to_bytes(32, "big") for n in utils.decode_dss_signature(sig)))
    headers = {"User-Agent": USER_AGENT, "X-Nonce": nonce, "X-Proof": proof}
    if profiles:
        headers["X-Profiles"] = profiles
    return websocket.create_connection(url.replace("http", "ws", 1) + "/connect",
                                       header=headers,
                                       sslopt={"ca_certs": certifi.where()}, timeout=10, redirect_limit=0)


PROFILE_FLAGS = frozenset("""
wealth_clock honey_dispenser blueberry_dispenser strawberry_dispenser royal_jelly_dispenser
treat_dispenser ant_pass_dispenser robo_pass_dispenser coconut_dispenser blue_booster
red_booster mountain_booster gather_boosted ladybug rhinobeetle scorpion mantis spider werewolf
""".split())
BALLOON_MODES = ("always", "every", "every_gather", "balloon_blessing", "never")


def config_ready(gui):
    return gui.run.value == 3 and not gui.isAnyToolRunning()


def valid_setting(key, value, fields):
    if key in PROFILE_FLAGS:
        return type(value) is bool
    if key == "fields_enabled":
        return isinstance(value, list) and len(value) == len(fields) and all(type(v) is bool for v in value)
    if key == "convert_balloon":
        return value in BALLOON_MODES
    if key == "convert_balloon_every":
        return type(value) is int and 1 <= value <= 1440
    return False


def profile_snapshot(gui, manager):
    manager.loadCurrentProfile()
    current = manager.getCurrentProfile()
    root = Path(manager.getProfilesDir()).resolve()
    profiles = [name for name in manager.listProfiles()
                if name and name == name.strip() and not name.startswith(".")
                and len(name) <= 128 and name.isprintable() and "/" not in name and "\\" not in name
                and (root / name).resolve().parent == root and not (root / name).is_symlink()]
    if current not in profiles or len(profiles) > 128:
        raise ValueError("Unsupported profiles")
    settings = manager._getMacroProfileStore().load_settings(current)["profile_settings"]
    fields = settings.get("fields", [])
    if not isinstance(fields, list) or len(fields) > 128 or not all(isinstance(f, str) for f in fields):
        raise ValueError("Invalid gather list")
    values = {}
    for key in PROFILE_FLAGS.union(("fields_enabled", "convert_balloon", "convert_balloon_every")):
        value = settings.get(key)
        if key == "convert_balloon":
            value = str(value).lower().replace(" ", "_")
        elif key == "convert_balloon_every" and isinstance(value, str) and value.isdecimal():
            value = int(value)
        if valid_setting(key, value, fields):
            values[key] = value
    result = dict(current=current, profiles=profiles, fields=fields, values=values)
    result["revision"] = hashlib.sha256(json.dumps(result, sort_keys=True).encode()).hexdigest()
    result["editable"] = config_ready(gui)
    return result


def configure(gui, manager, msg, instance, primary, seen):
    request = msg["config"]
    if (not primary or msg.get("profile") != primary or request in seen or
            not time.time() * 1000 < msg["expires"] <= time.time() * 1000 + 15000 or not access(instance)["controls"]):
        return {"error": "denied"}
    seen.append(request)
    snapshot = profile_snapshot(gui, manager)
    if msg["action"] == "read":
        return snapshot
    if not snapshot["editable"]:
        return {"error": "busy"}
    if snapshot["revision"] != msg.get("revision"):
        return {"error": "stale"}
    if not config_ready(gui) or time.time() * 1000 >= msg["expires"] or not access(instance)["controls"]:
        return {"error": "denied"}
    if msg["action"] == "switch":
        name = msg.get("name")
        if name not in snapshot["profiles"] or name == snapshot["current"]:
            return {"error": "denied"}
        if not manager.switchProfile(name)[0]:
            return {"error": "failed"}
    elif msg["action"] == "save":
        changes = msg.get("changes")
        if not isinstance(changes, dict) or not changes or not all(
                key in snapshot["values"] and valid_setting(key, v, snapshot["fields"]) for key, v in changes.items()):
            return {"error": "denied"}
        manager._getMacroProfileStore().apply_changes(snapshot["current"], "profile", changes)
    else:
        return {"error": "denied"}
    if hasattr(gui, "_eelLoop"):
        gui._eelLoop.run_callback_threadsafe(gui.gevent.spawn, gui.updateGUI)
    saved = profile_snapshot(gui, manager)
    if msg["action"] == "switch":
        if saved["current"] != name:
            return {"error": "failed"}
    elif saved["current"] != snapshot["current"] or any(saved["values"].get(k) != v for k, v in changes.items()):
        return {"error": "stale"}
    return saved


def tasks_ready(gui, manager):
    return hasattr(manager, "loadAllSettings") and all(callable(getattr(gui, name, None)) for name in (
        "getManualPlanterData", "getAutoPlanterData", "resetManualPlanterTimer", "resetAutoPlanterTimer"))


def interrupts_ready(gui):
    """Newer Macros share the slot that interrupts a task and the queue that names a planter to harvest."""
    return hasattr(gui, "remoteSkipTask") and hasattr(gui, "remotePlanterCommands")


def planter_rows(gui, settings):
    """The planters Macro has placed, with the seconds until it harvests each one."""
    mode = int(settings.get("planters_mode") or 0)
    if mode == 1:
        data = gui.getManualPlanterData()
        fields, times = data.get("fields", []), data.get("harvestTimes", [])
        slots = [(name, fields[i] if i < len(fields) else "", times[i] if i < len(times) else 0)
                 for i, name in enumerate(data.get("planters", []))]
    elif mode == 2:
        slots = [(slot.get("planter"), slot.get("field"), slot.get("harvest_time"))
                 for slot in gui.getAutoPlanterData().get("planters", [])]
    else:
        slots = []
    # Newer Macros can hold planter timers, and keep a planter's set time of day.
    due = getattr(gui, "getPlanterDueTimes", lambda: [])()
    now = time.time() - getattr(gui, "getPlanterHeldSeconds", lambda: 0)()
    # The stored time tells one planting from the next in the same slot.
    return mode, [dict(slot=i, planter=str(name)[:48], field=str(field or "")[:48], due=max(0, int(float(harvest or 0))),
                       seconds=max(0, int(float((due[i] if i < len(due) else harvest) or 0) - now)))
                  for i, (name, field, harvest) in enumerate(slots[:8]) if name]


def cooldown_rows(settings):
    """Enabled collectibles and machines with the seconds until each is ready, and whether they can be reset."""
    try:
        from modules.misc import cooldowns
        now = time.time()
        rows = [dict(name=str(name)[:48], seconds=max(0, int(ready - now)))
                for name, ready in cooldowns.get_cooldown_rows(settings)[:48]]
        return rows, hasattr(cooldowns, "reset_cooldown")
    except Exception:
        return [], False


def tasks_snapshot(gui, manager):
    settings = manager.loadAllSettings()
    mode, planters = planter_rows(gui, settings)
    cooldowns, resettable = cooldown_rows(settings)
    return dict(planting=mode in (1, 2), planters=planters, cooldowns=cooldowns, resettable=resettable,
                interrupts=interrupts_ready(gui), state=STATES.get(gui.run.value, "unknown"))


def tasks(gui, manager, msg, instance, primary, seen):
    token, action = msg["tasks"], msg.get("action")
    now = time.time() * 1000
    if (not primary or msg.get("profile") != primary or token in seen or
            not now < msg["expires"] <= now + 15000 or not access(instance)["controls"]):
        return {"error": "denied"}
    seen.append(token)
    if action in ("harvest", "skip", "reset", "rejoin") and gui.run.value != 2:
        return {"error": "stopped"}
    if action in ("harvest", "skip", "reset"):
        if not interrupts_ready(gui):
            return {"error": "denied"}
        # Macro handles one interruption at a time, and a second would replace the first.
        if gui.remoteSkipTask.value:
            return {"error": "busy"}
        from modules.controls import sleep
    if action in ("harvest", "clear"):
        mode, planters = planter_rows(gui, manager.loadAllSettings())
        # The slot may have been harvested and replanted since the dashboard loaded.
        row = next((row for row in planters if all(row[key] == msg.get(key) for key in ("slot", "planter", "field", "due"))), None)
        if not row:
            return {"error": "stale"}
        if action == "clear":
            if not (gui.resetManualPlanterTimer if mode == 1 else gui.resetAutoPlanterTimer)(row["slot"]):
                return {"error": "failed"}
        elif not row["field"]:
            return {"error": "failed"}
        else:
            gui.remotePlanterCommands.put(dict(action="collect", mode=mode, index=row["slot"],
                                               planter=row["planter"], field=row["field"]))
            gui.remoteSkipTask.value = sleep.INTERRUPT_COLLECT_PLANTER
    elif action == "cooldown":
        from modules.misc import cooldowns
        if not cooldowns.reset_cooldown(str(msg.get("name")), manager.loadAllSettings())[0]:
            return {"error": "stale"}
    elif action == "skip":
        gui.remoteSkipTask.value = sleep.INTERRUPT_SKIP
    elif action == "reset":
        gui.remoteSkipTask.value = sleep.INTERRUPT_RESET
    elif action == "rejoin":
        gui.run.value = 4
    elif action != "read":
        return {"error": "denied"}
    if action == "clear" and hasattr(gui, "_eelLoop"):
        gui._eelLoop.run_callback_threadsafe(gui.gevent.spawn, gui.updateGUI)
    return tasks_snapshot(gui, manager)


MIRROR_READ = frozenset("""
getRunState getRecentLogs getMacroVersion getQuestObjectiveTypes getQuestGatherDefaults getPatterns
getDefaultPatterns getManualPlanterData getAutoPlanterData getPlanterDropPlanters getModelStatus
getModelDownloadProgress getModelDownloadStatus usesLegacyDiscordBot getAutoUpdateCheckDisabled
getSystemFonts loadFuzzyAITokenRanking exportFieldSettings exportPlanterSettings getTadAltStatus
getVicHopStats loadFields loadGatherEntry loadSettings loadAllSettings listProfiles getCurrentProfile
getAutoClickerStatus getAutoGiftedBasicBeeStatus getSsaRollerStatus getMutationRollingStatus
getHotbarBuffStatus isAnyToolRunning getAlarmStatus getMiniStatus getNightHopStatus
""".split())
MIRROR_WRITE = frozenset("""
saveProfileSetting saveDictProfileSettings saveGeneralSetting saveField saveGatherEntry
setGatherEntryField saveFuzzyAITokenRanking resetFieldToDefault resetTaskPrioritiesToDefault
importFieldSettings importPlanterSettings clearManualPlanters clearAutoPlanters setAutoPlanterGather
resetManualPlanterTimer resetAutoPlanterTimer clearBlender moveBlenderSlots clearAFB switchProfile
createProfile duplicateProfile applyMacroProfileChange
""".split())
MIRROR_CONTROL = frozenset(("start", "stop", "pause", "resume"))
MIRROR_PUSH = frozenset(("log", "loadTasks", "updateMacroMode", "toggleStartStop", "loadInputs",
                         "refreshCurrentTabContent"))
MIRROR_NAMES = {"switchProfile": (0,), "createProfile": (0,), "duplicateProfile": (0, 1)}
MIRROR_SECRET = None
MIRROR_EVENTS = deque(maxlen=200)
MIRROR_SEEN = [0.0, False]


def sensitive(key, value=None):
    import re
    global MIRROR_SECRET
    if MIRROR_SECRET is None:
        MIRROR_SECRET = re.compile(r"webhook|discord|private_server|bot_token|password|secret|api_key|_link$|_url$",
                                   re.I)
    manager = sys.modules.get("modules.misc.settingsManager")
    try:
        if manager and manager.isSensitiveSetting(key, value):
            return True
    except Exception:
        pass
    return bool(MIRROR_SECRET.search(str(key)))


def scrub(value, depth=0):
    if depth > 16:
        raise ValueError("Too deep")
    if isinstance(value, dict):
        return {str(k): scrub(v, depth + 1) for k, v in value.items() if not sensitive(k, v)}
    if isinstance(value, (list, tuple)):
        return [scrub(v, depth + 1) for v in value]
    if isinstance(value, float) and value != value:
        return None
    return value


def hide_links(value):
    """Hide links and long tokens in log text, such as the stream key or a private server link."""
    import re
    if isinstance(value, str):
        return re.sub(r"(?i)https?://\S+|[A-Za-z0-9_.-]{32,}", "[hidden]", value)
    if isinstance(value, dict):
        return {k: hide_links(v) for k, v in value.items()}
    if isinstance(value, list):
        return [hide_links(v) for v in value]
    return value


def clean_args(value, depth=0):
    """Reject secrets and anything that is not plain JSON."""
    if depth > 16:
        raise ValueError("Too deep")
    if isinstance(value, dict):
        for key, item in value.items():
            if not isinstance(key, str) or sensitive(key, item):
                raise ValueError("Unsupported setting")
            clean_args(item, depth + 1)
    elif isinstance(value, list):
        for item in value:
            clean_args(item, depth + 1)
    elif isinstance(value, float):
        if value != value or value in (float("inf"), float("-inf")):
            raise ValueError("Invalid number")
    elif value is not None and not isinstance(value, (str, int, bool)):
        raise ValueError("Unsupported value")


def safe_profile(name):
    return (isinstance(name, str) and 0 < len(name) <= 128 and name == name.strip() and name.isprintable()
            and not name.startswith(".") and "/" not in name and "\\" not in name)


def mirror_ready():
    eel = sys.modules.get("eel")
    manager = sys.modules.get("modules.misc.settingsManager")
    return bool(eel and isinstance(getattr(eel, "_exposed_functions", None), dict) and manager and
                hasattr(manager, "isSensitiveSetting"))


def tee_events(gui):
    eel = sys.modules.get("eel")
    send = getattr(eel, "_repeated_send", None)
    if send is None or getattr(send, "fuzzy_remote", False):
        return

    def tee(ws, msg):
        try:
            if MIRROR_SEEN[1] and time.monotonic() - MIRROR_SEEN[0] < 60:
                data = json.loads(msg) if isinstance(msg, str) else msg
                if isinstance(data, dict) and data.get("name") in MIRROR_PUSH:
                    args = scrub(data.get("args", []))
                    MIRROR_EVENTS.append({"name": data["name"], "args": hide_links(args) if data["name"] == "log" else args})
        except Exception:
            pass
        return send(ws, msg)
    tee.fuzzy_remote = True
    eel._repeated_send = tee


def mirror(gui, msg, instance, primary, seen):
    token = msg["mirror"]
    policy = access(instance)
    now = time.time() * 1000
    if (not primary or msg.get("profile") != primary or token in seen or not mirror_ready() or
            not policy["controls"] or not policy["fullConfig"] or not now < msg["expires"] <= now + 15000):
        return {"error": "denied"}
    seen.append(token)
    calls = msg.get("calls")
    if not isinstance(calls, list) or len(calls) > 16:
        return {"error": "denied"}
    tee_events(gui)
    MIRROR_SEEN[0], MIRROR_SEEN[1] = time.monotonic(), True
    eel = sys.modules["eel"]
    results = []
    wrote = False
    for call in calls:
        try:
            fn, args = call["fn"], call["args"]
            if not isinstance(fn, str) or not isinstance(args, list) or len(args) > 8:
                raise ValueError("denied")
            clean_args(args)
            if fn in MIRROR_WRITE:
                if not config_ready(gui):
                    results.append({"error": "busy"})
                    continue
                if not all(i >= len(args) or safe_profile(args[i]) for i in MIRROR_NAMES.get(fn, ())):
                    raise ValueError("denied")
                if fn in ("saveProfileSetting", "saveGeneralSetting") and (
                        len(args) != 2 or not isinstance(args[0], str) or sensitive(args[0], args[1])):
                    raise ValueError("denied")
                if fn == "applyMacroProfileChange" and (
                        len(args) != 3 or args[0] not in ("profile", "general") or not isinstance(args[1], str) or
                        sensitive(args[1], args[2])):
                    raise ValueError("denied")
            elif fn in MIRROR_CONTROL:
                if time.time() * 1000 >= msg["expires"] or not access(instance)["controls"]:
                    raise ValueError("denied")
            elif fn not in MIRROR_READ:
                raise ValueError("denied")
            function = eel._exposed_functions.get(fn)
            if not callable(function):
                raise ValueError("missing")
            value = scrub(function(*args))
            if fn == "getRecentLogs":
                value = hide_links(value)
            json.dumps(value, allow_nan=False)
            wrote = wrote or fn in MIRROR_WRITE
            results.append({"value": value})
        except Exception:
            results.append({"error": "denied"})
    if wrote and hasattr(gui, "_eelLoop"):
        gui._eelLoop.run_callback_threadsafe(gui.gevent.spawn, gui.updateGUI)
    events = []
    while MIRROR_EVENTS and len(events) < 100:
        events.append(MIRROR_EVENTS.popleft())
    return {"results": results, "events": events, "state": STATES.get(gui.run.value, "unknown"),
            "editable": config_ready(gui)}


def open_launcher_link(url):
    if sys.platform == "darwin":
        subprocess.check_call(["/usr/bin/open", url])
        return
    if sys.platform == "linux":
        import socket
        data = os.environ.get("XDG_DATA_HOME") or os.path.expanduser("~/.local/share")
        try:
            with socket.socket(socket.AF_UNIX) as launcher:
                launcher.connect(os.path.join(data, "fuzzy-macro-launcher", "launcher.sock"))
                launcher.sendall(url.encode("utf-8"))
            return
        except OSError:
            pass
        subprocess.check_call(["xdg-open", url])
        return
    user = os.environ.get("USERNAME") or getpass.getuser()
    pipe = "\\\\.\\pipe\\FuzzyMacroLauncher-" + user
    try:
        with open(pipe, "wb") as handle:
            handle.write(url.encode("utf-8"))
        return
    except OSError:
        pass
    os.startfile(url)


def execute(gui, msg, seen):
    request = msg["request"]
    now = time.time() * 1000
    if request in seen or not now < msg["expires"] <= now + 30000:
        return False
    seen.append(request)
    if msg["action"] == "close-ready" and not config_ready(gui):
        return False
    if msg["action"] in ("close", "close-ready"):
        path = os.environ.get("FUZZY_RUN_STATE_FILE")
        if not path:
            return False
        folder = Path(path).parent.name
        url = "fuzzylauncher://close?folder=" + urllib.parse.quote(folder, safe="")
        open_launcher_link(url)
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
    import re
    try:
        url = Path("stream_url.txt").read_text().strip()
        if len(url) >= 256:
            return None
        # One name in front of trycloudflare.com, then the end or a path. Checking the whole text keeps out
        # lookalikes such as evil.example\.trycloudflare.com, which browsers and urlparse read differently.
        if re.fullmatch(r"https://[a-z0-9-]+\.trycloudflare\.com(:443)?([/?#][!-\[\]-~]*)?", url, re.IGNORECASE):
            return url
    except (OSError, ValueError):
        pass


def access(instance):
    import re
    defaults = dict(controls=True, stream=True, reports=True, activity=False, shareReports=False, fullConfig=False,
                    viewers=[])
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
        return dict(controls=False, stream=False, reports=False, activity=False, shareReports=False, fullConfig=False,
                    viewers=[])


def recent_rows(gui):
    logs = getattr(gui, "getRecentLogs", lambda: [])()
    return [{key: hide_links(str(row.get(key, "")))[:240] for key in ("title", "desc", "time", "color")}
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
        self.report_path = self.updated = self.totals = None

    def report_summary(self, interactive):
        # Macro uses the saved report's mtime as its revision. Older versions may
        # not expose its path, so fall back to their normal payload builder.
        path = None
        try:
            path = interactive.settingsManager.getUserDataPath("hourly_report_stats.pkl")
            if path == self.report_path:
                try:
                    stamp = os.path.getmtime(path)
                except FileNotFoundError:
                    stamp = 0
                if stamp == self.updated:
                    return self.updated, self.totals
        except (AttributeError, OSError, TypeError):
            pass
        data = interactive.buildReportPayload()
        updated, totals = data.get("updated", 0), summary(data)
        if path is not None and (totals is not None or not updated):
            self.report_path, self.updated, self.totals = path, updated, totals
        else:
            self.report_path = None
        return updated, totals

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
                updated, totals = self.report_summary(interactive)
                history = interactive.listHistory()
                revision = ",".join(str(int(stamp)) for stamp in (
                    updated * 1000,
                    *[next((entry["start"] for entry in history[key]), 0) for key in ("hours", "sessions")]))
                if revision != self.revision:
                    update.update(summary=totals, revision=revision)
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
    info = {"launcher": "0.11.3", "platform": sys.platform, "update": True}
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


def serve(gui, sock, seen, instance=None, instances=None, primary=None):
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
    manager = sys.modules.get("modules.misc.settingsManager")
    details["config"] = bool(primary and hasattr(gui, "isAnyToolRunning") and
                             all(hasattr(manager, key) for key in ("_getMacroProfileStore", "switchProfile",
                                                                   "listProfiles", "loadCurrentProfile", "getProfilesDir")))
    details["tasks"] = bool(primary and tasks_ready(gui, manager))
    details["mirror"] = bool(primary and details["config"] and mirror_ready())
    activity = {}
    offered = {}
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
            if instances is not None and folders(instance.parent) != instances:
                return
            current = task_info(gui) if policy["activity"] else {}
            newer = macro_updates({primary: instance}) if primary else {}
            changed = activity != current or offered != newer
            activity, offered = current, newer
        if changed or result or policy != last_policy or stream != last_stream or previous != state:
            last_policy = policy
            last_stream = stream
            frame = dict(state=state, policy=policy, live=True, stream=stream, details={**details, **activity}, **offered, **result)
            if previous is None and len(json.dumps(dict(frame, **info))) <= 1536:
                frame.update(info)
            sock.send(json.dumps(frame))
            previous, sent, result = state, time.monotonic(), {}
        elif time.monotonic() - sent >= 45:
            sock.send("ping")
            sent = time.monotonic()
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
        if data == "pong":
            continue
        msg = json.loads(data)
        if "watch" in msg:
            if not msg["watch"]:
                updates = None
            elif not updates or not msg.get("ack"):
                updates = LiveUpdates()
        if "config" in msg:
            try:
                payload = configure(gui, manager, msg, instance, primary, seen) if details["config"] else {"error": "denied"}
                reply = json.dumps({"config": msg["config"], "payload": payload})
                if len(reply) > 65536:
                    raise ValueError("Large configuration")
            except Exception:
                reply = json.dumps({"config": msg["config"], "payload": {"error": "failed"}})
            sock.send(reply)
        elif "tasks" in msg:
            try:
                payload = tasks(gui, manager, msg, instance, primary, seen) if details["tasks"] else {"error": "denied"}
                reply = json.dumps({"tasks": msg["tasks"], "payload": payload}, allow_nan=False)
            except Exception:
                reply = json.dumps({"tasks": msg["tasks"], "payload": {"error": "failed"}})
            sock.send(reply)
        elif "mirror" in msg:
            try:
                payload = mirror(gui, msg, instance, primary, seen) if details["mirror"] else {"error": "denied"}
                reply = json.dumps({"mirror": msg["mirror"], "payload": payload}, allow_nan=False)
                if len(reply) > 1500000:
                    raise ValueError("Large reply")
            except Exception:
                reply = json.dumps({"mirror": msg["mirror"], "payload": {"error": "failed"}})
            sock.send(reply)
        elif "report" in msg:
            sock.send(remote_reply(gui, msg, access(instance)))
        elif "request" in msg:
            policy = access(instance)
            allowed = (not primary or msg.get("profile") == primary) and policy["controls"] and (policy["stream"] or not msg["action"].startswith("stream-"))
            result = dict(request=msg["request"], ok=allowed and execute(gui, msg, seen))


@contextmanager
def connection(root, instances, active=None):
    # The server accepts one socket per computer. Competing processes would evict each other.
    with (root / "remote-connection.lock").open("a+b") as lock:
        if not try_lock(lock):
            yield None, None
            return
        sock, profiles = computer_socket(root, instances, active)
        try:
            yield sock, profiles
        finally:
            if sock:
                sock.close()


def reconnect_delay(delay, connected):
    # A successful upgrade may be followed immediately by a disconnect.
    if connected is not None and time.monotonic() - connected >= 60:
        delay = 2
    time.sleep(delay + random.random())
    return min(120, delay * 2)


def worker(path):
    while not hasattr(getattr(sys.modules.get("gui"), "run", None), "value"):
        time.sleep(1)
    gui = sys.modules["gui"]
    seen = deque(maxlen=128)
    delay = 2
    while True:
        connected = None
        try:
            instance = Path(path).parent
            instances = folders(instance.parent)
            with connection(instance.parent, instances, instance) as (sock, profiles):
                if sock:
                    connected = time.monotonic()
                    serve(gui, sock, seen, instance, instances, next(iter(profiles)))
            if not sock:
                time.sleep(2 if profiles is None else 10)
                continue
        except Exception as exc:
            if getattr(exc, "code", None) == 403:
                return
            print("Fuzzy Remote disconnected", type(exc).__name__)
        delay = reconnect_delay(delay, connected)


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


def macro_open(instances):
    for instance in instances:
        try:
            if alive((instance / "remote-macro.pid").read_text().strip()):
                return True
        except (OSError, ValueError):
            continue
    return False


def macro_updates(profiles):
    """What Launcher says about newer Macro versions, by the first 8 characters of each profile ID."""
    try:
        names = {instance.name: device[:8] for device, instance in profiles.items()}
        root = next(iter(profiles.values())).parent
        data = json.loads((root / "remote-updates.json").read_text(encoding="utf-8-sig"))
        found = {"macroUpdates": {names[k]: str(v)[:16] for k, v in data["updates"].items() if k in names}}
        last = data["last"]
        if last.get("folder") in names:
            found["macroUpdate"] = {"id": names[last["folder"]], "state": str(last["state"])[:8],
                                    "version": str(last["version"])[:16]}
        return found
    except (OSError, ValueError, KeyError, TypeError, AttributeError, StopIteration):
        return {}


def closed_frame(profiles, **extra):
    instance = next(iter(profiles.values()))
    frame = dict(state="closed", details=metadata(), policy=access(instance), **extra)
    full = dict(frame, **macro_updates(profiles))
    # The server counts UTF-16 units, and escaping a computer name written in emoji would take six times the room.
    text = json.dumps(full, ensure_ascii=False)
    return text if len(text.encode("utf-16-le")) <= 3072 else json.dumps(frame, ensure_ascii=False)


# An update Launcher was sent but hasn't reported yet: what it last reported, and when to stop waiting for more.
unreported = None


def update_busy(profiles):
    global unreported
    last = macro_updates(profiles).get("macroUpdate")
    # Nothing to read isn't a report. The file can be briefly unreadable while Launcher replaces it.
    if unreported and (last and last != unreported[0] or time.monotonic() > unreported[1]):
        unreported = None
    return bool(unreported) or (last or {}).get("state") == "updating"


def launch_request(msg, profiles, seen):
    global unreported
    instance = profiles.get(msg.get("profile"))
    now = time.time() * 1000
    if (not instance or not access(instance)["controls"] or
            msg.get("action") not in ("launch", "update-launcher", "update-macro") or msg["request"] in seen or
            not now < msg.get("expires", 0) <= now + 30000):
        return False, False
    if macro_open(folders(instance.parent)) or update_busy(profiles):
        return False, True
    seen.append(msg["request"])
    name = json.loads((instance / "instance.json").read_text(encoding="utf-8-sig")).get("name") or instance.name
    url = ("fuzzylauncher://update-launcher" if msg["action"] == "update-launcher"
           else "fuzzylauncher://update-macro?folder=" + urllib.parse.quote(instance.name, safe="")
           if msg["action"] == "update-macro" else "fuzzylauncher://launch?instance=" + urllib.parse.quote(name, safe=""))
    before = macro_updates(profiles).get("macroUpdate")
    open_launcher_link(url)
    if msg["action"] == "update-macro":
        # Launcher usually reports the update within a moment. If it's slower, other requests are told it's busy.
        unreported = before, time.monotonic() + 30
        for _ in range(20):
            update_busy(profiles)
            if not unreported:
                break
            time.sleep(0.1)
    return True, False


def idle_socket(sock, profiles, parent, instances, seen):
    import websocket
    instance = next(iter(profiles.values()))
    sock.settimeout(2)
    last_shown = None
    sent = 0
    received = time.monotonic()
    while alive(parent) and time.monotonic() - received < 100:
        if folders(instance.parent) != instances or macro_open(instances):
            return True
        shown = access(instance), macro_updates(profiles)
        if last_shown != shown:
            sock.send(closed_frame(profiles, **(computer_info(instance) if not sent else {})))
            last_shown = shown
            sent = time.monotonic()
        elif time.monotonic() - sent >= 45:
            sock.send("ping")
            sent = time.monotonic()
        try:
            data = sock.recv()
        except websocket.WebSocketTimeoutException:
            continue
        if not data:
            return False
        received = time.monotonic()
        if data == "pong":
            continue
        msg = json.loads(data)
        if "request" not in msg:
            continue
        ok, busy = launch_request(msg, profiles, seen)
        sock.send(closed_frame(profiles, request=msg["request"], busy=busy, ok=ok))
        if ok and msg["action"] != "update-macro":
            return True


def monitor(root, parent):
    subprocess.check_call([sys.executable, "-s", str(Path(__file__).with_name("install.py"))])
    seen = deque(maxlen=128)
    delay = 2
    while alive(parent):
        handoff = False
        connected = None
        try:
            instances = folders(root)
            if not instances or macro_open(instances):
                time.sleep(2)
                continue
            with connection(root, instances) as (sock, profiles):
                if sock:
                    if macro_open(instances):
                        delay = 2
                        continue
                    connected = time.monotonic()
                    handoff = idle_socket(sock, profiles, parent, instances, seen)
            if handoff:
                delay = 2
                time.sleep(2)
                continue
            if not sock:
                time.sleep(2 if profiles is None else 5)
                continue
        except Exception as exc:
            print("Fuzzy Remote disconnected", type(exc).__name__)
        delay = reconnect_delay(delay, connected)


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
        pair_computer(API, code, name, root, vault())
    except PairingError as error:
        return str(error)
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
    if args.forget:
        store.delete_password(SERVICE, account(args.instance))
    else:
        name = input("Computer name: ").strip() or computer_name()
        pair_computer(LOCAL if args.local else API, getpass.getpass("Pairing code: ").strip(), name, args.instance, store)
        print("Paired. Every instance on this computer now appears on the dashboard.")
