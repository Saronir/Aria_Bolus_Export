#!/usr/bin/env python3
"""Time STL export on one fixed reconstruction. Use a new output folder."""
import argparse
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

from run_sdf_benchmark import compile_project, TESTS


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--geometry", type=Path,
                        default=TESTS.parent / "packages/geometry3Sharp.1.0.324/lib/net45/geometry3Sharp.dll")
    parser.add_argument("--baseline", type=Path, help="compile this Phase 7 checkout's ASCII exporter")
    parser.add_argument("--stl", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--rounds", type=int, default=7)
    parser.add_argument("--dotnet8", action="store_true")
    parser.add_argument("--serial-repair", action="store_true")
    args = parser.parse_args()
    if not args.geometry.is_file() or not args.stl.is_file() or args.rounds < 1 or args.out.exists():
        parser.error("Supply an existing DLL and STL, a new output directory and a positive round count.")
    root = TESTS.parent
    with tempfile.TemporaryDirectory(prefix="sdf-export-") as tmp:
        folder = Path(tmp).resolve()
        dll = folder / "geometry3Sharp.dll"
        shutil.copyfile(args.geometry, dll)
        cfg = ET.parse(root / "param_config.xml")
        cfg.find("export_path").text = str(folder)
        cfg.find("smoothing_method").text = "SDF"
        if args.serial_repair:
            cfg.find("sdf_mc_serial_repair").text = "true"
        cfg.write(folder / "param_config.xml", encoding="utf-8", xml_declaration=True)
        command = compile_project(root, dll, folder / "ExportBenchmark.exe", testing=False,
                                  dotnet8=args.dotnet8, export_benchmark=True, ascii_baseline=args.baseline)
        args.out.mkdir(parents=True)
        with (args.out / "timings.csv").open("wb") as output:
            subprocess.run([*command, args.stl.resolve(), args.out.resolve(), str(args.rounds)],
                           stdout=output, check=True)
        print("Wrote timings and geometry to", args.out, file=sys.stderr)


if __name__ == "__main__":
    main()
