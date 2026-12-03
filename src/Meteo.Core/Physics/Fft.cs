namespace Meteo.Core.Physics;

/// <summary>In-place radix-2 complex FFT (1D and 2D, sizes = powers of two).</summary>
public static class Fft
{
    /// <summary>Transforms <paramref name="n"/> values at re/im[offset + k·stride]; inverse includes the 1/n scaling.</summary>
    public static void Transform(double[] re, double[] im, int offset, int stride, int n, bool inverse)
    {
        // bit reversal
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                int a = offset + i * stride, b = offset + j * stride;
                (re[a], re[b]) = (re[b], re[a]);
                (im[a], im[b]) = (im[b], im[a]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = 2 * Math.PI / len * (inverse ? 1 : -1);
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = offset + (i + k) * stride, b = offset + (i + k + len / 2) * stride;
                    double xr = re[b] * cr - im[b] * ci, xi = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - xr; im[b] = im[a] - xi;
                    re[a] += xr; im[a] += xi;
                    double t = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = t;
                }
            }
        }
        if (inverse)
            for (int k = 0; k < n; k++) { re[offset + k * stride] /= n; im[offset + k * stride] /= n; }
    }

    /// <summary>2D transform of an nx × ny array stored row by row (index = j·nx + i).</summary>
    public static void Transform2D(double[] re, double[] im, int nx, int ny, bool inverse)
    {
        if ((nx & (nx - 1)) != 0 || (ny & (ny - 1)) != 0) throw new ArgumentException("Sizes must be powers of two.");
        for (int j = 0; j < ny; j++) Transform(re, im, j * nx, 1, nx, inverse);
        for (int i = 0; i < nx; i++) Transform(re, im, i, nx, ny, inverse);
    }

    public static int NextPow2(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }
}
