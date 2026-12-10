using System.IO;
using System.Text.Json;

namespace AnyPip;

public sealed record PipGeometry(double Left, double Top, double Width, double Height);

public static class PipGeometryStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AnyPip", "geometry.json");

    private static readonly Dictionary<string, PipGeometry> Map = Load();

    public static PipGeometry? Get(string appKey)
    {
        lock (Map)
            return Map.TryGetValue(appKey, out var g) ? g : null;
    }

    public static void Set(string appKey, PipGeometry geometry)
    {
        lock (Map)
        {
            Map[appKey] = geometry;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(Map, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }

    private static Dictionary<string, PipGeometry> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<Dictionary<string, PipGeometry>>(File.ReadAllText(StorePath))
                       ?? new Dictionary<string, PipGeometry>();
        }
        catch { }
        return new Dictionary<string, PipGeometry>();
    }
}