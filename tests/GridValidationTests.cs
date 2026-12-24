using System;
using ABE;

internal static class GridValidationTests
{
    private static void Reject(Action check, string message)
    {
        try { check(); }
        catch (InvalidOperationException ex) when (ex.Message.Contains(message)) { return; }
        throw new Exception("Missing validation failure " + message);
    }

    public static void Run()
    {
        const int nx = 129, ny = 67, nz = 23;
        var values = new float[nx*ny*nz];
        for (int i = 0; i < values.Length; ++i) values[i] = float.MaxValue;
        Reject(() => SmoothedDistanceField.CheckInput(values), "No interior");
        values[values.Length - 1] = -float.MaxValue;
        SmoothedDistanceField.CheckInput(values);
        foreach (float v in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            values[65536] = v;
            Reject(() => SmoothedDistanceField.CheckInput(values), "Non-finite SDF sample");
        }

        Action filtered = () => SmoothedDistanceField.CheckFiltered(values, nx, ny, nz, 0.5);
        Reject(filtered, "Non-finite smoothed");
        values[0] = 0.5f;
        Reject(filtered, "boundary"); // First in traversal order wins.
        values[65536] = values[0] = values[values.Length - 1] = float.MaxValue;
        var b = SmoothedDistanceField.CheckFiltered(values, nx, ny, nz, 0.5);
        if (b.X0 != nx || b.Y0 != ny || b.Z0 != nz || b.X1 != -1 || b.Y1 != -1 || b.Z1 != -1)
            throw new Exception("Empty crop changed.");

        values[12 + nx * (56 + ny * 2)] = 0.5f;
        values[75 + nx * (30 + ny * 13)] = 0;
        values[42 + nx * (4 + ny * 19)] = -float.MaxValue;
        b = SmoothedDistanceField.CheckFiltered(values, nx, ny, nz, 0.5);
        if (b.X0 != 12 || b.X1 != 75 || b.Y0 != 4 || b.Y1 != 56 || b.Z0 != 2 || b.Z1 != 19)
            throw new Exception("Parallel bounds changed.");
        int mid = values.Length/2;
        foreach (int offset in new[] { nx/2, nx*(ny/2), nx*ny*(nz/2) })
        foreach (int index in new[] { mid - offset, mid + offset })
        {
            values[index] = 0.5f;
            Reject(filtered, "boundary");
            values[index] = float.MaxValue;
        }
        Console.WriteLine("Grid validation, boundary failures and crop bounds passed.");
    }
}
