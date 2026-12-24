#!/usr/bin/env python3
"""Build and exercise the SDF path with Mono or a Visual Studio Developer Prompt."""
import argparse
from contextlib import ExitStack
import filecmp
import json
import math
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

TESTS = Path(__file__).resolve().parent
WINDOWS = os.name == "nt"


def insert_before(code, marker, statement):
    if code.count(marker) != 1:
        raise ValueError(f"Could not locate a unique grid verification point at {marker}")
    return code.replace(marker, statement + "\n            " + marker)


def compile_project(root, dll, exe, testing, stages=False, fallback=False, serial_g3=False, verify_grid=False,
                    dotnet8=False, verify_export=False, export_benchmark=False, ascii_baseline=None):
    # Use the compile list from each checkout and the same benchmark for both.
    project = ET.parse(root / "Aria_Bolus_Export.csproj")
    skipped = {"Script.cs", "Properties/AssemblyInfo.cs", "STL_Exporter.cs", "SdfStlExport.cs"}
    includes = [e.get("Include").replace("\\", "/") for e in project.findall(
        ".//{http://schemas.microsoft.com/developer/msbuild/2003}Compile")]
    files = [root / name for name in includes if name not in skipped]
    # Use the same timer precision in both temporary builds. Older reports
    # round per-attempt seconds to milliseconds, which hides fast operations.
    source = root / "SDF_Reconstruction.cs"
    copy = exe.with_suffix(".cs")
    code = source.read_text(encoding="utf-8-sig")
    for key in ("generationSeconds", "conversionSeconds", "preparationSeconds", "sdfSeconds",
                "filterSeconds", "fieldSeconds", "meshSeconds", "finalSeconds"):
        for precision in ("F2", "F3"):
            code = code.replace("{" + key + ":" + precision + "}", "{" + key + ":F7}")
    if serial_g3:
        # Separate geometry oracle only. Keep ordinary Phase 3 timings untouched.
        token = "new MarchingCubes { Implicit=field, Bounds=field.Bounds(), CubeSize=cube, IsoValue=iso }"
        if code.count(token) != 1:
            raise ValueError("Could not isolate the Phase 3 reference extractor.")
        code = code.replace(token, token[:-2] + ", ParallelCompute=false }")
    if verify_grid:
        # Instrument temporary copies only. Take the raw snapshot before the
        # in-place filter and the final mesh after any winding correction.
        code = insert_before(code, "return best;", "SdfGridCapture.Mesh(best);")
        field = root / "SmoothedDistanceField.cs"
        instrumented = exe.with_suffix(".field.cs")
        body = insert_before(field.read_text(encoding="utf-8-sig"), "CheckInput(data);",
                             "SdfGridCapture.Raw(data, nx, ny, nz, sdf.GridOrigin, sdf.CellSize);")
        body = insert_before(body, "SampleBounds crop = CheckFiltered(", "SdfGridCapture.Filtered(data);")
        instrumented.write_text(body, encoding="utf-8-sig")
        files[files.index(field)] = instrumented
        files.append(TESTS / "SdfGridCapture.cs")
    copy.write_text(code, encoding="utf-8-sig")
    files[files.index(source)] = copy
    files.extend([TESTS / "SdfTestSupport.cs", TESTS / "SdfBenchmark.cs",
                  TESTS / "MediumBolus.cs"])
    flags = ["-nologo", "-optimize+", "-platform:x64", "-r:System.Xml.Linq.dll"]
    if verify_export:
        flags.append("-define:SDF_CHECK_EXPORT")
        files.append(root / "STL_Exporter.cs")
    if export_benchmark or (testing and (root / "SdfStlExport.cs").is_file()):
        files.extend([root / "STL_Exporter.cs", root / "SdfStlExport.cs"])
        if export_benchmark:
            files.append(TESTS / "ExportBenchmark.cs")
            flags.append("-main:ExportBenchmark")
            if ascii_baseline:
                # Put only the earlier writer in its own namespace. It consumes
                # the exact same in-memory IMesh object as the new writer.
                previous = (ascii_baseline / "STL_Exporter.cs").read_text(encoding="utf-8-sig")
                if previous.count("namespace ABE") != 1:
                    raise ValueError("Expected the Phase 7 ASCII exporter.")
                legacy = exe.with_suffix(".ascii.cs")
                legacy.write_text(previous.replace("namespace ABE", "namespace ABE.Legacy"), encoding="utf-8-sig")
                files.append(legacy)
                flags.append("-define:ASCII_BASELINE")
        else:
            files.append(TESTS / "StlExportTests.cs")
            flags.append("-define:STL_EXPORT_TESTS")
    if stages:
        files.append(TESTS / "SdfStageBenchmark.cs")
        flags.append("-define:SDF_STAGES")
    if fallback:
        files.extend([TESTS / "FallbackBenchmark.cs", TESTS / "FallbackField.cs"])
        flags.append("-define:SDF_FALLBACK")
    if testing:
        files.extend(TESTS / name for name in ("FallbackTests.cs", "FinalMeshTests.cs", "FallbackField.cs",
                     "SdfGridTests.cs", "GridValidationTests.cs", "MarchingCubesTests.cs", "CorrespondenceTests.cs",
                     "HybridSmoothingTests.cs", "MeshRefinerTests.cs", "MeshPreparationTests.cs", "FieldVolumeEstimatorTests.cs"))
        flags.extend(["-main:SdfBenchmark", "-define:SDF_TESTS"])
    if WINDOWS:
        flags.extend(["-langversion:7.3", "-codepage:65001"])
        base = Path(os.environ.get("ProgramFiles(x86)", os.environ["ProgramFiles"]))
        refs = base / "Reference Assemblies/Microsoft/Framework/.NETFramework/v4.8"
        flags.extend(f"-r:{refs / lib}" for lib in ("WindowsBase.dll", "PresentationCore.dll"))
    else:
        flags.extend(["-langversion:latest", "-define:HEADLESS"])
    subprocess.run(["csc" if WINDOWS else "mcs", *flags, f"-r:{dll}", f"-out:{exe}", *files],
                   check=True, stdout=sys.stderr)
    if dotnet8:
        # Same headless assembly and geometry library for both builds.
        # Disable tiered JIT to keep code generation stable across rounds.
        runtime = {"tfm": "net8.0", "framework": {"name": "Microsoft.NETCore.App", "version": "8.0.0"},
                   "configProperties": {"System.Runtime.TieredCompilation": False}}
        exe.with_suffix(".runtimeconfig.json").write_text(json.dumps({"runtimeOptions": runtime}))
        return ["dotnet", exe]
    return [exe] if WINDOWS else ["mono", exe]


