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
        public int Size = 140;
        public double Opacity = 0.96;
        public string ActiveBucket = "5h";
        public bool Topmost = true;
        public bool ClickThrough = false;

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
                if (TryGetInt(d, "size", out iv) && iv >= 90 && iv <= 240) cfg.Size = iv;
                if (TryGetDouble(d, "opacity", out dv) && dv >= 0.3 && dv <= 1.0) cfg.Opacity = dv;
                if (d.ContainsKey("activeBucket") && d["activeBucket"] != null)
                {
                    string ab = d["activeBucket"].ToString().ToLowerInvariant();
                    if (ab == "5h" || ab == "weekly") cfg.ActiveBucket = ab;
                }
                if (TryGetBool(d, "topmost", out bv)) cfg.Topmost = bv;
                if (TryGetBool(d, "clickThrough", out bv)) cfg.ClickThrough = bv;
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
        public double X;        // normalized [-1, 1] inside sphere
        public double Y;        // normalized [0, 1] from bottom of sphere
        public double Radius;   // normalized radius
        public double Speed;    // vertical units/sec
        public double WobbleAmp;
        public double WobbleFreq;
        public double Phase;
        public double Alpha;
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
        private double _scanPhase = 0.0;
        private string _activeLabel = "5H";
        private bool _isLoading = true;
        private bool _hasError = false;
        private bool _isLocked = false;
        private bool _isHovered = false;
        private bool _hasInitialData = false;

        // Cached cyber-tech typefaces
        private readonly Typeface _mainTypeface = new Typeface(
            new WpfFontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private readonly Typeface _subTypeface = new Typeface(
            new WpfFontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        public LiquidOrbControl()
        {
            for (int i = 0; i < 20; i++)
                _bubbles.Add(SpawnBubble(true));
        }

        private LiquidBubble SpawnBubble(bool randomY)
        {
            LiquidBubble b = new LiquidBubble();
            b.X = (_rng.NextDouble() * 1.72) - 0.86;
            b.Y = randomY ? _rng.NextDouble() * 0.92 : 0.02 + _rng.NextDouble() * 0.06;
            b.Radius = 0.016 + _rng.NextDouble() * 0.032;
            b.Speed = 0.09 + _rng.NextDouble() * 0.16;
            b.WobbleAmp = 0.012 + _rng.NextDouble() * 0.030;
            b.WobbleFreq = 2.0 + _rng.NextDouble() * 2.8;
            b.Phase = _rng.NextDouble() * Math.PI * 2.0;
            b.Alpha = 0.28 + _rng.NextDouble() * 0.45;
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
                    _energy = Math.Min(1.0, _energy + 0.75);
                }
                else if (diff < -0.002)
                {
                    _drainPulse = 1.0;
                    _energy = Math.Min(1.0, _energy + 0.60);
                }
            }
            else if (!_hasInitialData)
            {
                _energy = 0.8;
                _rechargeGlow = 0.7;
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
            _sloshVelocity += clamped * 0.022;
            _energy = Math.Min(1.0, _energy + Math.Abs(clamped) * 0.018);
        }

        public void TriggerRipple()
        {
            _energy = 1.0;
            _rechargeGlow = 0.85;
        }

        public void Step(double dt)
        {
            if (dt <= 0) return;
            if (dt > 0.05) dt = 0.05;

            double lerpRate = 1.0 - Math.Exp(-3.4 * dt);
            _currentLevel += (_targetLevel - _currentLevel) * lerpRate;
            _secondaryCurrent += (_secondaryTarget - _secondaryCurrent) * lerpRate;

            double springK = 38.0;
            double damping = 5.0;
            double acc = -springK * _sloshTilt - damping * _sloshVelocity;
            _sloshVelocity += acc * dt;
            _sloshTilt += _sloshVelocity * dt;
            if (_sloshTilt > 0.32) _sloshTilt = 0.32;
            if (_sloshTilt < -0.32) _sloshTilt = -0.32;

            _energy = Math.Max(0.0, _energy - dt * 0.55);
            _rechargeGlow = Math.Max(0.0, _rechargeGlow - dt * 0.48);
            _drainPulse = Math.Max(0.0, _drainPulse - dt * 0.65);

            _wavePhase += dt * (2.6 + _energy * 2.8);
            _spinPhase += dt * 4.0;
            _scanPhase = (_scanPhase + dt * 0.38) % 1.0;

            double speedBoost = 1.0 + _rechargeGlow * 1.5 + _energy * 0.6;
            for (int i = 0; i < _bubbles.Count; i++)
            {
                LiquidBubble b = _bubbles[i];
                b.Y += b.Speed * speedBoost * dt;
                b.Phase += b.WobbleFreq * dt;
                if (b.Y > _currentLevel - 0.02 || b.Y > 0.98)
                    _bubbles[i] = SpawnBubble(false);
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

        private void GetCyberPalette(double level, out WpfColor crest, out WpfColor top, out WpfColor bottom, out WpfColor accent)
        {
            // Neon Crimson / Glitch Magenta (critical < 25%)
            WpfColor critCrest = WpfColor.FromRgb(255, 190, 210);
            WpfColor critTop = WpfColor.FromRgb(255, 42, 109);
            WpfColor critBot = WpfColor.FromRgb(120, 12, 52);
            WpfColor critAcc = WpfColor.FromRgb(255, 42, 109);

            // Neon Cyber Gold / Electric Amber (25% - 55%)
            WpfColor midCrest = WpfColor.FromRgb(254, 249, 195);
            WpfColor midTop = WpfColor.FromRgb(252, 238, 10);
            WpfColor midBot = WpfColor.FromRgb(194, 65, 12);
            WpfColor midAcc = WpfColor.FromRgb(0, 240, 255);

            // Neon Cyan / Cyber Aqua (> 55%)
            WpfColor hiCrest = WpfColor.FromRgb(207, 250, 254);
            WpfColor hiTop = WpfColor.FromRgb(0, 240, 255);
            WpfColor hiBot = WpfColor.FromRgb(6, 78, 148);
            WpfColor hiAcc = WpfColor.FromRgb(255, 42, 109);

            // Electric Acid Mint (near full > 85%)
            WpfColor fullCrest = WpfColor.FromRgb(220, 255, 245);
            WpfColor fullTop = WpfColor.FromRgb(0, 255, 179);
            WpfColor fullBot = WpfColor.FromRgb(0, 118, 110);
            WpfColor fullAcc = WpfColor.FromRgb(0, 240, 255);

            if (level < 0.25)
            {
                double t = level / 0.25;
                crest = BlendColor(critCrest, midCrest, t * 0.25);
                top = BlendColor(critTop, midTop, t * 0.25);
                bottom = BlendColor(critBot, midBot, t * 0.25);
                accent = critAcc;
            }
            else if (level < 0.55)
            {
                double t = (level - 0.25) / 0.30;
                crest = BlendColor(midCrest, hiCrest, t * 0.6);
                top = BlendColor(midTop, hiTop, t * 0.6);
                bottom = BlendColor(midBot, hiBot, t * 0.6);
                accent = BlendColor(WpfColor.FromRgb(255, 42, 109), midAcc, 0.7);
            }
            else if (level < 0.85)
            {
                double t = (level - 0.55) / 0.30;
                crest = BlendColor(hiCrest, fullCrest, t * 0.35);
                top = BlendColor(hiTop, fullTop, t * 0.35);
                bottom = BlendColor(hiBot, fullBot, t * 0.35);
                accent = hiAcc;
            }
            else
            {
                crest = fullCrest;
                top = fullTop;
                bottom = fullBot;
                accent = fullAcc;
            }

            if (_rechargeGlow > 0.01)
            {
                crest = BlendColor(crest, WpfColor.FromRgb(230, 255, 250), _rechargeGlow * 0.45);
                top = BlendColor(top, WpfColor.FromRgb(0, 255, 200), _rechargeGlow * 0.30);
            }
            if (_drainPulse > 0.01)
            {
                accent = BlendColor(accent, WpfColor.FromRgb(255, 42, 109), _drainPulse * 0.65);
            }
        }

        private static StreamGeometry BuildChamferRect(double x, double y, double w, double h, double cTL, double cTR, double cBR, double cBL)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                ctx.BeginFigure(new WpfPoint(x + cTL, y), true, true);
                ctx.LineTo(new WpfPoint(x + w - cTR, y), true, false);
                ctx.LineTo(new WpfPoint(x + w, y + cTR), true, false);
                ctx.LineTo(new WpfPoint(x + w, y + h - cBR), true, false);
                ctx.LineTo(new WpfPoint(x + w - cBR, y + h), true, false);
                ctx.LineTo(new WpfPoint(x + cBL, y + h), true, false);
                ctx.LineTo(new WpfPoint(x, y + h - cBL), true, false);
                ctx.LineTo(new WpfPoint(x, y + cTL), true, false);
            }
            geo.Freeze();
            return geo;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 20 || h <= 20) return;

            WpfColor crestColor, topColor, bottomColor, accentColor;
            GetCyberPalette(_currentLevel, out crestColor, out topColor, out bottomColor, out accentColor);

            double pad = 12.0;
            double cx = w * 0.5;
            double bodyX = pad + 2;
            double bodyY = pad + 4;
            double bodyW = w - (pad + 2) * 2;
            double bodyH = h - (pad + 4) * 2;
            double ch = Math.Min(bodyW, bodyH) * 0.16;

            // Asymmetric cyberpunk chamfered armor frame (iconic angled corner cuts)
            StreamGeometry outerGeo = BuildChamferRect(bodyX, bodyY, bodyW, bodyH, ch * 1.05, ch * 0.52, ch * 1.05, ch * 0.52);

            // 1. Subtle neon outer ambient glow
            WpfPen glowPenWide = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(_isHovered ? 56 : 32), topColor.R, topColor.G, topColor.B)), 9.0);
            glowPenWide.Freeze();
            dc.DrawGeometry(null, glowPenWide, outerGeo);

            WpfPen glowPenMid = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(_isHovered ? 110 : 68), topColor.R, topColor.G, topColor.B)), 3.5);
            glowPenMid.Freeze();
            dc.DrawGeometry(null, glowPenMid, outerGeo);

            // 2. Dark obsidian metallic armor shell
            WpfLinearGradientBrush chassisBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(245, 16, 20, 34),
                WpfColor.FromArgb(250, 6, 8, 16),
                new WpfPoint(0.0, 0.0),
                new WpfPoint(1.0, 1.0));
            chassisBrush.Freeze();
            dc.DrawGeometry(chassisBrush, null, outerGeo);

            // Crisp neon chassis border
            WpfPen outerStroke = new WpfPen(new SolidColorBrush(WpfColor.FromArgb((byte)(_isHovered ? 250 : 210), topColor.R, topColor.G, topColor.B)), 1.5);
            outerStroke.Freeze();
            dc.DrawGeometry(null, outerStroke, outerGeo);

            // 3. Top tactical header strip + status LED
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double hdrHeight = Math.Max(20.0, bodyH * 0.13);
            double hdrSize = Math.Max(7.0, bodyW * 0.066);
            string hdrText = "GEMINI // " + (_hasError ? "ERR" : _activeLabel);
            FormattedText hdrFt = new FormattedText(
                hdrText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _subTypeface,
                hdrSize,
                new SolidColorBrush(WpfColor.FromArgb(235, topColor.R, topColor.G, topColor.B)),
                dpi);
            dc.DrawText(hdrFt, new WpfPoint(bodyX + ch * 0.95 + 2.0, bodyY + (hdrHeight - hdrFt.Height) * 0.52));

            // Glowing status LED top-right
            double ledX = bodyX + bodyW - 14.0;
            double ledY = bodyY + hdrHeight * 0.5;
            WpfColor ledColor = _hasError
                ? WpfColor.FromRgb(255, 42, 109)
                : (_isLoading ? WpfColor.FromRgb(252, 238, 10) : WpfColor.FromRgb(0, 255, 179));
            double pulse = _isLoading ? (0.45 + 0.55 * Math.Abs(Math.Sin(_spinPhase * 2.0))) : 1.0;
            WpfBrush ledHalo = new SolidColorBrush(WpfColor.FromArgb((byte)(90 * pulse), ledColor.R, ledColor.G, ledColor.B));
            ledHalo.Freeze();
            dc.DrawEllipse(ledHalo, null, new WpfPoint(ledX, ledY), 4.8, 4.8);
            WpfBrush ledCore = new SolidColorBrush(WpfColor.FromArgb((byte)(255 * pulse), ledColor.R, ledColor.G, ledColor.B));
            ledCore.Freeze();
            dc.DrawEllipse(ledCore, null, new WpfPoint(ledX, ledY), 2.3, 2.3);

            // Top metallic vent / emitter cap above body
            StreamGeometry topCap = BuildChamferRect(cx - bodyW * 0.26, bodyY - 5.5, bodyW * 0.52, 6, 3, 3, 0, 0);
            WpfBrush capBrush = new SolidColorBrush(WpfColor.FromArgb(245, 24, 32, 50));
            capBrush.Freeze();
            WpfPen capPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(220, accentColor.R, accentColor.G, accentColor.B)), 1.2);
            capPen.Freeze();
            dc.DrawGeometry(capBrush, capPen, topCap);

            // 4. Inner liquid containment chamber
            double chamberX = bodyX + 9.0;
            double chamberY = bodyY + hdrHeight;
            double chamberW = bodyW - 18.0;
            double chamberH = bodyH - hdrHeight - 23.0;
            double ich = Math.Min(chamberW, chamberH) * 0.13;
            StreamGeometry chamberGeo = BuildChamferRect(chamberX, chamberY, chamberW, chamberH, ich, ich * 0.45, ich, ich * 0.45);

            // Dark chamber glass interior
            WpfLinearGradientBrush cavBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(248, 8, 13, 28),
                WpfColor.FromArgb(252, 3, 5, 12),
                new WpfPoint(0.5, 0.0),
                new WpfPoint(0.5, 1.0));
            cavBrush.Freeze();
            dc.DrawGeometry(cavBrush, null, chamberGeo);

            // Faint tactical background grid inside chamber
            dc.PushClip(chamberGeo);

            WpfPen gridPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(28, topColor.R, topColor.G, topColor.B)), 0.7);
            gridPen.Freeze();
            double gridStep = Math.Max(10, chamberW * 0.14);
            for (double gx = chamberX + gridStep; gx < chamberX + chamberW; gx += gridStep)
                dc.DrawLine(gridPen, new WpfPoint(gx, chamberY), new WpfPoint(gx, chamberY + chamberH));
            for (double gy = chamberY + gridStep; gy < chamberY + chamberH; gy += gridStep)
                dc.DrawLine(gridPen, new WpfPoint(chamberX, gy), new WpfPoint(chamberX + chamberW, gy));

            // 5. Dual-layer neon plasma waves
            double liquidTopY = (chamberY + chamberH) - (_currentLevel * chamberH);
            double halfW = chamberW * 0.5;
            double chamberCx = chamberX + halfW;
            double baseAmp = Math.Max(3.2, chamberH * (0.032 + _energy * 0.042));
            double backAmp = Math.Max(2.6, chamberH * (0.024 + _energy * 0.032));

            // Back wave (deeper electric glow)
            WpfLinearGradientBrush backWaveBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(145, accentColor.R, accentColor.G, accentColor.B),
                WpfColor.FromArgb(175, bottomColor.R, bottomColor.G, bottomColor.B),
                new WpfPoint(0.5, 0.0),
                new WpfPoint(0.5, 1.0));
            backWaveBrush.Freeze();
            StreamGeometry backGeo = BuildChamberWave(chamberX, chamberW, chamberY + chamberH, liquidTopY - 3.5, backAmp, 1.5, -_wavePhase * 0.88 + 1.4, _sloshTilt * 0.72);
            dc.DrawGeometry(backWaveBrush, null, backGeo);

            // Front main plasma fluid
            WpfLinearGradientBrush frontWaveBrush = new WpfLinearGradientBrush();
            frontWaveBrush.StartPoint = new WpfPoint(0.5, 0.0);
            frontWaveBrush.EndPoint = new WpfPoint(0.5, 1.0);
            frontWaveBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(240, topColor.R, topColor.G, topColor.B), 0.0));
            frontWaveBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(238, bottomColor.R, bottomColor.G, bottomColor.B), 0.72));
            frontWaveBrush.GradientStops.Add(new GradientStop(WpfColor.FromArgb(250, (byte)(bottomColor.R * 0.45), (byte)(bottomColor.G * 0.45), (byte)(bottomColor.B * 0.65)), 1.0));
            frontWaveBrush.Freeze();
            StreamGeometry frontGeo = BuildChamberWave(chamberX, chamberW, chamberY + chamberH, liquidTopY, baseAmp, 1.85, _wavePhase, _sloshTilt);
            dc.DrawGeometry(frontWaveBrush, null, frontGeo);

            // Glowing electric meniscus crest
            if (_currentLevel > 0.02 && _currentLevel < 0.99)
            {
                StreamGeometry crestGeo = BuildChamberCrest(chamberX, chamberW, liquidTopY, baseAmp, 1.85, _wavePhase, _sloshTilt);
                WpfPen crestGlow = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(120, topColor.R, topColor.G, topColor.B)), 5.0);
                crestGlow.Freeze();
                dc.DrawGeometry(null, crestGlow, crestGeo);
                WpfPen crestCore = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(250, crestColor.R, crestColor.G, crestColor.B)), 1.8);
                crestCore.Freeze();
                dc.DrawGeometry(null, crestCore, crestGeo);
            }

            // Rising plasma micro-bubbles & sparks
            if (_currentLevel > 0.04)
            {
                for (int i = 0; i < _bubbles.Count; i++)
                {
                    LiquidBubble b = _bubbles[i];
                    if (b.Y > _currentLevel - 0.015) continue;
                    double bx = chamberCx + (b.X + Math.Sin(b.Phase) * b.WobbleAmp) * halfW;
                    double by = (chamberY + chamberH) - b.Y * chamberH;
                    double br = b.Radius * chamberW * 0.55;
                    byte alpha = (byte)Math.Min(235, (b.Alpha * (0.75 + _rechargeGlow * 0.6)) * 255);
                    WpfBrush bubBrush = new SolidColorBrush(WpfColor.FromArgb(alpha, crestColor.R, crestColor.G, crestColor.B));
                    bubBrush.Freeze();
                    dc.DrawRectangle(bubBrush, null, new WpfRect(bx - br, by - br, br * 2, br * 2));
                }
            }

            // Animated horizontal holo scanline sweeping down chamber
            double scanY = chamberY + _scanPhase * chamberH;
            WpfLinearGradientBrush scanBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(0, 255, 255, 255),
                WpfColor.FromArgb(46, crestColor.R, crestColor.G, crestColor.B),
                new WpfPoint(0.5, 0.0),
                new WpfPoint(0.5, 1.0));
            scanBrush.Freeze();
            dc.DrawRectangle(scanBrush, null, new WpfRect(chamberX, scanY - 12, chamberW, 12));

            // Calibration tick marks on left & right walls of chamber
            WpfPen tickPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(145, 226, 232, 240)), 1.1);
            tickPen.Freeze();
            for (int t = 1; t <= 9; t++)
            {
                double ty = chamberY + chamberH * (t / 10.0);
                double len = (t == 5) ? 9.5 : ((t % 2 == 0) ? 6.0 : 3.5);
                dc.DrawLine(tickPen, new WpfPoint(chamberX, ty), new WpfPoint(chamberX + len, ty));
                dc.DrawLine(tickPen, new WpfPoint(chamberX + chamberW - len, ty), new WpfPoint(chamberX + chamberW, ty));
            }

            // Center diagonal glass reflection sheen
            WpfLinearGradientBrush sheenBrush = new WpfLinearGradientBrush(
                WpfColor.FromArgb(48, 255, 255, 255),
                WpfColor.FromArgb(0, 255, 255, 255),
                new WpfPoint(0.0, 0.0),
                new WpfPoint(0.6, 0.65));
            sheenBrush.Freeze();
            dc.DrawRectangle(sheenBrush, null, new WpfRect(chamberX, chamberY, chamberW * 0.42, chamberH));

            // Subtle chromatic CRT horizontal micro-scanlines
            WpfPen crtPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(18, 0, 0, 0)), 1.0);
            crtPen.Freeze();
            for (double sy = chamberY + 3; sy < chamberY + chamberH; sy += 4.0)
                dc.DrawLine(crtPen, new WpfPoint(chamberX, sy), new WpfPoint(chamberX + chamberW, sy));

            dc.Pop(); // end chamber clip

            // Crisp chamber inner frame
            WpfPen chamberPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(160, 226, 232, 240)), 1.0);
            chamberPen.Freeze();
            dc.DrawGeometry(null, chamberPen, chamberGeo);

            // 6. Center percentage readout with cyberpunk RGB chromatic split
            string pctText = _hasInitialData
                ? (Math.Round(_targetLevel * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%")
                : "--";
            double mainFontSize = Math.Max(22, chamberW * 0.36);

            FormattedText pctCyan = new FormattedText(
                pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(165, 0, 240, 255)), dpi);
            FormattedText pctMag = new FormattedText(
                pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(165, 255, 42, 109)), dpi);
            FormattedText pctDark = new FormattedText(
                pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                new SolidColorBrush(WpfColor.FromArgb(195, 0, 0, 0)), dpi);
            FormattedText pctMain = new FormattedText(
                pctText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _mainTypeface, mainFontSize,
                WpfBrushes.White, dpi);

            double pctX = chamberCx - pctMain.Width * 0.5;
            double pctY = chamberY + chamberH * 0.5 - pctMain.Height * 0.52;
            dc.DrawText(pctDark, new WpfPoint(pctX, pctY + 2.0));
            dc.DrawText(pctCyan, new WpfPoint(pctX - 1.4, pctY));
            dc.DrawText(pctMag, new WpfPoint(pctX + 1.4, pctY));
            dc.DrawText(pctMain, new WpfPoint(pctX, pctY));

            // 7. Bottom segmented LED bar for SECONDARY bucket (always visible!)
            string secLabel = _activeLabel == "WK" ? "5H" : "WK";
            double barY = chamberY + chamberH + 7.5;
            double barH = 6.5;
            FormattedText secFt = new FormattedText(
                secLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _subTypeface,
                Math.Max(7.0, bodyW * 0.066),
                new SolidColorBrush(WpfColor.FromArgb(215, 203, 213, 225)), dpi);
            dc.DrawText(secFt, new WpfPoint(chamberX, barY - 1.5));

            double segStartX = chamberX + secFt.Width + 6.0;
            double segTotalW = (chamberX + chamberW) - segStartX;
            int segCount = 10;
            double segGap = 2.0;
            double segW = (segTotalW - segGap * (segCount - 1)) / segCount;
            double litCount = _secondaryCurrent * segCount;

            WpfColor secC, secT, secB, secA;
            GetCyberPalette(_secondaryCurrent, out secC, out secT, out secB, out secA);
            WpfBrush offBrush = new SolidColorBrush(WpfColor.FromArgb(55, 148, 163, 184));
            offBrush.Freeze();
            WpfBrush onBrush = new SolidColorBrush(WpfColor.FromArgb(240, secT.R, secT.G, secT.B));
            onBrush.Freeze();

            for (int s = 0; s < segCount; s++)
            {
                double sx = segStartX + s * (segW + segGap);
                WpfBrush b = (s < litCount - 0.15) ? onBrush : offBrush;
                dc.DrawRectangle(b, null, new WpfRect(sx, barY, segW, barH));
            }

            // 8. Corner neon tactical brackets (cyberpunk reticle framing, cleanly inside window bounds)
            WpfPen brkPen = new WpfPen(new SolidColorBrush(WpfColor.FromArgb(235, accentColor.R, accentColor.G, accentColor.B)), 1.8);
            brkPen.Freeze();
            double bLen = 10.0;
            // Top-right corner bracket
            dc.DrawLine(brkPen, new WpfPoint(bodyX + bodyW + 4.0, bodyY - 4.0), new WpfPoint(bodyX + bodyW - bLen, bodyY - 4.0));
            dc.DrawLine(brkPen, new WpfPoint(bodyX + bodyW + 4.0, bodyY - 4.0), new WpfPoint(bodyX + bodyW + 4.0, bodyY + bLen));
            // Bottom-left corner bracket
            dc.DrawLine(brkPen, new WpfPoint(bodyX - 4.0, bodyY + bodyH + 4.0), new WpfPoint(bodyX + bLen, bodyY + bodyH + 4.0));
            dc.DrawLine(brkPen, new WpfPoint(bodyX - 4.0, bodyY + bodyH + 4.0), new WpfPoint(bodyX - 4.0, bodyY + bodyH - bLen));

            // 9. Lock indicator badge if click-through enabled
            if (_isLocked)
            {
                WpfBrush lockBrush = new SolidColorBrush(WpfColor.FromRgb(252, 238, 10));
                lockBrush.Freeze();
                dc.DrawRectangle(lockBrush, null, new WpfRect(cx - 12, bodyY + bodyH + 1.5, 24, 3));
            }
        }

        private StreamGeometry BuildChamberWave(double x, double w, double bottomY, double baseY, double amp, double freq, double phase, double tilt)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                int steps = 32;
                double leftX = x - 2;
                double rightX = x + w + 2;
                double span = rightX - leftX;
                double halfW = w * 0.5;
                double midX = x + halfW;

                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double px = leftX + t * span;
                    double nx = (px - midX) / halfW;
                    double py = baseY + Math.Sin(nx * Math.PI * freq + phase) * amp
                                + Math.Cos(nx * Math.PI * 0.9 - phase * 0.7) * (amp * 0.28)
                                + nx * halfW * tilt;
                    if (i == 0)
                        ctx.BeginFigure(new WpfPoint(px, py), true, true);
                    else
                        ctx.LineTo(new WpfPoint(px, py), true, false);
                }
                ctx.LineTo(new WpfPoint(rightX, bottomY + 4), true, false);
                ctx.LineTo(new WpfPoint(leftX, bottomY + 4), true, false);
            }
            geo.Freeze();
            return geo;
        }

        private StreamGeometry BuildChamberCrest(double x, double w, double baseY, double amp, double freq, double phase, double tilt)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                int steps = 32;
                double leftX = x - 2;
                double rightX = x + w + 2;
                double span = rightX - leftX;
                double halfW = w * 0.5;
                double midX = x + halfW;

                for (int i = 0; i <= steps; i++)
                {
                    double t = (double)i / steps;
                    double px = leftX + t * span;
                    double nx = (px - midX) / halfW;
                    double py = baseY + Math.Sin(nx * Math.PI * freq + phase) * amp
                                + Math.Cos(nx * Math.PI * 0.9 - phase * 0.7) * (amp * 0.28)
                                + nx * halfW * tilt;
                    if (i == 0)
                        ctx.BeginFigure(new WpfPoint(px, py), false, false);
                    else
                        ctx.LineTo(new WpfPoint(px, py), true, false);
                }
            }
            geo.Freeze();
            return geo;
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

            Border card = new Border();
            card.Width = 252;
            card.CornerRadius = new CornerRadius(2, 10, 2, 10);
            card.Padding = new Thickness(14, 12, 14, 11);
            card.Background = new SolidColorBrush(WpfColor.FromArgb(242, 8, 12, 24));
            card.BorderBrush = new SolidColorBrush(WpfColor.FromArgb(205, 0, 240, 255));
            card.BorderThickness = new Thickness(1.2);
            DropShadowEffect shadow = new DropShadowEffect();
            shadow.BlurRadius = 18;
            shadow.ShadowDepth = 0;
            shadow.Opacity = 0.55;
            shadow.Color = WpfColor.FromRgb(0, 240, 255);
            card.Effect = shadow;
            card.Margin = new Thickness(14);

            StackPanel root = new StackPanel();

            // Header
            Grid hdr = new Grid();
            hdr.Margin = new Thickness(0, 0, 0, 8);
            _titleText = new TextBlock();
            _titleText.Text = "GEMINI // QUOTA HUD";
            _titleText.Foreground = new SolidColorBrush(WpfColor.FromRgb(0, 240, 255));
            _titleText.FontFamily = new WpfFontFamily("Consolas");
            _titleText.FontSize = 12;
            _titleText.FontWeight = FontWeights.Bold;
            hdr.Children.Add(_titleText);

            _statusText = new TextBlock();
            _statusText.Text = "SYNC...";
            _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(255, 42, 109));
            _statusText.FontFamily = new WpfFontFamily("Consolas");
            _statusText.FontSize = 9.8;
            _statusText.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            _statusText.VerticalAlignment = VerticalAlignment.Center;
            hdr.Children.Add(_statusText);
            root.Children.Add(hdr);

            // 5-hour section
            root.Children.Add(BuildRowHeader("5-Hour Limit", out _fiveLabel, out _fiveValue));
            _fiveBarTrack = BuildBar(out _fiveBarFill);
            root.Children.Add(_fiveBarTrack);
            _fiveReset = BuildSubText();
            _fiveReset.Margin = new Thickness(0, 2, 0, 8);
            root.Children.Add(_fiveReset);

            // Weekly section
            root.Children.Add(BuildRowHeader("Weekly Limit", out _weekLabel, out _weekValue));
            _weekBarTrack = BuildBar(out _weekBarFill);
            root.Children.Add(_weekBarTrack);
            _weekReset = BuildSubText();
            _weekReset.Margin = new Thickness(0, 2, 0, 8);
            root.Children.Add(_weekReset);

            // Divider
            Border div = new Border();
            div.Height = 1;
            div.Background = new SolidColorBrush(WpfColor.FromArgb(40, 255, 255, 255));
            div.Margin = new Thickness(0, 0, 0, 6);
            root.Children.Add(div);

            _footerText = new TextBlock();
            _footerText.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            _footerText.FontFamily = new WpfFontFamily("Segoe UI");
            _footerText.FontSize = 10;
            _footerText.Text = "Click: 5H/WK  •  Drag: Move  •  Right-click: Menu";
            root.Children.Add(_footerText);

            card.Child = root;
            Content = card;
        }

        private Grid BuildRowHeader(string label, out TextBlock lbl, out TextBlock val)
        {
            Grid g = new Grid();
            g.Margin = new Thickness(0, 0, 0, 3);
            lbl = new TextBlock();
            lbl.Text = label;
            lbl.Foreground = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
            lbl.FontFamily = new WpfFontFamily("Segoe UI");
            lbl.FontSize = 11.5;
            g.Children.Add(lbl);

            val = new TextBlock();
            val.Text = "--%";
            val.Foreground = WpfBrushes.White;
            val.FontFamily = new WpfFontFamily("Segoe UI");
            val.FontSize = 11.5;
            val.FontWeight = FontWeights.Bold;
            val.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            g.Children.Add(val);
            return g;
        }

        private Border BuildBar(out Border fill)
        {
            Border track = new Border();
            track.Height = 6;
            track.CornerRadius = new CornerRadius(3);
            track.Background = new SolidColorBrush(WpfColor.FromArgb(55, 255, 255, 255));
            track.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            track.ClipToBounds = true;

            fill = new Border();
            fill.Height = 6;
            fill.CornerRadius = new CornerRadius(3);
            fill.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            fill.Width = 0;
            fill.Background = new SolidColorBrush(WpfColor.FromRgb(56, 189, 248));
            track.Child = fill;
            return track;
        }

        private TextBlock BuildSubText()
        {
            TextBlock tb = new TextBlock();
            tb.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            tb.FontFamily = new WpfFontFamily("Segoe UI");
            tb.FontSize = 10;
            tb.Text = "Waiting for data...";
            return tb;
        }

        public void UpdateContent(QuotaSnapshot snap, string activeBucket, bool isRefreshing)
        {
            double barMaxW = 220.0;
            if (snap == null)
            {
                _statusText.Text = isRefreshing ? "Syncing..." : "No data";
                return;
            }

            if (isRefreshing)
            {
                _statusText.Text = "Syncing...";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(125, 211, 252));
            }
            else if (!snap.Success)
            {
                _statusText.Text = "Offline / Retry";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(253, 164, 175));
            }
            else
            {
                TimeSpan ago = DateTime.UtcNow - snap.FetchedAtUtc;
                if (ago.TotalSeconds < 10)
                    _statusText.Text = "Live • just now";
                else if (ago.TotalMinutes < 1)
                    _statusText.Text = "Live • " + ((int)ago.TotalSeconds) + "s ago";
                else
                    _statusText.Text = "Live • " + ((int)ago.TotalMinutes) + "m ago";
                _statusText.Foreground = new SolidColorBrush(WpfColor.FromRgb(110, 231, 183));
            }

            _fiveLabel.Text = activeBucket == "5h" ? "5-Hour Limit  ●" : "5-Hour Limit";
            _weekLabel.Text = activeBucket == "weekly" ? "Weekly Limit  ●" : "Weekly Limit";

            UpdateBucket(snap.FiveHour, _fiveValue, _fiveBarFill, _fiveReset, barMaxW);
            UpdateBucket(snap.Weekly, _weekValue, _weekBarFill, _weekReset, barMaxW);

            if (!snap.Success && !string.IsNullOrEmpty(snap.Error))
                _footerText.Text = snap.Error;
            else
                _footerText.Text = "Click: 5H/WK  •  Drag: Move  •  Double-click: Refresh";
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

            WpfColor c;
            if (b.RemainingFraction < 0.25) c = WpfColor.FromRgb(255, 42, 109);
            else if (b.RemainingFraction < 0.55) c = WpfColor.FromRgb(252, 238, 10);
            else if (b.RemainingFraction < 0.85) c = WpfColor.FromRgb(0, 240, 255);
            else c = WpfColor.FromRgb(0, 255, 179);
            fill.Background = new SolidColorBrush(c);

            if (b.ResetTimeUtc != DateTime.MinValue)
            {
                TimeSpan rem = b.ResetTimeUtc - DateTime.UtcNow;
                if (rem.TotalSeconds <= 0)
                    resetTb.Text = "Refreshing soon...";
                else
                    resetTb.Text = "Resets in " + FormatDuration(rem) + " (" + b.ResetTimeUtc.ToLocalTime().ToString("ddd HH:mm") + ")";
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
            Height = Math.Round(_config.Size * 1.32);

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
            Height = Math.Round(size * 1.32);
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
            _config.Save();
            SyncMenuCheckmarks();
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
            _config.Save();
            Show();
            _orb.TriggerRipple();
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
            double popW = 272;
            double popH = 196;
            Rect work = SystemParameters.WorkArea;

            double px = Left + (Width - popW) * 0.5;
            double py = Top - popH - 6;

            if (py < work.Top + 4)
                py = Top + Height + 6;
            if (px < work.Left + 4)
                px = work.Left + 4;
            if (px + popW > work.Right - 4)
                px = work.Right - popW - 4;

            _popup.Left = px;
            _popup.Top = py;
        }

        // Unified WinForms Context Menu (used for both right-click on widget and system tray icon)
        private System.Windows.Forms.ToolStripMenuItem _t5h, _tWk, _tTop, _tLock, _tStartup;
        private System.Windows.Forms.ToolStripMenuItem _tS108, _tS140, _tS180, _tO100, _tO85, _tO70, _tO55;

        private void BuildTrayIcon()
        {
            _trayMenu = new System.Windows.Forms.ContextMenuStrip();
            _trayMenu.AutoClose = true;
            _trayMenu.Opening += delegate
            {
                SyncMenuCheckmarks();
            };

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

            _tLock = new System.Windows.Forms.ToolStripMenuItem("Click-Through Lock (Ctrl+Alt+G)");
            _tLock.Click += delegate { Dispatcher.Invoke(new Action(ToggleClickThrough)); };
            _trayMenu.Items.Add(_tLock);

            System.Windows.Forms.ToolStripMenuItem tSize = new System.Windows.Forms.ToolStripMenuItem("Size");
            _tS108 = new System.Windows.Forms.ToolStripMenuItem("Small (108 x 143)");
            _tS108.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(108); })); };
            _tS140 = new System.Windows.Forms.ToolStripMenuItem("Medium (140 x 185)");
            _tS140.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(140); })); };
            _tS180 = new System.Windows.Forms.ToolStripMenuItem("Large (180 x 238)");
            _tS180.Click += delegate { Dispatcher.Invoke(new Action(delegate { SetSizePreset(180); })); };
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
            _trayIcon.Icon = CreateOrbTrayIcon(System.Drawing.Color.FromArgb(0, 240, 255));
            _trayIcon.Text = "Gemini Liquid Quota";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { Dispatcher.Invoke(new Action(ResetPosition)); };

            SyncMenuCheckmarks();
        }

        private void UpdateTrayIconColor()
        {
            if (_trayIcon == null || _lastSnapshot == null) return;
            double frac = _config.ActiveBucket == "weekly"
                ? _lastSnapshot.Weekly.RemainingFraction
                : _lastSnapshot.FiveHour.RemainingFraction;
            System.Drawing.Color col = frac < 0.25
                ? System.Drawing.Color.FromArgb(255, 42, 109)
                : (frac < 0.55
                    ? System.Drawing.Color.FromArgb(252, 238, 10)
                    : (frac < 0.85
                        ? System.Drawing.Color.FromArgb(0, 240, 255)
                        : System.Drawing.Color.FromArgb(0, 255, 179)));
            System.Drawing.Icon old = _trayIcon.Icon;
            _trayIcon.Icon = CreateOrbTrayIcon(col);
            if (old != null) old.Dispose();
        }

        private void UpdateTrayTooltip()
        {
            if (_trayIcon == null) return;
            string txt;
            if (_lastSnapshot != null && _lastSnapshot.Success)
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
            if (_tLock != null) _tLock.Checked = _config.ClickThrough;
            if (_tS108 != null) _tS108.Checked = _config.Size == 108;
            if (_tS140 != null) _tS140.Checked = _config.Size == 140;
            if (_tS180 != null) _tS180.Checked = _config.Size == 180;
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
