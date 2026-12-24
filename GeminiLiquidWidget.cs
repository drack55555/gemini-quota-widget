using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfLinearGradientBrush = System.Windows.Media.LinearGradientBrush;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfRect = System.Windows.Rect;
using WpfSize = System.Windows.Size;

namespace GeminiLiquidWidget
{
    internal sealed class WidgetConfig
    {
        public double X = double.NaN;
        public double Y = double.NaN;
        public int Size = 164;
        public double Opacity = 0.98;
        public string ActiveBucket = "5h";
        public bool Topmost = true;
        public bool ClickThrough = false;
        public bool AutoHideFullscreen = true;

        private static string ConfigPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GeminiLiquidWidget");
                return Path.Combine(dir, "config.json");
            }
        }

        public static WidgetConfig Load()
        {
            WidgetConfig cfg = new WidgetConfig();
            try
            {
                if (!File.Exists(ConfigPath))
                    return cfg;
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                if (json.Length > 0 && json[0] == '\uFEFF')
                    json = json.Substring(1);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(json);
                if (d == null)
                    return cfg;
                double dv;
                int iv;
                bool bv;
                if (TryGetDouble(d, "x", out dv)) cfg.X = dv;
                if (TryGetDouble(d, "y", out dv)) cfg.Y = dv;
                if (TryGetInt(d, "size", out iv) && iv >= 110 && iv <= 320) cfg.Size = iv;
                if (TryGetDouble(d, "opacity", out dv) && dv >= 0.3 && dv <= 1.0) cfg.Opacity = dv;
                if (d.ContainsKey("activeBucket") && d["activeBucket"] != null)
                {
                    string ab = d["activeBucket"].ToString().ToLowerInvariant();
                    if (ab == "5h" || ab == "weekly") cfg.ActiveBucket = ab;
                }
                if (TryGetBool(d, "topmost", out bv)) cfg.Topmost = bv;
                if (TryGetBool(d, "clickThrough", out bv)) cfg.ClickThrough = bv;
                if (TryGetBool(d, "autoHideFullscreen", out bv)) cfg.AutoHideFullscreen = bv;
            }
            catch
            {
                // Use defaults on corrupt config
            }
            return cfg;
        }

        public void Save()
        {
            try
            {
                string path = ConfigPath;
                string dir = Path.GetDirectoryName(path);
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                Dictionary<string, object> d = new Dictionary<string, object>();
                if (!double.IsNaN(X)) d["x"] = Math.Round(X, 1);
                if (!double.IsNaN(Y)) d["y"] = Math.Round(Y, 1);
                d["size"] = Size;
                d["opacity"] = Math.Round(Opacity, 2);
                d["activeBucket"] = ActiveBucket;
                d["topmost"] = Topmost;
                d["clickThrough"] = ClickThrough;
                d["autoHideFullscreen"] = AutoHideFullscreen;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(path, ser.Serialize(d), new UTF8Encoding(false));
            }
            catch
            {
                // Non-fatal
            }
        }

        private static bool TryGetDouble(Dictionary<string, object> d, string key, out double val)
        {
            val = 0;
            if (!d.ContainsKey(key) || d[key] == null) return false;
            return double.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }

        private static bool TryGetInt(Dictionary<string, object> d, string key, out int val)
        {
            val = 0;
            if (!d.ContainsKey(key) || d[key] == null) return false;
            return int.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
        }

        private static bool TryGetBool(Dictionary<string, object> d, string key, out bool val)
        {
            val = false;
            if (!d.ContainsKey(key) || d[key] == null) return false;
            if (d[key] is bool) { val = (bool)d[key]; return true; }
            return bool.TryParse(d[key].ToString(), out val);
        }
    }

    internal sealed class QuotaBucket
    {
        public string Id = "";
        public string Name = "";
        public string WindowKey = "";
        public double RemainingFraction = 0.0;
        public DateTime ResetTimeUtc = DateTime.MinValue;
        public string Description = "";
        public bool HasData = false;
    }

    internal sealed class QuotaSnapshot
    {
        public bool Success = false;
        public string Error = "";
        public string GroupName = "Gemini Models";
        public QuotaBucket FiveHour = new QuotaBucket();
        public QuotaBucket Weekly = new QuotaBucket();
        public DateTime FetchedAtUtc = DateTime.UtcNow;
    }

    internal static class QuotaFetcher
    {
        private static readonly string FallbackAgyPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"agy\bin\agy.exe");

        public static string ResolveAgyPath()
        {
            if (File.Exists(FallbackAgyPath))
                return FallbackAgyPath;
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] parts = pathEnv.Split(';');
            foreach (string p in parts)
            {
                if (string.IsNullOrEmpty(p)) continue;
                try
                {
                    string candidate = Path.Combine(p.Trim(), "agy.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
            return "agy.exe";
        }

        public static QuotaSnapshot Fetch()
        {
            QuotaSnapshot snap = new QuotaSnapshot();
            snap.FetchedAtUtc = DateTime.UtcNow;

            string exe = ResolveAgyPath();
            StringBuilder stdout = new StringBuilder();
            StringBuilder stderr = new StringBuilder();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = "usage --json";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    proc.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) stdout.AppendLine(e.Data);
                    };
                    proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) stderr.AppendLine(e.Data);
                    };

                    if (!proc.Start())
                    {
                        snap.Error = "Could not start agy CLI";
                        return snap;
                    }

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    if (!proc.WaitForExit(25000))
                    {
                        try { proc.Kill(); } catch { }
                        snap.Error = "Quota check timed out";
                        return snap;
                    }
                    proc.WaitForExit();

                    if (proc.ExitCode != 0)
                    {
                        string err = stderr.ToString().Trim();
                        snap.Error = string.IsNullOrEmpty(err) ? ("agy exited with code " + proc.ExitCode) : Truncate(err, 120);
                        return snap;
                    }
                }

                string raw = stdout.ToString().Trim();
                int jsonStart = raw.IndexOf('{');
                if (jsonStart < 0)
                {
                    snap.Error = "No JSON returned by agy usage";
                    return snap;
                }
                raw = raw.Substring(jsonStart);

                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = 4 * 1024 * 1024;
                Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(raw);
                if (root == null)
                {
                    snap.Error = "Empty JSON response";
                    return snap;
                }

                Dictionary<string, object> cmd = GetDict(root, "command");
                Dictionary<string, object> data = GetDict(cmd, "data");
                object[] groups = GetArray(data, "groups");
                if (groups == null || groups.Length == 0)
                {
                    snap.Error = "No quota groups found";
                    return snap;
                }

                Dictionary<string, object> geminiGroup = null;
                foreach (object gObj in groups)
                {
                    Dictionary<string, object> g = gObj as Dictionary<string, object>;
                    if (g == null) continue;
                    string gName = GetString(g, "name");
                    if (gName.IndexOf("Gemini", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        geminiGroup = g;
                        break;
                    }
                }
                if (geminiGroup == null)
                    geminiGroup = groups[0] as Dictionary<string, object>;

                if (geminiGroup == null)
                {
                    snap.Error = "No Gemini quota group found";
                    return snap;
                }

                snap.GroupName = GetString(geminiGroup, "name");
                object[] buckets = GetArray(geminiGroup, "buckets");
                if (buckets != null)
                {
                    foreach (object bObj in buckets)
                    {
                        Dictionary<string, object> b = bObj as Dictionary<string, object>;
                        if (b == null) continue;
                        string id = GetString(b, "id").ToLowerInvariant();
                        string win = GetString(b, "window").ToLowerInvariant();
                        string name = GetString(b, "name");
                        double frac = GetDouble(b, "remaining_fraction");
                        if (frac < 0) frac = 0;
                        if (frac > 1) frac = 1;
                        DateTime resetUtc = DateTime.MinValue;
                        string resetStr = GetString(b, "reset_time");
                        if (!string.IsNullOrEmpty(resetStr))
                        {
                            DateTime parsed;
                            if (DateTime.TryParse(resetStr, CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
                            {
                                resetUtc = parsed;
                            }
                        }

                        QuotaBucket target = null;
                        if (win == "5h" || id.Contains("5h") || name.IndexOf("Five Hour", StringComparison.OrdinalIgnoreCase) >= 0)
                            target = snap.FiveHour;
                        else if (win == "weekly" || id.Contains("weekly") || name.IndexOf("Weekly", StringComparison.OrdinalIgnoreCase) >= 0)
                            target = snap.Weekly;

                        if (target != null)
                        {
                            target.Id = id;
                            target.Name = name;
                            target.WindowKey = win;
                            target.RemainingFraction = frac;
                            target.ResetTimeUtc = resetUtc;
                            target.Description = GetString(b, "description");
                            target.HasData = true;
                        }
                    }
                }

                if (!snap.FiveHour.HasData && !snap.Weekly.HasData)
                {
                    snap.Error = "No Gemini quota buckets found";
                    return snap;
                }

                snap.Success = true;
                return snap;
            }
            catch (Exception ex)
            {
                snap.Error = Truncate(ex.Message, 120);
                return snap;
            }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        private static object[] GetArray(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return null;
            object val = d[key];
            if (val is object[]) return (object[])val;
            System.Collections.ArrayList al = val as System.Collections.ArrayList;
            if (al != null) return al.ToArray();
            return null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        private static double GetDouble(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return 0;
            double v;
            if (double.TryParse(Convert.ToString(d[key], CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                return v;
            return 0;
        }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max - 3) + "...";
        }
    }

    internal sealed class LiquidBubble
    {
        public double X;        // normalized [0, 1] across wave width
        public double Y;        // normalized [0, 1] above bottom base
        public double Radius;   // normalized radius
        public double Speed;    // vertical units/sec
        public double WobbleAmp;
        public double WobbleFreq;
        public double Phase;
        public double Alpha;
        public bool IsMist;     // floats above crest as energy droplet
    }

    internal sealed class LiquidOrbControl : FrameworkElement
    {
        private readonly List<LiquidBubble> _bubbles = new List<LiquidBubble>();
        private readonly Random _rng = new Random();

        private double _currentLevel = 0.0;
        private double _targetLevel = 0.0;
        private double _secondaryCurrent = 0.0;
        private double _secondaryTarget = 0.0;
        private double _wavePhase = 0.0;
        private double _sloshTilt = 0.0;
        private double _sloshVelocity = 0.0;
        private double _energy = 0.0;
        private double _rechargeGlow = 0.0;
        private double _drainPulse = 0.0;
        private double _spinPhase = 0.0;
        private double _pulsePhase = 0.0;
        private string _activeLabel = "5H";
        private bool _isLoading = true;
        private bool _hasError = false;
        private bool _isLocked = false;
        private bool _isHovered = false;
        private bool _hasInitialData = false;

        // Cached modern clean typefaces
        private readonly Typeface _mainTypeface = new Typeface(
            new WpfFontFamily("Segoe UI"), FontStyles.Normal, FontWeights.ExtraBold, FontStretches.Normal);
        private readonly Typeface _subTypeface = new Typeface(
            new WpfFontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        public LiquidOrbControl()
        {
            for (int i = 0; i < 26; i++)
                _bubbles.Add(SpawnBubble(true, i >= 18));
        }

        private LiquidBubble SpawnBubble(bool randomY, bool isMist)
        {
            LiquidBubble b = new LiquidBubble();
            b.IsMist = isMist;
            b.X = 0.14 + _rng.NextDouble() * 0.72;
            b.Y = randomY
                ? (isMist ? 0.15 + _rng.NextDouble() * 0.75 : _rng.NextDouble() * 0.85)
                : (isMist ? Math.Max(0.08, _currentLevel) : 0.02 + _rng.NextDouble() * 0.05);
            b.Radius = isMist ? (0.007 + _rng.NextDouble() * 0.011) : (0.008 + _rng.NextDouble() * 0.014);
            b.Speed = isMist ? (0.09 + _rng.NextDouble() * 0.14) : (0.07 + _rng.NextDouble() * 0.12);
            b.WobbleAmp = 0.012 + _rng.NextDouble() * 0.024;
            b.WobbleFreq = 1.9 + _rng.NextDouble() * 2.5;
            b.Phase = _rng.NextDouble() * Math.PI * 2.0;
            b.Alpha = isMist ? (0.50 + _rng.NextDouble() * 0.42) : (0.35 + _rng.NextDouble() * 0.45);
            return b;
        }

        public void SetTargets(double primary, double secondary, string label, bool triggerDeltaEffects)
        {
            primary = Clamp01(primary);
            secondary = Clamp01(secondary);
            _activeLabel = label;

            if (triggerDeltaEffects && _hasInitialData)
            {
                double diff = primary - _targetLevel;
                if (diff > 0.002)
                {
                    _rechargeGlow = 1.0;
                    _energy = Math.Min(1.0, _energy + 0.85);
                }
                else if (diff < -0.002)
                {
                    _drainPulse = 1.0;
                    _energy = Math.Min(1.0, _energy + 0.65);
                }
            }
            else if (!_hasInitialData)
            {
                _energy = 0.85;
                _rechargeGlow = 0.75;
            }

            _hasInitialData = true;
            _targetLevel = primary;
            _secondaryTarget = secondary;
        }

        public void SetState(bool loading, bool hasError, bool isLocked, bool isHovered)
        {
            _isLoading = loading;
            _hasError = hasError;
            _isLocked = isLocked;
            _isHovered = isHovered;
        }

        public void AddHorizontalImpulse(double deltaPixels)
        {
            double clamped = Math.Max(-40, Math.Min(40, deltaPixels));
            _sloshVelocity += clamped * 0.024;
            _energy = Math.Min(1.0, _energy + Math.Abs(clamped) * 0.020);
        }

        public void TriggerRipple()
        {
            _energy = 1.0;
            _rechargeGlow = 0.9;
        }

        public void Step(double dt)
        {
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            double lerpRate = 1.0 - Math.Exp(-3.0 * dt);
            _currentLevel += (_targetLevel - _currentLevel) * lerpRate;
            _secondaryCurrent += (_secondaryTarget - _secondaryCurrent) * lerpRate;

            double springK = 34.0;
            double damping = 4.6;
            double acc = -springK * _sloshTilt - damping * _sloshVelocity;
            _sloshVelocity += acc * dt;
            _sloshTilt += _sloshVelocity * dt;
            if (_sloshTilt > 0.30) _sloshTilt = 0.30;
            if (_sloshTilt < -0.30) _sloshTilt = -0.30;

            _energy = Math.Max(0.0, _energy - dt * 0.50);
            _rechargeGlow = Math.Max(0.0, _rechargeGlow - dt * 0.45);
            _drainPulse = Math.Max(0.0, _drainPulse - dt * 0.60);

            _wavePhase += dt * (2.45 + _energy * 2.9);
            _spinPhase += dt * 3.8;
            _pulsePhase += dt * 1.9;

            double speedBoost = 1.0 + _rechargeGlow * 1.6 + _energy * 0.65;
            for (int i = 0; i < _bubbles.Count; i++)
            {
                LiquidBubble b = _bubbles[i];
                b.Y += b.Speed * speedBoost * dt;
                b.Phase += b.WobbleFreq * dt;
                double limit = b.IsMist ? Math.Min(0.98, _currentLevel + 0.32) : Math.Max(0.08, _currentLevel - 0.02);
                if (b.Y > limit)
                    _bubbles[i] = SpawnBubble(false, b.IsMist);
            }

            InvalidateVisual();
        }

        public double CurrentLevel { get { return _currentLevel; } }
        public double TargetLevel { get { return _targetLevel; } }

        private static double Clamp01(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private static WpfColor BlendColor(WpfColor a, WpfColor b, double t)
        {
            t = Clamp01(t);
            byte r = (byte)(a.R + (b.R - a.R) * t);
            byte g = (byte)(a.G + (b.G - a.G) * t);
            byte bl = (byte)(a.B + (b.B - a.B) * t);
            byte al = (byte)(a.A + (b.A - a.A) * t);
            return WpfColor.FromArgb(al, r, g, bl);
        }

        private void GetAuroraPalette(double level, out WpfColor crest, out WpfColor frontTop, out WpfColor frontBot, out WpfColor midColor, out WpfColor backColor)
        {
            // Critical (< 30%): Laser Neon Red -> Radioactive Orange -> Hot Pink
            WpfColor cCrest = WpfColor.FromRgb(255, 240, 232);
            WpfColor cTop = WpfColor.FromRgb(255, 23, 68);
            WpfColor cBot = WpfColor.FromRgb(255, 85, 0);
            WpfColor cMid = WpfColor.FromRgb(255, 0, 110);
            WpfColor cBack = WpfColor.FromRgb(255, 45, 0);

            // Mid (30% - 60%): Pure Cyberpunk Hot Neon Magenta -> Electric Pink -> Neon Violet (ZERO blue!)
            WpfColor mCrest = WpfColor.FromRgb(255, 235, 250);
            WpfColor mTop = WpfColor.FromRgb(255, 28, 247);     // #FF1CF7
            WpfColor mBot = WpfColor.FromRgb(157, 0, 255);      // #9D00FF
            WpfColor mMid = WpfColor.FromRgb(255, 0, 128);      // #FF0080
            WpfColor mBack = WpfColor.FromRgb(255, 102, 0);     // subtle neon sunset rim

            // High (> 60%): Radioactive Neon Lime -> Acid Matrix Green -> Electric Mint (ZERO blue!)
            WpfColor hCrest = WpfColor.FromRgb(242, 255, 214);
            WpfColor hTop = WpfColor.FromRgb(57, 255, 20);      // #39FF14
            WpfColor hBot = WpfColor.FromRgb(0, 214, 108);      // #00D66C
            WpfColor hMid = WpfColor.FromRgb(204, 255, 0);      // #CCFF00
            WpfColor hBack = WpfColor.FromRgb(0, 255, 135);     // #00FF87

            if (level < 0.30)
            {
                double t = level / 0.30;
                crest = BlendColor(cCrest, mCrest, t * 0.25);
                frontTop = BlendColor(cTop, mTop, t * 0.20);
                frontBot = BlendColor(cBot, mBot, t * 0.30);
                midColor = BlendColor(cMid, mMid, t * 0.40);
                backColor = BlendColor(cBack, mBack, t * 0.35);
            }
            else if (level < 0.60)
            {
                double t = (level - 0.30) / 0.30;
                // Keep vivid pure neon magenta through ~52%, then crisp transition toward acid lime above 52%
                double mToH = t < 0.65 ? 0.0 : (t - 0.65) / 0.35;
                crest = BlendColor(mCrest, hCrest, mToH);
                frontTop = BlendColor(mTop, hTop, mToH);
                frontBot = BlendColor(mBot, hBot, mToH);
                midColor = BlendColor(mMid, hMid, mToH);
                backColor = BlendColor(mBack, hBack, mToH);
            }
            else
            {
                crest = hCrest;
                frontTop = hTop;
                frontBot = hBot;
                midColor = hMid;
                backColor = hBack;
            }

            if (_rechargeGlow > 0.01)
            {
                crest = BlendColor(crest, WpfColor.FromRgb(255, 255, 240), _rechargeGlow * 0.55);
                frontTop = BlendColor(frontTop, WpfColor.FromRgb(204, 255, 0), _rechargeGlow * 0.30);
            }
            if (_drainPulse > 0.01)
            {
                midColor = BlendColor(midColor, WpfColor.FromRgb(255, 23, 68), _drainPulse * 0.65);
            }
        }

        private static double WaveHeightAt(double nx, double baseY, double amp, double freq, double phase, double tilt, double halfSpan)
        {
            // Organic multi-harmonic silk wave (3 layered frequencies, non-repetitive living feel)
            double w1 = Math.Sin(nx * Math.PI * freq + phase) * amp;
            double w2 = Math.Sin(nx * Math.PI * (freq * 1.65) - phase * 0.78 + 1.1) * (amp * 0.38);
            double w3 = Math.Cos(nx * Math.PI * (freq * 0.62) + phase * 1.32 - 0.6) * (amp * 0.28);
            // Smooth tapering envelope so edges curve organically into open air instead of hard box sides
            double edgeEnv = Math.Max(0.0, 1.0 - Math.Pow(Math.Abs(nx), 2.15));
            return baseY + (w1 + w2 + w3) * (0.45 + 0.55 * edgeEnv) + nx * halfSpan * tilt * 0.45;
        }

        private static StreamGeometry BuildFloatingWaveBody(double x, double w, double baseBottomY, double baseY, double amp, double freq, double phase, double tilt, double bottomCurve)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                int steps = 56;
                double halfW = w * 0.5;
                double midX = x + halfW;

                // Top flowing multi-harmonic wave crest
                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double px = x + t * w;
                    double nx = (px - midX) / halfW;
                    double py = WaveHeightAt(nx, baseY, amp, freq, phase, tilt, halfW);
                    if (i == 0)
                        ctx.BeginFigure(new WpfPoint(px, py), true, true);
                    else
                        ctx.LineTo(new WpfPoint(px, py), true, false);
                }

                // Organic curved zero-gravity base (smooth billowing underside, no flat box bottom!)
                for (int i = steps; i >= 0; i--)
                {
                    double t = (double)i / steps;
                    double px = x + t * w;
                    double nx = (px - midX) / halfW;
                    double bow = Math.Cos(nx * Math.PI * 0.5) * bottomCurve;
                    double py = baseBottomY - (bottomCurve * 0.62) + bow
                                + Math.Sin(nx * Math.PI * 1.15 - phase * 0.5) * (amp * 0.22);
                    ctx.LineTo(new WpfPoint(px, py), true, false);
                }
            }
            geo.Freeze();
            return geo;
        }

        private static StreamGeometry BuildFloatingCrestLine(double x, double w, double baseY, double amp, double freq, double phase, double tilt)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                int steps = 56;
                double halfW = w * 0.5;
                double midX = x + halfW;

                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double px = x + t * w;
                    double nx = (px - midX) / halfW;
                    double py = WaveHeightAt(nx, baseY, amp, freq, phase, tilt, halfW);
                    if (i == 0)
                        ctx.BeginFigure(new WpfPoint(px, py), false, false);
                    else
                        ctx.LineTo(new WpfPoint(px, py), true, false);
                }
            }
            geo.Freeze();
            return geo;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 20 || h <= 20) return;

            WpfColor crestColor, frontTop, frontBot, midColor, backColor;
            GetAuroraPalette(_currentLevel, out crestColor, out frontTop, out frontBot, out midColor, out backColor);

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double padX = Math.Max(14.0, w * 0.08);
            double waveX = padX;
            double waveW = w - padX * 2.0;
            double midX = w * 0.5;

            // Vertical fluid travel range (no visible box — pure invisible vertical scale!)
            double fullTopY = h * 0.16;
            double baseBottomY = h * 0.80;
            double fluidSpan = baseBottomY - fullTopY;

            // Keep a minimum living plasma pool even at 0–5% so the wave never vanishes completely
            double visualLevel = 0.13 + _currentLevel * 0.87;
            double crestBaseY = baseBottomY - visualLevel * fluidSpan;
            double bottomCurve = Math.Max(12.0, h * 0.095);

            // Subtle invisible hit target inside the center so dragging/clicking is effortless with zero visible box
            WpfBrush hitBrush = new SolidColorBrush(WpfColor.FromArgb(2, 0, 0, 0));
            hitBrush.Freeze();
            dc.DrawEllipse(hitBrush, null, new WpfPoint(midX, h * 0.50), waveW * 0.46, h * 0.42);

            // 1. Soft colored aura strictly hugging the live wave height (zero muddy gray fog!)
            RadialGradientBrush ambientGlow = new RadialGradientBrush();
            ambientGlow.GradientOrigin = new WpfPoint(0.5, 0.5);
            ambientGlow.Center = new WpfPoint(0.5, 0.5);
            ambientGlow.RadiusX = 0.5;
            ambientGlow.RadiusY = 0.5;
            double glowPulse = 0.88 + 0.12 * Math.Sin(_pulsePhase);
            ambientGlow.GradientStops.Add(new GradientStop(WpfColor.FromArgb((byte)((_isHovered ? 64 : 42) * glowPulse), frontTop.R, frontTop.G, frontTop.B), 0.0));
            ambientGlow.GradientStops.Add(new GradientStop(WpfColor.FromArgb((byte)((_isHovered ? 24 : 12) * glowPulse), midColor.R, midColor.G, midColor.B), 0.52));
            ambientGlow.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, backColor.R, backColor.G, backColor.B), 1.0));
            ambientGlow.Freeze();
            dc.DrawEllipse(ambientGlow, null, new WpfPoint(midX, crestBaseY + (baseBottomY - crestBaseY) * 0.50), waveW * 0.50, Math.Max(30.0, (baseBottomY - crestBaseY) * 0.62 + 16.0));

            // 2. Silky wide horizontal feather mask so left & right dissolve completely into open air (ZERO box/edge!)
            WpfLinearGradientBrush featherMask = new WpfLinearGradientBrush();
            featherMask.StartPoint = new WpfPoint(0.0, 0.5);
            featherMask.EndPoint = new WpfPoint(1.0, 0.5);
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, 255, 255, 255), 0.0));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(40, 255, 255, 255), 0.09));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(185, 255, 255, 255), 0.21));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(255, 255, 255, 255), 0.34));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(255, 255, 255, 255), 0.66));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(185, 255, 255, 255), 0.79));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(40, 255, 255, 255), 0.91));
            featherMask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0, 255, 255, 255), 1.0));
            featherMask.Freeze();

            dc.PushOpacityMask(featherMask);

            // Wave amplitudes dynamically boost during dragging / recharge / drain
            double amp1 = Math.Max(6.5, h * (0.044 + _energy * 0.036));
            double amp2 = Math.Max(5.5, h * (0.036 + _energy * 0.028));
            double amp3 = Math.Max(5.0, h * (0.032 + _energy * 0.024));

            // Layer A — Back vivid electric violet/fuchsia wave
            WpfLinearGradientBrush backBrush = new WpfLinearGradientBrush();
            backBrush.StartPoint = new WpfPoint(0.0, 0.0);
            backBrush.EndPoint = new WpfPoint(1.0, 1.0);
            backBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(190, backColor.R, backColor.G, backColor.B), 0.0));
            backBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(165, midColor.R, midColor.G, midColor.B), 0.58));
            backBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(40, frontBot.R, frontBot.G, frontBot.B), 1.0));
            backBrush.Freeze();
            StreamGeometry backGeo = BuildFloatingWaveBody(waveX, waveW, baseBottomY + 2, crestBaseY - 6, amp3, 1.15, -_wavePhase * 0.72 + 1.8, _sloshTilt * 0.65, bottomCurve);
            dc.DrawGeometry(backBrush, null, backGeo);

            // Layer B — Mid vibrant magenta/aqua iridescent wave
            WpfLinearGradientBrush midBrush = new WpfLinearGradientBrush();
            midBrush.StartPoint = new WpfPoint(0.0, 0.0);
            midBrush.EndPoint = new WpfPoint(1.0, 1.0);
            midBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(205, midColor.R, midColor.G, midColor.B), 0.0));
            midBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(198, frontTop.R, frontTop.G, frontTop.B), 0.52));
            midBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(95, backColor.R, backColor.G, backColor.B), 1.0));
            midBrush.Freeze();
            StreamGeometry midGeo = BuildFloatingWaveBody(waveX, waveW, baseBottomY + 3, crestBaseY - 3, amp2, 1.42, -_wavePhase * 0.94 + 0.7, _sloshTilt * 0.85, bottomCurve * 0.96);
            dc.DrawGeometry(midBrush, null, midGeo);

            // Layer C — Front saturated liquid neon silk body (diagonal luminous gradient)
            WpfLinearGradientBrush frontBrush = new WpfLinearGradientBrush();
            frontBrush.StartPoint = new WpfPoint(0.0, 0.0);
            frontBrush.EndPoint = new WpfPoint(1.0, 1.0);
            frontBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(245, frontTop.R, frontTop.G, frontTop.B), 0.0));
            frontBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(236, frontBot.R, frontBot.G, frontBot.B), 0.62));
            frontBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(185, backColor.R, backColor.G, backColor.B), 1.0));
            frontBrush.Freeze();
            StreamGeometry frontGeo = BuildFloatingWaveBody(waveX, waveW, baseBottomY + 4, crestBaseY, amp1, 1.62, _wavePhase, _sloshTilt, bottomCurve * 0.92);
            dc.DrawGeometry(frontBrush, null, frontGeo);

            // Glowing crisp neon crest ribbons riding top waves
            StreamGeometry midCrestGeo = BuildFloatingCrestLine(waveX, waveW, crestBaseY - 3, amp2, 1.42, -_wavePhase * 0.94 + 0.7, _sloshTilt * 0.85);
            WpfPen midCrestGlow = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(135, midColor.R, midColor.G, midColor.B)), 3.6);
            midCrestGlow.Freeze();
            dc.DrawGeometry(null, midCrestGlow, midCrestGeo);

            StreamGeometry frontCrestGeo = BuildFloatingCrestLine(waveX, waveW, crestBaseY, amp1, 1.62, _wavePhase, _sloshTilt);
            WpfPen frontCrestHalo = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(150, frontTop.R, frontTop.G, frontTop.B)), 4.8);
            frontCrestHalo.Freeze();
            dc.DrawGeometry(null, frontCrestHalo, frontCrestGeo);

            WpfPen frontCrestCore = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(255, crestColor.R, crestColor.G, crestColor.B)), 1.8);
            frontCrestCore.Freeze();
            dc.DrawGeometry(null, frontCrestCore, frontCrestGeo);

            dc.Pop(); // end featherMask

            // 3. Rising luminous micro-bubbles inside the wave AND floating plasma droplets escaping above the crest
            for (int i = 0; i < _bubbles.Count; i++)
            {
                LiquidBubble b = _bubbles[i];
                double bx = waveX + (b.X + Math.Sin(b.Phase) * b.WobbleAmp) * waveW;
                double by = baseBottomY - b.Y * fluidSpan;
                double br = b.Radius * Math.Min(waveW, h) * 0.85;
                if (by < fullTopY - 8 || by > baseBottomY + 2) continue;

                // Softly fade mist droplets out as they drift above the crest
                double alphaMul = 1.0;
                if (b.IsMist)
                {
                    double distAbove = (crestBaseY - by) / (h * 0.30);
                    if (distAbove > 0) alphaMul = Math.Max(0.0, 1.0 - distAbove);
                }
                byte a = (byte)Math.Min(235, b.Alpha * alphaMul * (0.8 + _rechargeGlow * 0.5) * 255);
                if (a < 8) continue;

                WpfColor dotCol = b.IsMist ? crestColor : WpfColor.FromRgb(255, 255, 255);
                WpfBrush dGlow = new SolidColorBrush(WpfColor.FromArgb((byte)(a * 0.38), frontTop.R, frontTop.G, frontTop.B));
                dGlow.Freeze();
                dc.DrawEllipse(dGlow, null, new WpfPoint(bx, by), br * 2.1, br * 2.1);

                WpfBrush dCore = new SolidColorBrush(WpfColor.FromArgb(a, dotCol.R, dotCol.G, dotCol.B));
                dCore.Freeze();
                dc.DrawEllipse(dCore, null, new WpfPoint(bx, by), br, br);
            }

            // 4. Subtle hover-only calibration guide dots (25 / 50 / 75 / 100%) — completely invisible when idle!
            if (_isHovered)
            {
                double[] marks = new double[] { 0.25, 0.50, 0.75, 1.0 };
                WpfBrush mkBrush = new SolidColorBrush(WpfColor.FromArgb(165, 255, 255, 255));
                mkBrush.Freeze();
                WpfBrush mkBg = new SolidColorBrush(WpfColor.FromArgb(120, 8, 12, 24));
                mkBg.Freeze();
                for (int i = 0; i < marks.Length; i++)
                {
                    double my = baseBottomY - (0.13 + marks[i] * 0.87) * fluidSpan;
                    double mx = w - padX * 0.75;
                    dc.DrawEllipse(mkBg, null, new WpfPoint(mx, my), 2.8, 2.8);
                    dc.DrawEllipse(mkBrush, null, new WpfPoint(mx, my), 1.6, 1.6);
                }
            }

            // 5. Floating borderless typography — compact crisp jewel-like readability
            string pctText = _hasInitialData
                ? (Math.Round(_targetLevel * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%")
                : "--";
            double mainFontSize = Math.Max(26.0, Math.Min(w, h) * 0.255);

            FormattedText pctFt = new FormattedText(
                pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize, WpfBrushes.White, dpi);

            // Place the big % slightly riding on/above the live crest, clamped smoothly inside the widget
            double targetTextY = crestBaseY - pctFt.Height * 0.56;
            double pctY = Math.Max(fullTopY - 6.0, Math.Min(baseBottomY - pctFt.Height - 16.0, targetTextY));
            double pctX = midX - pctFt.Width * 0.5;

            // Crisp neon chromatic split (lime/magenta — zero blue!)
            FormattedText pctLeft = new FormattedText(pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(205, 57, 255, 20)), dpi);
            FormattedText pctRight = new FormattedText(pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(205, 255, 0, 128)), dpi);
            FormattedText pctShadow = new FormattedText(pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(170, 12, 6, 20)), dpi);

            dc.DrawText(pctShadow, new WpfPoint(pctX, pctY + 2.4));
            dc.DrawText(pctShadow, new WpfPoint(pctX - 1.0, pctY + 1.0));
            dc.DrawText(pctShadow, new WpfPoint(pctX + 1.0, pctY + 1.0));
            dc.DrawText(pctLeft, new WpfPoint(pctX - 1.7, pctY - 0.3));
            dc.DrawText(pctRight, new WpfPoint(pctX + 1.7, pctY + 0.3));
            dc.DrawText(pctFt, new WpfPoint(pctX, pctY));

            // 6. High-contrast compact readout right beneath the wave (100% crisp on both white & dark screens!)
            string secLabel = _activeLabel == "WK" ? "5H" : "WK";
            string secPct = _hasInitialData
                ? (Math.Round(_secondaryTarget * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%")
                : "--";
            string actPart = _hasError ? "ERR" : _activeLabel;
            string secPart = secLabel + " " + secPct;
            double subSize = Math.Max(9.0, w * 0.056);

            Typeface uiBold = new Typeface(new WpfFontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            WpfColor activeTextCol = _hasError
                ? WpfColor.FromRgb(255, 65, 108)
                : (_currentLevel >= 0.60 ? WpfColor.FromRgb(125, 255, 92) : WpfColor.FromRgb(255, 118, 248)); // neon lime or hot neon pink!

            FormattedText actFt = new FormattedText(actPart, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, uiBold, subSize,
                new SolidColorBrush(activeTextCol), dpi);
            FormattedText sepFt = new FormattedText("·", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, uiBold, subSize,
                new SolidColorBrush(WpfColor.FromArgb(200, 148, 163, 184)), dpi);
            FormattedText secFt = new FormattedText(secPart, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, uiBold, subSize,
                new SolidColorBrush(WpfColor.FromRgb(248, 250, 252)), dpi);

            double ledSpace = 10.0;
            double sepGap = 5.0;
            double contentW = ledSpace + actFt.Width + sepGap + sepFt.Width + sepGap + secFt.Width;
            double pillPadX = 9.0;
            double pillH = Math.Max(16.0, actFt.Height + 3.0);
            double pillW = contentW + pillPadX * 2.0;
            double pillX = midX - pillW * 0.5;
            double pillY = baseBottomY + 2.0;

            // Sleek ultra-subtle dark translucent micro-pill (zero border, razor-sharp contrast at small sizes)
            WpfBrush pillBg = new SolidColorBrush(WpfColor.FromArgb(228, 10, 14, 26));
            pillBg.Freeze();
            dc.DrawRoundedRectangle(pillBg, null, new WpfRect(pillX, pillY, pillW, pillH), pillH * 0.5, pillH * 0.5);

            // Live pulsing beacon dot inside pill
            WpfColor ledColor = _hasError
                ? WpfColor.FromRgb(255, 23, 68)
                : (_isLoading ? WpfColor.FromRgb(204, 255, 0) : WpfColor.FromRgb(57, 255, 20));
            double ledPulse = _isLoading ? (0.45 + 0.55 * Math.Abs(Math.Sin(_spinPhase * 2.0))) : 1.0;
            WpfBrush lCore = new SolidColorBrush(WpfColor.FromArgb((byte)(255 * ledPulse), ledColor.R, ledColor.G, ledColor.B));
            lCore.Freeze();
            double tx = pillX + pillPadX;
            double ty = pillY + (pillH - actFt.Height) * 0.5 - 0.3;
            dc.DrawEllipse(lCore, null, new WpfPoint(tx + 2.5, pillY + pillH * 0.5), 2.5, 2.5);

            tx += ledSpace;
            dc.DrawText(actFt, new WpfPoint(tx, ty));
            tx += actFt.Width + sepGap;
            dc.DrawText(sepFt, new WpfPoint(tx, ty));
            tx += sepFt.Width + sepGap;
            dc.DrawText(secFt, new WpfPoint(tx, ty));

            // Feather-thin floating energy bar right under the micro-pill (instant 0–100% horizontal fill cue)
            double lineW = Math.Max(68.0, pillW * 0.92);
            double lineX = midX - lineW * 0.5;
            double lineY = pillY + pillH + 5.0;

            WpfPen trackPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(115, 15, 23, 42)), 2.6);
            trackPen.StartLineCap = PenLineCap.Round;
            trackPen.EndLineCap = PenLineCap.Round;
            trackPen.Freeze();
            dc.DrawLine(trackPen, new WpfPoint(lineX, lineY), new WpfPoint(lineX + lineW, lineY));

            double fillW = Math.Max(2.0, lineW * _currentLevel);
            WpfLinearGradientBrush lineBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(255, midColor.R, midColor.G, midColor.B),
                WpfColor.FromArgb(255, frontTop.R, frontTop.G, frontTop.B),
                new WpfPoint(0.0, 0.5),
                new WpfPoint(1.0, 0.5));
            lineBrush.Freeze();

            WpfPen fillGlow = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(90, frontTop.R, frontTop.G, frontTop.B)), 5.0);
            fillGlow.StartLineCap = PenLineCap.Round;
            fillGlow.EndLineCap = PenLineCap.Round;
            fillGlow.Freeze();
            dc.DrawLine(fillGlow, new WpfPoint(lineX, lineY), new WpfPoint(lineX + fillW, lineY));

            WpfPen fillCore = new WpfPen(lineBrush, 2.4);
            fillCore.StartLineCap = PenLineCap.Round;
            fillCore.EndLineCap = PenLineCap.Round;
            fillCore.Freeze();
            dc.DrawLine(fillCore, new WpfPoint(lineX, lineY), new WpfPoint(lineX + fillW, lineY));

            // Subtle amber dot at end of line if click-through locked
            if (_isLocked)
            {
                WpfBrush lkBrush = new SolidColorBrush(WpfColor.FromRgb(252, 238, 10));
                lkBrush.Freeze();
                dc.DrawEllipse(lkBrush, null, new WpfPoint(lineX + lineW + 6.5, lineY), 2.3, 2.3);
            }
        }
    }

    internal sealed class InfoPopupWindow : Window
    {
        private readonly TextBlock _titleText;
        private readonly TextBlock _statusText;
        private readonly TextBlock _fiveLabel;
        private readonly TextBlock _fiveValue;
        private readonly Border _fiveBarFill;
        private readonly Border _fiveBarTrack;
        private readonly TextBlock _fiveReset;
        private readonly TextBlock _weekLabel;
        private readonly TextBlock _weekValue;
        private readonly Border _weekBarFill;
        private readonly Border _weekBarTrack;
        private readonly TextBlock _weekReset;
        private readonly TextBlock _footerText;

        public InfoPopupWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = WpfBrushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            // Use a separate sibling shadow layer so the card itself is 100% opaque crisp glass (zero bleed-through!)
            Grid outer = new Grid();
            outer.Margin = new Thickness(12);

            Border shadowPlate = new Border();
            shadowPlate.Width = 204;
            shadowPlate.CornerRadius = new CornerRadius(12);
            shadowPlate.Background = new SolidColorBrush(WpfColor.FromRgb(10, 14, 26));
            DropShadowEffect shadow = new DropShadowEffect();
            shadow.BlurRadius = 14;
            shadow.ShadowDepth = 2;
            shadow.Opacity = 0.55;
            shadow.Color = Colors.Black;
            shadowPlate.Effect = shadow;
            outer.Children.Add(shadowPlate);

            Border card = new Border();
            card.Width = 204;
            card.CornerRadius = new CornerRadius(12);
            card.Padding = new Thickness(12, 10, 12, 9);
            card.Background = new SolidColorBrush(WpfColor.FromRgb(14, 10, 22));
            card.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(145, 255, 28, 247));
            card.BorderThickness = new Thickness(1);

            StackPanel root = new StackPanel();

            // Compact Header
            Grid hdr = new Grid();
            hdr.Margin = new Thickness(0, 0, 0, 7);
            _titleText = new TextBlock();
            _titleText.Text = "Gemini Quota";
            _titleText.Foreground = WpfBrushes.White;
            _titleText.FontFamily = new WpfFontFamily("Segoe UI");
            _titleText.FontSize = 11.5;
            _titleText.FontWeight = FontWeights.SemiBold;
            hdr.Children.Add(_titleText);

            _statusText = new TextBlock();
            _statusText.Text = "Sync...";
            _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(52, 211, 153));
            _statusText.FontFamily = new WpfFontFamily("Segoe UI");
            _statusText.FontSize = 9.5;
            _statusText.FontWeight = FontWeights.SemiBold;
            _statusText.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            hdr.Children.Add(_statusText);
            root.Children.Add(hdr);

            // 5-hour section
            root.Children.Add(BuildRowHeader("5-Hour Limit", out _fiveLabel, out _fiveValue));
            _fiveBarTrack = BuildBar(out _fiveBarFill);
            root.Children.Add(_fiveBarTrack);
            _fiveReset = BuildSubText();
            _fiveReset.Margin = new Thickness(0, 2, 0, 7);
            root.Children.Add(_fiveReset);

            // Weekly section
            root.Children.Add(BuildRowHeader("Weekly Limit", out _weekLabel, out _weekValue));
            _weekBarTrack = BuildBar(out _weekBarFill);
            root.Children.Add(_weekBarTrack);
            _weekReset = BuildSubText();
            _weekReset.Margin = new Thickness(0, 2, 0, 6);
            root.Children.Add(_weekReset);

            // Subtle divider
            Border div = new Border();
            div.Height = 1;
            div.Background = new SolidColorBrush(WpfColor.FromArgb(35, 255, 255, 255));
            div.Margin = new Thickness(0, 0, 0, 5);
            root.Children.Add(div);

            _footerText = new TextBlock();
            _footerText.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            _footerText.FontFamily = new WpfFontFamily("Segoe UI");
            _footerText.FontSize = 9.2;
            _footerText.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            _footerText.Text = "Click: 5H/WK  ·  2× Click: Sync";
            root.Children.Add(_footerText);

            card.Child = root;
            outer.Children.Add(card);
            Content = outer;
        }

        private Grid BuildRowHeader(string label, out TextBlock lbl, out TextBlock val)
        {
            Grid g = new Grid();
            g.Margin = new Thickness(0, 0, 0, 2.5);
            lbl = new TextBlock();
            lbl.Text = label;
            lbl.Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
            lbl.FontFamily = new WpfFontFamily("Segoe UI");
            lbl.FontSize = 10.5;
            lbl.FontWeight = FontWeights.SemiBold;
            g.Children.Add(lbl);

            val = new TextBlock();
            val.Text = "--%";
            val.Foreground = WpfBrushes.White;
            val.FontFamily = new WpfFontFamily("Segoe UI");
            val.FontSize = 10.5;
            val.FontWeight = FontWeights.Bold;
            val.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            g.Children.Add(val);
            return g;
        }

        private Border BuildBar(out Border fill)
        {
            Border track = new Border();
            track.Height = 5;
            track.CornerRadius = new CornerRadius(2.5);
            track.Background = new SolidColorBrush(WpfColor.FromArgb(48, 148, 163, 184));
            track.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            track.ClipToBounds = true;

            fill = new Border();
            fill.Height = 5;
            fill.CornerRadius = new CornerRadius(2.5);
            fill.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            fill.Width = 0;
            fill.Background = new SolidColorBrush(WpfColor.FromRgb(0, 224, 255));
            track.Child = fill;
            return track;
        }

        private TextBlock BuildSubText()
        {
            TextBlock tb = new TextBlock();
            tb.Foreground = new SolidColorBrush(WpfColor.FromRgb(180, 196, 218));
            tb.FontFamily = new WpfFontFamily("Segoe UI");
            tb.FontSize = 9.2;
            tb.Text = "Waiting for data...";
            return tb;
        }

        public void UpdateContent(QuotaSnapshot snap, string activeBucket, bool isRefreshing)
        {
            double barMaxW = 178.0;
            if (snap == null)
            {
                _statusText.Text = isRefreshing ? "Sync..." : "No data";
                return;
            }

            if (isRefreshing)
            {
                _statusText.Text = "Syncing...";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(204, 255, 0));
            }
            else if (!snap.Success)
            {
                _statusText.Text = "Offline";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 65, 108));
            }
            else
            {
                TimeSpan ago = DateTime.UtcNow - snap.FetchedAtUtc;
                if (ago.TotalSeconds < 10)
                    _statusText.Text = "● Live";
                else if (ago.TotalMinutes < 1)
                    _statusText.Text = "● " + ((int)ago.TotalSeconds) + "s ago";
                else
                    _statusText.Text = "● " + ((int)ago.TotalMinutes) + "m ago";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(57, 255, 20));
            }

            _fiveLabel.Text = activeBucket == "5h" ? "5H Limit  ●" : "5H Limit";
            _fiveLabel.Foreground = activeBucket == "5h"
                ? new SolidColorBrush(WpfColor.FromRgb(255, 118, 248))
                : new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
            _weekLabel.Text = activeBucket == "weekly" ? "Weekly Limit  ●" : "Weekly Limit";
            _weekLabel.Foreground = activeBucket == "weekly"
                ? new SolidColorBrush(WpfColor.FromRgb(255, 118, 248))
                : new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));

            UpdateBucket(snap.FiveHour, _fiveValue, _fiveBarFill, _fiveReset, barMaxW);
            UpdateBucket(snap.Weekly, _weekValue, _weekBarFill, _weekReset, barMaxW);

            if (!snap.Success && !string.IsNullOrEmpty(snap.Error))
                _footerText.Text = snap.Error;
            else
                _footerText.Text = "Click: 5H/WK  ·  2× Click: Sync";
        }

        private void UpdateBucket(QuotaBucket b, TextBlock val, Border fill, TextBlock resetTb, double maxW)
        {
            if (b == null || !b.HasData)
            {
                val.Text = "--";
                fill.Width = 0;
                resetTb.Text = "Unavailable";
                return;
            }
            double pct = b.RemainingFraction * 100.0;
            val.Text = pct.ToString("0.0", CultureInfo.InvariantCulture) + "%";
            fill.Width = Math.Max(0, Math.Min(maxW, b.RemainingFraction * maxW));

            WpfColor c1, c2;
            if (b.RemainingFraction < 0.30)
            {
                c1 = WpfColor.FromRgb(255, 23, 68);
                c2 = WpfColor.FromRgb(255, 85, 0);
            }
            else if (b.RemainingFraction < 0.60)
            {
                c1 = WpfColor.FromRgb(157, 0, 255);
                c2 = WpfColor.FromRgb(255, 28, 247);
            }
            else
            {
                c1 = WpfColor.FromRgb(0, 214, 108);
                c2 = WpfColor.FromRgb(57, 255, 20);
            }
            WpfLinearGradientBrush gb = new WpfLinearGradientBrush(c1, c2, new WpfPoint(0, 0.5), new WpfPoint(1, 0.5));
            gb.Freeze();
            fill.Background = gb;

            if (b.ResetTimeUtc != DateTime.MinValue)
            {
                TimeSpan rem = b.ResetTimeUtc - DateTime.UtcNow;
                if (rem.TotalSeconds <= 0)
                    resetTb.Text = "Refreshing soon...";
                else
                    resetTb.Text = "Resets " + FormatDuration(rem) + " · " + b.ResetTimeUtc.ToLocalTime().ToString("ddd HH:mm");
            }
            else if (!string.IsNullOrEmpty(b.Description))
            {
                resetTb.Text = b.Description;
            }
            else
            {
                resetTb.Text = "";
            }
        }

        private static string FormatDuration(TimeSpan ts)
        {
            if (ts.TotalDays >= 1.0)
                return ((int)ts.TotalDays) + "d " + ts.Hours + "h";
            if (ts.TotalHours >= 1.0)
                return ((int)ts.TotalHours) + "h " + ts.Minutes + "m";
            if (ts.TotalMinutes >= 1.0)
                return ((int)ts.TotalMinutes) + "m " + ts.Seconds + "s";
            return Math.Max(1, (int)ts.TotalSeconds) + "s";
        }
    }

    internal sealed class WidgetWindow : Window
    {
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_LAYERED = 0x00080000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private static readonly IntPtr HWND_TOP = new IntPtr(0);
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        // SHQueryUserNotificationState values
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        private const int QUNS_PRESENTATION_MODE = 4;

        private const int HOTKEY_TOGGLE_LOCK = 9001;
        private const int WM_HOTKEY = 0x0312;
        private const uint WM_NULL = 0x0000;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint VK_G = 0x47;
        private HwndSource _hwndSource;

        private readonly WidgetConfig _config;
        private readonly LiquidOrbControl _orb;
        private readonly InfoPopupWindow _popup;
        private readonly DispatcherTimer _animTimer;
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _secondTimer;
        private readonly Stopwatch _frameWatch = Stopwatch.StartNew();

        private System.Windows.Forms.NotifyIcon _trayIcon;
        private System.Windows.Forms.ContextMenuStrip _trayMenu;

        private QuotaSnapshot _lastSnapshot;
        private bool _isFetching = false;
        private bool _autoHiddenForFullscreen = false;
        private bool _manuallyBroughtToFront = false;
        private IntPtr _lastFullscreenHwnd = IntPtr.Zero;
        private DateTime _resetRefreshArmedFor = DateTime.MinValue;

        // Drag state
        private bool _isDragging = false;
        private bool _dragMoved = false;
        private WpfPoint _dragStartScreen;
        private double _dragStartLeft;
        private double _dragStartTop;
        private double _lastScreenX;

        // Demo preview animation state
        private DispatcherTimer _demoTimer;
        private int _demoStep = 0;

        public WidgetWindow(WidgetConfig config)
        {
            _config = config;

            Title = "Gemini Liquid Quota";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = WpfBrushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Topmost = _config.Topmost;
            Opacity = _config.Opacity;
            Width = _config.Size;
            Height = Math.Round(_config.Size * 0.87);

            _orb = new LiquidOrbControl();
            _orb.Cursor = System.Windows.Input.Cursors.Hand;
            Content = _orb;

            _popup = new InfoPopupWindow();

            RestorePosition();
            BuildTrayIcon();

            SourceInitialized += OnSourceInitialized;
            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonUp += OnRightClickOrb;
            MouseEnter += OnMouseEnterOrb;
            MouseLeave += OnMouseLeaveOrb;
            Closing += OnWindowClosing;

            // 60 FPS fluid render loop
            _animTimer = new DispatcherTimer(DispatcherPriority.Render);
            _animTimer.Interval = TimeSpan.FromMilliseconds(16);
            _animTimer.Tick += OnAnimTick;
            _animTimer.Start();

            // Background quota poll every 60 seconds
            _pollTimer = new DispatcherTimer();
            _pollTimer.Interval = TimeSpan.FromSeconds(60);
            _pollTimer.Tick += delegate { StartQuotaRefresh(); };
            _pollTimer.Start();

            // 1s timer to keep countdown text & reset-time auto-refetch live
            _secondTimer = new DispatcherTimer();
            _secondTimer.Interval = TimeSpan.FromSeconds(1);
            _secondTimer.Tick += OnSecondTick;
            _secondTimer.Start();

            // Kick off immediate live quota fetch
            Loaded += delegate { StartQuotaRefresh(); };
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            ApplyWindowStyles();
            WindowInteropHelper helper = new WindowInteropHelper(this);
            _hwndSource = HwndSource.FromHwnd(helper.Handle);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(WndProc);
                RegisterHotKey(helper.Handle, HOTKEY_TOGGLE_LOCK, MOD_CONTROL | MOD_ALT, VK_G);
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_TOGGLE_LOCK)
            {
                ToggleClickThrough();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void ApplyWindowStyles()
        {
            WindowInteropHelper helper = new WindowInteropHelper(this);
            IntPtr hwnd = helper.Handle;
            if (hwnd == IntPtr.Zero) return;

            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_LAYERED;
            if (_config.ClickThrough)
                ex |= WS_EX_TRANSPARENT;
            else
                ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(hwnd, GWL_EXSTYLE, ex);
            ApplyZOrder();
        }

        private void ApplyZOrder()
        {
            WindowInteropHelper helper = new WindowInteropHelper(this);
            IntPtr hwnd = helper.Handle;
            if (hwnd == IntPtr.Zero) return;
            IntPtr target = _config.Topmost ? HWND_TOPMOST : HWND_NOTOPMOST;
            SetWindowPos(hwnd, target, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | (_autoHiddenForFullscreen ? 0u : SWP_SHOWWINDOW));
        }

        private bool IsFullscreenAppOnSameMonitor(out IntPtr fsHwnd)
        {
            fsHwnd = IntPtr.Zero;
            IntPtr myHwnd = new WindowInteropHelper(this).Handle;
            IntPtr popupHwnd = new WindowInteropHelper(_popup).Handle;
            IntPtr fg = GetForegroundWindow();

            if (fg == IntPtr.Zero || fg == myHwnd || fg == popupHwnd)
                return false;

            // Check system-level D3D exclusive fullscreen or presentation mode (games / slideshows)
            int quns;
            if (SHQueryUserNotificationState(out quns) == 0)
            {
                if (quns == QUNS_RUNNING_D3D_FULL_SCREEN || quns == QUNS_PRESENTATION_MODE)
                {
                    IntPtr fgMon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                    IntPtr myMon = MonitorFromWindow(myHwnd, MONITOR_DEFAULTTONEAREST);
                    if (myHwnd == IntPtr.Zero || fgMon == myMon)
                    {
                        fsHwnd = fg;
                        return true;
                    }
                }
            }

            if (!IsWindowVisible(fg) || IsIconic(fg))
                return false;

            // Ignore Windows shell / desktop / taskbar windows
            StringBuilder clsSb = new StringBuilder(128);
            GetClassName(fg, clsSb, clsSb.Capacity);
            string cls = clsSb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                cls == "Shell_SecondaryTrayWnd" || cls == "TaskListThumbnailWnd" ||
                cls == "NotifyIconOverflowWindow" || cls == "Windows.UI.Core.CoreWindow")
                return false;

            // Check if foreground window fills the ENTIRE monitor bounds (covers taskbar = borderless game / fullscreen YouTube / Netflix / VLC)
            RECT wr;
            if (!GetWindowRect(fg, out wr))
                return false;

            IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero)
                return false;

            // On multi-monitor setups, only hide if the fullscreen app is on the SAME monitor as this widget
            if (myHwnd != IntPtr.Zero)
            {
                IntPtr widgetMon = MonitorFromWindow(myHwnd, MONITOR_DEFAULTTONEAREST);
                if (mon != widgetMon)
                    return false;
            }

            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (!GetMonitorInfo(mon, ref mi))
                return false;

            int tol = 2;
            bool fillsMonitor =
                wr.Left <= mi.rcMonitor.Left + tol &&
                wr.Top <= mi.rcMonitor.Top + tol &&
                wr.Right >= mi.rcMonitor.Right - tol &&
                wr.Bottom >= mi.rcMonitor.Bottom - tol;

            if (fillsMonitor)
            {
                // Distinguish true fullscreen (borderless games / F11 / YouTube / Netflix / VLC) from normal maximized apps
                // even when Windows taskbar is set to Auto-Hide (where rcWork == rcMonitor).
                int style = GetWindowLong(fg, GWL_STYLE);
                bool hasTitleBarAndResizeFrame = ((style & WS_CAPTION) == WS_CAPTION) && ((style & WS_THICKFRAME) == WS_THICKFRAME);
                if (!hasTitleBarAndResizeFrame)
                {
                    fsHwnd = fg;
                    return true;
                }
            }
            return false;
        }

        private void CheckFullscreenState()
        {
            if (!_config.AutoHideFullscreen)
            {
                if (_autoHiddenForFullscreen)
                    RestoreFromAutoHide();
                return;
            }

            // Don't auto-hide while the user is actively dragging or has the context menu open
            if (_isDragging || (_trayMenu != null && _trayMenu.Visible))
                return;

            IntPtr fsHwnd;
            bool isFs = IsFullscreenAppOnSameMonitor(out fsHwnd);

            if (isFs)
            {
                // Respect a manual "Show Widget" override only until the user switches to a different fullscreen app
                if (_manuallyBroughtToFront && fsHwnd == _lastFullscreenHwnd)
                    return;

                _manuallyBroughtToFront = false;
                _lastFullscreenHwnd = fsHwnd;

                if (!_autoHiddenForFullscreen)
                {
                    _autoHiddenForFullscreen = true;
                    _popup.Hide();
                    _animTimer.Stop(); // Pause 60 FPS loop to save GPU/CPU/battery during games & videos
                    Hide();
                    Program.LogError("Auto-hidden for fullscreen app hwnd=" + fsHwnd);
                    UpdateTrayTooltip();
                }
            }
            else
            {
                _manuallyBroughtToFront = false;
                _lastFullscreenHwnd = IntPtr.Zero;
                if (_autoHiddenForFullscreen)
                    RestoreFromAutoHide();
            }
        }

        private void RestoreFromAutoHide()
        {
            _autoHiddenForFullscreen = false;
            Show();
            ApplyZOrder();
            _frameWatch.Restart();
            _animTimer.Start();
            _orb.TriggerRipple();
            Program.LogError("Restored from fullscreen auto-hide.");
            UpdateTrayTooltip();
        }

        private void RestorePosition()
        {
            double vsLeft = SystemParameters.VirtualScreenLeft;
            double vsTop = SystemParameters.VirtualScreenTop;
            double vsRight = vsLeft + SystemParameters.VirtualScreenWidth;
            double vsBottom = vsTop + SystemParameters.VirtualScreenHeight;

            if (double.IsNaN(_config.X) || double.IsNaN(_config.Y))
            {
                Rect work = SystemParameters.WorkArea;
                Left = work.Right - Width - 28;
                Top = work.Bottom - Height - 32;
            }
            else
            {
                Left = _config.X;
                Top = _config.Y;
            }

            // Ensure orb stays inside visible screen area
            if (Left < vsLeft - 20 || Left > vsRight - 40) Left = SystemParameters.WorkArea.Right - Width - 28;
            if (Top < vsTop - 20 || Top > vsBottom - 40) Top = SystemParameters.WorkArea.Bottom - Height - 32;
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            double dt = _frameWatch.Elapsed.TotalSeconds;
            _frameWatch.Restart();
            _orb.SetState(_isFetching, _lastSnapshot != null && !_lastSnapshot.Success, _config.ClickThrough, IsMouseOver);
            _orb.Step(dt);
        }

        private void OnSecondTick(object sender, EventArgs e)
        {
            CheckFullscreenState();

            if (_popup.IsVisible)
            {
                _popup.UpdateContent(_lastSnapshot, _config.ActiveBucket, _isFetching);
                PositionPopup();
            }

            // Trigger an automatic refresh shortly after a bucket resets so the liquid fills up right away
            if (_lastSnapshot != null && _lastSnapshot.Success && !_isFetching)
            {
                DateTime now = DateTime.UtcNow;
                QuotaBucket active = _config.ActiveBucket == "weekly" ? _lastSnapshot.Weekly : _lastSnapshot.FiveHour;
                if (active != null && active.HasData && active.ResetTimeUtc != DateTime.MinValue)
                {
                    if (now >= active.ResetTimeUtc.AddSeconds(4) && _resetRefreshArmedFor != active.ResetTimeUtc)
                    {
                        _resetRefreshArmedFor = active.ResetTimeUtc;
                        StartQuotaRefresh();
                    }
                }
            }
        }

        private void StartQuotaRefresh()
        {
            if (_isFetching) return;
            _isFetching = true;
            UpdateTrayTooltip();

            ThreadPool.QueueUserWorkItem(delegate
            {
                QuotaSnapshot snap = QuotaFetcher.Fetch();
                Program.LogError("Fetch done: success=" + snap.Success + " 5h=" + snap.FiveHour.RemainingFraction.ToString("0.000", CultureInfo.InvariantCulture) + " wk=" + snap.Weekly.RemainingFraction.ToString("0.000", CultureInfo.InvariantCulture) + " err=" + snap.Error);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isFetching = false;
                    if (snap.Success)
                    {
                        _lastSnapshot = snap;
                        ApplyTargetsFromSnapshot(true);
                    }
                    else
                    {
                        if (_lastSnapshot == null)
                            _lastSnapshot = snap;
                        else
                            _lastSnapshot.Error = snap.Error;
                    }
                    if (_popup.IsVisible)
                        _popup.UpdateContent(_lastSnapshot, _config.ActiveBucket, _isFetching);
                    UpdateTrayTooltip();
                    UpdateTrayIconColor();
                }));
            });
        }

        private void ApplyTargetsFromSnapshot(bool deltaEffects)
        {
            if (_lastSnapshot == null) return;
            double five = _lastSnapshot.FiveHour.HasData ? _lastSnapshot.FiveHour.RemainingFraction : 0.0;
            double week = _lastSnapshot.Weekly.HasData ? _lastSnapshot.Weekly.RemainingFraction : 0.0;

            if (_config.ActiveBucket == "weekly" && _lastSnapshot.Weekly.HasData)
                _orb.SetTargets(week, five, "WK", deltaEffects);
            else
                _orb.SetTargets(five, week, "5H", deltaEffects);
        }

        private void SwitchBucket(string bucket)
        {
            if (bucket != "5h" && bucket != "weekly") return;
            _config.ActiveBucket = bucket;
            _config.Save();
            ApplyTargetsFromSnapshot(true);
            _orb.TriggerRipple();
            if (_popup.IsVisible)
                _popup.UpdateContent(_lastSnapshot, _config.ActiveBucket, _isFetching);
            UpdateTrayTooltip();
            SyncMenuCheckmarks();
        }

        private void SetSizePreset(int size)
        {
            double cx = Left + Width * 0.5;
            double cy = Top + Height * 0.5;
            _config.Size = size;
            Width = size;
            Height = Math.Round(size * 0.87);
            Left = cx - Width * 0.5;
            Top = cy - Height * 0.5;
            _config.X = Left;
            _config.Y = Top;
            _config.Save();
            if (_popup.IsVisible) PositionPopup();
            SyncMenuCheckmarks();
        }

        private void SetOpacityPreset(double op)
        {
            _config.Opacity = op;
            Opacity = op;
            _config.Save();
            SyncMenuCheckmarks();
        }

        private void ToggleTopmost()
        {
            _config.Topmost = !_config.Topmost;
            Topmost = _config.Topmost;
            _popup.Topmost = _config.Topmost;
            ApplyZOrder();
            _config.Save();
            SyncMenuCheckmarks();
            if (!_config.Topmost && _trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(3000, "Gemini Quota Widget",
                    "Always on Top is OFF (widget sits on desktop behind open windows). Double-click the tray icon anytime to bring it back.",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            Program.LogError("Topmost toggled to " + _config.Topmost);
        }

        private void ToggleAutoHideFullscreen()
        {
            _config.AutoHideFullscreen = !_config.AutoHideFullscreen;
            _config.Save();
            CheckFullscreenState();
            SyncMenuCheckmarks();
            Program.LogError("AutoHideFullscreen toggled to " + _config.AutoHideFullscreen);
        }

        private void BringToFront()
        {
            // Force visible, Always on Top, safe opacity, and on-screen bounds
            _manuallyBroughtToFront = true;
            _autoHiddenForFullscreen = false;
            _config.Topmost = true;
            Topmost = true;
            _popup.Topmost = true;
            if (_config.Opacity < 0.55)
            {
                _config.Opacity = 0.98;
                Opacity = 0.98;
            }
            RestorePosition();
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            WindowInteropHelper helper = new WindowInteropHelper(this);
            IntPtr hwnd = helper.Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            _frameWatch.Restart();
            if (!_animTimer.IsEnabled) _animTimer.Start();
            _config.Save();
            SyncMenuCheckmarks();
            _orb.TriggerRipple();
            UpdateTrayTooltip();
            Program.LogError("Brought widget to front (Topmost=True).");
        }

        private void ToggleClickThrough()
        {
            _config.ClickThrough = !_config.ClickThrough;
            if (_config.ClickThrough) _popup.Hide();
            ApplyWindowStyles();
            _config.Save();
            SyncMenuCheckmarks();
            if (_config.ClickThrough && _trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(3000, "Gemini Liquid Widget",
                    "Locked (click-through ON). Press Ctrl+Alt+G or right-click the tray icon to unlock.",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
            else if (!_config.ClickThrough && _trayIcon != null)
            {
                _trayIcon.ShowBalloonTip(2000, "Gemini Liquid Widget",
                    "Unlocked — you can drag and right-click the widget.",
                    System.Windows.Forms.ToolTipIcon.Info);
            }
        }

        private void ResetPosition()
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Right - Width - 28;
            Top = work.Bottom - Height - 32;
            _config.X = Left;
            _config.Y = Top;
            BringToFront();
        }

        private void RunFillDemo()
        {
            if (_demoTimer != null)
            {
                _demoTimer.Stop();
                _demoTimer = null;
            }
            _demoStep = 0;
            double savedPrimary = _orb.TargetLevel;
            double savedSecondary = _lastSnapshot != null
                ? (_config.ActiveBucket == "weekly" ? _lastSnapshot.FiveHour.RemainingFraction : _lastSnapshot.Weekly.RemainingFraction)
                : 0.5;
            string lbl = _config.ActiveBucket == "weekly" ? "WK" : "5H";

            _demoTimer = new DispatcherTimer();
            _demoTimer.Interval = TimeSpan.FromMilliseconds(950);
            _demoTimer.Tick += delegate
            {
                _demoStep++;
                if (_demoStep == 1)
                    _orb.SetTargets(0.14, savedSecondary, lbl, true);
                else if (_demoStep == 2)
                    _orb.SetTargets(0.95, savedSecondary, lbl, true);
                else
                {
                    _demoTimer.Stop();
                    _demoTimer = null;
                    if (_lastSnapshot != null && _lastSnapshot.Success)
                        ApplyTargetsFromSnapshot(true);
                    else
                        _orb.SetTargets(savedPrimary, savedSecondary, lbl, true);
                }
            };
            _orb.SetTargets(0.14, savedSecondary, lbl, true);
            _demoTimer.Start();
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_config.ClickThrough) return;
            if (e.ClickCount == 2)
            {
                _orb.TriggerRipple();
                StartQuotaRefresh();
                e.Handled = true;
                return;
            }
            _isDragging = true;
            _dragMoved = false;
            System.Drawing.Point cur = System.Windows.Forms.Cursor.Position;
            _dragStartScreen = new WpfPoint(cur.X, cur.Y);
            _lastScreenX = cur.X;
            _dragStartLeft = Left;
            _dragStartTop = Top;
            CaptureMouse();
            e.Handled = true;
        }

        private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_isDragging) return;
            System.Drawing.Point cur = System.Windows.Forms.Cursor.Position;
            double dx = cur.X - _dragStartScreen.X;
            double dy = cur.Y - _dragStartScreen.Y;
            if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            {
                _dragMoved = true;
                if (_popup.IsVisible) _popup.Hide();
            }

            if (_dragMoved)
            {
                double stepX = cur.X - _lastScreenX;
                _orb.AddHorizontalImpulse(-stepX);
                Left = _dragStartLeft + dx;
                Top = _dragStartTop + dy;
            }
            _lastScreenX = cur.X;
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            _isDragging = false;
            ReleaseMouseCapture();

            if (_dragMoved)
            {
                _config.X = Left;
                _config.Y = Top;
                _config.Save();
            }
            else
            {
                // Clean single click toggles between 5-Hour and Weekly liquid level
                SwitchBucket(_config.ActiveBucket == "5h" ? "weekly" : "5h");
            }
        }

        private void OnRightClickOrb(object sender, MouseButtonEventArgs e)
        {
            if (_config.ClickThrough) return;
            _popup.Hide();
            if (_trayMenu != null)
            {
                SyncMenuCheckmarks();
                WindowInteropHelper helper = new WindowInteropHelper(this);
                IntPtr hwnd = helper.Handle;
                if (hwnd != IntPtr.Zero)
                    SetForegroundWindow(hwnd);
                _trayMenu.Show(System.Windows.Forms.Cursor.Position);
                if (hwnd != IntPtr.Zero)
                    PostMessage(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            }
            e.Handled = true;
        }

        private void OnMouseEnterOrb(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_config.ClickThrough || _isDragging) return;
            if (_trayMenu != null && _trayMenu.Visible) return;
            _popup.UpdateContent(_lastSnapshot, _config.ActiveBucket, _isFetching);
            PositionPopup();
            _popup.Show();
        }

        private void OnMouseLeaveOrb(object sender, System.Windows.Input.MouseEventArgs e)
        {
            _popup.Hide();
        }

        private void PositionPopup()
        {
            double popW = 228;
            double popH = 152;
            Rect work = SystemParameters.WorkArea;

            double px = Left + (Width - popW) * 0.5;
            double py = Top - popH - 2;

            if (py < work.Top + 4)
                py = Top + Height + 2;
            if (px < work.Left + 4)
                px = work.Left + 4;
            if (px + popW > work.Right - 4)
                px = work.Right - popW - 4;

            _popup.Left = px;
            _popup.Top = py;
        }

        // Unified WinForms Context Menu (used for both right-click on widget and system tray icon)
        private System.Windows.Forms.ToolStripMenuItem _t5h, _tWk, _tTop, _tAutoHide, _tLock, _tStartup;
        private System.Windows.Forms.ToolStripMenuItem _tS108, _tS140, _tS180, _tO100, _tO85, _tO70, _tO55;

        private void BuildTrayIcon()
        {
            _trayMenu = new System.Windows.Forms.ContextMenuStrip();
            _trayMenu.AutoClose = true;
            _trayMenu.Opening += delegate
            {
                SyncMenuCheckmarks();
            };

            System.Windows.Forms.ToolStripMenuItem tShow = new System.Windows.Forms.ToolStripMenuItem("Show / Bring to Front");
            tShow.Font = new System.Drawing.Font(tShow.Font, System.Drawing.FontStyle.Bold);
            tShow.Click += delegate { Dispatcher.Invoke(new Action(BringToFront)); };
            _trayMenu.Items.Add(tShow);
            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            _t5h = new System.Windows.Forms.ToolStripMenuItem("Show 5-Hour Limit");
            _t5h.Click += delegate { Dispatcher.Invoke(new Action(delegate { SwitchBucket("5h"); })); };
            _trayMenu.Items.Add(_t5h);

            _tWk = new System.Windows.Forms.ToolStripMenuItem("Show Weekly Limit");
            _tWk.Click += delegate { Dispatcher.Invoke(new Action(delegate { SwitchBucket("weekly"); })); };
            _trayMenu.Items.Add(_tWk);

            _trayMenu.Items.Add("Refresh Now", null, delegate { Dispatcher.Invoke(new Action(delegate { _orb.TriggerRipple(); StartQuotaRefresh(); })); });
            _trayMenu.Items.Add("Preview Drain / Fill Animation", null, delegate { Dispatcher.Invoke(new Action(RunFillDemo)); });
            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            _tTop = new System.Windows.Forms.ToolStripMenuItem("Always on Top");
            _tTop.Click += delegate { Dispatcher.Invoke(new Action(ToggleTopmost)); };
            _trayMenu.Items.Add(_tTop);

            _tAutoHide = new System.Windows.Forms.ToolStripMenuItem("Auto-Hide in Fullscreen / Games");
            _tAutoHide.Click += delegate { Dispatcher.Invoke(new Action(ToggleAutoHideFullscreen)); };
            _trayMenu.Items.Add(_tAutoHide);

            _tLock = new System.Windows.Forms.ToolStripMenuItem("Click-Through Lock (Ctrl+Alt+G)");
            _tLock.Click += delegate { Dispatcher.Invoke(new Action(ToggleClickThrough)); };
            _trayMenu.Items.Add(_tLock);

            System.Windows.Forms.ToolStripMenuItem tSize = new System.Windows.Forms.ToolStripMenuItem("Size");
            _tS108 = new System.Windows.Forms.ToolStripMenuItem("Small (136 x 118)");
            _tS108.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(136); })); };
            _tS140 = new System.Windows.Forms.ToolStripMenuItem("Medium (164 x 143)");
            _tS140.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(164); })); };
            _tS180 = new System.Windows.Forms.ToolStripMenuItem("Large (208 x 181)");
            _tS180.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(208); })); };
            tSize.DropDownItems.Add(_tS108);
            tSize.DropDownItems.Add(_tS140);
            tSize.DropDownItems.Add(_tS180);
            _trayMenu.Items.Add(tSize);

            System.Windows.Forms.ToolStripMenuItem tOp = new System.Windows.Forms.ToolStripMenuItem("Opacity");
            _tO100 = new System.Windows.Forms.ToolStripMenuItem("100%");
            _tO100.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetOpacityPreset(1.0); })); };
            _tO85 = new System.Windows.Forms.ToolStripMenuItem("85%");
            _tO85.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetOpacityPreset(0.85); })); };
            _tO70 = new System.Windows.Forms.ToolStripMenuItem("70%");
            _tO70.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetOpacityPreset(0.70); })); };
            _tO55 = new System.Windows.Forms.ToolStripMenuItem("55%");
            _tO55.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetOpacityPreset(0.55); })); };
            tOp.DropDownItems.Add(_tO100);
            tOp.DropDownItems.Add(_tO85);
            tOp.DropDownItems.Add(_tO70);
            tOp.DropDownItems.Add(_tO55);
            _trayMenu.Items.Add(tOp);

            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

            _tStartup = new System.Windows.Forms.ToolStripMenuItem("Start with Windows");
            _tStartup.Click += delegate { Dispatcher.Invoke(new Action(ToggleStartup)); };
            _trayMenu.Items.Add(_tStartup);

            _trayMenu.Items.Add("Reset Position", null, delegate { Dispatcher.Invoke(new Action(ResetPosition)); });
            _trayMenu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            _trayMenu.Items.Add("Exit", null, delegate { Dispatcher.Invoke(new Action(Close)); });

            _trayIcon = new System.Windows.Forms.NotifyIcon();
            _trayIcon.Icon = CreateOrbTrayIcon(System.Drawing.Color.FromArgb(255, 28, 247));
            _trayIcon.Text = "Gemini Liquid Quota";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { Dispatcher.Invoke(new Action(BringToFront)); };

            SyncMenuCheckmarks();
        }

        private void UpdateTrayIconColor()
        {
            if (_trayIcon == null || _lastSnapshot == null) return;
            double frac = _config.ActiveBucket == "weekly"
                ? _lastSnapshot.Weekly.RemainingFraction
                : _lastSnapshot.FiveHour.RemainingFraction;
            System.Drawing.Color col = frac < 0.30
                ? System.Drawing.Color.FromArgb(255, 23, 68)
                : (frac < 0.60
                    ? System.Drawing.Color.FromArgb(255, 28, 247)
                    : System.Drawing.Color.FromArgb(57, 255, 20));
            System.Drawing.Icon old = _trayIcon.Icon;
            _trayIcon.Icon = CreateOrbTrayIcon(col);
            if (old != null) old.Dispose();
        }

        private void UpdateTrayTooltip()
        {
            if (_trayIcon == null) return;
            string txt;
            if (_autoHiddenForFullscreen)
            {
                txt = "Gemini Quota — Hidden (Fullscreen)";
            }
            else if (_lastSnapshot != null && _lastSnapshot.Success)
            {
                string f5 = _lastSnapshot.FiveHour.HasData ? Math.Round(_lastSnapshot.FiveHour.RemainingFraction * 100) + "%" : "--";
                string fw = _lastSnapshot.Weekly.HasData ? Math.Round(_lastSnapshot.Weekly.RemainingFraction * 100) + "%" : "--";
                txt = "Gemini Quota — 5H: " + f5 + " | WK: " + fw;
            }
            else if (_isFetching)
            {
                txt = "Gemini Quota — Updating...";
            }
            else
            {
                txt = "Gemini Quota — Waiting";
            }
            if (txt.Length > 63) txt = txt.Substring(0, 63);
            _trayIcon.Text = txt;
        }

        private static System.Drawing.Icon CreateOrbTrayIcon(System.Drawing.Color liquidColor)
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);
                    System.Drawing.Point[] hex = new System.Drawing.Point[]
                    {
                        new System.Drawing.Point(10, 2),
                        new System.Drawing.Point(22, 2),
                        new System.Drawing.Point(26, 8),
                        new System.Drawing.Point(26, 24),
                        new System.Drawing.Point(22, 30),
                        new System.Drawing.Point(10, 30),
                        new System.Drawing.Point(6, 24),
                        new System.Drawing.Point(6, 8)
                    };
                    using (System.Drawing.SolidBrush bg = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(248, 8, 12, 24)))
                        g.FillPolygon(bg, hex);
                    using (System.Drawing.SolidBrush liq = new System.Drawing.SolidBrush(liquidColor))
                        g.FillRectangle(liq, 9, 14, 14, 12);
                    using (System.Drawing.Pen rim = new System.Drawing.Pen(liquidColor, 2.0f))
                        g.DrawPolygon(rim, hex);
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (System.Drawing.Icon tmp = System.Drawing.Icon.FromHandle(hIcon))
                    {
                        return (System.Drawing.Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private void SyncMenuCheckmarks()
        {
            bool is5 = _config.ActiveBucket == "5h";
            bool startup = IsStartupEnabled();
            if (_t5h != null) _t5h.Checked = is5;
            if (_tWk != null) _tWk.Checked = !is5;
            if (_tTop != null) _tTop.Checked = _config.Topmost;
            if (_tAutoHide != null) _tAutoHide.Checked = _config.AutoHideFullscreen;
            if (_tLock != null) _tLock.Checked = _config.ClickThrough;
            if (_tS108 != null) _tS108.Checked = _config.Size == 136;
            if (_tS140 != null) _tS140.Checked = _config.Size == 164;
            if (_tS180 != null) _tS180.Checked = _config.Size == 208;
            if (_tO100 != null) _tO100.Checked = Math.Abs(_config.Opacity - 1.0) < 0.03;
            if (_tO85 != null) _tO85.Checked = Math.Abs(_config.Opacity - 0.85) < 0.03;
            if (_tO70 != null) _tO70.Checked = Math.Abs(_config.Opacity - 0.70) < 0.03;
            if (_tO55 != null) _tO55.Checked = Math.Abs(_config.Opacity - 0.55) < 0.03;
            if (_tStartup != null) _tStartup.Checked = startup;
        }

        private static string StartupShortcutPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                    "GeminiLiquidWidget.lnk");
            }
        }

        private static bool IsStartupEnabled()
        {
            return File.Exists(StartupShortcutPath);
        }

        private void ToggleStartup()
        {
            try
            {
                string lnk = StartupShortcutPath;
                if (File.Exists(lnk))
                {
                    File.Delete(lnk);
                }
                else
                {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                    object shell = Activator.CreateInstance(shellType);
                    object shortcut = shellType.InvokeMember("CreateShortcut",
                        System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                    Type scType = shortcut.GetType();
                    scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { exePath });
                    scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(exePath) });
                    scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "Gemini Liquid Quota Desktop Widget" });
                    scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
                }
            }
            catch { }
            SyncMenuCheckmarks();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                WindowInteropHelper helper = new WindowInteropHelper(this);
                UnregisterHotKey(helper.Handle, HOTKEY_TOGGLE_LOCK);
                if (_hwndSource != null)
                    _hwndSource.RemoveHook(WndProc);
            }
            catch { }
            _animTimer.Stop();
            _pollTimer.Stop();
            _secondTimer.Stop();
            if (_demoTimer != null) _demoTimer.Stop();
            _popup.Close();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _config.X = Left;
            _config.Y = Top;
            _config.Save();
        }
    }

    internal static class Program
    {
        public static void LogError(string msg)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GeminiLiquidWidget");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + msg + Environment.NewLine;
                File.AppendAllText(Path.Combine(dir, "widget.log"), line, Encoding.UTF8);
            }
            catch { }
        }

        [STAThread]
        public static void Main()
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                LogError("AppDomain crash: " + e.ExceptionObject);
            };
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\GeminiLiquidWidget_SingleInstance", out createdNew))
            {
                if (!createdNew)
                    return;

                try
                {
                    LogError("Starting widget...");
                    System.Windows.Application app = new System.Windows.Application();
                    app.DispatcherUnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                    {
                        LogError("Dispatcher crash: " + e.Exception);
                        e.Handled = false;
                    };
                    app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                    WidgetConfig cfg = WidgetConfig.Load();
                    WidgetWindow win = new WidgetWindow(cfg);
                    app.MainWindow = win;
                    win.Show();
                    app.Run();
                    LogError("Exited normally.");
                }
                catch (Exception ex)
                {
                    LogError("Fatal Main exception: " + ex);
                }
            }
        }
    }
}
