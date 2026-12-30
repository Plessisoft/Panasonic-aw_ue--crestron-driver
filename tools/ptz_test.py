#!/usr/bin/env python3
"""Teste une camera PTZ Panasonic et mesure ses temps de reponse.

  python tools/ptz_test.py --ip 192.168.1.60 --user admin --model AW-UE50 --year 2022

La camera bouge pendant le test, puis revient a sa position.
En RS-422, --ip est l'adresse de l'automate (voir tools/Rs422Tunnel).
Le resultat est ecrit dans results/. Python 3.8+, aucune dependance.
"""
import argparse
import datetime
import getpass
import http.client
import json
import math
import pathlib
import re
import socket
import statistics
import time
import urllib.error
import urllib.parse
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent.parent
PORTS = {"ip": 80, "rs422": 50422}
GAP = 0.04


class Refused(Exception):
    """La camera a repondu ER1, ER2 ou ER3."""


class IpLink:
    def __init__(self, host, port, user, password, timeout=2.0):
        self.root, self.timeout = "http://%s:%d/cgi-bin/" % (host, port), timeout
        handlers = [urllib.request.ProxyHandler({})]
        if user:
            manager = urllib.request.HTTPPasswordMgrWithDefaultRealm()
            manager.add_password(None, self.root, user, password)
            handlers.append(urllib.request.HTTPDigestAuthHandler(manager))    # jamais Basic
        self.opener = urllib.request.build_opener(*handlers)

    def exchange(self, command, camera):
        page = "aw_cam?cmd=" if camera else "aw_ptz?cmd=%23"
        try:
            with self.opener.open(self.root + page + urllib.parse.quote(command, safe=":") + "&res=1", timeout=self.timeout) as reply:
                return reply.read().decode("ascii", "replace").strip("\r\n")
        except (urllib.error.HTTPError, ValueError) as error:
            raise SystemExit("La camera refuse l'acces : %s" % error)
        except http.client.HTTPException as error:
            raise OSError(str(error))

    def subscribe(self, port, enable):
        self.opener.open(self.root + "event?connect=%s&my_port=%d&uid=0"
                         % ("start" if enable else "stop", port), timeout=self.timeout).close()


class SerialLink:
    def __init__(self, host, port, timeout=1.0):
        self.address, self.timeout, self.sock = (host, port), timeout, None

    def exchange(self, command, camera):
        try:
            if not self.sock:
                self.sock = socket.create_connection(self.address, self.timeout)
            self.sock.settimeout(self.timeout)
            self.sock.sendall((("\x02%s\x03" if camera else "#%s\r") % command).encode("ascii"))
            data = b""
            while not data.endswith((b"\r", b"\x03")):
                chunk = self.sock.recv(64)
                if not chunk:
                    raise ConnectionError("tunnel ferme")
                data += chunk
            return re.split("[\r\x02\x03]+", data.decode("ascii", "replace").strip("\r\x02\x03\n"))[-1]
        except OSError:
            if self.sock:
                self.sock.close()
            self.sock = None
            raise


def base_model(name, models):
    """AW-UE40WEJ -> AW-UE40 : couleur (W ou K) et zone de vente ne changent pas les commandes."""
    name = name.upper()
    for item in models:
        if re.fullmatch(re.escape(item["model"]) + "([WK][A-Z0-9]*)?", name):
            return item["model"], item.get("electronic_ptz", False)
    return name, False


class Camera:
    def __init__(self, link):
        self.link, self.times = link, []
        self.electronic = False                  # AW-UE4 et UE5 : zoom et firmware se lisent autrement

    def ask(self, command, camera=False):
        time.sleep(GAP)
        start = time.monotonic()
        reply = self.link.exchange(command, camera)
        self.times.append((time.monotonic() - start) * 1000)
        if re.match(r"[eE][rR][123]:", reply):
            raise Refused(reply[:3].upper())
        return reply

    def position(self):
        reply = self.ask("APC")
        match = re.fullmatch("aPC([0-9A-Fa-f]{4})([0-9A-Fa-f]{4})", reply)
        if not match:
            raise Refused("reponse " + reply)
        return tuple(int(x, 16) for x in match.groups())

    def zoom(self):
        reply = self.ask("AXZ" if self.electronic else "GZ")
        if not re.fullmatch("(gz|axz)[0-9A-Fa-f]{3}", reply):
            raise Refused("reponse " + reply)
        return int(reply[-3:], 16)

    def firmware(self):
        if self.electronic:
            return self.ask("QSV", True).replace("OSV:", "")
        return re.sub("^qSV.", "", self.ask("QSV"))


