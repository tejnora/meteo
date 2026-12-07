using Meteo.Core.Geo;
using Meteo.Core.Model;
using Meteo.Core.Physics;

namespace Meteo.Core.Tests;

public class SlopeTests
{
    // synthetic ridge along the real axis (Horušice → Podmoklany): 300 m plain, crest 650 m, half width ~1.5 km
    private static readonly SlopeTerrain Terrain = MakeTerrain();

    private static SlopeTerrain MakeTerrain()
    {
        var g = new GridDefinition(SlopeSite.TerrainGrid.X0, SlopeSite.TerrainGrid.Y0, 400, 165, 120);
        var probe = new SlopeTerrain(g, new float[g.Nx * g.Ny]);
        var elev = new float[g.Nx * g.Ny];
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
            {
                var (sec, off) = probe.ToAxis(g.CenterX(i), g.CenterY(j));
                double along = sec < 0 ? -sec * SlopeTerrain.SectionSpacing : sec > probe.SectionCount ? (sec - probe.SectionCount) * SlopeTerrain.SectionSpacing : 0;
                elev[j * g.Nx + i] = (float)(300 + 350 * Math.Exp(-off * off / (1500.0 * 1500)) * Math.Exp(-along * along / (3000.0 * 3000)));
            }
        return new SlopeTerrain(g, elev);
    }

    /// <summary>Uniform wind blowing across the ridge towards +offset (north-east) with the given speed.</summary>
    private static ForecastHour Hour(double speed, double lapse = -0.0065)
    {
        var win = new LatLonWindow(15.10, 49.62, 0.02, 0.02, 51, 26);
        var f = new Dictionary<string, float[]> { [SlopeSite.WindowField] = SlopeSite.Encode(win) };
        double ue = Terrain.Across.X * speed, vn = Terrain.Across.Y * speed;
        for (int q = 0; q < 18; q++)
        {
            float z = 250 + 100 * q;
            f[SlopeSite.Z(q)] = Enumerable.Repeat(z, win.Count).ToArray();
            f[SlopeSite.U(q)] = Enumerable.Repeat((float)ue, win.Count).ToArray();
            f[SlopeSite.V(q)] = Enumerable.Repeat((float)vn, win.Count).ToArray();
            if (q % 2 == 0) f[SlopeSite.T(q)] = Enumerable.Repeat((float)(290 + lapse * z), win.Count).ToArray();
        }
        return new ForecastHour { ValidUtc = new DateTime(2026, 6, 21, 10, 0, 0, DateTimeKind.Utc), Model = "ICON-D2", RunUtc = default, Fields = f };
    }

    private static readonly SlopeModel Model = new(Terrain);

    /// <summary>Lift at an offset across the axis in the middle of the ridge.</summary>
    private static float LiftAt(SlopeSlice s, double offset)
    {
        var (x, y) = Terrain.SectionPoint(Terrain.SectionCount / 2, offset);
        return Terrain.Sample(s.Lift, x, y);
    }

    [Fact]
    public void WindwardSideRisesLeeSideSinks()
    {
        var hour = Model.Compute(Hour(8), null, null, null)!;
        var s = hour.Slice(500);
        Assert.True(LiftAt(s, -1500) > 0.5f, $"windward {LiftAt(s, -1500)}");
        Assert.True(LiftAt(s, 1500) < -0.3f, $"lee {LiftAt(s, 1500)}");
        Assert.True(float.IsNaN(LiftAt(s, 0)), "the crest (650 m) is above the 500 m slice");
    }

    [Fact]
    public void LiftDecaysWithHeightAndGrowsWithWind()
    {
        var hour = Model.Compute(Hour(8), null, null, null)!;
        float low = hour.Slice(550).Track.Where(p => p != null).Max(p => p!.Lift);
        float high = hour.Slice(800).Track.Where(p => p != null).Max(p => p!.Lift);
        Assert.True(high < low, $"{high} < {low}");
        var strong = Model.Compute(Hour(14), null, null, null)!;
        Assert.True(strong.Slice(550).Track.Where(p => p != null).Max(p => p!.Lift) > low);
    }

    [Fact]
    public void IdealTrackLiesOnTheWindwardSideAboveTheTerrain()
    {
        var s = Model.Compute(Hour(8), null, null, null)!.Slice(600);
        var mid = s.Track[Terrain.SectionCount / 2];
        Assert.NotNull(mid);
        var (_, off) = Terrain.ToAxis(mid!.X, mid.Y);
        Assert.InRange(off, -3000, -100);   // upwind of the crest
        Assert.True(Terrain.Sample(Terrain.Elevation, mid.X, mid.Y) <= 600 - SlopeModel.TrackClearance + 1);
        Assert.True(mid.Lift >= SlopeModel.TrackMinLift);
    }

