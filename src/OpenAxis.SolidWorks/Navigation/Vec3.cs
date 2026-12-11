using System;

namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>Small immutable 3-vector with the handful of ops the pose math needs.</summary>
    internal readonly struct Vec3
    {
        public readonly double X, Y, Z;
        public Vec3(double x, double y, double z) { X = x; Y = y; Z = z; }

        public static Vec3 FromArray(double[] a) => new Vec3(a[0], a[1], a[2]);
        public double[] ToArray() => new[] { X, Y, Z };

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(Vec3 a, double s) => new Vec3(a.X * s, a.Y * s, a.Z * s);

        public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;
        public Vec3 Cross(Vec3 b) => new Vec3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public double Length => Math.Sqrt(Dot(this));
        public Vec3 Normalized()
        {
            double l = Length;
            return l > 1e-12 ? this * (1.0 / l) : new Vec3(0, 0, 0);
        }
    }
}
