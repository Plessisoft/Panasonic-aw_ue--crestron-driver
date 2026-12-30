#!/usr/bin/env python3
"""Genere COMPATIBILITY.md a partir de models.json et de results/*.json."""
import json
import pathlib
import statistics

ROOT = pathlib.Path(__file__).resolve().parent.parent
COMMANDS = ["Power status", "Power On", "Standby", "Model", "Position status", "Pan/Tilt",
            "Position absolute", "Zoom", "Zoom position", "Auto focus", "Notifications", "Tally",
            "Preset save", "Preset recall", "Preset name", "Tracking status", "Tracking start", "Tracking stop", "Group framing"]
CONNECTIONS = {"ip": "IP", "rs422": "RS-422"}
TIMINGS = [("response_ms", "Réponse (ms)"), ("notification_ms", "Notification (ms)"), ("move_start_ms", "Départ mouvement (ms)"),
           ("move_stop_ms", "Arrêt (ms)"), ("preset_recall_s", "Rappel preset (s)"),
           ("power_off_s", "Veille (s)"), ("power_on_s", "Allumage (s)"),
           ("power_on_to_ready_s", "Allumage → prête (s)")]


def cell(value):
    return "—" if value is None else str(value).replace("|", "\\|").replace("\n", " ")


def mark(value):
    if value is None:
        return "—"
    if value.startswith("refused"):
        return "❌ " + value[8:]
    return {"ok": "✅", "ack": "🟡", "no_response": "⚠️"}[value]


def table(headers, rows):
    lines = ["| " + " | ".join(headers) + " |", "|" + "---|" * len(headers)]
    return "\n".join(lines + ["| " + " | ".join(row) + " |" for row in rows])


def build(root=ROOT):
    models = json.loads((root / "models.json").read_text(encoding="utf-8"))
    results = [json.loads(p.read_text(encoding="utf-8")) for p in sorted((root / "results").glob("*.json"))]
    results.sort(key=lambda r: (r["model"], list(CONNECTIONS).index(r["connection"]), r["date"], r["firmware"] or ""))
    tested = {r["model"] for r in results}

    out = ["# Suivi des modèles testés", "",
           "> Fichier généré par `python tools/build_table.py`. Ne pas le modifier à la main.", "",
           "**%d test(s), %d modèle(s) testé(s).**" % (len(results), len(tested)), "",
           "## Temps mesurés", ""]
    if results:
        out.append(table(["Modèle", "Connexion", "Année", "Firmware", "Testé le"] + [t[1] for t in TIMINGS],
                         [[r["model"], CONNECTIONS[r["connection"]], cell(r["year"]), cell(r["firmware"]), r["date"]]
                          + [cell(r["timings"].get(k)) for k, _ in TIMINGS]
                          for r in results]))
    else:
        out.append("Aucune caméra testée pour l'instant.")

    out += ["", "## Commandes testées", "",
            "✅ confirmée en relecture · 🟡 acceptée, non confirmée · ❌ refusée (code) · ⚠️ sans réponse · — non testée", ""]
    if results:
        out.append(table(["Commande"] + ["%s<br>%s<br>%s" % (r["model"], CONNECTIONS[r["connection"]], cell(r["firmware"])) for r in results],
                         [[c] + [mark(r["commands"].get(c)) for r in results] for c in COMMANDS]))
    else:
        out.append("Aucune commande testée pour l'instant.")

    out += ["", "## Moyenne par année et par connexion", ""]
    rows = []
    for year in sorted({r["year"] for r in results if r["year"]}):
        for connection, label in CONNECTIONS.items():
            group = [r for r in results if (r["year"], r["connection"]) == (year, connection)]
            if not group:
                continue
            row = [str(year), label, str(len(group))]
            for key, _ in TIMINGS:
                values = [r["timings"][key] for r in group if r["timings"].get(key) is not None]
                row.append(str(round(statistics.mean(values), 1)) if values else "—")
            rows.append(row)
    out.append(table(["Année", "Connexion", "Tests"] + [t[1] for t in TIMINGS], rows) if rows
               else "Disponible dès le premier test. Permettra de comparer les générations de caméras.")

    out += ["", "## Avancement par modèle et par connexion", "",
            "Date du dernier test, « à tester », ou — si la caméra n'a pas cette connexion.", ""]
    last = {}
    for r in results:
        key = (r["model"], r["connection"])
        last[key] = max(r["date"], last.get(key, ""))
    known = {m["model"] for m in models}
    models = models + [{"model": m, "year": None} for m in sorted(tested - known)]
    years = {r["model"]: r["year"] for r in results}
    out.append(table(["Modèle", "Année"] + list(CONNECTIONS.values()),
                     [[m["model"], cell(m["year"] or years.get(m["model"]))]
                      + ["—" if c == "rs422" and m.get("electronic_ptz") else last.get((m["model"], c), "à tester")
                         for c in CONNECTIONS] for m in models]))
    out.append("")
    return "\n".join(out)


if __name__ == "__main__":
    (ROOT / "COMPATIBILITY.md").write_text(build(), encoding="utf-8")
    print("COMPATIBILITY.md mis a jour")
