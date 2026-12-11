using System;

namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>
    /// 3x3 rotation matrix helpers (row-major, stored as double[9] = [m00,m01,m02, m10,...]) and
    /// conversions to/from the OpenAxis rotation-vector convention (axis * angle, radians) used by
    /// <c>camera.pose.r</c>.
    ///
    /// A matrix here maps a column vector: v' = M * v.
    /// </summary>
    internal static class Rot
    {
        public static readonly double[] Identity = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };

        /// <summary>Builds a rotation matrix from its three column axes (right, up, back).</summary>
        public static double[] FromColumns(Vec3 c0, Vec3 c1, Vec3 c2) => new[]
        {
            c0.X, c1.X, c2.X,
            c0.Y, c1.Y, c2.Y,
            c0.Z, c1.Z, c2.Z,
        };

        public static Vec3 Column(double[] m, int c) => new Vec3(m[c], m[3 + c], m[6 + c]);

        public static Vec3 Mul(double[] m, Vec3 v) => new Vec3(
            m[0] * v.X + m[1] * v.Y + m[2] * v.Z,
            m[3] * v.X + m[4] * v.Y + m[5] * v.Z,
            m[6] * v.X + m[7] * v.Y + m[8] * v.Z);

        public static double[] Mul(double[] a, double[] b)
        {
            var r = new double[9];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 3; k++) s += a[i * 3 + k] * b[k * 3 + j];
                    r[i * 3 + j] = s;
                }
            return r;
        }

        public static double[] Transpose(double[] m) => new[]
        {
            m[0], m[3], m[6],
            m[1], m[4], m[7],
            m[2], m[5], m[8],
        };

        /// <summary>Rodrigues: rotation vector (axis*angle) -> rotation matrix.</summary>
        public static double[] FromRotationVector(Vec3 rv)
        {
            double theta = rv.Length;
            if (theta < 1e-12) return (double[])Identity.Clone();
            Vec3 k = rv * (1.0 / theta);
            double c = Math.Cos(theta), s = Math.Sin(theta), t = 1 - c;
            double x = k.X, y = k.Y, z = k.Z;
            return new[]
            {
                t * x * x + c,     t * x * y - s * z, t * x * z + s * y,
                t * x * y + s * z, t * y * y + c,     t * y * z - s * x,
                t * x * z - s * y, t * y * z + s * x, t * z * z + c,
            };
        }

        /// <summary>Rotation matrix -> rotation vector (axis*angle). Inverse of Rodrigues.</summary>
        public static Vec3 ToRotationVector(double[] m)
        {
            double trace = m[0] + m[4] + m[8];
            double cos = (trace - 1) * 0.5;
            cos = Math.Max(-1.0, Math.Min(1.0, cos));
            double theta = Math.Acos(cos);

            if (theta < 1e-9)
                return new Vec3(0, 0, 0);

            if (Math.PI - theta < 1e-6)
            {
                // Near 180 deg: axis from the largest diagonal term for numerical stability.
                int i = 0;
                if (m[4] > m[0]) i = 1;
                if (m[8] > m[i * 3 + i]) i = 2;
                int j = (i + 1) % 3, k = (i + 2) % 3;
                double r = Math.Sqrt(Math.Max(0, m[i * 3 + i] - m[j * 3 + j] - m[k * 3 + k] + 1));
                double[] axis = new double[3];
                axis[i] = r * 0.5;
                if (r > 1e-9)
                {
                    axis[j] = (m[j * 3 + i] + m[i * 3 + j]) / (2 * r);
                    axis[k] = (m[k * 3 + i] + m[i * 3 + k]) / (2 * r);
                }
                var a = new Vec3(axis[0], axis[1], axis[2]).Normalized();
                return a * theta;
            }

            double sin2 = 2 * Math.Sin(theta);
            var axisv = new Vec3(
                (m[7] - m[5]) / sin2,
                (m[2] - m[6]) / sin2,
                (m[3] - m[1]) / sin2);
            return axisv * theta;
        }

        /// <summary>Re-orthonormalizes a possibly-drifted rotation matrix (Gram-Schmidt on columns).</summary>
        public static double[] Orthonormalize(double[] m)
        {
            Vec3 c0 = Column(m, 0).Normalized();
            Vec3 c1 = Column(m, 1);
            c1 = (c1 - c0 * c0.Dot(c1)).Normalized();
            Vec3 c2 = c0.Cross(c1);
            return FromColumns(c0, c1, c2);
        }
    }
}
