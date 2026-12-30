#!/usr/bin/env python3
"""Genere un driver par modele de models.json, avec ses temps et fonctions en dur.

  python tools/build_drivers.py

Pour ajouter une camera ou corriger un temps : modifier models.json et relancer.
"""
import json
import pathlib
import re
import shutil

ROOT = pathlib.Path(__file__).resolve().parent.parent

PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <!-- Genere par tools/build_drivers.py -->
  <PropertyGroup>
    <TargetFramework>net472</TargetFramework>
    <LangVersion>7.3</LangVersion>
    <RootNamespace>PanasonicPtz.Drivers</RootNamespace>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\\..\\src\\PanasonicPtz\\PanasonicPtz.csproj" />
  </ItemGroup>
</Project>
"""

SOURCE = """// Genere par tools/build_drivers.py a partir de models.json. Ne pas modifier a la main.
using System;

namespace PanasonicPtz.Drivers
{
    /// <summary>
    /// Panasonic %(model)s.
    /// Specification : %(specification)s
    /// </summary>
    public sealed class %(cls)s : PanasonicCamera
    {
        public const int CommandGapMs = %(gap)d;
        public const int PowerOnSeconds = %(power_on)d;
        public const bool HasPresetNames = %(names)s;
        public const bool HasTracking = %(tracking)s;
        public const bool IsElectronic = %(electronic)s;
        public const bool HasFraming = %(framing)s;

        public %(cls)s(ICameraLink link, Action<string> log = null)
            : base(new CameraModel("%(model)s", CommandGapMs, PowerOnSeconds, HasPresetNames, HasTracking, IsElectronic, HasFraming), link, log)
        {
        }
    }
}
"""


def class_name(model):
    return "".join(part.capitalize() for part in model.split("-")) + "Camera"


def generate(models):
    """Renvoie {chemin relatif : contenu}."""
    files = {}
    for item in models:
        model = item["model"]
        if not re.fullmatch(r"[A-Z0-9]+(-[A-Z0-9]+)*", model):
            raise ValueError("nom de modele invalide : " + model)
        folder, name = "Panasonic_" + model, class_name(model)
        files["%s/%s.csproj" % (folder, folder)] = PROJECT
        files["%s/%s.cs" % (folder, name)] = SOURCE % {
            "model": model, "cls": name, "specification": item["specification"],
            "gap": item["command_gap_ms"], "power_on": item["power_on_s"],
            "names": str(item["preset_names"]).lower(), "tracking": str(item["tracking"]).lower(),
            "electronic": str(item.get("electronic_ptz", False)).lower(),
            "framing": str(item.get("framing", False)).lower()}
    return files


def main():
    models = json.loads((ROOT / "models.json").read_text(encoding="utf-8"))
    files = generate(models)
    target = ROOT / "drivers"
    shutil.rmtree(target, ignore_errors=True)        # dossier entierement genere
    for path, content in files.items():
        (target / path).parent.mkdir(parents=True, exist_ok=True)
        (target / path).write_text(content, encoding="utf-8")
    print("%d drivers generes" % len(models))


if __name__ == "__main__":
    main()