def outcome(action):
    try:
        return "ok" if action() else "ack"
    except Refused as error:
        return "refused " + str(error)
    except OSError:
        return "no_response"


def until(action, limit):
    """Secondes ecoulees avant que action renvoie True, ou None."""
    start = time.monotonic()
    while time.monotonic() - start < limit:
        try:
            if action():
                return round(time.monotonic() - start, 2)
        except (Refused, OSError):
            pass
    return None


def near(a, b, tolerance=0x20):
    return all(abs(x - y) <= tolerance for x, y in zip(a, b))


def settle(read, limit=30):
    """Attend que la position ne bouge plus. Renvoie (position, instant du dernier mouvement)."""
    last, moved, same, end = read(), time.monotonic(), 0, time.monotonic() + limit
    while same < 4 and time.monotonic() < end:
        time.sleep(0.05)
        current = read()
        if current == last:
            same += 1
        else:
            last, moved, same = current, time.monotonic(), 0
    return last, moved


def test_drive(camera, read, forward, stop, timings, start_key=None, stop_key=None):
    """Mouvement court : verifie qu'il demarre et qu'il s'arrete."""
    origin = read()
    try:
        camera.ask(forward)
        delay = until(lambda: read() != origin, 3)
    finally:
        stop_time = time.monotonic()
        for _ in range(5):                       # ne jamais laisser la camera tourner
            try:
                camera.ask(stop)
                break
            except (OSError, Refused):
                continue
    _, moved = settle(read)
    if delay is None:
        return False
    if start_key:
        timings[start_key] = round(delay * 1000)
    if stop_key:
        timings[stop_key] = max(0, round((moved - stop_time) * 1000))
    return True


def test_goto(camera, origin):
    target = (origin[0] + (0x400 if origin[0] < 0x8000 else -0x400), origin[1])
    camera.ask("APC%04X%04X" % target)
    return near(settle(camera.position)[0], target)


def test_focus_mode(camera):
    original = camera.ask("QAF", True)
    other = "OAF:0" if original == "OAF:1" else "OAF:1"
    try:
        camera.ask(other, True)
        return camera.ask("QAF", True) == other
    finally:
        camera.ask(original, True)


def test_notifications(camera, port, timings):
    """La camera doit signaler d'elle-meme un changement : mode de focus, ou tally sans focus."""
    listener = socket.create_server(("", port))
    listener.settimeout(5)
    if camera.electronic:
        original = camera.ask("DA")
        other = "dA0" if original == "dA1" else "dA1"
    else:
        original = camera.ask("QAF", True)
        other = "OAF:0" if original == "OAF:1" else "OAF:1"

    def write(state):
        camera.ask(state.upper(), not camera.electronic)
    try:
        camera.link.subscribe(port, True)
        start = time.monotonic()
        write(other)
        while time.monotonic() - start < 5:
            client, _ = listener.accept()
            with client:
                client.settimeout(1)
                if other.encode() in client.recv(1024):
                    timings["notification_ms"] = round((time.monotonic() - start) * 1000)
                    return True
        return False
    finally:
        camera.link.subscribe(port, False)      # avant de fermer le port
        listener.close()
        write(original)


def test_tally(camera):
    original = camera.ask("DA")
    if original not in ("dA0", "dA1"):
        raise Refused("reponse " + original)
    other = "DA0" if original == "dA1" else "DA1"
    try:
        camera.ask(other)
        return camera.ask("DA") == "d" + other[1:]
    finally:
        camera.ask("D" + original[1:])


def test_preset_name(camera, number):
    code = "%02d" % (number - 1)
    original = camera.ask("QSJ:35:" + code, True)[10:].strip()
    try:
        camera.ask("OSJ:35:%s:%-15s" % (code, "TEST 1"), True)
        return camera.ask("QSJ:35:" + code, True)[10:].strip() == "TEST 1"
    finally:
        camera.ask("OSJ:35:%s:%-15s" % (code, original) if original else "OSJ:36:" + code, True)


