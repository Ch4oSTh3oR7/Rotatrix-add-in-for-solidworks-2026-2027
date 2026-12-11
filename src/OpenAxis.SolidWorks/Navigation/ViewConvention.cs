namespace OpenAxis.SolidWorks.Navigation
{
    /// <summary>
    /// Single source of truth for how SOLIDWORKS' <c>Orientation3</c> maps to a model→view
    /// rotation. Used by both <see cref="SwCameraController"/> (orbit apply) and
    /// <see cref="PivotResolver"/> (view-center pivot) so they always agree.
    ///
    /// The default (<see cref="Default"/> = 4) treats <c>Orientation3</c> as the transpose of the
    /// documented "model→view" matrix — validated live against SOLIDWORKS 3DEXPERIENCE R2026x,
    /// where the documented composition orbits about the wrong frame. Should a different SOLIDWORKS
    /// build need another convention, override it without rebuilding by writing a number (0–7) to
    /// <c>%APPDATA%\OpenAxis\convention.txt</c>: bit 2 (≥4) transposes; bits 0–1 add a 180° view
    /// flip about X/Y/Z (1/2/3).
    /// </summary>
    internal static class ViewConvention
    {
        public const int Default = 4;

        private static readonly double[] I3    = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
        private static readonly double[] Rx180 = { 1, 0, 0, 0, -1, 0, 0, 0, -1 };
        private static readonly double[] Ry180 = { -1, 0, 0, 0, 1, 0, 0, 0, -1 };
        private static readonly double[] Rz180 = { -1, 0, 0, 0, -1, 0, 0, 0, 1 };

        public static int Read()
        {
            try
            {
                string p = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "OpenAxis", "convention.txt");
                if (System.IO.File.Exists(p) && int.TryParse(System.IO.File.ReadAllText(p).Trim(), out int c))
                    return c;
            }
            catch { }
            return Default;
        }

        private static double[] Flip(int conv)
        {
            switch (conv & 3) { case 1: return Rx180; case 2: return Ry180; case 3: return Rz180; default: return I3; }
        }

        private static bool UseTranspose(int conv) => conv >= 4;

        /// <summary>model→view rotation derived from Orientation3 under the active convention.</summary>
        public static double[] ViewRot(double[] ori, int conv) =>
            Rot.Mul(Flip(conv), UseTranspose(conv) ? Rot.Transpose(ori) : ori);

        /// <summary>Inverse: the Orientation3 to store, given a model→view rotation.</summary>
        public static double[] OriFromView(double[] vr, int conv)
        {
            var b = Rot.Mul(Flip(conv), vr);
            return UseTranspose(conv) ? Rot.Transpose(b) : b;
        }
    }
}
