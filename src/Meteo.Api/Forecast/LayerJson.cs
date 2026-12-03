using System.Text.Encodings.Web;
using System.Text.Json;
using Meteo.Core.Export;
using Meteo.Core.Vector;

namespace Meteo.Api.Forecast;

/// <summary>Serialises vector layers for the client: a small header (title, legend, …) plus the GeoJSON features (WGS84).</summary>
public static class LayerJson
{
    // UTF-8 text as is (Czech diacritics would otherwise be escaped)
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Layer(VectorLayer layer)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("title", layer.Title);
            w.WriteString("subtitle", layer.Subtitle);
            w.WriteNumber("opacity", layer.Opacity);
            w.WriteNumber("symbolSpacing", layer.SymbolSpacing);
            if (layer.Bounds is { } b)
            {
                // [west, south, east, north] – the map zooms here when the layer covers only a small area
                w.WriteStartArray("bbox");
                foreach (var v in new[] { b.West, b.South, b.East, b.North }) w.WriteNumberValue(Math.Round(v, 4));
                w.WriteEndArray();
            }
            w.WriteStartArray("legend");
            foreach (var l in layer.Legend)
            {
                w.WriteStartObject();
                w.WriteString("color", l.Color);
                w.WriteString("label", l.Label);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WritePropertyName("features");
            JsonSerializer.Serialize(w, GeoJsonExporter.ToFeatureCollection(layer), GeoJson.Options);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    public static byte[] BaseMap(VectorLayer relief, VectorLayer borders)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WritePropertyName("relief");
            JsonSerializer.Serialize(w, GeoJsonExporter.ToFeatureCollection(relief), GeoJson.Options);
            w.WritePropertyName("borders");
            JsonSerializer.Serialize(w, GeoJsonExporter.ToFeatureCollection(borders), GeoJson.Options);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

}
