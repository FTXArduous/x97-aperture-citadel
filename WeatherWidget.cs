using System.Globalization;
using System.Text.Json;
using Windows.Devices.Geolocation;

namespace Woee;

internal static class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<string> GetTextAsync()
    {
        try
        {
            var position = await GetPositionAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (position is null)
            {
                return "Weather: location off";
            }

            bool metric = RegionInfo.CurrentRegion.IsMetric;
            string unit = metric ? "celsius" : "fahrenheit";
            string url = FormattableString.Invariant(
                $"https://api.open-meteo.com/v1/forecast?latitude={position.Value.Latitude}&longitude={position.Value.Longitude}&current=temperature_2m,weather_code&temperature_unit={unit}");

            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var current = doc.RootElement.GetProperty("current");
            double temperature = current.GetProperty("temperature_2m").GetDouble();
            int code = current.GetProperty("weather_code").GetInt32();
            return string.Create(CultureInfo.InvariantCulture,
                $"{Math.Round(temperature)}°{(metric ? "C" : "F")}  {Describe(code)}");
        }
        catch (Exception)
        {
            return "Weather unavailable";
        }
    }

    private static async Task<BasicGeoposition?> GetPositionAsync()
    {
        var access = await Geolocator.RequestAccessAsync();
        if (access != GeolocationAccessStatus.Allowed)
        {
            return null;
        }

        var geolocator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
        var geoposition = await geolocator.GetGeopositionAsync();
        return geoposition.Coordinate.Point.Position;
    }

    // WMO weather interpretation codes used by Open-Meteo.
    private static string Describe(int code) => code switch
    {
        0 => "Clear",
        1 or 2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        >= 51 and <= 57 => "Drizzle",
        >= 61 and <= 67 => "Rain",
        >= 71 and <= 77 => "Snow",
        >= 80 and <= 82 => "Showers",
        85 or 86 => "Snow showers",
        >= 95 => "Thunderstorm",
        _ => "Unknown",
    };
}
