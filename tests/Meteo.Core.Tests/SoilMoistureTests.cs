using Meteo.Core.Physics;

namespace Meteo.Core.Tests;

public class SoilMoistureTests
{
    // water of the top 9 cm (kg/m²) split over the layers 0–1, 1–3 and 3–9 cm in proportion to their thickness
    private static float[][] Layers(double theta) =>
        [[(float)(theta * 10)], [(float)(theta * 20)], [(float)(theta * 60)]];

    [Fact]
    public void LoamAtFieldCapacityIsOneAndAtWiltingPointZero()
    {
        // TERRA loam (type 5): field capacity 0.340, wilting point 0.110
        Assert.Equal(1.0, SoilMoisture.Index(Layers(0.340), [5f])[0], 3);
        Assert.Equal(0.0, SoilMoisture.Index(Layers(0.110), [5f])[0], 3);
        Assert.Equal(0.5, SoilMoisture.Index(Layers(0.225), [5f])[0], 3);
    }

    [Theory]
    [InlineData(1f)] // ice
    [InlineData(2f)] // rock
    [InlineData(9f)] // sea
    [InlineData(float.NaN)]
    public void NoIndexWithoutSoil(float type) =>
        Assert.True(float.IsNaN(SoilMoisture.Index(Layers(0.3), [type])[0]));
}
