"""python -m unittest discover tests   (aucune camera necessaire)"""
import argparse
import datetime
import hashlib
import http.server
import json
import pathlib
import re
import shutil
import socket
import sys
import tempfile
import threading
import time
import unittest
import urllib.parse

ROOT = pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
import build_drivers  # noqa: E402
import build_table  # noqa: E402
import ptz_test  # noqa: E402


class FakeCamera:
    """Camera simulee : vitesses, positions, presets, demarrage de 1,5 s, tally refuse."""

    def __init__(self):
        self.lock, self.log = threading.Lock(), []
        self.pan, self.zoom, self.focus, self.on, self.boot = 0x7000, 0x600, "1", True, 0
        self.goal, self.speed, self.zoom_speed, self.last = None, 0, 0, time.monotonic()
        self.presets, self.recalled = {}, "00"
        self.names, self.mode, self.tracking, self.mode_since = {"99": "Porte"}, "0", "0", 0
        self.old_firmware, self.notify_port = False, None
        self.electronic, self.tally = "", "0"
        self.framing = {"98": "0", "99": "0"}

    def advance(self):
        now = time.monotonic()
        elapsed, self.last = now - self.last, now
        if self.goal is not None:
            step = 0x4000 * elapsed
            gap = self.goal - self.pan
            self.pan = self.goal if abs(gap) <= step else self.pan + (step if gap > 0 else -step)
            if self.pan == self.goal:
                self.goal = None
        self.pan += self.speed * 200 * elapsed
        self.zoom = min(0xFFF, max(0x555, self.zoom + self.zoom_speed * 20 * elapsed))

    def push(self, message):
        if self.notify_port:
            body = ("\r\n%s\r\n" % message).encode()
            with socket.create_connection(("127.0.0.1", self.notify_port)) as link:
                link.sendall(bytes(22) + (len(body) + 8).to_bytes(2, "big") + bytes(4) + body + bytes(24))

    def reply(self, command, camera):
        with self.lock:
            self.log.append(command)
            self.advance()
            return self.answer(command, camera)

    def answer_ue4(self, c, camera):
        """Ce que les AW-UE4 et UE5 font autrement, d'apres leur specification. None : comme les autres."""
        if camera:
            if self.electronic == "AW-UE5" and c[1:4] == "SM:":
                if c[0] == "O" and c[4:6] in self.framing:
                    self.framing[c[4:6]] = c[7]
                    return c
                if c == "QSM:9A":
                    return "OSM:9A:" + ("1" if self.framing == {"98": "1", "99": "1"} else "0")
                if c == "QSM:9B":
                    return "OSM:9B:0C"
                if c[4:6] in self.framing:
                    return "OSM:%s:%s" % (c[4:6], self.framing[c[4:6]])
            return {"QID": "OID:" + self.electronic, "QSV": "OSV:V01.05"}.get(c, "ER1:" + c[:3])
        if c in ("GZ", "QSV") or re.match("F[0-9]|UPVS", c):
            return "eR1:" + c
        if c == "AXZ":
            return "axz%03X" % round(self.zoom)
        if re.fullmatch("DA[01]?", c) and self.on and time.monotonic() >= self.boot:
            if len(c) == 3:
                self.tally = c[2]
                self.push("dA" + self.tally)
            return "dA" + self.tally
        if c.startswith(("PTS", "APC")) and len(c) > 3 and self.on and self.zoom <= 0x555:
            return "p" + c[1:] if c[0] == "P" else "a" + c[1:]       # rien a deplacer en grand angle
        return None

    def answer(self, c, camera):
        special = self.answer_ue4(c, camera) if self.electronic else None
        if special:
            return special
        if camera:
            if c == "QID":
                return "OID:AW-UE50"
            if c.startswith(("OSL", "QSL")) and self.old_firmware:
                return "ER1:" + c[:6]
            if c.startswith("OSJ:35:"):
                self.names[c[7:9]] = c[10:].strip()
                return c
            if c.startswith("OSJ:36:"):
                self.names.pop(c[7:9], None)
                return c
            if c.startswith("QSJ:35:"):
                return "OSJ:35:%s:%-15s" % (c[7:9], self.names.get(c[7:9], ""))
            if c.startswith("OSL:B6:"):
                if c[7] == "1" and self.mode == "0":
                    self.mode_since = time.monotonic()
                self.mode, self.tracking = c[7], self.tracking if c[7] == "1" else "0"
            if c in ("OSL:B6:0", "OSL:B6:1", "QSL:B6"):
                return "OSL:B6:" + self.mode
            if c.startswith("OSL:BC:"):          # occupee pendant la premiere seconde
                if self.mode == "0" or time.monotonic() - self.mode_since < 1:
                    return "ER2:OSL"
                self.tracking = c[7]
                return c
            if c == "QSL:BB":
                return "OSL:BB:" + self.tracking
            if c.startswith("OAF:"):
                self.focus = c[4:]
                self.push(c)
            return "OAF:" + self.focus if c in ("QAF",) or c.startswith("OAF") else "ER1:" + c
        if c == "O":
            return "p0" if not self.on else "p3" if time.monotonic() < self.boot else "p1"
        if c in ("O0", "O1"):
            if c == "O1" and not self.on:
                self.boot = time.monotonic() + 1.5
            self.on = c == "O1"
            return "p" + c[1]
        if c == "QSV":
            return "qSV3V01.00L.002"
        if c == "APC":
            return "aPC%04X8000" % round(self.pan)
        if c == "GZ":
            return "gz%03X" % round(self.zoom)
        if c == "S":
            return "s" + self.recalled
        if not self.on or time.monotonic() < self.boot:
            return "eR2:" + c[:3]
        if c.startswith("PTS"):
            self.speed, self.goal = int(c[3:5]) - 50, None
            return "p" + c[1:]
        if c.startswith("APC"):
            self.goal = int(c[3:7], 16)
            return "a" + c[1:]
        if c.startswith("AXZ"):
            self.zoom = int(c[3:], 16)
            return "a" + c[1:].lower()
        if re.fullmatch("Z[0-9]{2}", c):
            self.zoom_speed = int(c[1:]) - 50
            return "zS" + c[1:]
        if re.fullmatch("M[0-9]{2}", c):
            self.presets[c[1:]] = self.pan
            return "s" + c[1:]
        if re.fullmatch("R[0-9]{2}", c):
            self.goal, self.recalled = self.presets.get(c[1:], self.pan), c[1:]
            return "s" + c[1:]
        return "eR1:" + c


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        server, header = self.server, self.headers.get("Authorization", "")
        if server.password:
            field = dict(re.findall(r'(\w+)="?([^",]+)"?', header))
            md5 = lambda text: hashlib.md5(text.encode()).hexdigest()  # noqa: E731
            secret = md5("admin:cam:" + server.password)
            parts = [secret, field.get("nonce", "")]
            if "qop" in field:
                parts += [field.get("nc", ""), field.get("cnonce", ""), field["qop"]]
            expected = md5(":".join(parts + [md5("GET:" + field.get("uri", ""))]))
            if not header.startswith("Digest") or field.get("response") != expected:
                self.send_response(401)
                self.send_header("WWW-Authenticate", 'Digest realm="cam", nonce="abc123", qop="auth"')
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
        page, _, query = self.path.partition("?")
        if page.endswith("/event"):
            values = urllib.parse.parse_qs(query)
            server.camera.notify_port = int(values["my_port"][0]) if values["connect"] == ["start"] else None
            server.events.append((self.client_address[0], urllib.parse.parse_qs(query)))
            self.send_response(204)
            self.end_headers()
            return
        command = urllib.parse.unquote(re.search("cmd=([^&]*)", query).group(1)).lstrip("#")
        body = server.camera.reply(command, page.endswith("aw_cam")).encode()
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


