using HamLog.App.Infrastructure;
using HamLog.Core.SpaceWeather;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Condition = HamLog.Core.SpaceWeather.Condition;

namespace HamLog.App.Views
{
    /// <summary>
    /// Interaction logic for SpaceWX.xaml
    /// </summary>
    public partial class SpaceWX : Window
    {
        private static readonly HttpClient HttpClient = new()
        {
            BaseAddress = new Uri("https://services.swpc.noaa.gov/"),
            Timeout = TimeSpan.FromSeconds(20)
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly List<string> _failedSources = [];

        public SpaceWX()
        {
            InitializeComponent();
            BuildLegend();

            SourceInitialized += (_, _) => WindowChromeHelper.ApplyDarkWindowFrame(this);
            Loaded += async (_, _) =>
            {
                await LoadSolarWeatherAsync();
            };
        }

        private async void RefreshButton_Click(
            object sender,
            RoutedEventArgs e)
        {
            await LoadSolarWeatherAsync();
        }

        private async Task LoadSolarWeatherAsync()
        {
            try
            {
                RefreshButton.IsEnabled = false;
                RefreshButton.Content = "Loading...";
                _failedSources.Clear();

                Task<List<KpRecord>?> kpTask = TryGetJsonAsync<List<KpRecord>>(
                    "Kp", "json/planetary_k_index_1m.json");
                Task<List<SolarWindRecord>?> plasmaTask = TryGetJsonAsync<List<SolarWindRecord>>(
                    "Solar wind", "json/rtsw/rtsw_wind_1m.json");
                Task<List<MagneticFieldRecord>?> magneticTask = TryGetJsonAsync<List<MagneticFieldRecord>>(
                    "Magnetic field", "json/rtsw/rtsw_mag_1m.json");
                Task<List<FluxRecord>?> fluxTask = TryGetJsonAsync<List<FluxRecord>>(
                    "Solar flux", "json/f107_cm_flux.json");
                Task<JsonElement?> cycleTask = TryGetJsonAsync<JsonElement?>(
                    "Sunspot number", "json/solar-cycle/observed-solar-cycle-indices.json");
                Task<List<GoesRecord>?> xrayTask = TryGetJsonAsync<List<GoesRecord>>(
                    "X-ray flux", "json/goes/primary/xrays-6-hour.json");
                Task<List<GoesRecord>?> protonTask = TryGetJsonAsync<List<GoesRecord>>(
                    "Proton flux", "json/goes/primary/integral-protons-6-hour.json");
                Task<JsonElement?> scalesTask = TryGetJsonAsync<JsonElement?>(
                    "NOAA scales", "products/noaa-scales.json");
                Task<string?> forecastTask = TryGetTextAsync(
                    "Forecast", "text/3-day-geomag-forecast.txt");

                await Task.WhenAll(
                    kpTask, plasmaTask, magneticTask, fluxTask, cycleTask,
                    xrayTask, protonTask, scalesTask, forecastTask);

                List<KpRecord>? kpData = await kpTask;
                List<GoesRecord>? xray = await xrayTask;
                List<GoesRecord>? proton = await protonTask;
                JsonElement? scales = await scalesTask;

                // Solar activity
                SolarPanel.Children.Clear();
                DisplaySolarFlux(await fluxTask);
                DisplaySunspots(await cycleTask);

                // Geomagnetic
                GeomagPanel.Children.Clear();
                double? kp = LatestKp(kpData);
                DisplayKp(kp, kpData);
                DisplayGeomagneticScale(kp, scales);

                // Flares & radiation
                RadiationPanel.Children.Clear();
                DisplayXray(xray);
                DisplayRadioBlackout(xray, scales);
                DisplayProton(proton);
                DisplayRadiationScale(proton, scales);

                // Solar wind
                WindPanel.Children.Clear();
                DisplaySolarWind(await plasmaTask);
                DisplayMagneticField(await magneticTask);

                ForecastTextBox.Text = await forecastTask ?? "Forecast unavailable.";

                UpdatedText.Text = _failedSources.Count == 0
                    ? $"Updated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}"
                    : $"Updated {DateTime.Now:HH:mm:ss} — unavailable: {string.Join(", ", _failedSources)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Could not retrieve solar-weather data.\n\n{ex.Message}",
                    "Solar Weather Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                RefreshButton.IsEnabled = true;
                RefreshButton.Content = "Refresh";
            }
        }

        private async Task<T?> TryGetJsonAsync<T>(string name, string url)
        {
            try
            {
                using HttpResponseMessage response = await HttpClient.GetAsync(url);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync();
                return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _failedSources.Add(name);
                return default;
            }
        }

        private async Task<string?> TryGetTextAsync(string name, string url)
        {
            try
            {
                using HttpResponseMessage response = await HttpClient.GetAsync(url);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                _failedSources.Add(name);
                return null;
            }
        }

        // ---- Display ----

        private void DisplaySolarFlux(List<FluxRecord>? records)
        {
            FluxRecord? latest = records?
                .Where(x => x.Flux is > 0)
                .OrderByDescending(x => x.TimeTag)
                .FirstOrDefault();

            if (latest == null)
            {
                AddTile(SolarPanel, "Solar Flux (SFI)", "—", SolarConditions.Unavailable);
                return;
            }

            double sfi = latest.Flux!.Value;
            AddTile(SolarPanel, "Solar Flux (SFI)", $"{sfi:0}", SolarConditions.SolarFlux(sfi), "10.7 cm, sfu");
        }

        private void DisplaySunspots(JsonElement? cycle)
        {
            double? ssn = null;

            if (cycle is { ValueKind: JsonValueKind.Array } array)
            {
                // The file is monthly and chronological; the latest rows may not be filled in yet.
                foreach (JsonElement row in array.EnumerateArray().Reverse())
                {
                    if (row.TryGetProperty("ssn", out JsonElement v)
                        && v.ValueKind == JsonValueKind.Number
                        && v.GetDouble() >= 0)
                    {
                        ssn = v.GetDouble();
                        break;
                    }
                }
            }

            if (ssn == null)
            {
                AddTile(SolarPanel, "Sunspot Number (SSN)", "—", SolarConditions.Unavailable);
                return;
            }

            AddTile(SolarPanel, "Sunspot Number (SSN)", $"{ssn:0}", SolarConditions.SunspotNumber(ssn.Value), "latest monthly mean");
        }

        private static double? LatestKp(List<KpRecord>? records) =>
            records?
                .Where(x => x.KpIndex.HasValue)
                .OrderByDescending(x => x.TimeTag)
                .FirstOrDefault()?.KpIndex;

        private void DisplayKp(double? kp, List<KpRecord>? records)
        {
            if (kp == null)
            {
                AddTile(GeomagPanel, "Planetary Kp", "—", SolarConditions.Unavailable);
                AddTile(GeomagPanel, "A index (6 h)", "—", SolarConditions.Unavailable);
                return;
            }

            AddTile(GeomagPanel, "Planetary Kp", $"{kp:0.0}", SolarConditions.Kp(kp.Value), "0 – 9");

            // Mean ap estimated from the 1-minute Kp series. NOAA publishes only about the last 6 hours;
            // the 24-hour cutoff just rejects a stale feed.
            DateTimeOffset since = DateTimeOffset.UtcNow.AddHours(-24);
            List<double> recent = records!
                .Where(x => x.KpIndex.HasValue && x.TimeTag >= since)
                .Select(x => SolarConditions.KpToAp(x.KpIndex!.Value))
                .ToList();

            if (recent.Count == 0)
            {
                AddTile(GeomagPanel, "A index (6 h)", "—", SolarConditions.Unavailable);
                return;
            }

            double a = recent.Average();
            AddTile(GeomagPanel, "A index (6 h)", $"{a:0}", SolarConditions.AIndex(a), "estimated from Kp");
        }

        private void DisplayGeomagneticScale(double? kp, JsonElement? scales)
        {
            int? g = ScaleFromNoaa(scales, "G") ?? (kp.HasValue ? SolarConditions.GeomagneticScale(kp.Value) : null);
            AddTile(GeomagPanel, "Geomagnetic Storm (G)",
                g?.ToString(CultureInfo.InvariantCulture) ?? "—",
                g.HasValue ? SolarConditions.GeomagneticScaleCondition(g.Value) : SolarConditions.Unavailable,
                "NOAA scale 0 – 5");
        }

        private void DisplayXray(List<GoesRecord>? records)
        {
            double? flux = LatestFlux(records, "0.1-0.8nm");

            if (flux == null)
            {
                AddTile(RadiationPanel, "X-ray Flux", "—", SolarConditions.Unavailable);
                return;
            }

            AddTile(RadiationPanel, "X-ray Flux", SolarConditions.XrayClass(flux.Value),
                SolarConditions.XrayFlux(flux.Value), "GOES 0.1–0.8 nm");
        }

        private void DisplayRadioBlackout(List<GoesRecord>? xray, JsonElement? scales)
        {
            double? flux = LatestFlux(xray, "0.1-0.8nm");
            int? r = ScaleFromNoaa(scales, "R") ?? (flux.HasValue ? SolarConditions.RadioBlackoutScale(flux.Value) : null);
            AddTile(RadiationPanel, "Radio Blackout (R)",
                r?.ToString(CultureInfo.InvariantCulture) ?? "—",
                r.HasValue ? SolarConditions.RadioBlackoutScaleCondition(r.Value) : SolarConditions.Unavailable,
                "NOAA scale 0 – 5");
        }

        private void DisplayProton(List<GoesRecord>? records)
        {
            double? flux = LatestFlux(records, ">=10 MeV");

            if (flux == null)
            {
                AddTile(RadiationPanel, "Proton Flux", "—", SolarConditions.Unavailable);
                return;
            }

            AddTile(RadiationPanel, "Proton Flux", $"{flux:0.##} pfu",
                SolarConditions.ProtonFlux(flux.Value), "≥10 MeV");
        }

        private void DisplayRadiationScale(List<GoesRecord>? proton, JsonElement? scales)
        {
            double? flux = LatestFlux(proton, ">=10 MeV");
            int? s = ScaleFromNoaa(scales, "S") ?? (flux.HasValue ? SolarConditions.SolarRadiationScale(flux.Value) : null);
            AddTile(RadiationPanel, "Radiation Storm (S)",
                s?.ToString(CultureInfo.InvariantCulture) ?? "—",
                s.HasValue ? SolarConditions.SolarRadiationScaleCondition(s.Value) : SolarConditions.Unavailable,
                "NOAA scale 0 – 5");
        }

        private void DisplaySolarWind(List<SolarWindRecord>? records)
        {
            SolarWindRecord? latest = records?
                .Where(x => x.Speed.HasValue)
                .OrderByDescending(x => x.TimeTag)
                .FirstOrDefault();

            if (latest == null)
            {
                AddTile(WindPanel, "Speed", "—", SolarConditions.Unavailable);
                AddTile(WindPanel, "Proton Density", "—", SolarConditions.Unavailable);
                AddTile(WindPanel, "Temperature", "—", SolarConditions.Unavailable);
                return;
            }

            AddTile(WindPanel, "Speed", $"{latest.Speed:0} km/s", SolarConditions.WindSpeed(latest.Speed!.Value));

            if (latest.Density.HasValue)
                AddTile(WindPanel, "Proton Density", $"{latest.Density:0.##} /cm³", SolarConditions.ProtonDensity(latest.Density.Value));
            else
                AddTile(WindPanel, "Proton Density", "—", SolarConditions.Unavailable);

            AddTile(WindPanel, "Temperature",
                latest.Temperature.HasValue ? $"{latest.Temperature:N0} K" : "—",
                new Condition(ConditionLevel.Unknown, "Informational"));
        }

        private void DisplayMagneticField(List<MagneticFieldRecord>? records)
        {
            MagneticFieldRecord? latest = records?
                .Where(x => x.Bt.HasValue || x.BzGsm.HasValue)
                .OrderByDescending(x => x.TimeTag)
                .FirstOrDefault();

            if (latest?.Bt is double bt)
                AddTile(WindPanel, "Magnetic Field Bt", $"{bt:0.##} nT", SolarConditions.Bt(bt));
            else
                AddTile(WindPanel, "Magnetic Field Bt", "—", SolarConditions.Unavailable);

            if (latest?.BzGsm is double bz)
                AddTile(WindPanel, "Magnetic Field Bz", $"{bz:0.##} nT", SolarConditions.Bz(bz), "south (−) drives storms");
            else
                AddTile(WindPanel, "Magnetic Field Bz", "—", SolarConditions.Unavailable);
        }

        // ---- Data helpers ----

        private static double? LatestFlux(List<GoesRecord>? records, string energy) =>
            records?
                .Where(x => x.Energy == energy && x.Flux is > 0)
                .OrderByDescending(x => x.TimeTag)
                .FirstOrDefault()?.Flux;

        /// <summary>Current (index "0") R, S or G scale from NOAA's scales product, if present.</summary>
        private static int? ScaleFromNoaa(JsonElement? scales, string key)
        {
            if (scales is not { ValueKind: JsonValueKind.Object } root
                || !root.TryGetProperty("0", out JsonElement current)
                || !current.TryGetProperty(key, out JsonElement entry)
                || !entry.TryGetProperty("Scale", out JsonElement scale))
            {
                return null;
            }

            string? text = scale.ValueKind == JsonValueKind.String ? scale.GetString() : scale.ToString();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? Math.Clamp(value, 0, 5)
                : null;
        }

        // ---- UI building ----

        private static Brush BrushFor(ConditionLevel level) =>
            (Brush)new BrushConverter().ConvertFromString(SolarConditions.HexColor(level))!;

        private static void AddTile(
            Panel parent, string label, string value, Condition condition, string? note = null)
        {
            Brush color = BrushFor(condition.Level);

            var badge = new Border
            {
                Background = color,
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = condition.Label,
                    Foreground = Brushes.White,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold
                }
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Opacity = 0.8
            });
            stack.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 22,
                FontWeight = FontWeights.Bold
            });
            stack.Children.Add(badge);
            if (note != null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = note,
                    FontSize = 10,
                    Opacity = 0.65,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            parent.Children.Add(new Border
            {
                BorderBrush = color,
                BorderThickness = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(10, 4, 14, 6),
                Margin = new Thickness(4),
                MinWidth = 150,
                Child = stack
            });
        }

        private void BuildLegend()
        {
            (ConditionLevel Level, string Text)[] entries =
            [
                (ConditionLevel.Green, "Good / quiet"),
                (ConditionLevel.Yellow, "Fair / minor"),
                (ConditionLevel.Orange, "Poor / moderate"),
                (ConditionLevel.Red, "Bad / strong"),
                (ConditionLevel.DarkRed, "Severe"),
                (ConditionLevel.Purple, "Extreme"),
                (ConditionLevel.Unknown, "No data / info")
            ];

            foreach ((ConditionLevel level, string text) in entries)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 16, 4)
                };
                row.Children.Add(new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(2),
                    Background = BrushFor(level),
                    Margin = new Thickness(0, 0, 6, 0)
                });
                row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                LegendPanel.Children.Add(row);
            }
        }
    }

    public sealed class KpRecord
    {
        [JsonPropertyName("time_tag")]
        public DateTimeOffset? TimeTag { get; set; }

        [JsonPropertyName("kp_index")]
        public double? KpIndex { get; set; }
    }

    public sealed class SolarWindRecord
    {
        [JsonPropertyName("time_tag")]
        public DateTimeOffset? TimeTag { get; set; }

        [JsonPropertyName("proton_speed")]
        public double? Speed { get; set; }

        [JsonPropertyName("proton_density")]
        public double? Density { get; set; }

        [JsonPropertyName("proton_temperature")]
        public double? Temperature { get; set; }
    }

    public sealed class MagneticFieldRecord
    {
        [JsonPropertyName("time_tag")]
        public DateTimeOffset? TimeTag { get; set; }

        [JsonPropertyName("bt")]
        public double? Bt { get; set; }

        [JsonPropertyName("bz_gsm")]
        public double? BzGsm { get; set; }
    }

    public sealed class FluxRecord
    {
        [JsonPropertyName("time_tag")]
        public DateTimeOffset? TimeTag { get; set; }

        [JsonPropertyName("flux")]
        public double? Flux { get; set; }
    }

    /// <summary>One GOES X-ray or integral-proton sample.</summary>
    public sealed class GoesRecord
    {
        [JsonPropertyName("time_tag")]
        public DateTimeOffset? TimeTag { get; set; }

        [JsonPropertyName("flux")]
        public double? Flux { get; set; }

        [JsonPropertyName("energy")]
        public string? Energy { get; set; }
    }
}
