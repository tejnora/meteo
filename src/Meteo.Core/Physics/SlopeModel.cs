using Meteo.Core.Geo;
using Meteo.Core.Model;

namespace Meteo.Core.Physics;

/// <summary>
/// Ridge (slope) lift on the 200 m terrain of <see cref="SlopeTerrain"/> from the ICON-D2 wind and stability of the slope
/// window (<see cref="SlopeSite"/>):
/// <list type="number">
/// <item>Dynamic lift: linear theory of flow over terrain (Smith 1980) with the mean wind and Brunt–Väisälä frequency of
/// the window: ŵ(k, l, ζ) = i σ ĥ e^{i m ζ}, σ = U k + V l, m² = (N²/σ² − 1)(k² + l²) – the evanescent branch decays
/// with height, the propagating one gives lee waves. Evaluated terrain-following (ζ = height above the ground) and scaled
/// by the local wind speed of the slice.</item>
/// <item>Sun on the slopes: heat flux of each 200 m slope (sun incidence on its own normal) drives an upslope (anabatic)
/// flow. On the windward face it adds to the flow across the ridge, on the lee face it blows against the wind and weakens
/// it – and helps to break the laminar flow up.</item>
/// <item>Thermals: the more the convective velocity W* exceeds the wind across the ridge, the more the laminar slope
/// lift is replaced by (irregular) thermals; above the thermal top there are none.</item>
/// </list>
/// The constants are first estimates, to be calibrated by experience on the ridge.
/// </summary>
public sealed class SlopeModel
{
    // ---- constants (calibration) ----
    /// <summary>Anabatic speed u = C·(g/T · H/(ρ c_p) · L)^(1/3), slope length L (m), limit (m/s).</summary>
    public const double AnabaticC = 0.7, AnabaticLength = 400, AnabaticMax = 2.5;
    /// <summary>Weight of the anabatic flow of the windward / lee face in the effective flow across the ridge.</summary>
    public const double WindwardGain = 1.0, LeeLoss = 1.5;
    /// <summary>W*/U⊥ where the thermals start to disturb the laminar flow and where they replace it.</summary>
    public const double DisruptStart = 0.3, DisruptFull = 1.0;
    /// <summary>Climb in thermals relative to W* (air, not glider).</summary>
    public const double ThermalClimb = 0.6;
    /// <summary>Height scale (m) of the near-ground anabatic layer.</summary>
    public const double AnabaticDepth = 150;
    /// <summary>Minimum height above the terrain for the ideal track (m) and its maximum distance from the crest (m).</summary>
    public const double TrackClearance = 50, TrackMaxOffset = 3000;
    /// <summary>
    /// Ideal track as a path: offsets tried every 50 m, at most 100 m sideways between sections 250 m apart (~22°),
    /// costs (m/s of lift) per 100 m of shift, per km away from the crest and for a break in the track.
    /// </summary>
    public const double TrackOffsetStep = 50, TrackMaxShift = 100, TrackShiftCost = 0.05, TrackCrestCost = 0.05, TrackRestartCost = 2;
    /// <summary>Weakest lift that still carries a glider (m/s).</summary>
    public const double TrackMinLift = 0.5;
    /// <summary>Terrain-following levels of the linear solution (m above ground).</summary>
    public const int ZetaStep = 50, ZetaTop = 900;

    private const double G = 9.81, Cp = 1005;

    private readonly SlopeTerrain _t;
    private readonly int _nx, _ny;                  // padded FFT size
    private readonly double[] _hRe, _hIm;           // terrain spectrum
    private readonly float[] _sinSlope, _nE, _nN, _nU;
    private readonly int[] _section;                // nearest cross-section of a cell (-1 = off the ridge)
    private readonly float[] _offset;               // its offset across the axis (m)
    private readonly float[] _crest;                // slope line (brow) offset of each cross-section (m)