    [Fact]
    public void IdealTrackDoesNotZigzag()
    {
        var track = Model.Compute(Hour(8), null, null, null)!.Slice(600).Track;
        for (int s = 1; s < track.Count; s++)
        {
            if (track[s] is not { } a || track[s - 1] is not { } b) continue;
            double shift = Math.Abs(Terrain.ToAxis(a.X, a.Y).Offset - Terrain.ToAxis(b.X, b.Y).Offset);
            Assert.True(shift <= SlopeModel.TrackMaxShift + 1, $"section {s}: {shift} m");
        }
    }

    [Fact]
    public void WeakWindGivesNoTrack()
    {
        var s = Model.Compute(Hour(0.5), null, null, null)!.Slice(600);
        Assert.All(s.Track, p => Assert.Null(p));
    }

    [Fact]
    public void StableAirMakesLeeWaves()
    {
        // stable (isothermal) air: a propagating solution aloft – downstream of the ridge the vertical motion changes sign
        var hour = Model.Compute(Hour(6, lapse: 0.0), null, null, null)!;
        Assert.True(hour.N2 > 2e-4);
        var s = hour.Slice(800);
        var lift = Enumerable.Range(1, 30).Select(k => LiftAt(s, 400 * k)).Where(float.IsFinite).ToList();
        Assert.Contains(lift, w => w > 0.05f);
        Assert.Contains(lift, w => w < -0.05f);
    }

    // ---- sun and thermals ----

    private static (ThermalFields F, SurfaceData S) Thermals(float wstar, float heat)
    {
        var g = new GridDefinition(SlopeSite.TerrainGrid.X0, SlopeSite.TerrainGrid.Y0, 1000, 66, 48);
        int n = g.Nx * g.Ny;
        float[] F(float v) => Enumerable.Repeat(v, n).ToArray();
        var s = new SurfaceData
        {
            Grid = g, Elevation = F(400), NormalE = F(0), NormalN = F(0), NormalU = F(1),
            Albedo = F(0.2f), Efficiency = F(1), Water = F(0),
        };
        var f = new ThermalFields
        {
            Grid = g, CoarseGrid = g, WStar = F(wstar), Top = F(2000), CloudBase = F(float.NaN), Ceiling = F(2000), Cumulus = F(0),
            Overdevelopment = F(0), Spreading = F(0), Lee = F(0), Convergence = F(0), HeatFlux = F(heat), Radiation = F(600), StepHours = 1,
        };
        return (f, s);
    }

    [Fact]
    public void StrongThermalsInWeakWindReplaceTheSlopeLift()
    {
        var (f, s) = Thermals(wstar: 3, heat: 250);
        var hour = Model.Compute(Hour(2), f, s, null)!;
        var slice = hour.Slice(500);
        var (x, y) = Terrain.SectionPoint(Terrain.SectionCount / 2, -1500);
        int k = Terrain.IndexOf(x, y);
        Assert.True(slice.Disruption[k] > 0.9f);
        Assert.InRange(slice.Lift[k], 1.5f, 2.1f); // ≈ 0.6·W*
    }

    [Fact]
    public void AboveTheThermalTopTheSlopeIsLaminar()
    {
        var (f, s) = Thermals(wstar: 3, heat: 250);
        Array.Fill(f.Top, 450f);
        var slice = Model.Compute(Hour(2), f, s, null)!.Slice(500);
        Assert.All(slice.Disruption.Where(float.IsFinite), d => Assert.Equal(0f, d));
    }

    [Fact]
    public void SunOnTheLeeFaceWeakensTheFlowAcrossTheRidge()
    {
        // equal heating of both faces: the lee anabatic flow (×1.5) outweighs the windward one (×1)
        var (f, s) = Thermals(wstar: 0.2f, heat: 250);
        var sunny = Model.Compute(Hour(8), f, s, null)!;
        Assert.True(sunny.SectionFactor[Terrain.SectionCount / 2] < 1);
        var dull = Model.Compute(Hour(8), null, null, null)!;
        Assert.True(LiftAt(sunny.Slice(500), -1500) < LiftAt(dull.Slice(500), -1500) + 0.1f);
    }
}