def compare_grids(folder, capture, label, verify_export=False):
    # Every capture has a unique filename. Compare bytes directly, including
    # the sign of zero, face order and vertex IDs unused by any face.
    def compare(stage):
        a, b = [folder / f"{build}.exe.{capture}.{stage}" for build in ("baseline", "candidate")]
        if not filecmp.cmp(a, b, shallow=False):
            raise RuntimeError(f"{label}: {stage} changed")
        size = a.stat().st_size
        header = a.read_bytes() if stage == "lattice" else None
        a.unlink()
        b.unlink()
        return header if header is not None else size

    x, y, z, ox, oy, oz, h = struct.unpack("<iii4d", compare("lattice"))
    count = x * y * z
    if count <= 0 or compare("raw") != count * 4 or compare("filtered") != count * 4:
        raise RuntimeError(f"{label}: incomplete grid capture")
    vertices, indices = compare("vertices"), compare("indices")
    if not vertices or vertices % 24 or not indices or indices % 12:
        raise RuntimeError(f"{label}: incomplete mesh capture")
    suffix = ""
    if verify_export:
        size = compare("stl")
        if not size:
            raise RuntimeError(f"{label}: empty STL")
        suffix = f", {size:,} ASCII STL bytes"
    print(f"{label} byte-identical {x}x{y}x{z} origin ({ox}, {oy}, {oz}) spacing {h} mm, "
          f"{count:,} raw and {count:,} filtered samples, {vertices//24:,} vertices, "
          f"{indices//4:,} ordered triangle indices{suffix}", flush=True)


