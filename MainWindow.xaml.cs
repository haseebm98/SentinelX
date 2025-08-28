using CSDashboard.CsvMaps;
using CSDashboard.Models;
using CSDashboard.Utils;
using CsvHelper;
using CsvHelper.Configuration;
using GMap.NET;
using GMap.NET.MapProviders;
using GMap.NET.WindowsPresentation;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CSDashboard
{
    public partial class MainWindow : Window
    {
        public ObservableCollection<AssetRisk> AssetRisks { get; set; }
        public ObservableCollection<ISeries> AttackPieSeries { get; set; } = new();
        public ObservableCollection<LegendItem> AttackCategoryBreakdown { get; set; } = new();

        private readonly Dictionary<string, (double[] x, double[] y)> _aleCurvesSimple = new();
        private readonly Dictionary<string, List<(string feature, double value)>> _shapByAsset = new();
        private readonly Dictionary<string, List<(string feature, double value)>> _limeByAsset = new();

        private CancellationTokenSource _udpCts;
        private readonly ObservableCollection<string> _feed = new();
        private const int UdpPort = 5005;

        private sealed class MarkerInfo
        {
            public LiveEvent Evt { get; init; }
            public Ellipse Dot { get; init; }
            public Storyboard Blink { get; set; }
            public GMapMarker Marker { get; init; }
        }

        private sealed class MetaPacket
        {
            public string Kind { get; set; }                         // "meta"
            public List<PermutationImportance> Permutation { get; set; }
            public List<AlePoint> Ale { get; set; }
        }


        private readonly Dictionary<string, MarkerInfo> _markerById = new();

        public MainWindow()
        {
            InitializeComponent();

            LoadAssetRisks();
            LoadPieChart();
            LoadAttackTimeline();
            LoadLocalExplainability();
            LoadGlobalExplainability_Simple();

            RiskScoreDataGrid.ItemsSource = AssetRisks.Take(10).ToList();
            FullRiskScoreDataGrid.ItemsSource = AssetRisks;

            try { IncomingFeedList.ItemsSource = _feed; } catch {}

            DataContext = this;
        }


        private static bool TryParseDouble(string s, out double v) =>
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v);

        private static string GetBy(IDictionary<string, object> dict, IDictionary<string, string> keyMap, params string[] candidates)
        {
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                // find actual key by case-insensitive lookup
                foreach (var kv in keyMap)
                {
                    if (kv.Key.Equals(c, StringComparison.OrdinalIgnoreCase))
                    {
                        if (dict.TryGetValue(kv.Value, out var val))
                            return Convert.ToString(val, CultureInfo.InvariantCulture);
                    }
                }
            }
            return null;
        }

        private static readonly (string Name, double Lat, double Lon, int W)[] UK_CITY_POOL = new[]
        {
            ("London",           51.5074,  -0.1278, 8),
            ("Birmingham",       52.4862,  -1.8904, 4),
            ("Manchester",       53.4808,  -2.2426, 4),
            ("Leeds",            53.8008,  -1.5491, 3),
            ("Glasgow",          55.8642,  -4.2518, 3),
            ("Edinburgh",        55.9533,  -3.1883, 3),
            ("Sheffield",        53.3811,  -1.4701, 2),
            ("Nottingham",       52.9548,  -1.1581, 2),
            ("Leicester",        52.6369,  -1.1398, 2),
            ("Bristol",          51.4545,  -2.5879, 2),
            ("Cardiff",          51.4816,  -3.1791, 2),
            ("Newcastle",        54.9783,  -1.6178, 2),
            ("Coventry",         52.4068,  -1.5197, 2),
            ("Bradford",         53.7950,  -1.7594, 2),
            ("Wolverhampton",    52.5862,  -2.1280, 1),
            ("Derby",            52.9225,  -1.4746, 1),
            ("Stoke-on-Trent",   53.0027,  -2.1794, 1),
            ("Reading",          51.4543,  -0.9781, 1),
            ("Milton Keynes",    52.0406,  -0.7594, 1),
            ("Northampton",      52.2405,  -0.9027, 1),
            ("Oxford",           51.7520,  -1.2577, 1),
            ("Cambridge",        52.2053,   0.1218, 1),
            ("Peterborough",     52.5695,  -0.2405, 1),
            ("York",             53.9590,  -1.0815, 1),
            ("Huddersfield",     53.6457,  -1.7850, 1),
            ("Warrington",       53.3925,  -2.5802, 1),
            ("Preston",          53.7590,  -2.6993, 1),
            ("Belfast",          54.5973,  -5.9301, 2),
            ("Newport",          51.5842,  -2.9977, 1)
        };


        private static (double lat, double lon) PseudoLatLonFromAsset(string assetOrIp)
        {
            uint h = 2166136261;
            foreach (char ch in (assetOrIp ?? "unknown"))
            {
                h ^= ch;
                h *= 16777619;
            }

            int totalW = 0;
            for (int i = 0; i < UK_CITY_POOL.Length; i++) totalW += UK_CITY_POOL[i].W;

            uint rPick = (totalW > 0) ? (h % (uint)totalW) : 0u;
            int acc = 0;
            var city = UK_CITY_POOL[0];
            foreach (var c in UK_CITY_POOL)
            {
                acc += c.W;
                if (rPick < acc) { city = c; break; }
            }

            uint h2 = h * 2246822519u + 3266489917u;
            double u = ((h2 & 0xFFFF) / 65535.0);          // 0..1
            double v = (((h2 >> 16) & 0xFFFF) / 65535.0);  // 0..1
            double meters = 500 + 2000 * u;
            double angle = 2 * Math.PI * v;

            double dLat = (meters * Math.Cos(angle)) / 111_320.0;
            double dLon = (meters * Math.Sin(angle)) / (111_320.0 * Math.Cos(city.Lat * Math.PI / 180.0));

            return (city.Lat + dLat, city.Lon + dLon);
        }

        private readonly Dictionary<string, (int Count, double Sum)> _severityStats = new();

        private static string AssetKey(string assetOrId) => (assetOrId ?? "unknown").ToLowerInvariant();

        private static int BucketFromMean(double mean)
        {
            var b = (int)Math.Round(mean, MidpointRounding.AwayFromZero);
            return Math.Min(5, Math.Max(1, b));
        }
        private static string FormatLocalXai(string xai, int maxItems = 6)
        {
            if (string.IsNullOrWhiteSpace(xai)) return "—";
            var body = xai.StartsWith("SHAP:", StringComparison.OrdinalIgnoreCase)
                ? xai.Substring(5).Trim()
                : xai.Trim();

            var items = body.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim())
                            .Where(s => s.Length > 0)
                            .Take(maxItems)
                            .ToArray();

            if (items.Length == 0) return body;
            return "Top factors:\n" + string.Join("\n", items.Select(s => "• " + s));
        }

        private static List<PermutationImportance> ParsePermPayload(string json)
        {
            var list = new List<PermutationImportance>();
            if (string.IsNullOrWhiteSpace(json)) return list;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("items", out var items) &&
                    items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in items.EnumerateArray())
                    {
                        var feature = it.TryGetProperty("feature", out var f) ? f.GetString() : null;
                        double mean = it.TryGetProperty("importance_mean", out var m) && m.TryGetDouble(out var d) ? d : double.NaN;
                        if (!string.IsNullOrWhiteSpace(feature) && !double.IsNaN(mean))
                            list.Add(new PermutationImportance { Feature = feature, ImportanceMean = mean });
                    }
                }
            }
            catch { /* ignore bad JSON */ }
            return list;
        }

        private static List<AlePoint> ParseAlePayload(string json)
        {
            var pts = new List<AlePoint>();
            if (string.IsNullOrWhiteSpace(json)) return pts;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var featBlock in doc.RootElement.EnumerateArray())
                    {
                        var feature = featBlock.TryGetProperty("feature", out var f) ? f.GetString() : null;
                        if (string.IsNullOrWhiteSpace(feature)) continue;

                        var xs = featBlock.TryGetProperty("x", out var xv) && xv.ValueKind == JsonValueKind.Array
                            ? xv.EnumerateArray().Select(e => e.TryGetDouble(out var d) ? d : double.NaN).ToArray()
                            : Array.Empty<double>();
                        var ys = featBlock.TryGetProperty("y", out var yv) && yv.ValueKind == JsonValueKind.Array
                            ? yv.EnumerateArray().Select(e => e.TryGetDouble(out var d) ? d : double.NaN).ToArray()
                            : Array.Empty<double>();

                        int n = Math.Min(xs.Length, ys.Length);
                        for (int i = 0; i < n; i++)
                        {
                            if (double.IsNaN(xs[i]) || double.IsNaN(ys[i])) continue;
                            pts.Add(new AlePoint { Feature = feature, Center = xs[i], Ale = ys[i] });
                        }
                    }
                }
            }
            catch { /* ignore bad JSON */ }
            return pts;
        }


        private void LoadLocalExplainability()
        {
            try
            {
                _shapByAsset.Clear();
                if (AssetRisks != null)
                {
                    foreach (var r in AssetRisks)
                    {
                        var list = FeatureStringParser.Parse(r.TopFeatures);
                        if (list.Count > 0) _shapByAsset[r.DstIP] = list;
                    }
                }

                _limeByAsset.Clear();
                var limePath = "unsw_lime_per_asset.csv";
                if (File.Exists(limePath))
                {
                    using var sr = new StreamReader(limePath);
                    using var csv = new CsvReader(sr, new CsvConfiguration(CultureInfo.InvariantCulture) { DetectDelimiter = true });
                    foreach (var row in csv.GetRecords<LimePerAssetRow>())
                    {
                        var list = FeatureStringParser.Parse(row.top_features_by_lime);
                        if (list.Count > 0) _limeByAsset[row.dstip] = list;
                    }
                }

                var allAssets = _shapByAsset.Keys.Concat(_limeByAsset.Keys).Distinct().OrderBy(x => x).ToList();
                AssetSelector.SelectionChanged -= AssetSelector_SelectionChanged;
                AssetSelector.ItemsSource = allAssets;
                if (AssetSelector.Items.Count > 0) AssetSelector.SelectedIndex = 0;
                AssetSelector.SelectionChanged += AssetSelector_SelectionChanged;

                if (AssetSelector.SelectedItem is string asset)
                    DrawShapLimeForAsset(asset);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to load SHAP/LIME views: " + ex.Message);
            }
        }

        private void AssetSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            if (AssetSelector.SelectedItem is string asset) DrawShapLimeForAsset(asset);
        }

        private void DrawShapLimeForAsset(string asset, int topK = 5)
        {
            var axisPaint = new SolidColorPaint(SKColor.Parse("#EAF2FF"));
            var gridPaint = new SolidColorPaint(SKColor.Parse("#3A425C")) { StrokeThickness = 1 };
            var shapFill = new SolidColorPaint(SKColor.Parse("#4c9cb9"));
            var limeFill = new SolidColorPaint(SKColor.Parse("#ec8b33"));

            // SHAP
            {
                var data = (_shapByAsset.TryGetValue(asset, out var L) ? L : new())
                           .OrderByDescending(t => t.Item2).Take(topK).ToList();
                var labels = data.Select(t => t.Item1).Reverse().ToArray();
                var values = data.Select(t => t.Item2).Reverse().ToArray();

                ShapChart.Series = new ISeries[]
                {
                    new RowSeries<double> { Values = values, Stroke = null, Fill = shapFill, MaxBarWidth = 26 }
                };
                ShapChart.YAxes = new[]
                {
                    new Axis { Labels = labels, LabelsPaint = axisPaint, SeparatorsPaint = gridPaint,
                               Name = "Feature", NamePaint = axisPaint, TextSize = 11, NameTextSize = 12 }
                };
                ShapChart.XAxes = new[]
                {
                    new Axis { LabelsPaint = axisPaint, SeparatorsPaint = gridPaint, Name = "Mean |SHAP|",
                               NamePaint = axisPaint, MinLimit = 0, Labeler = v => v.ToString("0.###"),
                               TextSize = 11, NameTextSize = 12 }
                };
                ShapChart.AnimationsSpeed = TimeSpan.FromMilliseconds(250);
                ShapChart.Padding = new Thickness(8);
            }

            // LIME
            {
                var data = (_limeByAsset.TryGetValue(asset, out var L) ? L : new())
                           .OrderByDescending(t => t.Item2).Take(topK).ToList();
                var labels = data.Select(t => t.Item1).Reverse().ToArray();
                var values = data.Select(t => t.Item2).Reverse().ToArray();

                LimeChart.Series = new ISeries[]
                {
                    new RowSeries<double> { Values = values, Stroke = null, Fill = limeFill, MaxBarWidth = 26 }
                };
                LimeChart.YAxes = new[]
                {
                    new Axis { Labels = labels, LabelsPaint = axisPaint, SeparatorsPaint = gridPaint,
                               Name = "Feature", NamePaint = axisPaint, TextSize = 11, NameTextSize = 12 }
                };
                LimeChart.XAxes = new[]
                {
                    new Axis { LabelsPaint = axisPaint, SeparatorsPaint = gridPaint, Name = "Mean |weight|",
                               NamePaint = axisPaint, MinLimit = 0, Labeler = v => v.ToString("0.###"),
                               TextSize = 11, NameTextSize = 12 }
                };
                LimeChart.AnimationsSpeed = TimeSpan.FromMilliseconds(250);
                LimeChart.Padding = new Thickness(8);
            }
        }

        public void LoadAttackTimeline()
        {
            try
            {
                var json = File.ReadAllText("attack_timeline.json");
                var data = JsonSerializer.Deserialize<List<AttackTimePoint>>(json);
                if (data == null || data.Count == 0) return;

                static DateTime ParseWhen(string s)
                {
                    if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var epoch))
                    { if (epoch > 1e12) epoch /= 1000.0; return DateTimeOffset.FromUnixTimeSeconds((long)epoch).LocalDateTime; }
                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt)) return dt;
                    return DateTime.Now;
                }

                var times = data.Select(d => ParseWhen(d.stime)).ToArray();
                var counts = data.Select(d => (double)d.count).ToArray();

                int targetLabels = 8;
                int step = Math.Max(1, (int)Math.Ceiling(counts.Length / (double)targetLabels));
                bool oneDay = times.Select(t => t.Date).Distinct().Count() == 1;
                string fmt = oneDay ? "HH:mm" : "dd MMM HH:mm";
                string LabelAt(int i) => (i >= 0 && i < times.Length) ? times[i].ToString(fmt, CultureInfo.InvariantCulture) : string.Empty;

                var accent = SKColor.Parse("#4994b0");
                var text = SKColor.Parse("#EAF2FF");
                var grid = SKColor.Parse("#3A425C");

                var textPaint = new SolidColorPaint(text);
                var gridPaint = new SolidColorPaint(grid) { StrokeThickness = 1 };

                var series = new LineSeries<double>
                {
                    Values = counts,
                    Stroke = new SolidColorPaint(accent) { StrokeThickness = 2 },
                    Fill = new SolidColorPaint(new SKColor(accent.Red, accent.Green, accent.Blue, 40)),
                    GeometrySize = 0,
                    LineSmoothness = 0.2
                };

                AttackTimelineChart.Series = new ISeries[] { series };

                double ymax = counts.Length > 0 ? counts.Max() : 0;
                double ypad = ymax <= 0 ? 1 : Math.Ceiling(ymax * 1.15);

                AttackTimelineChart.XAxes = new[]
                {
                    new Axis
                    {
                        TextSize = 10, NameTextSize = 12,
                        MinStep = step,
                        LabelsRotation = 0,
                        Labeler = v => LabelAt((int)Math.Round(v)),
                        LabelsPaint = textPaint,
                        SeparatorsPaint = gridPaint,
                        TicksPaint = null,
                        Name = "Time",
                        NamePaint = textPaint
                    }
                };

                AttackTimelineChart.YAxes = new[]
                {
                    new Axis
                    {
                        TextSize = 11, NameTextSize = 12,
                        MinLimit = 0, MaxLimit = ypad,
                        LabelsPaint = textPaint,
                        SeparatorsPaint = gridPaint,
                        TicksPaint = null,
                        Name = "Attack Count",
                        NamePaint = textPaint,
                        Labeler = v => v.ToString("0", CultureInfo.InvariantCulture)
                    }
                };

                AttackTimelineChart.AnimationsSpeed = TimeSpan.FromMilliseconds(300);
                AttackTimelineChart.ZoomMode = LiveChartsCore.Measure.ZoomAndPanMode.X;
                AttackTimelineChart.Padding = new Thickness(8);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to load attack timeline: " + ex.Message);
            }
        }

        private void LoadPieChart()
        {
            try
            {
                var json = File.ReadAllText("attack_pie.json");
                var categories = JsonSerializer.Deserialize<List<AttackCategory>>(json) ?? new();
                if (categories.Count == 0) return;

                int totalCount = categories.Sum(c => c.count);
                var min = categories.Min(c => c.count);
                var max = categories.Max(c => c.count);
                double minOffset = 40, maxOffset = 140;

                double MapOffset(int v)
                {
                    if (max == min) return (minOffset + maxOffset) / 2.0;
                    return minOffset + (v - min) * (maxOffset - minOffset) / (double)(max - min);
                }

                SKColor GetColor(string category) => category.ToLowerInvariant() switch
                {
                    "normal" => SKColor.Parse("#4c9cb9"),
                    "generic" => SKColor.Parse("#ec8b33"),
                    "exploits" => SKColor.Parse("#f4ba41"),
                    "fuzzers" => SKColor.Parse("#f46341"),
                    "dos" => SKColor.Parse("#fa7397"),
                    "reconnaissance" => SKColor.Parse("#FFCA28"),
                    "analysis" => SKColor.Parse("#26A69A"),
                    "backdoor" => SKColor.Parse("#8D6E63"),
                    "shellcode" => SKColor.Parse("#EC407A"),
                    "worms" => SKColor.Parse("#7E57C2"),
                    _ => SKColor.Parse("#90A4AE")
                };

                AttackPieSeries.Clear();
                AttackCategoryBreakdown.Clear();

                foreach (var cat in categories.OrderByDescending(c => c.count))
                {
                    var color = GetColor(cat.attack_cat);
                    AttackPieSeries.Add(new PieSeries<int>
                    {
                        Values = new[] { cat.count },
                        Name = cat.attack_cat,
                        InnerRadius = 40,
                        OuterRadiusOffset = MapOffset(cat.count),
                        Fill = new SolidColorPaint(color),
                        Pushout = 10,
                        HoverPushout = 20
                    });

                    AttackCategoryBreakdown.Add(new LegendItem
                    {
                        Label = $"{cat.attack_cat} - {((double)cat.count / totalCount * 100):F1}%",
                        ColorBrush = new SolidColorBrush(Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue))
                    });
                }

                DataContext = null;
                DataContext = this;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Failed to load pie chart: " + ex.Message);
            }
        }

        private void LoadGlobalExplainability_Simple()
        {
            var textPaint = new SolidColorPaint(SKColor.Parse("#EAF2FF"));
            var gridPaint = new SolidColorPaint(SKColor.Parse("#3A425C")) { StrokeThickness = 1 };
            var accent = SKColor.Parse("#4994b0");

            // Permutation Importance
            try
            {
                var permPath = "unsw_permutation_importance_global.csv";
                if (File.Exists(permPath))
                {
                    using var sr = new StreamReader(permPath);
                    using var csv = new CsvReader(sr, new CsvConfiguration(CultureInfo.InvariantCulture) { DetectDelimiter = true });

                    csv.Context.RegisterClassMap<PermutationImportanceMap>();
                    var rows = csv.GetRecords<PermutationImportance>()
                                  .OrderByDescending(r => r.ImportanceMean)
                                  .Take(10)
                                  .ToList();

                    var labels = rows.Select(r => r.Feature).ToArray();
                    var values = rows.Select(r => Math.Max(0, r.ImportanceMean)).ToArray();

                    PermChart.Series = new ISeries[] { new ColumnSeries<double> { Values = values, Stroke = null, Fill = new SolidColorPaint(accent), MaxBarWidth = 36 } };
                    PermChart.XAxes = new[] { new Axis { Labels = labels, LabelsPaint = textPaint, SeparatorsPaint = gridPaint, LabelsRotation = 20, Name = "Feature", NamePaint = textPaint, TextSize = 11, NameTextSize = 12, MinStep = 1 } };
                    PermChart.YAxes = new[] { new Axis { LabelsPaint = textPaint, SeparatorsPaint = gridPaint, Labeler = v => v.ToString("0.###", CultureInfo.InvariantCulture), Name = "Importance", NamePaint = textPaint, TextSize = 11, NameTextSize = 12, MinLimit = 0 } };
                    PermChart.AnimationsSpeed = TimeSpan.FromMilliseconds(300);
                }
            }
            catch (Exception ex) { MessageBox.Show("Failed to load permutation importance: " + ex.Message); }

            // ALE 
            try
            {
                var alePath = "unsw_ale_curves.csv";
                if (!File.Exists(alePath)) return;

                using var sr = new StreamReader(alePath);
                using var csv = new CsvReader(sr, new CsvConfiguration(CultureInfo.InvariantCulture) { DetectDelimiter = true });

                csv.Context.RegisterClassMap<AlePointMap>();
                var rows = csv.GetRecords<AlePoint>().ToList();

                _aleCurvesSimple.Clear();
                foreach (var g in rows.GroupBy(r => r.Feature))
                    _aleCurvesSimple[g.Key] = (g.Select(r => r.Center).ToArray(), g.Select(r => r.Ale).ToArray());

                AleFeatureComboSimple.SelectionChanged -= AleFeatureComboSimple_SelectionChanged;
                AleFeatureComboSimple.ItemsSource = _aleCurvesSimple.Keys.OrderBy(k => k).ToList();
                if (AleFeatureComboSimple.Items.Count > 0) AleFeatureComboSimple.SelectedIndex = 0;
                AleFeatureComboSimple.SelectionChanged += AleFeatureComboSimple_SelectionChanged;

                if (AleFeatureComboSimple.SelectedItem is string first)
                    RenderAleLC(first, textPaint, gridPaint, accent);
            }
            catch (Exception ex) { MessageBox.Show("Failed to load ALE curves: " + ex.Message); }
        }

        private void RenderAleLC(string feature, SolidColorPaint textPaint, SolidColorPaint gridPaint, SKColor accent)
        {
            if (!_aleCurvesSimple.TryGetValue(feature, out var curve)) return;

            var pts = curve.x.Zip(curve.y, (x, y) => new LiveChartsCore.Defaults.ObservablePoint(x, y)).ToArray();

            AleChart.Series = new ISeries[]
            {
                new LineSeries<LiveChartsCore.Defaults.ObservablePoint>
                {
                    Values = pts, Stroke = new SolidColorPaint(accent){ StrokeThickness = 2 },
                    Fill = null, GeometrySize = 0, LineSmoothness = 0.2
                }
            };
            AleChart.XAxes = new[] { new Axis { LabelsPaint = textPaint, SeparatorsPaint = gridPaint, Name = "Scaled value", NamePaint = textPaint, TextSize = 11, NameTextSize = 12 } };
            AleChart.YAxes = new[] { new Axis { LabelsPaint = textPaint, SeparatorsPaint = gridPaint, Name = "ALE (Δ probability)", NamePaint = textPaint, Labeler = v => v.ToString("+0.000;-0.000;0", CultureInfo.InvariantCulture), TextSize = 11, NameTextSize = 12 } };
            AleChart.AnimationsSpeed = TimeSpan.FromMilliseconds(300);
        }

        private void AleFeatureComboSimple_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            var textPaint = new SolidColorPaint(SKColor.Parse("#EAF2FF"));
            var gridPaint = new SolidColorPaint(SKColor.Parse("#3A425C")) { StrokeThickness = 1 };
            var accent = SKColor.Parse("#4994b0");
            if (AleFeatureComboSimple.SelectedItem is string feat) RenderAleLC(feat, textPaint, gridPaint, accent);
        }

        private void LoadAssetRisks()
        {
            try
            {
                var config = new CsvConfiguration(CultureInfo.InvariantCulture)
                {
                    HasHeaderRecord = true,
                    PrepareHeaderForMatch = args => args.Header.Trim(),
                    DetectDelimiter = true
                };

                using var reader = new StreamReader("unsw_asset_risk_with_xai.csv");
                using var csv = new CsvReader(reader, config);
                csv.Context.RegisterClassMap<AssetRiskMap>();

                var records = csv.GetRecords<AssetRisk>().OrderByDescending(r => r.RiskScore).ToList();
                AssetRisks = new ObservableCollection<AssetRisk>(records);

                RiskScoreDataGrid.ItemsSource = AssetRisks.Take(12).ToList();
                FullRiskScoreDataGrid.ItemsSource = AssetRisks;
            }
            catch (Exception ex) { MessageBox.Show("Failed to load asset risks: " + ex.Message); }
        }

        private void ViewAllAssetRisks_Click(object sender, MouseButtonEventArgs e)
        {
            MainTabControl.SelectedItem = FullAssetRiskTab;
        }


        private void UKMap_Loaded(object sender, RoutedEventArgs e)
        {
            GMaps.Instance.Mode = AccessMode.ServerAndCache;
            UKMap.CacheLocation = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CSDashboardMapCache");

            UKMap.MapProvider = OpenStreetMapProvider.Instance; // OSM tiles
            UKMap.Position = new PointLatLng(54.5, -2.5);       // UK center
            UKMap.MinZoom = 3;
            UKMap.MaxZoom = 17;
            UKMap.Zoom = 5;

        }

        private volatile bool _udpPaused = false;
        private CancellationTokenSource _txCts;
        private volatile bool _txPaused = false;
        private const string CsvReplayPath = "wpf_all_in_one.csv";
        private const int ReplayRatePerSec = 2;


        private void StartUdp_Click(object sender, RoutedEventArgs e)
        {
            if (_udpCts != null)
            {
                if (_udpPaused)
                {
                    _udpPaused = false;
                    _feed.Insert(0, $"[{DateTime.Now:T}] UDP resumed.");
                }
                return;
            }

            _severityStats.Clear();

            _udpCts = new CancellationTokenSource();
            _udpPaused = false;
            _ = Task.Run(() => UdpLoopAsync(_udpCts.Token));
            _feed.Insert(0, $"[{DateTime.Now:T}] UDP listening on {UdpPort}...");
        }

        private void StartCsvSend_Click(object sender, RoutedEventArgs e)
        {
            if (_txCts != null)
            {
                if (_txPaused)
                {
                    _txPaused = false;
                    _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay resumed.");
                }
                return;
            }

            if (!File.Exists(CsvReplayPath))
            {
                MessageBox.Show($"CSV not found: {CsvReplayPath}");
                return;
            }

            _severityStats.Clear();

            _txCts = new CancellationTokenSource();
            _txPaused = false;
            _ = Task.Run(() => TransmitCsvAsync(CsvReplayPath, ReplayRatePerSec, _txCts.Token));
            _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay started: {CsvReplayPath} @ {ReplayRatePerSec}/s");
        }


        private void PauseUdp_Click(object sender, RoutedEventArgs e)
        {
            if (_udpCts == null)
            {
                _feed.Insert(0, $"[{DateTime.Now:T}] UDP not running.");
                return;
            }

            _udpPaused = !_udpPaused;
            _feed.Insert(0, _udpPaused ? $"[{DateTime.Now:T}] UDP paused."
                                       : $"[{DateTime.Now:T}] UDP resumed.");
        }


        private void ClearMarkers_Click(object sender, RoutedEventArgs e)
        {
            foreach (var kv in _markerById.Values) kv.Blink?.Stop();
            _markerById.Clear();
            _severityStats.Clear();

            UKMap?.Markers.Clear();

            try { LocalXaiText.Text = "Hover a marker to see details..."; } catch { }
            _feed.Insert(0, $"[{DateTime.Now:T}] Cleared markers.");
        }


        private async Task UdpLoopAsync(CancellationToken ct)
        {
            using var udp = new UdpClient(UdpPort);
            var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_udpPaused)
                    {
                        await Task.Delay(100, ct);
                        continue;
                    }

                    var result = await udp.ReceiveAsync(ct);
                    var json = Encoding.UTF8.GetString(result.Buffer);

                    bool isMeta = false;
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        if (doc.RootElement.TryGetProperty("kind", out var k) &&
                            string.Equals(k.GetString(), "meta", StringComparison.OrdinalIgnoreCase))
                            isMeta = true;
                    }
                    catch { /* ignore bad JSON */ }

                    if (isMeta)
                    {
                        MetaPacket meta = null;
                        try { meta = JsonSerializer.Deserialize<MetaPacket>(json, jsonOptions); } catch { }
                        if (meta != null)
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                ApplyGlobalXaiFromMeta(meta.Permutation ?? new(), meta.Ale ?? new());
                                _feed.Insert(0, $"[{DateTime.Now:T}] META received → Global XAI updated.");
                            }, DispatcherPriority.Background, ct);
                        }
                        continue;
                    }

                    LiveEvent ev = null;
                    try { ev = JsonSerializer.Deserialize<LiveEvent>(json, jsonOptions); } catch { /* ignore */ }
                    if (ev != null)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            _feed.Insert(0, $"[{DateTime.Now:T}] {ev.Asset} sev={ev.Severity} @ ({ev.Lat:F3},{ev.Lon:F3})");
                            if (_feed.Count > 500) _feed.RemoveAt(_feed.Count - 1);
                            PlaceOrUpdateMarkerGMap(ev);
                        }, DispatcherPriority.Background, ct);
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    await Dispatcher.InvokeAsync(() => _feed.Insert(0, "UDP error: " + ex.Message));
                    await Task.Delay(250, ct);
                }
            }
        }

        private void ApplyGlobalXaiFromMeta(List<PermutationImportance> perm, List<AlePoint> ale)
        {
            var textPaint = new SolidColorPaint(SKColor.Parse("#EAF2FF"));
            var gridPaint = new SolidColorPaint(SKColor.Parse("#3A425C")) { StrokeThickness = 1 };
            var accent = SKColor.Parse("#4994b0");

            if (perm != null && perm.Count > 0)
            {
                var top = perm.OrderByDescending(p => p.ImportanceMean).Take(10).ToList();
                var labels = top.Select(p => p.Feature).ToArray();
                var values = top.Select(p => Math.Max(0, p.ImportanceMean)).ToArray();

                PermChart.Series = new ISeries[]
                {
            new ColumnSeries<double> { Values = values, Stroke = null, Fill = new SolidColorPaint(accent), MaxBarWidth = 36 }
                };
                PermChart.XAxes = new[]
                {
            new Axis { Labels = labels, LabelsPaint = textPaint, SeparatorsPaint = gridPaint, LabelsRotation = 20,
                       Name = "Feature", NamePaint = textPaint, TextSize = 11, NameTextSize = 12, MinStep = 1 }
        };
                PermChart.YAxes = new[]
                {
            new Axis { LabelsPaint = textPaint, SeparatorsPaint = gridPaint,
                       Labeler = v => v.ToString("0.###", CultureInfo.InvariantCulture),
                       Name = "Importance", NamePaint = textPaint, TextSize = 11, NameTextSize = 12, MinLimit = 0 }
        };
            }

            if (ale != null && ale.Count > 0)
            {
                var prev = AleFeatureComboSimple.SelectedItem as string;

                _aleCurvesSimple.Clear();
                foreach (var g in ale.GroupBy(a => a.Feature))
                    _aleCurvesSimple[g.Key] = (g.Select(x => x.Center).ToArray(),
                                               g.Select(x => x.Ale).ToArray());

                AleFeatureComboSimple.SelectionChanged -= AleFeatureComboSimple_SelectionChanged;
                AleFeatureComboSimple.ItemsSource = _aleCurvesSimple.Keys.OrderBy(k => k).ToList();
                if (!string.IsNullOrWhiteSpace(prev) && _aleCurvesSimple.ContainsKey(prev))
                    AleFeatureComboSimple.SelectedItem = prev;
                else if (AleFeatureComboSimple.Items.Count > 0)
                    AleFeatureComboSimple.SelectedIndex = 0;

                AleFeatureComboSimple.SelectionChanged += AleFeatureComboSimple_SelectionChanged;

                if (AleFeatureComboSimple.SelectedItem is string feat)
                    RenderAleLC(feat, textPaint, gridPaint, accent);
            }
        }

        private void PauseCsvSend_Click(object sender, RoutedEventArgs e)
        {
            if (_txCts == null)
            {
                _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay not running.");
                return;
            }

            _txPaused = !_txPaused;
            _feed.Insert(0, _txPaused ? $"[{DateTime.Now:T}] CSV replay paused."
                                      : $"[{DateTime.Now:T}] CSV replay resumed.");
        }

        private async Task TransmitCsvAsync(string path, int ratePerSec, CancellationToken ct)
        {
            var delay = TimeSpan.FromMilliseconds(Math.Max(1, 1000 / Math.Max(1, ratePerSec)));
            var endpoint = new IPEndPoint(IPAddress.Loopback, UdpPort);
            var jsonOptions = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

            int flowsSent = 0;

            var permFromMeta = new List<PermutationImportance>();
            var aleFromMeta = new List<AlePoint>();

            try
            {
                using var client = new UdpClient();
                using var sr = new StreamReader(path);
                using var csv = new CsvReader(sr, new CsvConfiguration(CultureInfo.InvariantCulture)
                {
                    DetectDelimiter = true,
                    IgnoreBlankLines = true,
                    PrepareHeaderForMatch = args => args.Header?.Trim()
                });

                var records = csv.GetRecords<dynamic>();

                foreach (var dyn in records)
                {
                    ct.ThrowIfCancellationRequested();
                    while (_txPaused) { await Task.Delay(100, ct); }

                    var dict = (IDictionary<string, object>)dyn;

                    var keyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var k in dict.Keys)
                    {
                        var ks = k?.ToString() ?? string.Empty;
                        if (!keyMap.ContainsKey(ks)) keyMap[ks] = ks;
                    }

                    string RT = GetBy(dict, keyMap, "record_type") ?? string.Empty;
                    string metaKind = GetBy(dict, keyMap, "meta_kind") ?? string.Empty;

                    if (RT.Equals("META", StringComparison.OrdinalIgnoreCase))
                    {
                        var payl = GetBy(dict, keyMap, "meta_payload") ?? string.Empty;

                        if (metaKind.Equals("PERM_IMPORTANCE", StringComparison.OrdinalIgnoreCase))
                        {
                            var list = ParsePermPayload(payl);
                            if (list.Count > 0) permFromMeta = list;
                        }
                        else if (metaKind.Equals("ALE", StringComparison.OrdinalIgnoreCase))
                        {
                            var pts = ParseAlePayload(payl);
                            if (pts.Count > 0) aleFromMeta = pts;
                        }
                        continue;
                    }

                    if (!RT.Equals("FLOW", StringComparison.OrdinalIgnoreCase))
                        continue; // unknown row type

                    var asset = GetBy(dict, keyMap, "dstip", "asset") ?? "unknown";

                    int sevFromRisk = 0, sevFromPred = 0;
                    if (TryParseDouble(GetBy(dict, keyMap, "asset_risk_score"), out var rs))
                        sevFromRisk = (int)Math.Clamp(Math.Ceiling(rs / 20.0), 1, 5);
                    if (TryParseDouble(GetBy(dict, keyMap, "pred_score"), out var p))
                        sevFromPred = (int)Math.Clamp(Math.Ceiling(p * 5.0), 1, 5);
                    int severity = Math.Max(1, Math.Max(sevFromRisk, sevFromPred));
                    string xai = GetBy(dict, keyMap, "lime_top_terms");
                    if (string.IsNullOrWhiteSpace(xai))
                    {
                        var t1f = GetBy(dict, keyMap, "shap_top1_feat");
                        var t1c = GetBy(dict, keyMap, "shap_top1_contrib");
                        var t2f = GetBy(dict, keyMap, "shap_top2_feat");
                        var t2c = GetBy(dict, keyMap, "shap_top2_contrib");
                        var t3f = GetBy(dict, keyMap, "shap_top3_feat");
                        var t3c = GetBy(dict, keyMap, "shap_top3_contrib");

                        xai = "SHAP: " + string.Join("; ",
                                new[]
                                {
                            (!string.IsNullOrWhiteSpace(t1f) && !string.IsNullOrWhiteSpace(t1c)) ? $"{t1f} ({t1c})" : null,
                            (!string.IsNullOrWhiteSpace(t2f) && !string.IsNullOrWhiteSpace(t2c)) ? $"{t2f} ({t2c})" : null,
                            (!string.IsNullOrWhiteSpace(t3f) && !string.IsNullOrWhiteSpace(t3c)) ? $"{t3f} ({t3c})" : null
                                }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    }

                    double lat, lon;
                    if (TryParseDouble(GetBy(dict, keyMap, "lat", "latitude", "dst_lat"), out lat) &&
                        TryParseDouble(GetBy(dict, keyMap, "lon", "lng", "longitude", "dst_lon"), out lon))
                    {
                    }
                    else
                    {
                        (lat, lon) = PseudoLatLonFromAsset(asset); // <-- UK placement
                    }

                    var ev = new LiveEvent
                    {
                        Id = (asset ?? "unknown").ToLowerInvariant(),
                        Asset = asset,
                        Lat = lat,
                        Lon = lon,
                        Severity = severity,
                        Xai = xai ?? string.Empty,
                        Timestamp = DateTime.UtcNow
                    };

                    var payload = JsonSerializer.Serialize(ev, jsonOptions);
                    var bytes = Encoding.UTF8.GetBytes(payload);
                    await client.SendAsync(bytes, bytes.Length, endpoint);
                    flowsSent++;

                    await Task.Delay(delay, ct);
                }
                if (permFromMeta.Count > 0 || aleFromMeta.Count > 0)
                {
                    var meta = new MetaPacket
                    {
                        Kind = "meta",
                        Permutation = permFromMeta,
                        Ale = aleFromMeta
                    };
                    var metaJson = JsonSerializer.Serialize(meta, jsonOptions);
                    var metaBytes = Encoding.UTF8.GetBytes(metaJson);
                    await client.SendAsync(metaBytes, metaBytes.Length, endpoint);
                }

                await Dispatcher.InvokeAsync(() =>
                    _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay complete: {flowsSent} flow(s) + META sent."));
            }
            catch (OperationCanceledException)
            {
                await Dispatcher.InvokeAsync(() => _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay cancelled."));
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _feed.Insert(0, $"CSV replay error: {ex.Message}"));
            }
            finally
            {
                _txCts = null;
                _txPaused = false;
            }
        }

        private void PlaceOrUpdateMarkerGMap(LiveEvent ev)
        {
            if (string.IsNullOrWhiteSpace(ev.Id))
                ev.Id = Guid.NewGuid().ToString("N");

            if (!_markerById.TryGetValue(ev.Id, out var info))
            {
                double size = 15 + ev.Severity * 5;

                var dot = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Stroke = Brushes.White,
                    StrokeThickness = 1.0,
                    Fill = SeverityBrush(ev.Severity),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{ev.Asset}\nSeverity: {ev.Severity}\n({ev.Lat:F4},{ev.Lon:F4})\n\n{ev.Xai}"
                };

                dot.Effect = new DropShadowEffect
                {
                    ShadowDepth = 0,
                    BlurRadius = 16,
                    Opacity = 0.7,
                    Color = Colors.Black
                };

                var sb = MakeBlinkStoryboard(dot, ev.Severity);
                sb.Begin();

                var marker = new GMapMarker(new PointLatLng(ev.Lat, ev.Lon))
                {
                    Shape = dot,
                    ZIndex = 10
                };

                UKMap.Markers.Add(marker);

                info = new MarkerInfo { Evt = ev, Dot = dot, Blink = sb, Marker = marker };
                _markerById[ev.Id] = info;

                dot.Tag = info;
                dot.MouseEnter += (s, e) =>
                {
                    try
                    {
                        var mi = (MarkerInfo)((FrameworkElement)s).Tag;
                        var curr = mi?.Evt ?? ev; // fall back to ev if needed
                        LocalXaiText.Text =
                            $"Asset: {curr.Asset}\n" +
                            $"Severity: {curr.Severity}\n" +
                            $"Lat/Lon: {curr.Lat:F4}, {curr.Lon:F4}\n\n" +
                            $"{FormatLocalXai(curr.Xai)}";
                    }
                    catch { /* ignore if LocalXaiText not present */ }
                };
            }
            else
            {
                info.Evt.Lat = ev.Lat;
                info.Evt.Lon = ev.Lon;
                info.Evt.Severity = ev.Severity;
                info.Evt.Asset = ev.Asset;
                info.Evt.Xai = ev.Xai;

                info.Marker.Position = new PointLatLng(ev.Lat, ev.Lon);
                info.Dot.Fill = SeverityBrush(ev.Severity);
                info.Dot.ToolTip = $"{ev.Asset}\nSeverity: {ev.Severity}\n({ev.Lat:F4},{ev.Lon:F4})\n\n{ev.Xai}";

                double size = 15 + ev.Severity * 5;
                info.Dot.Width = size;
                info.Dot.Height = size;

                info.Blink.Stop();
                info.Blink = MakeBlinkStoryboard(info.Dot, ev.Severity);
                info.Blink.Begin();
            }
        }

        private async void StartAll_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_udpCts == null)
                {
                    StartUdp_Click(sender, e); // sets up listening + feed message
                }
                else if (_udpPaused)
                {
                    _udpPaused = false;
                    _feed.Insert(0, $"[{DateTime.Now:T}] UDP resumed.");
                }

                if (_txCts == null)
                {
                    StartCsvSend_Click(sender, e); // validates CSV and starts
                }
                else if (_txPaused)
                {
                    _txPaused = false;
                    _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay resumed.");
                }
            }
            catch (Exception ex)
            {
                _feed.Insert(0, $"StartAll error: {ex.Message}");
            }
        }

        private void PauseAll_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_udpCts != null)
                {
                    _udpPaused = !_udpPaused;
                    _feed.Insert(0, _udpPaused ? $"[{DateTime.Now:T}] UDP paused."
                                               : $"[{DateTime.Now:T}] UDP resumed.");
                }
                else
                {
                    _feed.Insert(0, $"[{DateTime.Now:T}] UDP not running.");
                }

                if (_txCts != null)
                {
                    _txPaused = !_txPaused;
                    _feed.Insert(0, _txPaused ? $"[{DateTime.Now:T}] CSV replay paused."
                                              : $"[{DateTime.Now:T}] CSV replay resumed.");
                }
                else
                {
                    _feed.Insert(0, $"[{DateTime.Now:T}] CSV replay not running.");
                }
            }
            catch (Exception ex)
            {
                _feed.Insert(0, $"PauseAll error: {ex.Message}");
            }
        }




        private Brush SeverityBrush(int s)
        {
            string hex = s switch
            {
                >= 5 => "#C62828",
                4 => "#EF5350", 
                3 => "#E57373",
                2 => "#EF9A9A", 
                _ => "#FFCDD2" 
            };
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        private Storyboard MakeBlinkStoryboard(UIElement target, int severity)
        {
            var period = severity switch
            {
                >= 5 => 0.45,
                4 => 0.7,
                3 => 1.0,
                2 => 1.4,
                _ => 1.8
            };

            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                From = 1.0,
                To = 0.25,
                Duration = TimeSpan.FromSeconds(period / 2.0),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, new PropertyPath(UIElement.OpacityProperty));
            sb.Children.Add(anim);
            return sb;
        }

        protected override void OnClosed(EventArgs e)
        {
            _udpCts?.Cancel();
            _txCts?.Cancel();
            base.OnClosed(e);
        }
    }
}