def test_tracking(camera, commands):
    original = camera.ask("QSL:B6", True)

    def start():
        camera.ask("OSL:B6:1", True)
        begin = until(lambda: camera.ask("OSL:BC:1", True) is not None, 5)
        return begin is not None and until(lambda: camera.ask("QSL:BB", True)[-1] in "12", 5) is not None
    try:
        commands["Tracking start"] = outcome(start)
        commands["Tracking stop"] = outcome(lambda: camera.ask("OSL:BC:0", True) is not None
                                            and until(lambda: camera.ask("QSL:BB", True)[-1] == "0", 5) is not None)
    finally:
        camera.ask(original, True)


def test_framing(camera):
    """Cadrage automatique : quelqu'un doit etre devant la camera."""
    originals = [camera.ask("QSM:98", True), camera.ask("QSM:99", True)]
    try:
        camera.ask("OSM:98:1", True)
        until(lambda: camera.ask("OSM:99:1", True) is not None, 5)
        return until(lambda: camera.ask("QSM:9A", True)[-1] != "0", 10) is not None
    finally:
        camera.ask(originals[1], True)
        camera.ask(originals[0], True)


def test_presets(camera, number, commands, timings):
    code, origin = "%02d" % (number - 1), camera.position()
    commands["Preset save"] = outcome(lambda: camera.ask("M" + code) == "s" + code)
    if commands["Preset save"] != "ok":
        return
    away = (origin[0] + (0x1000 if origin[0] < 0x8000 else -0x1000), origin[1])
    camera.ask("APC%04X%04X" % away)
    settle(camera.position)
    start, box = time.monotonic(), {}

    def recall():
        camera.ask("R" + code)
        until(lambda: camera.position() != away, 3)
        position, box["end"] = settle(camera.position)
        return near(position, origin)
    commands["Preset recall"] = outcome(recall)
    if commands["Preset recall"] == "ok":
        timings["preset_recall_s"] = round(box["end"] - start, 1)


def test_power(camera, commands, timings):
    commands["Standby"] = outcome(lambda: camera.ask("O0") is None)
    timings["power_off_s"] = until(lambda: camera.ask("O") == "p0", 60)
    commands["Standby"] = "ok" if timings["power_off_s"] is not None else commands["Standby"]
    time.sleep(3)
    start = time.monotonic()
    commands["Power On"] = outcome(lambda: camera.ask("O1") is None)
    timings["power_on_s"] = until(lambda: camera.ask("O") == "p1", 120)
    commands["Power On"] = "ok" if timings["power_on_s"] is not None else commands["Power On"]
    # Prete : accepte un ordre de position (ER2 tant qu'elle demarre)
    ready = until(lambda: camera.ask("APC%04X%04X" % camera.position()).startswith("aPC"), 120)
    timings["power_on_to_ready_s"] = None if ready is None else round(time.monotonic() - start, 1)