    public SlopeModel(SlopeTerrain terrain)
    {
        _t = terrain;
        var g = terrain.Grid;
        int n = g.Nx * g.Ny;
        _sinSlope = new float[n]; _nE = new float[n]; _nN = new float[n]; _nU = new float[n];
        for (int k = 0; k < n; k++)
        {
            double gx = terrain.GradX[k], gy = terrain.GradY[k], norm = Math.Sqrt(gx * gx + gy * gy + 1);
            _nE[k] = (float)(-gx / norm); _nN[k] = (float)(-gy / norm); _nU[k] = (float)(1 / norm);
            _sinSlope[k] = (float)(Math.Sqrt(gx * gx + gy * gy) / norm);
        }

        // terrain spectrum: mean removed, edges tapered to the mean (no step at the periodic boundary), zero padded
        _nx = Fft.NextPow2(g.Nx + 64); _ny = Fft.NextPow2(g.Ny + 64);
        _hRe = new double[_nx * _ny]; _hIm = new double[_nx * _ny];
        double mean = terrain.Elevation.Average(v => (double)v);
        const int taper = 25;
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
            {
                int d = Math.Min(Math.Min(i, g.Nx - 1 - i), Math.Min(j, g.Ny - 1 - j));
                double w = d >= taper ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * d / taper);
                _hRe[j * _nx + i] = (terrain.Elevation[j * g.Nx + i] - mean) * w;
            }
        Fft.Transform2D(_hRe, _hIm, _nx, _ny, false);

