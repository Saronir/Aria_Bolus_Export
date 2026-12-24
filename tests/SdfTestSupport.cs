// Headless test shim only. List-based storage has no WPF dispatcher / Freezable costs.
// Never include this file in an ESAPI project.
using System;
using System.Collections.Generic;
#if HEADLESS
namespace System.Windows.Media
{
    public sealed class Int32Collection : List<int>
    {
        public Int32Collection() {}
        public Int32Collection(int capacity) : base(capacity) {}
        public Int32Collection(IEnumerable<int> values) : base(values) {}
    }
}
namespace System.Windows.Media.Media3D
{
    public sealed class Point3DCollection : List<Point3D>
    {
        public Point3DCollection() {}
        public Point3DCollection(int capacity) : base(capacity) {}
        public Point3DCollection(IEnumerable<Point3D> values) : base(values) {}
    }
    public struct Point3D : IEquatable<Point3D>
    {
        public double X, Y, Z;
        public Point3D(double x, double y, double z) { X=x; Y=y; Z=z; }
        public static Vector3D operator -(Point3D a, Point3D b) { return new Vector3D(a.X-b.X,a.Y-b.Y,a.Z-b.Z); }
        public static Point3D operator +(Point3D a, Vector3D b) { return new Point3D(a.X+b.X,a.Y+b.Y,a.Z+b.Z); }
        public static Point3D operator -(Point3D a, Vector3D b) { return new Point3D(a.X-b.X,a.Y-b.Y,a.Z-b.Z); }
        public static bool operator ==(Point3D a, Point3D b) { return a.X==b.X && a.Y==b.Y && a.Z==b.Z; }
        public static bool operator !=(Point3D a, Point3D b) { return !(a==b); }
        public bool Equals(Point3D other) { return X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z); }
        public override bool Equals(object obj) { return obj is Point3D && Equals((Point3D)obj); }
        public override int GetHashCode() { return X.GetHashCode() ^ Y.GetHashCode() ^ Z.GetHashCode(); }
    }
    public struct Vector3D
    {
        public double X, Y, Z;
        public Vector3D(double x, double y, double z) { X=x; Y=y; Z=z; }
        public double LengthSquared { get { return X*X+Y*Y+Z*Z; } }
        public double Length { get { return Math.Sqrt(LengthSquared); } }
        public void Normalize()
        {
            this /= Math.Max(Math.Abs(X),Math.Max(Math.Abs(Y),Math.Abs(Z)));
            this /= Length;
        }
        public static double DotProduct(Vector3D a, Vector3D b) { return a.X*b.X+a.Y*b.Y+a.Z*b.Z; }
        public static Vector3D CrossProduct(Vector3D a, Vector3D b)
        { return new Vector3D(a.Y*b.Z-a.Z*b.Y, a.Z*b.X-a.X*b.Z, a.X*b.Y-a.Y*b.X); }
        public static Vector3D operator +(Vector3D a, Vector3D b) { return new Vector3D(a.X+b.X,a.Y+b.Y,a.Z+b.Z); }
        public static Vector3D operator -(Vector3D a, Vector3D b) { return new Vector3D(a.X-b.X,a.Y-b.Y,a.Z-b.Z); }
        public static Vector3D operator -(Vector3D a) { return new Vector3D(-a.X,-a.Y,-a.Z); }
        public static Vector3D operator *(Vector3D a, double b) { return new Vector3D(a.X*b,a.Y*b,a.Z*b); }
        public static Vector3D operator *(double b, Vector3D a) { return a*b; }
        public static Vector3D operator /(Vector3D a, double b) { return a*(1.0/b); }
    }
}
#endif

namespace VMS.TPS.Common.Model.API
{
    public sealed class Structure
    {
        public bool HasSegment { get { throw new NotSupportedException(); } }
        public ABE.IMesh MeshGeometry { get { throw new NotSupportedException(); } }
    }
}