def benchmark(commands, rounds, surfaces, suite, verify_folder=None, verify_export=False):
    # Keep both CLR processes warm. Only one runs at a time. Alternate which
    # build leads each round to limit bias from changes in CPU availability.
    with ExitStack() as stack:
        workers = {}
        try:
            for label, command in commands.items():
                dest = str(surfaces / label) if surfaces else ""
                workers[label] = stack.enter_context(subprocess.Popen(
                    [*command, str(rounds), dest, suite], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                    text=True, encoding="utf-8"))
            headers = {p.stdout.readline().lstrip("\ufeff").strip() for p in workers.values()}
            if len(headers) != 1 or "" in headers:
                raise RuntimeError("Missing or inconsistent benchmark header")
            if not verify_folder:
                print("build," + headers.pop(), flush=True)
            fixtures = ("reference", "dense4", "large8") if suite == "standard" else (suite,)
            for r in range(rounds + 1):
                results = set()
                for label in (reversed(list(workers)) if r % 2 == 0 else workers):
                    p = workers[label]
                    p.stdin.write("go\n")
                    p.stdin.flush()
                    for _ in fixtures:
                        row = p.stdout.readline().strip()
                        if not row:
                            raise RuntimeError(f"{label} stopped during round {r}")
                        if suite in ("mixed", "coincident"):
                            results.add(tuple(row.split(",")[9:]))
                        if r and not verify_folder:
                            print(label + "," + row, flush=True)
                if verify_folder:
                    for i, fixture in enumerate(fixtures):
                        compare_grids(verify_folder, r * len(fixtures) + i, f"{fixture} round {r}", verify_export)
                if results and len(workers) == 2:
                    if len(results) != 1:
                        raise RuntimeError(f"Stage outputs changed at round {r}: {results}")
                    filecmp.clear_cache()
                    checks = ["filtered.f32", "band.f32"]
                    if r == 0:
                        checks.append("raw.f32")
                    for name in checks:
                        if not filecmp.cmp(surfaces/"baseline"/name, surfaces/"candidate"/name, shallow=False):
                            raise RuntimeError(f"{name} changed at round {r}")
            for p in workers.values():
                if p.wait():
                    raise RuntimeError("Benchmark process failed")
        finally:
            for p in workers.values():
                if p.poll() is None:
                    p.terminate()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--project", type=Path, default=TESTS.parent)
    parser.add_argument("--geometry", type=Path, help="geometry3Sharp.dll (net45, 1.0.324)")
    parser.add_argument("--baseline", type=Path, help="also compile this checkout and alternate builds")
    parser.add_argument("--dotnet8", action="store_true", help="run both headless Linux builds on .NET 8")
    parser.add_argument("--phase7-only", choices=("cap2", "cap3", "cap4", "schedule", "mc"),
                        help="isolate one change in a temporary copy of the Phase 6 baseline")
    suite = parser.add_mutually_exclusive_group()
    suite.add_argument("--stl", type=Path, help="reconstruct one local ASCII or binary STL in mm")
    suite.add_argument("--medium", action="store_const", dest="fixture", const="medium",
                       help="reconstruct the 4496-face synthetic slab only")
    suite.add_argument("--near-node", action="store_const", dest="fixture", const="near_node",
                       help="reconstruct the slab with a one-ppm Y stretch")
    suite.add_argument("--box", action="store_const", dest="fixture", const="box",
                       help="thin box with a stable near-node extraction")
    suite.add_argument("--tilted", action="store_const", dest="fixture", const="tilted",
                       help="reconstruct the slab with a position-dependent tilt")
    suite.add_argument("--fallback", action="store_const", dest="fixture", const="fallback",
                       help="extract a controlled field that triggers repair in Phase 3")
    suite.add_argument("--stages", choices=("mixed", "coincident"), nargs="?", const="mixed",
                       help="isolate filter, predictor and mesh operations with mixed or exact-only seams")
    parser.add_argument("--serial-reference", action="store_true",
                        help="use serial g3 in the temporary baseline only, for exact comparisons")
    parser.add_argument("--serial-repair", action="store_true",
                        help="enable deterministic indexed repair in the temporary XML")
    parser.add_argument("--raw-grid", type=Path, help="save the --stages input for the separate SIMD test")
    suite.add_argument("--test", action="store_true", help="run regression tests instead of timing")
    parser.add_argument("--verify-grid", action="store_true",
                        help="compare raw and filtered grids and final indexed mesh byte for byte "
                             "against --baseline instead of timing (one repeat plus warm-up by default)")
    parser.add_argument("--verify-export", action="store_true",
                        help="add a byte comparison of exported ASCII STL to --verify-grid")
    parser.add_argument("--repeats", type=int)
    parser.add_argument("--cube", type=float, help="override only the temporary XML cube size in mm")
    parser.add_argument("--surfaces", type=Path, help="new folder for every measured surface")
    options = parser.parse_args()
    if options.dotnet8 and (WINDOWS or not shutil.which("dotnet")):
        parser.error("--dotnet8 requires the Linux headless harness and dotnet on PATH")
    if options.phase7_only and (not options.baseline or options.test or options.stages):
        parser.error("--phase7-only requires --baseline and a reconstruction comparison")
    if options.verify_export and not options.verify_grid:
        parser.error("--verify-export requires --verify-grid")
    if options.verify_grid and (not options.baseline or options.stages or options.test or
                                options.fixture == "fallback" or options.surfaces):
        parser.error("--verify-grid needs --baseline and a reconstruction fixture without --surfaces")
    if options.repeats is None:
        options.repeats = 1 if options.verify_grid else 6
    if options.cube is not None and (not math.isfinite(options.cube) or options.cube <= 0):
        parser.error("--cube must be finite and positive")
    if options.repeats < 1:
        parser.error("--repeats must be positive")
    if options.test and (options.baseline or options.surfaces):
        parser.error("--test runs on the selected project alone")
    if options.stages and (options.cube or options.surfaces):
        parser.error("--stages uses a fixed 0.50 mm grid and internal output checks")
    if options.serial_reference and not options.baseline:
        parser.error("--serial-reference requires a baseline")
    if options.fixture == "fallback" and options.cube is not None:
        parser.error("--fallback uses a fixed 0.50 mm cube size")
    if options.raw_grid and (not options.stages or options.raw_grid.exists()):
        parser.error("--raw-grid needs --stages and a new file path")
    root = options.project.resolve()
    dll = options.geometry or root / "packages/geometry3Sharp.1.0.324/lib/net45/geometry3Sharp.dll"
    fixture = root / "tests/hybrid_benchmark_output/reference.stl"
    if options.stl:
        options.fixture = "local_stl"
        fixture = options.stl.resolve()
        if not fixture.is_file():
            parser.error("Missing local STL")
    if not dll.is_file():
        parser.error(f"Need {dll}")
    if not (options.stages or options.fixture) and not fixture.is_file():
        parser.error(f"Need {fixture}")
    if not shutil.which("csc" if WINDOWS else "mcs") or (not WINDOWS and not shutil.which("mono")):
        parser.error("Use a Visual Studio Developer Prompt with .NET Framework 4.8 or install Mono with mcs.")
    with tempfile.TemporaryDirectory(prefix="sdf-benchmark-") as tmp:
        folder = Path(tmp).resolve()
        library = folder / "geometry3Sharp.dll"
        shutil.copyfile(dll, library)
        config = ET.parse(root / "param_config.xml")
        config.find("export_path").text = str(folder)
        config.find("smoothing_method").text = "SDF"
        if options.serial_repair:
            node = config.find("sdf_mc_serial_repair")
            if node is None:
                node = ET.SubElement(config.getroot(), "sdf_mc_serial_repair")
            node.text = "true"
        if options.cube is not None:
            config.find("sdf_cube_size").text = str(options.cube)
        config.write(folder / "param_config.xml", encoding="utf-8", xml_declaration=True)
        projects = {"candidate": root}
        if options.baseline:
            projects["baseline"] = options.baseline.resolve()
        if options.phase7_only:
            from phase7_variants import isolated_project
            projects["candidate"] = isolated_project(projects["baseline"], root, folder / "experiment",
                                                       options.phase7_only)
        commands = {}
        for label, src in projects.items():
            exe = folder / (label + ".exe")
            command = compile_project(src, library, exe, options.test, options.stages, options.fixture == "fallback",
                                      options.serial_reference and label == "baseline", options.verify_grid,
                                      options.dotnet8, options.verify_export)
            commands[label] = [*command, fixture]
        if options.test:
            return subprocess.run([*commands["candidate"], "test"]).returncode
        if options.serial_reference:
            print("Geometry reference only: baseline g3 uses serial traversal.", file=sys.stderr)
        if options.surfaces:
            options.surfaces.mkdir(parents=True, exist_ok=False)
        suite = options.stages or options.fixture or "standard"
        benchmark(commands, options.repeats, folder if options.stages else options.surfaces, suite,
                  folder if options.verify_grid else None, options.verify_export)
        if options.raw_grid:
            shutil.copyfile(folder / "candidate/raw.f32", options.raw_grid)


if __name__ == "__main__":
    raise SystemExit(main())