        // the slope line (brow of the face rising from the west), see SlopeLine
        _crest = SlopeLine(terrain);
        int ns = terrain.SectionCount;
        _section = new int[n]; _offset = new float[n];
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
            {
                int k = j * g.Nx + i;
                var (sec, off) = terrain.ToAxis(g.CenterX(i), g.CenterY(j));
                int s = (int)Math.Round(sec);
                _section[k] = s >= 0 && s < ns && Math.Abs(off) <= SlopeTerrain.SectionHalfWidth ? s : -1;
                _offset[k] = (float)off;
            }
    }

    /// <summary>
    /// Across-offset (m) of the slope line in each cross-section: the brow of the face that rises from the south-west
    /// (towards +offset). Valleys cut into the face (they push the brow inwards for a short stretch) are removed by
    /// a morphological opening along the ridge, then the line is smoothed so it has no sharp bends.
    /// </summary>
    public static float[] SlopeLine(SlopeTerrain t)
    {
        const double from = -4000, to = 3500, step = 100;
        int np = (int)((to - from) / step) + 1, ns = t.SectionCount;
        var raw = new double[ns];
        var h = new double[np]; var hs = new double[np];
        for (int s = 0; s < ns; s++)
        {
            for (int p = 0; p < np; p++)
            {
                var (x, y) = t.SectionPoint(s, from + p * step);
                float v = t.Sample(t.Elevation, x, y);
                h[p] = float.IsFinite(v) ? v : (p > 0 ? h[p - 1] : 0);
            }
            // smooth the profile (±300 m) so single knolls do not count as the face
            for (int p = 0; p < np; p++)
            {
                double sum = 0; int c = 0;
                for (int q = Math.Max(0, p - 3); q <= Math.Min(np - 1, p + 3); q++) { sum += h[q]; c++; }
                hs[p] = sum / c;
            }
            // steepest rise towards +offset within ±3 km of the axis
            int best = -1; double bestG = 0;
            for (int p = 1; p < np - 1; p++)
            {
                double o = from + p * step;
                if (o < -3000 || o > 3000) continue;
                double gr = (hs[p + 1] - hs[p - 1]) / (2 * step);
                if (gr > bestG) { bestG = gr; best = p; }
            }
            if (best < 0) { raw[s] = s > 0 ? raw[s - 1] : 0; continue; }
            // brow: go up the face until it flattens (gradient below a third of the steepest), at most 1.5 km
            int e = best;
            while (e < np - 2 && (e - best) * step < 1500 && (hs[e + 2] - hs[e]) / (2 * step) >= bestG / 3) e++;
            raw[s] = from + e * step;
        }

        // opening (minimum then maximum over ±1.5 km): removes stretches where a valley pushes the brow inwards
        const int half = 6;
        double[] Filter(double[] v, Func<double, double, double> pick)
        {
            var r = new double[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                double m = v[i];
                for (int q = Math.Max(0, i - half); q <= Math.Min(v.Length - 1, i + half); q++) m = pick(m, v[q]);
                r[i] = m;
            }
            return r;
        }
        var line = Filter(Filter(raw, Math.Min), Math.Max);

        // gaussian smoothing (sigma 1 km), twice, with the ends held by mirroring
        const int sigma = 4, reach = 3 * sigma;
        var kernel = Enumerable.Range(-reach, 2 * reach + 1).Select(d => Math.Exp(-0.5 * d * d / (sigma * sigma))).ToArray();
        for (int pass = 0; pass < 2; pass++)
        {
            var r = new double[ns];
            for (int i = 0; i < ns; i++)
            {
                double sum = 0, wsum = 0;
                for (int d = -reach; d <= reach; d++)
                {
                    int q = i + d;
                    if (q < 0) q = -q; else if (q >= ns) q = 2 * (ns - 1) - q;
                    q = Math.Clamp(q, 0, ns - 1);
                    sum += kernel[d + reach] * line[q]; wsum += kernel[d + reach];
                }
                r[i] = sum / wsum;
            }
            line = r;
        }
        return line.Select(v => (float)v).ToArray();
    }

    public SlopeTerrain Terrain => _t;
    public float[] CrestOffsets => _crest;

    /// <summary>The ridge forecast of one hour; null when the hour has no slope data (ICON-EU).</summary>
    public SlopeHour? Compute(ForecastHour hour, ThermalFields? thermal, SurfaceData? surface, LatLonWindow? detail)
    {
        if (!SlopeSite.HasData(hour) || SlopeSite.Window(hour) is not { } win) return null;
        return new SlopeHour(this, hour, win, thermal, surface, detail);
    }

    // ===================================================================================================

    /// <summary>One hour: background flow, sun on the slopes, thermals; slices are computed on demand.</summary>
    public sealed class SlopeHour
    {
        private readonly SlopeModel _m;
        private readonly LatLonWindow _win;
        private readonly int[] _wIdx;                // window cell (lower-left) of each terrain cell, -1 outside
        private readonly float[] _wTx, _wTy;
        private readonly List<(float[] Z, float[] U, float[] V)> _levels = new();
        private readonly Dictionary<int, float[]> _zeta = new();
        private readonly Dictionary<int, SlopeSlice> _slices = new();
        private readonly Lock _lock = new();

        /// <summary>Mean wind of the window at ridge level (towards east / north, m/s) and stability (1/s²).</summary>
        public double URef { get; }
        public double VRef { get; }
        public double N2 { get; }
        /// <summary>Upslope (anabatic) speed of each cell (m/s).</summary>
        public float[] Anabatic { get; }
        /// <summary>W* (m/s) and thermal top (m AMSL) per cell; NaN when unknown.</summary>
        public float[] WStar { get; }
        public float[] ThermalTop { get; }
        /// <summary>Breakup of the laminar flow by thermals below their top (0..1).</summary>
        public float[] Disruption { get; }
        /// <summary>Factor of the flow across the ridge by the sun on its faces, per cross-section.</summary>
        public float[] SectionFactor { get; }
        /// <summary>Showers (mm/h) and thunder (0/1) per cell; null when unknown.</summary>
        public float[]? Shower { get; }
        public float[]? Thunder { get; }
        public DateTime ValidUtc { get; }

        internal SlopeHour(SlopeModel m, ForecastHour hour, LatLonWindow win, ThermalFields? thermal, SurfaceData? surface, LatLonWindow? detail)
        {
            _m = m; _win = win;
            ValidUtc = hour.ValidUtc;
            var t = m._t; var g = t.Grid;
            int n = g.Nx * g.Ny;

            for (int q = 0; hour.Get(SlopeSite.U(q)) is { } u; q++)
                _levels.Add((hour.Get(SlopeSite.Z(q))!, u, hour.Get(SlopeSite.V(q))!));

            _wIdx = new int[n]; _wTx = new float[n]; _wTy = new float[n];
            for (int k = 0; k < n; k++)
            {
                double fi = (t.Lon[k] - win.Lon0) / win.DLon, fj = (t.Lat[k] - win.Lat0) / win.DLat;
                int i0 = (int)Math.Floor(fi), j0 = (int)Math.Floor(fj);
                _wIdx[k] = i0 < 0 || j0 < 0 || i0 >= win.Ni - 1 || j0 >= win.Nj - 1 ? -1 : j0 * win.Ni + i0;
                _wTx[k] = (float)(fi - i0); _wTy[k] = (float)(fj - j0);
            }

            // reference wind: window mean between 550 and 750 m AMSL (around the crest)
            double su = 0, sv = 0; int cnt = 0;
            for (int h = 550; h <= 750; h += 50)
            {
                var (uw, vw) = WindOnWindow(h);
                for (int c = 0; c < uw.Length; c++)
                    if (float.IsFinite(uw[c])) { su += uw[c]; sv += vw[c]; cnt++; }
            }
            URef = cnt > 0 ? su / cnt : 0; VRef = cnt > 0 ? sv / cnt : 0;
            N2 = Stability(hour);

            // ---- sun on the slopes ----
            Anabatic = new float[n];
            WStar = new float[n]; ThermalTop = new float[n];
            Array.Fill(WStar, float.NaN); Array.Fill(ThermalTop, float.NaN);
            var sunTime = hour.ValidUtc.AddMinutes(-30 * hour.StepHours);
            float[]? dirD = detail != null ? hour.Get(FieldNames.Detail(FieldNames.RadDirect)) : null;
            float[]? difD = detail != null ? hour.Get(FieldNames.Detail(FieldNames.RadDiffuse)) : null;
            for (int k = 0; k < n; k++)
            {
                if (thermal is null || surface is null) break;
                var sg = surface.Grid;
                double x = g.CenterX(k % g.Nx), y = g.CenterY(k / g.Nx);
                int fi = (int)Math.Floor((x - sg.X0) / sg.CellSize), fj = (int)Math.Floor((y - sg.Y0) / sg.CellSize);
                if (fi < 0 || fj < 0 || fi >= sg.Nx || fj >= sg.Ny) continue;
                int fk = fj * sg.Nx + fi;
                float h1 = thermal.HeatFlux[fk], r1 = thermal.Radiation[fk], w1 = thermal.WStar[fk];
                ThermalTop[k] = thermal.Top[fk];
                if (!float.IsFinite(h1) || !float.IsFinite(w1)) continue;

                // radiation on this 200 m slope relative to the 1 km cell → its own heat flux
                double dir = dirD != null ? detail!.Sample(dirD, t.Lon[k], t.Lat[k]) : double.NaN;
                double dif = difD != null ? detail!.Sample(difD, t.Lon[k], t.Lat[k]) : double.NaN;
                double h = h1;
                if (double.IsFinite(dir) && double.IsFinite(dif) && r1 > 20)
                {
                    var (zen, az) = SolarPosition.Compute(sunTime, t.Lat[k], t.Lon[k]);
                    double cosZ = Math.Cos(zen * Math.PI / 180);
                    double rad = Math.Max(0, dif) * (1 + m._nU[k]) / 2;
                    if (cosZ > 0.03)
                    {
                        var (se, sn, su2) = SolarPosition.Vector(zen, az);
                        double cosInc = m._nE[k] * se + m._nN[k] * sn + m._nU[k] * su2;
                        rad += Math.Min(Math.Max(0, dir) / Math.Max(cosZ, 0.08), 1100) * Math.Max(0, cosInc);
                    }
                    h = h1 * Math.Clamp(rad / r1, 0, 2.5);
                }
                h = Math.Max(0, h);
                WStar[k] = h1 > 1 ? (float)(w1 * Math.Cbrt(h / h1)) : w1;
                double steep = Math.Clamp(m._sinSlope[k] / 0.08, 0, 1); // slope flows need a slope (≥ ~5°)
                double rho = 1.225 * Math.Exp(-t.Elevation[k] / 8500.0);
                Anabatic[k] = (float)Math.Min(AnabaticMax, steep * AnabaticC * Math.Cbrt(G / 285.0 * h / (rho * Cp) * AnabaticLength));
            }

            // ---- per cross-section: anabatic flow of the windward and lee face, effect on the flow across ---
            double uAcross = URef * t.Across.X + VRef * t.Across.Y; // > 0: wind blows towards +offset (north-east)
            int ns = t.SectionCount;
            SectionFactor = new float[ns];
            var leeAna = new float[ns];
            var sumW = new double[ns]; var cntW = new int[ns]; var sumL = new double[ns]; var cntL = new int[ns];
            for (int k = 0; k < n; k++)
            {
                int s = m._section[k];
                if (s < 0) continue;
                double rel = m._offset[k] - m._crest[s];
                if (Math.Abs(rel) > 2000 || m._sinSlope[k] < 0.05) continue;
                bool windward = uAcross >= 0 ? rel < 0 : rel > 0;
                if (windward) { sumW[s] += Anabatic[k]; cntW[s]++; }
                else { sumL[s] += Anabatic[k]; cntL[s]++; }
            }
            double across = Math.Max(Math.Abs(uAcross), 1.0);
            for (int s = 0; s < ns; s++)
            {
                double aw = cntW[s] > 0 ? sumW[s] / cntW[s] : 0, al = cntL[s] > 0 ? sumL[s] / cntL[s] : 0;
                leeAna[s] = (float)al;
                SectionFactor[s] = (float)Math.Clamp((across + WindwardGain * aw - LeeLoss * al) / across, 0.2, 1.8);
            }

            // ---- thermal breakup of the laminar flow ----
            Disruption = new float[n];
            for (int k = 0; k < n; k++)
            {
                if (!float.IsFinite(WStar[k]) || WStar[k] < 0.3f) continue;
                int s = m._section[k];
                double ratio = WStar[k] / across;
                double f = Smooth((ratio - DisruptStart) / (DisruptFull - DisruptStart));
                if (s >= 0) f += 0.5 * leeAna[s] / across;
                Disruption[k] = (float)Math.Clamp(f, 0, 1);
            }

            // ---- showers ----
            if (detail != null && hour.Get(FieldNames.Detail(FieldNames.ShowerPrecip)) is { } shD && shD.Length == detail.Count)
            {
                Shower = new float[n]; Thunder = new float[n];
                var thD = hour.Get(FieldNames.Detail(FieldNames.Thunder));
                for (int k = 0; k < n; k++)
                {
                    Shower[k] = detail.Sample(shD, t.Lon[k], t.Lat[k]);
                    Thunder[k] = thD != null ? detail.Sample(thD, t.Lon[k], t.Lat[k]) : 0;
                }
            }
        }

        private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

        /// <summary>Wind of the window cells at a height AMSL (NaN-free: below the model ground the lowest level).</summary>
        private (float[] U, float[] V) WindOnWindow(double h)
        {
            int nw = _win.Count;
            var u = new float[nw]; var v = new float[nw];
            for (int c = 0; c < nw; c++)
            {
                int below = -1, above = -1;
                for (int q = 0; q < _levels.Count; q++)
                {
                    float z = _levels[q].Z[c];
                    if (z <= h) below = q;
                    else { above = q; break; }
                }
                if (below < 0 && above < 0) { u[c] = v[c] = float.NaN; continue; }
                if (below < 0) { u[c] = _levels[above].U[c]; v[c] = _levels[above].V[c]; continue; }
                if (above < 0) { u[c] = _levels[below].U[c]; v[c] = _levels[below].V[c]; continue; }
                float z0 = _levels[below].Z[c], z1 = _levels[above].Z[c];
                float a = (float)((h - z0) / Math.Max(1, z1 - z0));
                u[c] = _levels[below].U[c] + a * (_levels[above].U[c] - _levels[below].U[c]);
                v[c] = _levels[below].V[c] + a * (_levels[above].V[c] - _levels[below].V[c]);
            }
            return (u, v);
        }

        /// <summary>N² of the layer ground – 1600 m from the window mean temperature profile (0 for unstable).</summary>
        private static double Stability(ForecastHour hour)
        {
            var pts = new List<(double Z, double T)>();
            for (int q = 0; hour.Get(SlopeSite.U(q)) != null; q++)
                if (hour.Get(SlopeSite.T(q)) is { } t && hour.Get(SlopeSite.Z(q)) is { } z)
                {
                    double st = 0, sz = 0; int c = 0;
                    for (int i = 0; i < t.Length; i++)
                        if (float.IsFinite(t[i]) && float.IsFinite(z[i])) { st += t[i]; sz += z[i]; c++; }
                    if (c > 0) pts.Add((sz / c, st / c));
                }
            if (pts.Count < 2) return 1e-4;
            // least-squares lapse rate
            double mz = pts.Average(p => p.Z), mt = pts.Average(p => p.T);
            double num = pts.Sum(p => (p.Z - mz) * (p.T - mt)), den = pts.Sum(p => (p.Z - mz) * (p.Z - mz));
            double dTdz = den > 0 ? num / den : -0.0065;
            double n2 = G / mt * (dTdz + G / Cp);
            return Math.Clamp(n2, 0, 4e-4);
        }

        /// <summary>Linear-theory vertical velocity (m/s) at ζ m above the terrain, for the reference wind.</summary>
        private float[] Zeta(int zeta)
        {
            lock (_lock)
            {
                if (_zeta.TryGetValue(zeta, out var cached)) return cached;
                var t = _m._t; var g = t.Grid;
                int nx = _m._nx, ny = _m._ny;
                var re = new double[nx * ny]; var im = new double[nx * ny];
                double dk = 2 * Math.PI / (nx * g.CellSize), dl = 2 * Math.PI / (ny * g.CellSize);
                for (int j = 0; j < ny; j++)
                {
                    double l = (j <= ny / 2 ? j : j - ny) * dl;
                    for (int i = 0; i < nx; i++)
                    {
                        double k = (i <= nx / 2 ? i : i - nx) * dk;
                        double sigma = URef * k + VRef * l;
                        int p = j * nx + i;
                        if (Math.Abs(sigma) < 1e-9) continue;
                        double k2 = k * k + l * l;
                        double m2 = (N2 / (sigma * sigma) - 1) * k2;
                        // e^{i m ζ}: decaying (m imaginary) or propagating upwards (sign of σ: radiation condition)
                        double ar, ai;
                        if (m2 < 0) { ar = Math.Exp(-Math.Sqrt(-m2) * zeta); ai = 0; }
                        else { double mm = Math.Sign(sigma) * Math.Sqrt(m2) * zeta; ar = Math.Cos(mm); ai = Math.Sin(mm); }
                        // i σ ĥ · (ar + i ai)
                        double hr = _m._hRe[p], hi = _m._hIm[p];
                        double sr = -sigma * hi, si = sigma * hr;
                        re[p] = sr * ar - si * ai;
                        im[p] = sr * ai + si * ar;
                    }
                }
                Fft.Transform2D(re, im, nx, ny, true);
                var w = new float[g.Nx * g.Ny];
                for (int j = 0; j < g.Ny; j++)
                    for (int i = 0; i < g.Nx; i++) w[j * g.Nx + i] = (float)re[j * nx + i];
                _zeta[zeta] = w;
                return w;
            }
        }

        /// <summary>The slice at a height AMSL.</summary>
        public SlopeSlice Slice(int heightAmsl)
        {
            lock (_lock) if (_slices.TryGetValue(heightAmsl, out var s)) return s;
            var slice = BuildSlice(heightAmsl);
            lock (_lock) _slices[heightAmsl] = slice;
            return slice;
        }

        private SlopeSlice BuildSlice(int z)
        {
            var m = _m; var t = m._t; var g = t.Grid;
            int n = g.Nx * g.Ny;
            var (uw, vw) = WindOnWindow(z);
            double refSpeed = Math.Max(Math.Sqrt(URef * URef + VRef * VRef), 0.5);
            var lift = new float[n]; var u = new float[n]; var v = new float[n]; var dis = new float[n];
            var cache = new Dictionary<int, float[]>();
            float[] Z(int zeta) => cache.TryGetValue(zeta, out var a) ? a : cache[zeta] = Zeta(zeta);

            for (int k = 0; k < n; k++)
            {
                double zeta = z - t.Elevation[k];
                if (zeta < 0) { lift[k] = u[k] = v[k] = dis[k] = float.NaN; continue; }
                int wi = _wIdx[k];
                if (wi < 0) { lift[k] = u[k] = v[k] = dis[k] = float.NaN; continue; }
                float tx = _wTx[k], ty = _wTy[k];
                float Bil(float[] f) => (1 - ty) * ((1 - tx) * f[wi] + tx * f[wi + 1]) + ty * ((1 - tx) * f[wi + _win.Ni] + tx * f[wi + _win.Ni + 1]);
                u[k] = Bil(uw); v[k] = Bil(vw);

                // linear lift between the two nearest terrain-following levels
                double zc = Math.Min(zeta, ZetaTop);
                int z0 = (int)(zc / ZetaStep) * ZetaStep, z1 = Math.Min(z0 + ZetaStep, ZetaTop);
                double a = z1 > z0 ? (zc - z0) / (z1 - z0) : 0;
                double wl = Z(z0)[k] * (1 - a) + Z(z1)[k] * a;
                double speed = Math.Sqrt(u[k] * u[k] + v[k] * v[k]);
                double scale = Math.Clamp(speed / refSpeed, 0, 2);
                int s = m._section[k];
                double factor = s >= 0 ? SectionFactor[s] : 1;
                double dyn = wl * scale * factor;
                double ana = Anabatic[k] * m._sinSlope[k] * Math.Exp(-zeta / AnabaticDepth);

                bool belowTop = float.IsFinite(ThermalTop[k]) && z < ThermalTop[k];
                double f = belowTop ? Disruption[k] : 0;
                double therm = belowTop && float.IsFinite(WStar[k]) ? ThermalClimb * WStar[k] : 0;
                lift[k] = (float)((1 - f) * (dyn + ana) + f * therm);
                dis[k] = (float)f;
            }
            return new SlopeSlice(z, lift, u, v, dis, Track(z, lift));
        }

        /// <summary>
        /// The ideal track at height z: a continuous path through the cross-sections that maximizes the summed lift
        /// (with clearance above the terrain), found by dynamic programming. Between neighbouring sections the track
        /// may shift sideways by at most <see cref="TrackMaxShift"/> and every metre of shift costs a little lift, so
        /// it does not hop between two similar maxima (the per-section maximum zigzagged across the ridge).
        /// </summary>
        private List<TrackPoint?> Track(int z, float[] lift)
        {
            var m = _m; var t = m._t;
            int ns = t.SectionCount;
            int no = (int)(2 * TrackMaxOffset / TrackOffsetStep) + 1;
            // candidate lift per section and offset (NaN = in/too near the terrain or too weak)
            var w = new float[ns, no]; var off = new double[ns, no];
            for (int s = 0; s < ns; s++)
                for (int i = 0; i < no; i++)
                {
                    double o = m._crest[s] - TrackMaxOffset + i * TrackOffsetStep;
                    off[s, i] = o;
                    var (x, y) = t.SectionPoint(s, o);
                    float h = t.Sample(t.Elevation, x, y), l = t.Sample(lift, x, y);
                    w[s, i] = float.IsFinite(h) && h <= z - TrackClearance && float.IsFinite(l) && l >= TrackMinLift ? l : float.NaN;
                }

            var res = new List<TrackPoint?>(new TrackPoint?[ns]);
            var score = new double[ns, no]; var prev = new int[ns, no];
            for (int s0 = 0; s0 < ns;)
            {
                // a run of consecutive sections with some usable lift
                int s1 = s0;
                while (s1 < ns && Enumerable.Range(0, no).Any(i => float.IsFinite(w[s1, i]))) s1++;
                if (s1 == s0) { s0++; continue; }
                for (int s = s0; s < s1; s++)
                {
                    // the best previous point within reach; failing that, the track restarts here
                    double bestPrev = s > s0 ? Enumerable.Range(0, no).Max(j => float.IsFinite(w[s - 1, j]) ? score[s - 1, j] : double.NegativeInfinity) : 0;
                    for (int i = 0; i < no; i++)
                    {
                        prev[s, i] = -1;
                        if (!float.IsFinite(w[s, i])) { score[s, i] = double.NegativeInfinity; continue; }
                        double gain = w[s, i] - TrackCrestCost * Math.Abs(off[s, i] - m._crest[s]) / 1000;
                        double best = double.NegativeInfinity;
                        if (s > s0)
                            for (int j = 0; j < no; j++)
                            {
                                double shift = Math.Abs(off[s, i] - off[s - 1, j]);
                                if (shift > TrackMaxShift || double.IsNegativeInfinity(score[s - 1, j])) continue;
                                double c = score[s - 1, j] - TrackShiftCost * shift / 100;
                                if (c > best) { best = c; prev[s, i] = j; }
                            }
                        // restarting costs more than any shift, so it only happens where the lift really jumps
                        if (prev[s, i] < 0) best = s > s0 ? bestPrev - TrackRestartCost : 0;
                        score[s, i] = best + gain;
                    }
                }
                int k = Enumerable.Range(0, no).MaxBy(i => score[s1 - 1, i]);
                for (int s = s1 - 1; s >= s0; s--)
                {
                    var (x, y) = t.SectionPoint(s, off[s, k]);
                    res[s] = new TrackPoint(x, y, w[s, k]);
                    if (s > s0)
                        k = prev[s, k] >= 0 ? prev[s, k]
                            : Enumerable.Range(0, no).MaxBy(j => float.IsFinite(w[s - 1, j]) ? score[s - 1, j] : double.NegativeInfinity);
                }
                s0 = s1;
            }
            return res;
        }
    }
}

/// <summary>A point of the ideal track (UTM) with the lift there (m/s).</summary>
public sealed record TrackPoint(double X, double Y, float Lift);

/// <summary>
/// One slice of the ridge forecast at a height AMSL on the 200 m grid: vertical air motion (m/s, NaN in the terrain),
/// wind (towards east / north), breakup by thermals (0..1) and the ideal track (null = no usable lift in that section).
/// </summary>
public sealed record SlopeSlice(int Height, float[] Lift, float[] U, float[] V, float[] Disruption, IReadOnlyList<TrackPoint?> Track);
