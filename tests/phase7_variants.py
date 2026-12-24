"""Isolate one Phase 7 change in a temporary tree. No product build switches."""
import shutil


def between(code, start, stop):
    if code.count(start) != 1 or code.count(stop) != 1:
        raise ValueError(f"Expected Phase 6 and 7 sources near {start!r} and {stop!r}")
    return code[code.index(start):code.index(stop)]


def isolated_project(old, new, out, variant):
    out.mkdir()
    for f in old.glob("*.cs"):
        shutil.copyfile(f, out / f.name)
    # Isolated trials reference the source files that existed in Phase 6.
    shutil.copyfile(old / "Aria_Bolus_Export.csproj", out / "Aria_Bolus_Export.csproj")
    if variant == "mc":
        for name in ("FastMarchingCubes.cs", "AlignedExtractionField.cs"):
            shutil.copyfile(new / name, out / name)
        return out

    grid = out / "SdfDistanceGrid.cs"
    code = grid.read_text(encoding="utf-8-sig")
    updated = (new / grid.name).read_text(encoding="utf-8-sig")
    if variant == "schedule":
        # Reuse the actual production scheduler and keep the Phase 6 kernel.
        start = "            int active = 0;"
        end = "        private void FillPlane("
        code = code.replace(between(code, start, end), between(updated, "            result.setupTicks =", end))
        code = code.replace("private int peakSlices;", "private int peakSlices, workerCount;")
        code = code.replace("bins[z / SlabDepth]", "bins[z / slab]").replace(
            "            const int slab = 16;", "").replace(
            "        private int peakSlices,", "        private const int slab = 16;\n        private int peakSlices,")
    elif variant in ("cap2", "cap3", "cap4"):
        token = "Parallel.For(0, nz, ()"
        if code.count(token) != 1:
            raise ValueError("Missing Phase 6 slice loop")
        code = code.replace(token, "Parallel.For(0, nz, new ParallelOptions { MaxDegreeOfParallelism = "
                            + variant[-1] + " }, ()")
    else:
        raise ValueError(variant)
    grid.write_text(code, encoding="utf-8")
    return out
