# Seven-tap Gaussian SIMD experiment

This stand-alone .NET 8 project measures the incremental benefit of vectorizing the
optimized Gaussian filter on the synthetic medium slab. The .NET Framework 4.8
ESAPI project has no dependency on this project or on a vector library. Its
compiler removes the unimplemented partial method and uses the scalar loop.

Run from the repository root with the regular benchmark prerequisites and
the .NET 8 SDK. Use a new output path for the raw grid.

```sh
python tests/run_sdf_benchmark.py --stages --repeats 1 --raw-grid medium.f32
dotnet build tests/simd/GaussianSimd.csproj -c Release
dotnet tests/simd/bin/Release/net8.0/GaussianSimd.dll medium.f32 12 > simd-rerun.csv
```

The first command writes a little-endian 370 × 140 × 259 float32 array in X-major
order. Supply `--geometry` to that command if geometry3Sharp is outside the
package directory. The experiment exits on systems without hardware acceleration.

Both paths run on the same runtime with tiered compilation disabled, the same
active intervals and clamping, and a standard deviation of one voxel. The SIMD
path widens each block of floats into two vectors of doubles, accumulates the
seven taps in the same order and rounds back to float once per axis. Scalar
code handles short tails.

The timer covers all three passes, including scratch allocation. Input copies
and byte comparisons run outside the timer. Two unreported warm-up pairs
precede alternating timed pairs. Every output must match all 13,416,200 samples
of the first scalar result bit for bit. The scalar timing includes the branch
that disables vectorization in this experiment. Compare the two paths within
this process. This ratio does not predict an ESAPI or whole-reconstruction gain.