def serve(password="secret"):
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    server.camera, server.password, server.events = FakeCamera(), password, []
    threading.Thread(target=server.serve_forever, daemon=True).start()
    return server


def free_port():
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


class ToolsTest(unittest.TestCase):
    def setUp(self):
        self.server = serve()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)

    def run_test(self, **changes):
        values = dict(connection="ip", ip="127.0.0.1", port=self.server.server_address[1], user="admin",
                      password="secret", model="aw-ue50", year=2022, firmware=None, preset=100, power=True, tracking=True,
                      notify_port=free_port())
        values.update(changes)
        return ptz_test.run(argparse.Namespace(**values))

    def test_measures_and_returns_home(self):
        result = self.run_test()
        for name in ("Pan/Tilt", "Position absolute", "Zoom", "Zoom position", "Auto focus", "Notifications",
                     "Preset save", "Preset recall", "Preset name", "Tracking start", "Tracking stop", "Power On", "Standby", "Model"):
            self.assertEqual("ok", result["commands"][name], name)
        self.assertEqual("refused ER1", result["commands"]["Tally"])
        self.assertEqual("V01.00L.002", result["firmware"])
        self.assertAlmostEqual(1.5, result["timings"]["power_on_s"], delta=0.4)
        time.sleep(0.3)
        self.server.camera.reply("O", False)
        self.assertAlmostEqual(0x7000, self.server.camera.pan, delta=0x20)
        self.assertEqual(0, self.server.camera.speed)
        self.assertEqual({"99": "Porte"}, self.server.camera.names)
        self.assertEqual("0", self.server.camera.mode)
        self.assertNotIn("secret", json.dumps(result))

    def test_presets_untouched_by_default(self):
        self.run_test(preset=None, power=False)
        self.assertEqual({}, self.server.camera.presets)

    def test_firmware_without_tracking(self):
        self.server.camera.old_firmware = True
        result = self.run_test(preset=None, power=False)
        self.assertEqual("refused ER1", result["commands"]["Tracking status"])
        self.assertNotIn("Tracking start", result["commands"])

    def test_electronic_camera(self):
        fake = self.server.camera
        fake.electronic, fake.pan, fake.zoom = "AW-UE4", 0x8000, 0x555
        result = self.run_test(model="aw-ue4wg")
        self.assertEqual(("AW-UE4", "AW-UE4WG", "V01.05"),
                         (result["model"], result["reference"], result["firmware"]))
        for name in ("Pan/Tilt", "Position absolute", "Zoom", "Zoom position", "Notifications", "Tally",
                     "Preset save", "Preset recall", "Power On", "Standby"):
            self.assertEqual("ok", result["commands"][name], name)
        for name in ("Auto focus", "Tracking status", "Preset name"):
            self.assertNotIn(name, result["commands"])
        self.assertEqual((0x555, "0"), (round(fake.zoom), fake.tally))
        self.assertAlmostEqual(0x8000, fake.pan, delta=0x20)
        with self.assertRaises(SystemExit):
            self.run_test(model="AW-UE4", connection="rs422")

    def test_framing(self):
        fake = self.server.camera
        fake.electronic, fake.pan, fake.zoom = "AW-UE5", 0x8000, 0x555
        result = self.run_test(model="AW-UE5WG", power=False)
        self.assertEqual(("AW-UE5", "ok", "ok"), (result["model"], result["commands"]["Group framing"],
                                                  result["commands"]["Preset recall"]))
        self.assertEqual(({"98": "0", "99": "0"}, 0x555), (fake.framing, round(fake.zoom)))
        self.assertAlmostEqual(0x8000, fake.pan, delta=0x20)

    def test_references(self):
        models = json.loads((ROOT / "models.json").read_text(encoding="utf-8"))
        for name, expected in (("AW-UE40WEJ", "AW-UE40"), ("aw-ue4w", "AW-UE4"), ("AW-UE5WG", "AW-UE5"), ("AW-UE50", "AW-UE50"),
                               ("AW-UE150K", "AW-UE150"), ("AW-HE40", "AW-HE40")):
            self.assertEqual(expected, ptz_test.base_model(name, models)[0])

    def test_wrong_password(self):
        with self.assertRaises(SystemExit):
            self.run_test(password="bad")

    def test_table(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            (root / "results").mkdir()
            shutil.copy(ROOT / "models.json", root)
            self.assertIn("Aucune caméra testée", build_table.build(root))
            (root / "results/a.json").write_text(json.dumps(self.run_test(preset=None, power=False)))
            page = build_table.build(root)
        self.assertIn("| AW-UE50 | IP | 2022 | V01.00L.002 |", page)
        self.assertIn("| Tally | ❌ ER1 |", page)
        self.assertIn("| AW-UE50 | 2022 | %s | à tester |" % datetime.date.today().isoformat(), page)

    def test_committed_drivers_are_current(self):
        models = json.loads((ROOT / "models.json").read_text(encoding="utf-8"))
        folder = ROOT / "drivers"
        committed = {p.relative_to(folder).as_posix(): p.read_text(encoding="utf-8")
                     for p in folder.rglob("*") if p.suffix in (".cs", ".csproj")
                     and not {"bin", "obj"} & set(p.parts)}
        self.assertEqual(build_drivers.generate(models), committed)

    def test_committed_table_is_current(self):
        self.assertEqual(build_table.build(), (ROOT / "COMPATIBILITY.md").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