def run(args):
    if args.connection == "ip":
        link = IpLink(args.ip, args.port, args.user, args.password)
    else:
        link = SerialLink(args.ip, args.port)
    camera, commands, timings = Camera(link), {}, {}
    models = json.loads((ROOT / "models.json").read_text(encoding="utf-8"))
    model, camera.electronic = base_model(args.model, models)
    if camera.electronic and args.connection != "ip":
        raise SystemExit("%s se pilote en IP uniquement." % model)
    if camera.ask("O") != "p1":
        raise SystemExit("La camera doit etre allumee avant le test.")
    commands["Power status"] = "ok"

    detected = firmware = None
    try:
        detected = camera.ask("QID", True).replace("OID:", "")
        commands["Model"] = "ok"
        firmware = args.firmware or camera.firmware()
    except Refused as error:
        commands.setdefault("Model", "refused " + str(error))

    origin, wide = camera.position(), camera.zoom()
    commands["Position status"] = "ok"
    if camera.electronic:                        # recadrage : sans zoom, l'image ne peut pas se deplacer
        camera.ask("AXZAAA")
        settle(camera.zoom)
        origin = camera.position()
    direction = "PTS7050" if origin[0] < 0x8000 else "PTS3050"
    commands["Pan/Tilt"] = outcome(lambda: test_drive(
        camera, camera.position, direction, "PTS5050", timings, "move_start_ms", "move_stop_ms"))
    commands["Position absolute"] = outcome(lambda: test_goto(camera, origin))
    camera.ask("APC%04X%04X" % origin)
    settle(camera.position)

    zoom = camera.zoom()
    commands["Zoom"] = outcome(lambda: test_drive(
        camera, camera.zoom, "Z75" if zoom < 0xAAA else "Z25", "Z50", timings))
    outcome(lambda: camera.ask("AXZ%03X" % zoom))
    commands["Zoom position"] = outcome(lambda: abs(settle(camera.zoom)[0] - zoom) <= 8)

    if not camera.electronic:
        commands["Auto focus"] = outcome(lambda: test_focus_mode(camera))
    if args.connection == "ip":
        commands["Notifications"] = outcome(lambda: test_notifications(camera, args.notify_port, timings))
    commands["Tally"] = outcome(lambda: test_tally(camera))
    timings["response_ms"] = round(statistics.median(camera.times))
    if not camera.electronic:
        commands["Tracking status"] = outcome(lambda: camera.ask("QSL:B6", True).startswith("OSL:B6:"))
    if args.tracking and commands.get("Tracking status") == "ok":
        test_tracking(camera, commands)
    if args.tracking and any(m["model"] == model and m.get("framing") for m in models):
        commands["Group framing"] = outcome(lambda: test_framing(camera))
        camera.ask("AXZAAA")
        settle(camera.zoom)
        camera.ask("APC%04X%04X" % origin)
        settle(camera.position)
    if args.preset:
        if not camera.electronic:
            commands["Preset name"] = outcome(lambda: test_preset_name(camera, args.preset))
        test_presets(camera, args.preset, commands, timings)
    if args.power:
        test_power(camera, commands, timings)
    outcome(lambda: camera.ask("APC%04X%04X" % origin))
    if camera.electronic:
        settle(camera.position)
        outcome(lambda: camera.ask("AXZ%03X" % wide))

    return {"model": model, "reference": args.model.upper(), "detected_model": detected, "year": args.year,
            "connection": args.connection, "firmware": firmware,
            "date": datetime.date.today().isoformat(), "timings": timings, "commands": commands}


def main():
    parser = argparse.ArgumentParser(description="Test d'une camera PTZ Panasonic")
    parser.add_argument("--ip", required=True, help="camera, ou automate si RS-422")
    parser.add_argument("--connection", choices=sorted(PORTS), default="ip")
    parser.add_argument("--port", type=int, help="defaut : 80 en IP, 50422 en RS-422")
    parser.add_argument("--user", help="compte de la camera ; le mot de passe est demande")
    parser.add_argument("--model", required=True, help="ex. AW-UE50 ou AW-UE40WEJ")
    parser.add_argument("--year", type=int, required=True, help="annee de sortie du modele")
    parser.add_argument("--firmware", help="lu sur la camera si absent")
    parser.add_argument("--preset", type=int, choices=range(1, 101), metavar="1-100",
                        help="teste les presets en ECRASANT ce numero")
    parser.add_argument("--notify-port", type=int, default=31004, help="port du PC, a ouvrir dans son pare-feu")
    parser.add_argument("--tracking", action="store_true", help="active le suivi ou le cadrage automatique : se placer devant la camera")
    parser.add_argument("--power", action="store_true", help="met en veille puis rallume")
    parser.add_argument("--output", type=pathlib.Path, default=ROOT / "results")
    args = parser.parse_args()
    args.port = args.port or PORTS[args.connection]
    args.password = getpass.getpass("Mot de passe : ") if args.user else None

    try:
        result = run(args)
    except (OSError, Refused) as error:
        raise SystemExit("Echec du test : %s" % error)
    name = "_".join((result["model"], result["firmware"] or "firmware-inconnu", result["connection"], result["date"]))
    path = args.output / (re.sub(r"[^A-Za-z0-9._-]+", "-", name) + ".json")
    path.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps(result, indent=2, ensure_ascii=False))
    print("\nEnregistre :", path)
    ready = result["timings"].get("power_on_to_ready_s")
    if ready:
        print("A mettre dans models.json : \"power_on_s\": %d, puis lancer build_drivers.py" % (math.ceil(ready) + 3))


if __name__ == "__main__":
    main()
