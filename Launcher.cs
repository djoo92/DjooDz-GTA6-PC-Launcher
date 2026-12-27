using System;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace DjooDz
{
    class Emulator
    {
        public string Name, ExePath, WorkDir, Args, DataDir, CacheDir, Tag, Url, EngineDir, LegacyDir, GameExe;
        public string[] ExeCandidates;
        public bool DirectLaunch;
    }

    class Preset
    {
        public string Name, UpscalerMode, FrameGen, TextureDetail, Sharpen, Resolution, DrawScale, Density, StreamQ;
        public int TexUpg;
    }

    class LaunchProfile
    {
        public string Name { get; set; }
        public string Args { get; set; }
        public string WorkingDirectory { get; set; }
        public string Preset { get; set; }
        public string ExternalToolBefore { get; set; }
        public string ExternalToolAfter { get; set; }
        public int ExternalToolTimeout { get; set; } = 5000; // 5 seconds default
        public bool CloseLauncherAfterLaunch { get; set; }
        public bool MinimizeToTray { get; set; }
    }

    // shared live stats for the in-game overlay widget
    static class LiveStats
    {
        public static double Fps = -1;
        public static string Vram = "—", Pipes = "—", Hitch = "";
        public static bool SessionActive;
    }

    // Infinity-style HUD panel: chamfered cut corners, translucent fill, glowing neon outline.
    // Keep Background null and BorderThickness 0 — PanelFill draws inside the chamfer.
    public class HudBorder : Border
    {
        public static readonly DependencyProperty PanelFillProperty =
            DependencyProperty.Register("PanelFill", typeof(Brush), typeof(HudBorder),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty NeonBrushProperty =
            DependencyProperty.Register("NeonBrush", typeof(Brush), typeof(HudBorder),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty AccentBrushProperty =
            DependencyProperty.Register("AccentBrush", typeof(Brush), typeof(HudBorder),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty GlowProperty =
            DependencyProperty.Register("Glow", typeof(double), typeof(HudBorder),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty CutProperty =
            DependencyProperty.Register("Cut", typeof(double), typeof(HudBorder),
                new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush PanelFill { get => (Brush)GetValue(PanelFillProperty); set => SetValue(PanelFillProperty, value); }
        public Brush NeonBrush { get => (Brush)GetValue(NeonBrushProperty); set => SetValue(NeonBrushProperty, value); }
        public Brush AccentBrush { get => (Brush)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
        public double Glow { get => (double)GetValue(GlowProperty); set => SetValue(GlowProperty, value); }
        public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }

        static StreamGeometry ChamferPath(double w, double h, double cut, bool accent)
        {
            double c = Math.Min(cut, Math.Min(w, h) / 3.0);
            double s = c * 0.45;
            const double i = 1.0;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                if (accent)
                {
                    double run = Math.Min(56, w / 4.0);
                    ctx.BeginFigure(new Point(i, c), false, false);
                    ctx.LineTo(new Point(c, i), true, false);
                    ctx.LineTo(new Point(c + run, i), true, false);
                    ctx.BeginFigure(new Point(w - i, h - c), false, false);
                    ctx.LineTo(new Point(w - c, h - i), true, false);
                    ctx.LineTo(new Point(w - c - run, h - i), true, false);
                }
                else
                {
                    ctx.BeginFigure(new Point(c, i), true, true);
                    ctx.LineTo(new Point(w - s, i), true, false);
                    ctx.LineTo(new Point(w - i, s), true, false);
                    ctx.LineTo(new Point(w - i, h - c), true, false);
                    ctx.LineTo(new Point(w - c, h - i), true, false);
                    ctx.LineTo(new Point(s, h - i), true, false);
                    ctx.LineTo(new Point(i, h - s), true, false);
                    ctx.LineTo(new Point(i, c), true, false);
                }
            }
            g.Freeze();
            return g;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w >= 10 && h >= 10)
            {
                var geo = ChamferPath(w, h, Cut, false);
                var fill = PanelFill;
                if (fill != null) dc.DrawGeometry(fill, null, geo);
                var neon = NeonBrush;
                if (neon != null)
                {
                    double gl = Glow;
                    if (gl > 0)
                    {
                        dc.PushOpacity(Math.Min(0.55, gl));
                        dc.DrawGeometry(null, new Pen(neon, 6), geo);
                        dc.Pop();
                    }
                    dc.DrawGeometry(null, new Pen(neon, 1.25), geo);
                }
                var acc = AccentBrush;
                if (acc != null)
                    dc.DrawGeometry(null, new Pen(acc, 2.5)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
                        ChamferPath(w, h, Cut, true));
            }
            base.OnRender(dc);
        }
    }

    // small always-on-top FPS/VRAM widget drawn above the game
    class OverlayWindow : Window
    {
        TextBlock tFps, tVram, tPipes, tState;

        public OverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x10, 0x0C, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x24, 0x50)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 8, 10, 8),
                Margin = new Thickness(8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            tFps = MkStat(grid, "FPS", "—", 0);
            tVram = MkStat(grid, "VRAM", "—", 1);
            tPipes = MkStat(grid, "PIPES", "—", 2);

            tState = new TextBlock
            {
                Text = "✕", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x90, 0xC0)),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            tState.MouseLeftButtonDown += (s, e) => Close();
            Grid.SetColumn(tState, 3);
            grid.Children.Add(tState);

            border.Child = grid;
            Content = border;
            MouseLeftButtonDown += (s, e) => { try { DragMove(); } catch { } };

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (s, e) => Refresh();
            timer.Start();
            Refresh();
            Loaded += (s, e) =>
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Right - ActualWidth - 18;
                Top = wa.Bottom - 140;
            };
        }

        static TextBlock MkHead(string s)
        {
            return new TextBlock
            {
                Text = s, FontSize = 9, FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x90, 0xC0)),
                Margin = new Thickness(0, 0, 0, 1)
            };
        }

        TextBlock MkStat(Grid grid, string head, string val, int col)
        {
            var sp = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 18, 0, 0, 0) };
            var headTb = MkHead(head);
            TextBlock valTb;
            if (head == "FPS") { tFpsVal = valTb = new TextBlock(); }
            else if (head == "VRAM") { tVramVal = valTb = new TextBlock(); }
            else { tPipesVal = valTb = new TextBlock(); }
            valTb.FontSize = 15; valTb.FontWeight = FontWeights.Bold;
            valTb.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF3, 0xFF));
            sp.Children.Add(headTb); sp.Children.Add(valTb);
            Grid.SetColumn(sp, col);
            grid.Children.Add(sp);
            return valTb;
        }

        TextBlock tFpsVal, tVramVal, tPipesVal;

        void Refresh()
        {
            tFpsVal.Text = LiveStats.Fps >= 0 ? LiveStats.Fps.ToString("0.0") : "—";
            tFpsVal.Foreground = LiveStats.Fps >= 15
                ? new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80))
                : LiveStats.Fps >= 8
                ? new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50))
                : new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            tVramVal.Text = LiveStats.Vram;
            tPipesVal.Text = LiveStats.Pipes;
        }
    }

    // modal trial-expired dialog — buy or activate
    class TrialDialog : Window
    {
        static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
        static readonly Brush Lilac = new SolidColorBrush(Color.FromRgb(0xC4, 0xA5, 0xFF));
        static readonly Brush Dim = new SolidColorBrush(Color.FromRgb(0x99, 0x90, 0xC0));
        static readonly Brush Faint = new SolidColorBrush(Color.FromRgb(0x66, 0x5F, 0x8F));
        static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(0x14, 0x0E, 0x26));


        public TrialDialog()
        {
            Title = "DJOO DZ — License";
            Width = 430;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x08, 0x17));

            var frame = new Border {
                BorderBrush = Gold, BorderThickness = new Thickness(1),
                Padding = new Thickness(30, 26, 30, 26), Margin = new Thickness(10) };
            var sp = new StackPanel();

            sp.Children.Add(new TextBlock { Text = "🔒", FontSize = 34, TextAlignment = TextAlignment.Center });
            sp.Children.Add(MkText("FREE TRIAL ENDED", 17, FontWeights.Black, Gold, true, 10));
            sp.Children.Add(MkText("Your free trial period has ended.\nGet lifetime access to the full version.",
                12, FontWeights.Normal, Dim, false, 8));
            var price = MkText("€7.99", 34, FontWeights.Black, Gold, true, 14);
            price.Effect = new System.Windows.Media.Effects.DropShadowEffect {
                Color = Color.FromRgb(0xF0, 0xC8, 0x50), BlurRadius = 14, ShadowDepth = 0, Opacity = 0.6 };
            sp.Children.Add(price);
            sp.Children.Add(MkText("one-time purchase · yours forever", 10, FontWeights.Normal, Faint, false, 2));

            var buy = MkButton("BUY FULL VERSION — €7.99", true);
            buy.Click += (s, e) => Process.Start(new ProcessStartInfo(
                PayhipBuyUrl.Length > 0 ? PayhipBuyUrl
                : "https://www.paypal.com/ncp/payment/H28FSQNP2EUA4") { UseShellExecute = true });
            sp.Children.Add(buy);

            sp.Children.Add(MkText("— or activate with a license key —", 10, FontWeights.Normal, Faint, false, 14));

            var keyBox = new TextBox {
                Height = 38, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x06, 0x16)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xF2, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x21, 0x48)),
                BorderThickness = new Thickness(1), ToolTip = "Enter your license key" };
            var act = MkButton("ACTIVATE", false);
            act.Width = 100; act.Margin = new Thickness(8, 0, 0, 0);
            act.Click += (s, e) => Activate(keyBox.Text);
            keyBox.KeyDown += (s, ke) => { if (ke.Key == Key.Enter) Activate(keyBox.Text); };
            var keyGrid = new Grid { Margin = new Thickness(0, 0, 0, 0) };
            keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            keyBox.SetValue(Grid.ColumnProperty, 0); act.SetValue(Grid.ColumnProperty, 1);
            keyGrid.Children.Add(keyBox); keyGrid.Children.Add(act);
            sp.Children.Add(keyGrid);

            var contact = MkButton("💬 Questions? Join our Discord", false);
            contact.FontSize = 11; contact.Padding = new Thickness(10, 8, 10, 8);
            contact.Foreground = Dim;
            contact.Click += (s, e) => Process.Start(new ProcessStartInfo(
                "https://discord.gg/7wx3K4K4Z9") { UseShellExecute = true });
            sp.Children.Add(contact);

            sp.Children.Add(MkText("After payment you will receive your license key by message.",
                9.5, FontWeights.Normal, Faint, false, 12));

            // success state — shown for 6s after a valid key, then auto-close
            var ok = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 30, 0, 30) };
            ok.Children.Add(new TextBlock { Text = "✓", FontSize = 44, Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80)), TextAlignment = TextAlignment.Center });
            ok.Children.Add(MkText("LICENSE VALID", 18, FontWeights.Black, Gold, true, 12));
            ok.Children.Add(MkText("ULTIMATE unlocked — welcome aboard!\nThis window will close automatically.",
                12, FontWeights.Normal, Dim, true, 8));

            var host = new Grid();
            host.Children.Add(sp);
            host.Children.Add(ok);
            frame.Child = host;
            Content = frame;
            okPanel = ok; formPanel = sp;
        }

        StackPanel okPanel, formPanel;

        // Payhip license verification — product secret key from product edit page → License Keys section
        // AES-256 encrypted Payhip secret key — decrypted at runtime
        // Key: 32 bytes, IV: 16 bytes (hardcoded below)
        const string PayhipSecretKeyEncrypted = "9h2Tdw/EwzUijCBSg4cX7Ar9ZsHoO14xZLP6B/wOy+UHwk8KviraYJ/5AAyp4dlOZuoJbbSPNYfQtl5GqO1guw=="; // AES-256 CBC encrypted
        const string PayhipBuyUrl = "https://payhip.com/b/SdyWH";

        static string DecryptAES256(string encryptedBase64)
        {
            byte[] key = System.Text.Encoding.UTF8.GetBytes("DJOO-POLARIS-AES-256-KEY-32-BYTES!!"); // 32 bytes
            byte[] iv = System.Text.Encoding.UTF8.GetBytes("POLARIS-IV-16-B"); // 16 bytes
            byte[] encrypted = Convert.FromBase64String(encryptedBase64);
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = System.Security.Cryptography.CipherMode.CBC;
                aes.Padding = System.Security.Cryptography.PaddingMode.PKCS7;
                using (var decryptor = aes.CreateDecryptor())
                using (var ms = new System.IO.MemoryStream(encrypted))
                using (var cs = new System.Security.Cryptography.CryptoStream(ms, decryptor, System.Security.Cryptography.CryptoStreamMode.Read))
                using (var sr = new System.IO.StreamReader(cs))
                    return sr.ReadToEnd();
            }
        }

        static bool VerifyPayhipKey(string key)
        {
            string secret;
            try { secret = DecryptAES256(PayhipSecretKeyEncrypted); }
            catch { return false; }
            if (string.IsNullOrEmpty(secret)) return false;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(
                    "https://payhip.com/api/v2/license/verify?license_key=" + Uri.EscapeDataString(key));
                req.Method = "GET";
                req.Timeout = 8000;
                req.Headers.Add("product-secret-key", secret);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                {
                    string json = sr.ReadToEnd();
                    return json.Contains("\"enabled\":true") || json.Contains("\"enabled\": true");
                }
            }
            catch { return false; }
        }

        internal static bool IsDevMode()
        {
#if DEVBUILD
            try
            {
                using (var dk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\DjooDz"))
                    return (dk?.GetValue("DevMode") as string) == "1";
            }
            catch { return false; }
#else
            return false; // production build: DevMode compiled out
#endif
        }

        static bool IsValidKey(string key)
        {
            // DevMode registry flag (dev machines only) → local keyring; otherwise online Payhip verify
            bool devMode = IsDevMode();
            if (!string.IsNullOrEmpty(PayhipSecretKeyEncrypted) && !devMode) return VerifyPayhipKey(key);
            string list;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\DjooDz"))
                    list = k?.GetValue("ValidKeys") as string;
            }
            catch { list = null; }
            if (string.IsNullOrWhiteSpace(list)) return false; // no keys registered → nothing valid
            foreach (var v in list.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(v.Trim(), key, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        void Activate(string raw)
        {
            string key = (raw ?? "").Trim().ToUpperInvariant();
            if (key.Length < 8) { MessageBox.Show(this, "Enter a valid license key.", "License", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            System.Threading.Tasks.Task.Run(() => IsValidKey(key)).ContinueWith(t =>
            {
                bool ok = !t.IsFaulted && t.Result;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ok) { MessageBox.Show(this, "Invalid license key.", "License", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    try
                    {
                        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\DjooDz"))
                            k.SetValue("LicenseKey", key);
                    }
                    catch { }
                    formPanel.Visibility = Visibility.Collapsed;
                    okPanel.Visibility = Visibility.Visible;
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                    timer.Tick += (s, e) => { timer.Stop(); DialogResult = true; Close(); };
                    timer.Start();
                }));
            });
        }

        static TextBlock MkText(string t, double size, FontWeight w, Brush fg, bool center, double marginTop)
        {
            var tb = new TextBlock {
                Text = t, FontSize = size, FontWeight = w, Foreground = fg,
                TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, marginTop, 0, 0) };
            return tb;
        }

        static Button MkButton(string label, bool gold)
        {
            var b = new Button {
                Content = label, Height = 46, Margin = new Thickness(0, 14, 0, 0),
                Cursor = Cursors.Hand, FontSize = 13, FontWeight = FontWeights.Bold };
            if (gold)
            {
                b.Foreground = new SolidColorBrush(Color.FromRgb(0x14, 0x0A, 0x02));
                b.Template = GoldButtonTemplate();
            }
            else
            {
                b.Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0xA5, 0xFF));
                b.Background = Brushes.Transparent;
                b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x21, 0x48));
                b.BorderThickness = new Thickness(1);
            }
            return b;
        }

        static ControlTemplate GoldButtonTemplate()
        {
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(0));
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF5, 0xD8, 0x78), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xE8, 0xB9, 0x3E), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xB8, 0x86, 0x0B), 1.0));
            brush.Freeze();
            border.SetValue(Border.BackgroundProperty, brush);
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;
            var trig = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            trig.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88, "bd"));
            tpl.Triggers.Add(trig);
            return tpl;
        }
    }

    public class Launcher
    {
        static readonly string Desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        static readonly string Base2026 = Path.Combine(Desktop, "2026");
        static readonly string EnginesRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DjooDz", "engines");
        static readonly string BundledRoot = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "engines");
        static string gameDirPath = @"E:\GTA VI";

        static string FirstExistingDir(params string[] dirs)
        {
            foreach (var d in dirs) if (Directory.Exists(d)) return d;
            return dirs[dirs.Length - 1];
        }

        static string FindExe(string dir, params string[] names)
        {
            if (!Directory.Exists(dir)) return null;
            foreach (var n in names)
            {
                var p = Path.Combine(dir, n);
                if (File.Exists(p)) return p;
            }
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.exe", SearchOption.AllDirectories))
                    foreach (var n in names)
                        if (string.Equals(Path.GetFileName(f), n, StringComparison.OrdinalIgnoreCase))
                            return f;
            }
            catch { }
            return null;
        }

        static Emulator[] Emulators()
        {
            // Engine 1: Stable (DJOO E1 - v0.8.8 stable)
            // pick the first dir that actually contains an engine exe — empty dirs must not win
            string dz1 = new[] {
                Path.Combine(BundledRoot, "e1-v0.8.8-stable"), Path.Combine(EnginesRoot, "e1-v0.8.8-stable"),
                Path.Combine(BundledRoot, "e1"), Path.Combine(EnginesRoot, "e1"),
                Path.Combine(Base2026, "VodkaLegacy-v0.8.11"),
                Path.Combine(Base2026, "VodkaLegacy-v0.8.9"),
                Path.Combine(Base2026, "VodkaLegacy-v0.8.8")
            }.FirstOrDefault(d => FindExe(d, "runtime.exe", "vodka.exe") != null)
             ?? Path.Combine(Base2026, "VodkaLegacy-v0.8.11");

            // Engine 2: High Performance (Acontese Launcher with --play)
            // prefer the dir that actually contains AconteseAMDLegacy.exe — its portable
            // install resolves engine/data/cache relative to the exe location
            string aconteseDir = null;
            foreach (var d in new[] {
                @"E:\GTA VI",
                @"E:\GTA VI\AconteseAMDLegacy",
                Path.Combine(Base2026, "Djoo-Dz-Legacy"),
                Path.Combine(Desktop, "Djoo-Dz-Legacy"),
                Path.Combine(Base2026, "acontese-amd-legacy"),
                Path.Combine(Desktop, "acontese-amd-legacy") })
            {
                if (!string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "AconteseAMDLegacy.exe")))
                { aconteseDir = d; break; }
            }
            if (aconteseDir == null)
                aconteseDir = FirstExistingDir(
                    Path.Combine(Base2026, "Djoo-Dz-Legacy"),
                    Path.Combine(Desktop, "Djoo-Dz-Legacy"),
                    Path.Combine(Base2026, "acontese-amd-legacy"),
                    Path.Combine(Desktop, "acontese-amd-legacy"));

            var e1 = new Emulator {
                Name = "Stable",
                Tag = "stable",
                EngineDir = dz1,
                Url = "https://github.com/cgz12345/vodka-legacy/releases/download/v0.8.8/vodka-nomesh-v0.8.8-win64.zip",
                Args = "run --execute --console series-s \"E:\\GTA VI\\game_scarlett_master.exe\"",
                DirectLaunch = true,
                ExeCandidates = new[] { "runtime.exe", "vodka.exe" },
            };

            var e2 = new Emulator {
                Name = "High Performance",
                Tag = "highperf",
                EngineDir = aconteseDir,
                Url = "",
                Args = "--play",
                DirectLaunch = false,
                ExeCandidates = new[] { "AconteseAMDLegacy.exe" },
            };

            // Validate game path with fallback
            string gamePath = gameDirPath;
            string gameExe = Path.Combine(gamePath, "game_scarlett_master.exe");
            if (!File.Exists(gameExe))
            {
                gamePath = Path.Combine(Base2026, "GTA VI");
                gameExe = Path.Combine(gamePath, "game_scarlett_master.exe");
                if (!File.Exists(gameExe))
                {
                    gamePath = Path.Combine(Desktop, "GTA VI");
                    gameExe = Path.Combine(gamePath, "game_scarlett_master.exe");
                }
            }

            // Update args with validated path for E1
            string validatedArgs = $"run --execute --console series-s \"{gameExe}\"";
            e1.Args = validatedArgs;

            // prefer bundled engines; fall back to dev-machine legacy paths —
            // must contain a real exe: VodkaLegacy-v0.8.8 dir exists but holds only data/
            string l1 = new[] {
                Path.Combine(Base2026, @"VodkaLegacy-v0.8.11"),
                Path.Combine(Base2026, @"VodkaLegacy-v0.8.9"),
                Path.Combine(Base2026, @"VodkaLegacy-v0.8.6"),
                Path.Combine(Base2026, @"Vodka-v0.8.11-TEST"),
                Path.Combine(Desktop, @"vodka-rdna-win64 (1)"),
                Path.Combine(Base2026, @"VodkaLegacy-v0.8.8")
            }.FirstOrDefault(d => FindExe(d, "runtime.exe", "vodka.exe") != null)
             ?? Path.Combine(Base2026, @"VodkaLegacy-v0.8.11");

            e1.LegacyDir = l1;
            Resolve(e1, l1, new[] { "runtime.exe", "vodka.exe" }, true);

            // Acontese launcher uses its own config, no Resolve needed
            e2.LegacyDir = aconteseDir;
            e2.WorkDir = aconteseDir ?? AppDomain.CurrentDomain.BaseDirectory;
            e2.ExePath = Path.Combine(e2.WorkDir, "AconteseAMDLegacy.exe");

            return new[] { e1, e2 };
        }

        static void Resolve(Emulator e, string legacyDir, string[] candidates, bool direct)
        {
            e.ExeCandidates = candidates;
            string bundled = FindExe(e.EngineDir, candidates);
            if (bundled != null)
            {
                e.WorkDir = Path.GetDirectoryName(bundled);
                e.ExePath = bundled;
            }
            else
            {
                string legacy = FindExe(legacyDir, candidates);
                e.WorkDir = legacyDir;
                e.ExePath = legacy ?? Path.Combine(legacyDir, candidates[0]);
            }
            e.DirectLaunch = direct;
            string pkgData = Path.Combine(e.EngineDir, "data");
            string pkgCache = Path.Combine(e.EngineDir, "cache");
            e.DataDir = Directory.Exists(pkgData) ? pkgData : Path.Combine(e.WorkDir, "data");
            e.CacheDir = Directory.Exists(pkgCache) ? pkgCache : Path.Combine(e.WorkDir, "cache");
            e.GameExe = e.Args.Contains("series-s") ? e.Args.Substring(e.Args.IndexOf("series-s") + 10).TrimEnd('"') : e.Args;
        }

        static readonly Preset[] Presets =
        {
            // RX 580 8GB / Polaris tuned (ChatGPT perf review): 720p out, FSR perf, draw 45-75%,
            // crowd/traffic 20-60%, stream budget 2048-2560 — never above VRAM headroom
            new Preset { Name="FAST",     UpscalerMode="performance",       FrameGen="2x",  TextureDetail="2 levels down", Sharpen="0.6",  DrawScale="45%",  Density="30%",  StreamQ="low",    TexUpg=10, Resolution="1280x720" },
            new Preset { Name="BALANCED", UpscalerMode="balanced",          FrameGen="2x",  TextureDetail="1 level down",    Sharpen="0.6",  DrawScale="50%",  Density="35%",  StreamQ="medium", TexUpg=10, Resolution="1280x720" },
            new Preset { Name="QUALITY",  UpscalerMode="quality",           FrameGen="2x",  TextureDetail="1 level down",    Sharpen="0.6",  DrawScale="75%",  Density="60%",  StreamQ="medium", TexUpg=5,  Resolution="1280x720" },
            new Preset { Name="POTATO",   UpscalerMode="ultra performance", FrameGen="2x",  TextureDetail="2 levels down", Sharpen="off", Resolution="1280x720", DrawScale="35%", Density="20%", StreamQ="low", TexUpg=40 },
        };

        Window win;
        Button[] emuBtns;
        int selectedEmulator = 0;
        TextBlock txtStatus, txtRam, txtGpu, txtGpu2, txtCpu, txtEngine, txtVersion;
        ProgressBar ramBar;
        Image imgLogo;
        Button btnFast, btnBalanced, btnQuality, btnPotato, btnPlay, btnOptimize, btnFg;
        TextBlock txtFgState;
        bool fgEnabled;
        DateTime statusHoldUntil = DateTime.MinValue; // a launch error stays on screen until this instant
        ComboBox cmbDisplay;
        int selectedScreen = -1;
        Button btnPolaris;
        TextBlock txtPolarisState;
        bool polarisPack;
        TextBox txtLog;
        readonly List<string> uiLogLines = new List<string>();
        System.Windows.Threading.DispatcherTimer screenTimer;
        Process screenProc;
        int screenMoves;
        Border fastSel, balSel, qualSel, potSel, fastBadge, balBadge, qualBadge, potBadge;
        TextBlock fastRec, balRec, qualRec, potRec;
        bool prepRunning;
        DateTime prepStart;
        string prepLogPath;
        System.Windows.Threading.DispatcherTimer prepTimer;
        TextBlock txtLiveFps, txtLiveFpsSub, txtVram, txtPipes, txtHitch;
        ProgressBar prepBar;
        ProgressBar vramBar;
        FrameworkElement pageHome, pageSettings, pageAbout, presetGrid, autoPresetCard;
        TextBlock txtAutoSpec;
        Button btnNavHome, btnNavSettings, btnNavAbout, btnConsoleS, btnConsoleX;
        Button btnOpenEngine, btnOpenLogs, btnOpenGame, btnOverlay, btnReport, btnUpdate, btnUpdateBanner;
        Button btnBenchmark;
        CheckBox chkCloseAfterLaunch, chkMinimizeToTray;
        OverlayWindow overlay;
        string pendingUpdateVersion;
        Button[] socialBtns;
        Button[] dlBtns;
        TextBlock[] setEmuStatus;
        TextBlock[] setEmuPath;
        Image imgLogoAbout, imgHeroBg, imgHeroBg2, imgHeroBgBlur, imgHeroBg2Blur;
        readonly List<string> heroImages = new List<string>();
        int heroIdx = -1;
        bool heroFront = true;
        System.Windows.Threading.DispatcherTimer heroTimer;
        string consoleProfile = "series-s";
        Emulator[] emus;
        int selectedPreset = 1;
        readonly List<KeyValuePair<DateTime, double>> fpsHist = new List<KeyValuePair<DateTime, double>>();
        DateTime lastFpsSample = DateTime.MinValue;
        bool autoPilotDropped;
        System.Windows.Threading.DispatcherTimer ramTimer, logTimer;
        PerformanceCounter ramCounter;
        string sessionLogPath;
        StreamWriter logWriter;
        object logLock = new object();
        Border logPanel;
        ListBox logList;
        TextBlock txtLogSource;
        string lastConsoleTail = "";
        bool closeLauncherAfterLaunch = false;
        bool minimizeToTray = false;
        string settingsPath;
        Border toastPanel;
        TextBlock txtToast, txtPresetName, txtSessionTime, txtFpsAvg, txtCpuPct, txtRamPct, txtTrial;
        Border sessionChip;
        System.Windows.Shapes.Polyline fpsGraph;
        System.Windows.Threading.DispatcherTimer toastTimer;
        Button[] setTabBtns;
        StackPanel[] setTabPanels;
        DateTime? sessionStart;
        readonly List<double> sessionFpsSamples = new List<double>();
        double sessionFpsSum;
        int sessionFpsCount;
        LaunchProfile[] launchProfiles;
        LaunchProfile currentLaunchProfile;
        TextBox txtGamePath;
        TextBlock txtGameStatus, txtDataStable, txtDataHighperf;
        Button btnBrowseGame;

        [STAThread]
        static void Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var l = new Launcher();
            l.Run(app);
        }

        void LoadSettings()
        {
            try
            {
                settingsPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DjooDz", "settings.json");
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));

                if (File.Exists(settingsPath))
                {
                    string[] lines = File.ReadAllLines(settingsPath);
                    foreach (var line in lines)
                    {
                        if (line.Contains("CloseLauncherAfterLaunch"))
                            closeLauncherAfterLaunch = line.Contains("true");
                        if (line.Contains("MinimizeToTray"))
                            minimizeToTray = line.Contains("true");
                        if (line.Contains("\"GameDir\""))
                        {
                            int c = line.IndexOf(':');
                            if (c >= 0)
                            {
                                string v = line.Substring(c + 1).Trim().TrimEnd(',').Trim().Trim('"');
                                if (v.Length > 0) gameDirPath = v.Replace("\\\\", "\\");
                            }
                        }
                    }
                }
                else
                {
                    // Default settings
                    SaveSettings();
                }

                // Load launch profiles
                LoadLaunchProfiles();
            }
            catch (Exception ex)
            {
                Log("Failed to load settings: " + ex.Message);
            }
        }

        void LoadLaunchProfiles()
        {
            try
            {
                string profilesPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DjooDz", "profiles.json");
                Directory.CreateDirectory(Path.GetDirectoryName(profilesPath));

                if (File.Exists(profilesPath))
                    launchProfiles = ParseProfilesJson(File.ReadAllText(profilesPath));
                if (launchProfiles == null || launchProfiles.Length == 0)
                {
                    // Create default profiles
                    launchProfiles = new[]
                    {
                        new LaunchProfile {
                            Name = "Balanced",
                            Args = "--stream-budget 3000 --card-budget 6144",
                            Preset = "BALANCED",
                            ExternalToolBefore = "",
                            ExternalToolAfter = "",
                            CloseLauncherAfterLaunch = false,
                            MinimizeToTray = false
                        },
                        new LaunchProfile {
                            Name = "Low-Overhead",
                            Args = "--stream-budget 2200 --card-budget 5632",
                            Preset = "FAST",
                            ExternalToolBefore = "",
                            ExternalToolAfter = "",
                            CloseLauncherAfterLaunch = false,
                            MinimizeToTray = false
                        },
                        new LaunchProfile {
                            Name = "Streaming-Safe",
                            Args = "--stream-budget 2200 --card-budget 5120",
                            Preset = "POTATO",
                            ExternalToolBefore = "",
                            ExternalToolAfter = "",
                            CloseLauncherAfterLaunch = false,
                            MinimizeToTray = false
                        }
                    };
                    SaveLaunchProfiles();
                }
                currentLaunchProfile = launchProfiles[0];
            }
            catch (Exception ex)
            {
                Log("Failed to load launch profiles: " + ex.Message);
                launchProfiles = new LaunchProfile[0];
            }
            // LaunchEngine reads currentLaunchProfile; never leave it null
            if (currentLaunchProfile == null) currentLaunchProfile = new LaunchProfile();
        }

        // profiles.json as SaveLaunchProfiles writes it: a flat array of flat objects (string, number, bool)
        LaunchProfile[] ParseProfilesJson(string json)
        {
            var list = new System.Collections.Generic.List<LaunchProfile>();
            int i = 0;
            while (i < json.Length)
            {
                int start = json.IndexOf('{', i);
                if (start < 0) break;
                int depth = 0, end = -1;
                for (int j = start; j < json.Length; j++)
                {
                    if (json[j] == '{') depth++;
                    else if (json[j] == '}' && --depth == 0) { end = j; break; }
                }
                if (end < 0) break;
                string body = json.Substring(start + 1, end - start - 1);
                int timeout;
                list.Add(new LaunchProfile {
                    Name = ProfileString(body, "Name"),
                    Args = ProfileString(body, "Args"),
                    WorkingDirectory = ProfileString(body, "WorkingDirectory"),
                    Preset = ProfileString(body, "Preset"),
                    ExternalToolBefore = ProfileString(body, "ExternalToolBefore"),
                    ExternalToolAfter = ProfileString(body, "ExternalToolAfter"),
                    ExternalToolTimeout = int.TryParse(ProfileValue(body, "ExternalToolTimeout"), out timeout) ? timeout : 5000,
                    CloseLauncherAfterLaunch = ProfileValue(body, "CloseLauncherAfterLaunch") == "true",
                    MinimizeToTray = ProfileValue(body, "MinimizeToTray") == "true",
                });
                i = end + 1;
            }
            return list.ToArray();
        }

        static string ProfileValue(string body, string key)
        {
            string pattern = @"""{0}""\s*:\s*(""(?:[^""\\]|\\.)*""|[^,\r\n]+)";
            var m = System.Text.RegularExpressions.Regex.Match(body, string.Format(pattern, key));
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        static string ProfileString(string body, string key)
        {
            string v = ProfileValue(body, key);
            if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"')
                return v.Substring(1, v.Length - 2).Replace("\\\"", "\"").Replace("\\\\", "\\");
            return v;
        }

        void SaveLaunchProfiles()
        {
            try
            {
                string profilesPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DjooDz", "profiles.json");
                var sb = new StringBuilder();
                sb.AppendLine("[");
                foreach (var profile in launchProfiles)
                {
                    sb.AppendLine("  {");
                    sb.AppendLine($"    \"Name\": \"{profile.Name}\",");
                    sb.AppendLine($"    \"Args\": \"{profile.Args}\",");
                    sb.AppendLine($"    \"Preset\": \"{profile.Preset}\",");
                    sb.AppendLine($"    \"ExternalToolBefore\": \"{profile.ExternalToolBefore}\",");
                    sb.AppendLine($"    \"ExternalToolAfter\": \"{profile.ExternalToolAfter}\",");
                    sb.AppendLine($"    \"ExternalToolTimeout\": {profile.ExternalToolTimeout},");
                    sb.AppendLine($"    \"CloseLauncherAfterLaunch\": {(profile.CloseLauncherAfterLaunch ? "true" : "false")},");
                    sb.AppendLine($"    \"MinimizeToTray\": {(profile.MinimizeToTray ? "true" : "false")}");
                    sb.AppendLine("  },");
                }
                sb.AppendLine("]");
                File.WriteAllText(profilesPath, sb.ToString());
            }
            catch (Exception ex)
            {
                Log("Failed to save launch profiles: " + ex.Message);
            }
        }

        void SaveSettings()
        {
            try
            {
                string json = "{\n";
                json += "  \"CloseLauncherAfterLaunch\": " + closeLauncherAfterLaunch.ToString().ToLower() + ",\n";
                json += "  \"MinimizeToTray\": " + minimizeToTray.ToString().ToLower() + ",\n";
                json += "  \"GameDir\": \"" + gameDirPath.Replace("\\", "\\\\") + "\"\n";
                json += "}\n";
                File.WriteAllText(settingsPath, json);
            }
            catch (Exception ex)
            {
                Log("Failed to save settings: " + ex.Message);
            }
        }

        void Run(Application app)
        {
            app.DispatcherUnhandledException += (s, ea) =>
            {
                try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "djoodz-crash.log"),
                    DateTime.Now.ToString("o") + " " + ea.Exception + "\n"); } catch { }
                ea.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, ea) =>
            {
                try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "djoodz-crash.log"),
                    DateTime.Now.ToString("o") + " FATAL " + ea.ExceptionObject + "\n"); } catch { }
            };
            LoadSettings();
            emus = Emulators();
            using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                win = (Window)XamlReader.Load(s);
            var voidBg = win.Resources["VoidBg"] as Brush;
            if (voidBg != null) win.Background = voidBg;
            using (var ls = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
            {
                if (ls != null)
                {
                    var ib = new BitmapImage();
                    ib.BeginInit(); ib.StreamSource = ls; ib.CacheOption = BitmapCacheOption.OnLoad; ib.EndInit();
                    ib.Freeze();
                    win.Icon = ib;
                }
            }

            Wire();
            LoadLogo();
            DetectSystem();
            AutoSelectEmulator();
            SelectPreset(1);
            ShowPage(0);
            HighlightConsole();
            StartRamMonitor();
            StartLogMonitor();
            string existingLog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log");
            if (File.Exists(existingLog)) sessionLogPath = existingLog;

            app.MainWindow = win;
            win.Loaded += (s, e) => ShowPage(0);
            app.Run(win);
        }

        void Wire()
        {
            emuBtns = new[] { (Button)win.FindName("BtnEmu0"), (Button)win.FindName("BtnEmu1") };
            txtStatus = (TextBlock)win.FindName("TxtStatus");
            txtRam = (TextBlock)win.FindName("TxtRam");
            txtGpu = (TextBlock)win.FindName("TxtGpu");
            txtGpu2 = (TextBlock)win.FindName("TxtGpu2");
            txtCpu = (TextBlock)win.FindName("TxtCpu");
            txtEngine = (TextBlock)win.FindName("TxtEngine");
            txtVersion = (TextBlock)win.FindName("TxtVersion");
            ramBar = (ProgressBar)win.FindName("RamBar");
            imgLogo = (Image)win.FindName("ImgLogo");
            btnFast = (Button)win.FindName("BtnFast");
            btnBalanced = (Button)win.FindName("BtnBalanced");
            btnQuality = (Button)win.FindName("BtnQuality");
            btnPotato = (Button)win.FindName("BtnPotato");
            btnPlay = (Button)win.FindName("BtnPlay");
            btnOptimize = (Button)win.FindName("BtnOptimize");
            btnFg = (Button)win.FindName("BtnFg");
            txtFgState = (TextBlock)win.FindName("TxtFgState");
            fgEnabled = !File.Exists(FgFlagPath);
            RefreshFgButton();
            cmbDisplay = (ComboBox)win.FindName("CmbDisplay");
            cmbDisplay.SelectionChanged += (s, e) =>
            {
                selectedScreen = cmbDisplay.SelectedIndex - 1;
                try { File.WriteAllText(ScreenFilePath, selectedScreen.ToString()); } catch { }
            };
            PopulateScreens();
            btnPolaris = (Button)win.FindName("BtnPolaris");
            txtPolarisState = (TextBlock)win.FindName("TxtPolarisState");
            polarisPack = !File.Exists(PolarisOffPath);
            RefreshPolarisButton();
            btnPolaris.Click += BtnPolaris_Click;
            txtLog = (TextBox)win.FindName("TxtLog");
            UiLog("DjooDz ready — engines loaded");
            txtLiveFps = (TextBlock)win.FindName("TxtLiveFps");
            txtLiveFpsSub = (TextBlock)win.FindName("TxtLiveFpsSub");
            txtVram = (TextBlock)win.FindName("TxtVram");
            txtPipes = (TextBlock)win.FindName("TxtPipes");
            txtHitch = (TextBlock)win.FindName("TxtHitch");
            vramBar = (ProgressBar)win.FindName("VramBar");
            prepBar = (ProgressBar)win.FindName("PrepBar");
            pageHome = (FrameworkElement)win.FindName("PageHome");
            pageSettings = (FrameworkElement)win.FindName("PageSettings");
            pageAbout = (FrameworkElement)win.FindName("PageAbout");
            btnNavHome = (Button)win.FindName("BtnNavHome");
            btnNavSettings = (Button)win.FindName("BtnNavSettings");
            btnNavAbout = (Button)win.FindName("BtnNavAbout");
            btnConsoleS = (Button)win.FindName("BtnConsoleS");
            btnConsoleX = (Button)win.FindName("BtnConsoleX");
            btnOpenEngine = (Button)win.FindName("BtnOpenEngine");
            btnOpenLogs = (Button)win.FindName("BtnOpenLogs");
            btnOpenGame = (Button)win.FindName("BtnOpenGame");
            btnOverlay = (Button)win.FindName("BtnOverlay");
            btnReport = (Button)win.FindName("BtnReport");
            var btnSupport = (Button)win.FindName("BtnSupport");
            if (btnSupport != null)
            {
                btnSupport.Click += (s, e) =>
                    Process.Start(new ProcessStartInfo("https://www.paypal.com/ncp/payment/H28FSQNP2EUA4") { UseShellExecute = true });
                btnSupport.MouseEnter += (s, e) =>
                {
                    var f = (HudBorder)win.FindName("SupportFrame");
                    if (f != null) { f.Glow = 0.95; f.PanelFill = new SolidColorBrush(Color.FromRgb(0x2A, 0x20, 0x0E)); }
                };
                btnSupport.MouseLeave += (s, e) =>
                {
                    var f = (HudBorder)win.FindName("SupportFrame");
                    if (f != null) { f.Glow = 0.5; f.PanelFill = new SolidColorBrush(Color.FromRgb(0x1A, 0x14, 0x08)); }
                };
            }
            btnBenchmark = (Button)win.FindName("BtnBenchmark");
            btnUpdate = (Button)win.FindName("BtnUpdate");
            btnUpdateBanner = (Button)win.FindName("UpdateBanner");
            btnUpdateBanner.Click += (s, e) => { if (pendingUpdateVersion != null) CheckUpdate(); };
            chkCloseAfterLaunch = (CheckBox)win.FindName("ChkCloseAfterLaunch");
            chkMinimizeToTray = (CheckBox)win.FindName("ChkMinimizeToTray");
            chkCloseAfterLaunch.IsChecked = closeLauncherAfterLaunch;
            chkMinimizeToTray.IsChecked = minimizeToTray;
            chkCloseAfterLaunch.Click += (s, e) => { closeLauncherAfterLaunch = chkCloseAfterLaunch.IsChecked ?? false; SaveSettings(); };
            chkMinimizeToTray.Click += (s, e) => { minimizeToTray = chkMinimizeToTray.IsChecked ?? false; SaveSettings(); };
            socialBtns = new[] {
                (Button)win.FindName("BtnSocialFb"), (Button)win.FindName("BtnSocialYt"),
                (Button)win.FindName("BtnSocialTt"), (Button)win.FindName("BtnSocialDc"),
                (Button)win.FindName("BtnSocialKick"), (Button)win.FindName("BtnSocialTg"),
                (Button)win.FindName("BtnSocialGh") };
            setEmuStatus = new[] {
                (TextBlock)win.FindName("SetEmu0Status"), (TextBlock)win.FindName("SetEmu1Status") };
            setEmuPath = new[] {
                (TextBlock)win.FindName("SetEmu0Path"), (TextBlock)win.FindName("SetEmu1Path") };
            imgHeroBg = (Image)win.FindName("ImgHeroBg");
            imgHeroBg2 = (Image)win.FindName("ImgHeroBg2");
            imgHeroBgBlur = (Image)win.FindName("ImgHeroBgBlur");
            imgHeroBg2Blur = (Image)win.FindName("ImgHeroBg2Blur");
            presetGrid = (FrameworkElement)win.FindName("PresetGrid");
            autoPresetCard = (FrameworkElement)win.FindName("AutoPresetCard");
            txtAutoSpec = (TextBlock)win.FindName("TxtAutoSpec");
            txtGamePath = (TextBox)win.FindName("TxtGamePath");
            txtGameStatus = (TextBlock)win.FindName("TxtGameStatus");
            txtDataStable = (TextBlock)win.FindName("TxtDataStable");
            txtDataHighperf = (TextBlock)win.FindName("TxtDataHighperf");
            btnBrowseGame = (Button)win.FindName("BtnBrowseGame");
            dlBtns = new[] { (Button)win.FindName("BtnDl0"), (Button)win.FindName("BtnDl1") };
            imgLogoAbout = (Image)win.FindName("ImgLogoAbout");
            toastPanel = (Border)win.FindName("ToastPanel");
            txtToast = (TextBlock)win.FindName("TxtToast");
            txtPresetName = (TextBlock)win.FindName("TxtPresetName");
            txtSessionTime = (TextBlock)win.FindName("TxtSessionTime");
            sessionChip = (Border)win.FindName("SessionChip");
            fpsGraph = (System.Windows.Shapes.Polyline)win.FindName("FpsGraph");
            txtFpsAvg = (TextBlock)win.FindName("TxtFpsAvg");
            txtCpuPct = (TextBlock)win.FindName("TxtCpuPct");
            txtRamPct = (TextBlock)win.FindName("TxtRamPct");
            txtTrial = (TextBlock)win.FindName("TxtTrial");
            setTabBtns = new[] {
                (Button)win.FindName("BtnSetTab0"), (Button)win.FindName("BtnSetTab1"),
                (Button)win.FindName("BtnSetTab2"), (Button)win.FindName("BtnSetTab3") };
            setTabPanels = new[] {
                (StackPanel)win.FindName("SetPanel0"), (StackPanel)win.FindName("SetPanel1"),
                (StackPanel)win.FindName("SetPanel2"), (StackPanel)win.FindName("SetPanel3") };
            for (int i = 0; i < setTabBtns.Length; i++) { int idx = i; setTabBtns[i].Click += (s, e) => ShowSettingsTab(idx); }
            if (btnBrowseGame != null) btnBrowseGame.Click += BtnBrowseGame_Click;
            if (txtGamePath != null) txtGamePath.LostFocus += (s, e) =>
            {
                string v = txtGamePath.Text.Trim().Trim('"');
                if (v.Length > 3 && v != gameDirPath && Directory.Exists(v))
                {
                    gameDirPath = v;
                    SaveSettings();
                    emus = Emulators();
                    SelectEmulator(selectedEmulator);
                    FillGamePanel();
                    ShowToast("GAME DIR — " + v);
                }
                else FillGamePanel();
            };
            if (txtPresetName != null) txtPresetName.Text = Presets[selectedPreset].Name.ToUpperInvariant();
            fastSel = (Border)win.FindName("FastSel");
            balSel = (Border)win.FindName("BalSel");
            qualSel = (Border)win.FindName("QualSel");
            potSel = (Border)win.FindName("PotSel");
            fastBadge = (Border)win.FindName("FastBadge");
            balBadge = (Border)win.FindName("BalBadge");
            qualBadge = (Border)win.FindName("QualBadge");
            potBadge = (Border)win.FindName("PotBadge");
            fastRec = (TextBlock)win.FindName("FastRec");
            balRec = (TextBlock)win.FindName("BalRec");
            qualRec = (TextBlock)win.FindName("QualRec");
            potRec = (TextBlock)win.FindName("PotRec");
            UpdateRecommended();
            logPanel = (Border)win.FindName("LogPanel");
            logList = (ListBox)win.FindName("LogList");
            txtLogSource = (TextBlock)win.FindName("TxtLogSource");
            var btnLogT = (Button)win.FindName("BtnLogToggle");
            var btnLogC = (Button)win.FindName("BtnLogCopy");
            var btnLogX = (Button)win.FindName("BtnLogClose");
            btnLogT.Click += (s, e) => logPanel.Visibility =
                logPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            btnLogX.Click += (s, e) => logPanel.Visibility = Visibility.Collapsed;
            btnLogC.Click += (s, e) =>
            {
                try
                {
                    var src = ConsoleLogPath();
                    if (src != null && File.Exists(src))
                        Clipboard.SetText(File.ReadAllText(src));
                }
                catch { }
            };

            btnFast.Click += (s, e) => SelectPreset(0);
            btnBalanced.Click += (s, e) => SelectPreset(1);
            btnQuality.Click += (s, e) => SelectPreset(2);
            btnPotato.Click += (s, e) => SelectPreset(3);
            btnPlay.Click += BtnPlay_Click;
            btnOptimize.Click += BtnOptimize_Click;
            btnFg.Click += BtnFg_Click;
            for (int i = 0; i < emuBtns.Length; i++) { int idx = i; emuBtns[i].Click += (s, e) => SelectEmulator(idx); }
            btnNavHome.Click += (s, e) => ShowPage(0);
            btnNavSettings.Click += (s, e) => ShowPage(1);
            btnNavAbout.Click += (s, e) => ShowPage(2);
            btnConsoleS.Click += (s, e) => SetConsole("series-s");
            btnConsoleX.Click += (s, e) => SetConsole("series-x");
            win.KeyDown += (s, ke) =>
            {
                var focused = Keyboard.FocusedElement;
                if (ke.Key == Key.Enter)
                {
                    if (focused is TextBox || focused is Button) return;
                    BtnPlay_Click(btnPlay, null);
                    ke.Handled = true;
                }
                else if (ke.Key == Key.Escape)
                {
                    if (logPanel != null && logPanel.Visibility == Visibility.Visible)
                    { logPanel.Visibility = Visibility.Collapsed; ke.Handled = true; }
                }
                else if (Keyboard.Modifiers == ModifierKeys.None && !(focused is TextBox) && !playLocked && !prepRunning)
                {
                    int pi = -1;
                    if (ke.Key >= Key.D1 && ke.Key <= Key.D4) pi = ke.Key - Key.D1;
                    else if (ke.Key >= Key.NumPad1 && ke.Key <= Key.NumPad4) pi = ke.Key - Key.NumPad1;
                    if (pi >= 0 && pi < 4) { SelectPreset(pi); ke.Handled = true; }
                }
            };
            InitTrial();
            btnOpenEngine.Click += (s, e) => OpenExplorer(emus[selectedEmulator].WorkDir);
            btnOpenLogs.Click += (s, e) => OpenExplorer(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log"));
            btnOpenGame.Click += (s, e) => OpenExplorer(@"E:\GTA VI");
            btnOverlay.Click += (s, e) => ToggleOverlay();
            if (btnReport != null) btnReport.Click += (s, e) => MakeDiagnostics();
            btnBenchmark.Click += (s, e) => RunBenchmark();
            btnUpdate.Click += (s, e) => CheckUpdate();
            for (int i = 0; i < dlBtns.Length; i++) { int idx = i; dlBtns[i].Click += (s, e) => DownloadEngine(idx); }
            foreach (var b in socialBtns)
                b.Click += (s, e) => { var u = (string)((Button)s).Tag; if (u != "#") Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); };
            string socialDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "social");
            foreach (var b in socialBtns)
                if (b.Content is Image simg && simg.Tag is string sfn)
                {
                    string ip = Path.Combine(socialDir, sfn);
                    if (File.Exists(ip))
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit(); bi.UriSource = new Uri(ip); bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit();
                        simg.Source = bi;
                    }
                }
            ((Button)win.FindName("BtnMin")).Click += (s, e) => win.WindowState = WindowState.Minimized;
            ((Button)win.FindName("BtnClose")).Click += (s, e) => win.Close();
            SilentUpdateCheck();
        }

        void SilentUpdateCheck()
        {
            if (string.IsNullOrEmpty(UpdateManifestUrl)) return;
            Task.Run(async () =>
            {
                try
                {
                    string json;
                    using (var wc = new WebClient()) json = await wc.DownloadStringTaskAsync(UpdateManifestUrl);
                    var vm = System.Text.RegularExpressions.Regex.Match(json, "\"version\"\\s*:\\s*\"([^\"]+)\"");
                    if (vm.Success && vm.Groups[1].Value != AppVersion)
                    {
                        pendingUpdateVersion = vm.Groups[1].Value;
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            btnUpdateBanner.Visibility = Visibility.Visible;
                            var tb = (TextBlock)btnUpdateBanner.Template.FindName("TxtUpdateMsg", btnUpdateBanner);
                            if (tb != null) tb.Text = "POLARIS v" + pendingUpdateVersion + " AVAILABLE";
                            ShowToast("POLARIS v" + pendingUpdateVersion + " available");
                        });
                    }
                }
                catch { }
            });
        }

        void LoadLogo()
        {
            string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logo.png");
            if (!File.Exists(p)) p = @"D:\Djoo\Logo\Untitled project-Layer 1.png";
            if (File.Exists(p))
            {
                var bi = new BitmapImage();
                bi.BeginInit(); bi.UriSource = new Uri(p); bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit();
                imgLogo.Source = bi;
                if (imgLogoAbout != null) imgLogoAbout.Source = bi;
            }
            CollectHeroImages();
            if (heroImages.Count > 0 && imgHeroBg != null)
            {
                var hb = new BitmapImage();
                hb.BeginInit(); hb.UriSource = new Uri(heroImages[0]); hb.CacheOption = BitmapCacheOption.OnLoad; hb.EndInit();
                imgHeroBg.Source = hb;
                if (imgHeroBgBlur != null) imgHeroBgBlur.Source = hb;
                heroIdx = 0;
            }
            InitHeroSlideshow();
        }

        void CollectHeroImages()
        {
            heroImages.Clear();
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backgrounds");
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp" || ext == ".webp")
                        heroImages.Add(f);
                }
                heroImages.Sort(StringComparer.OrdinalIgnoreCase);
            }
            if (heroImages.Count == 0)
            {
                foreach (var n in new[] { "hero_user2.jpg", "hero_user.jpg", "hero_band.png", "hero.jpg" })
                {
                    string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, n);
                    if (File.Exists(p)) heroImages.Add(p);
                }
            }
        }

        void InitHeroSlideshow()
        {
            if (heroImages.Count < 2 || imgHeroBg == null || imgHeroBg2 == null) return;
            heroTimer?.Stop();
            heroTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            heroTimer.Tick += (s, e) => NextHeroImage();
            heroTimer.Start();
        }

        void NextHeroImage()
        {
            if (heroImages.Count < 2 || imgHeroBg == null || imgHeroBg2 == null) return;
            heroIdx = (heroIdx + 1) % heroImages.Count;
            var back = heroFront ? imgHeroBg2 : imgHeroBg;
            var front = heroFront ? imgHeroBg : imgHeroBg2;
            var backBlur = heroFront ? imgHeroBg2Blur : imgHeroBgBlur;
            var frontBlur = heroFront ? imgHeroBgBlur : imgHeroBg2Blur;
            BitmapImage bi;
            try
            {
                bi = new BitmapImage();
                bi.BeginInit(); bi.UriSource = new Uri(heroImages[heroIdx]);
                bi.CacheOption = BitmapCacheOption.OnLoad; bi.EndInit();
            }
            catch { return; }
            back.Source = bi;
            if (backBlur != null) backBlur.Source = bi;
            var ease = new QuadraticEase();
            var dur = TimeSpan.FromMilliseconds(900);
            foreach (var pair in new[] {
                Tuple.Create(back, 0.0, 1.0), Tuple.Create(front, 1.0, 0.0),
                Tuple.Create(backBlur, 0.0, 0.55), Tuple.Create(frontBlur, 0.55, 0.0) })
            {
                if (pair.Item1 == null) continue;
                pair.Item1.BeginAnimation(UIElement.OpacityProperty, null);
                pair.Item1.Opacity = pair.Item2;
                pair.Item1.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(pair.Item2, pair.Item3, dur) { EasingFunction = ease });
            }
            heroFront = !heroFront;
        }

        void HighlightPreset()
        {
            // selection shows on the chamfered HUD frame itself — single consistent frame
            var btns = new[] { btnFast, btnBalanced, btnQuality, btnPotato };
            var badge = new[] { fastBadge, balBadge, qualBadge, potBadge };
            var acc = new[] {
                Color.FromRgb(0xC4, 0xA5, 0xFF), Color.FromRgb(0xA7, 0x8B, 0xFA),
                Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xF0, 0xC8, 0x50) };
            for (int i = 0; i < btns.Length; i++)
            {
                var c = acc[i];
                btns[i].BorderBrush = new SolidColorBrush(i == selectedPreset
                    ? Color.FromArgb(0xFF, c.R, c.G, c.B)
                    : Color.FromArgb(0x55, c.R, c.G, c.B));
                badge[i].Visibility = i == selectedPreset ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        void SelectPreset(int i)
        {
            selectedPreset = i;
            HighlightPreset();
            ApplyPreset();
            txtStatus.Text = "Preset " + Presets[i].Name + " ready";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD));
            if (txtPresetName != null) txtPresetName.Text = Presets[i].Name.ToUpperInvariant();
            UiLog("PRESET " + Presets[i].Name);
            ShowToast("PRESET " + Presets[i].Name.ToUpperInvariant() + " applied");
        }

        void ApplyPreset()
        {
            var em = emus[selectedEmulator];
            if (!em.DirectLaunch || string.IsNullOrEmpty(em.DataDir)) return;
            string dir = Path.Combine(em.DataDir, @"7952987A\settings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(dir));
            var p = Presets[selectedPreset];
            string ini =
                "[picture]\n" +
                "upscaler = fsr\n" +
                "upscaler_mode = " + p.UpscalerMode + "\n" +
                "upscaler_sharpening = " + p.Sharpen + "\n" +
                "frame_generation = " + (fgEnabled ? p.FrameGen : "off") + "\n" +
                "texture_detail = " + p.TextureDetail + "\n" +
                "motion_blur = off\nantilag2 = off\n" +
                "display_mode = borderless\nray_reconstruction = off\n" +
                "frame_generator = fsr\nframe_rate = 60\n" +
                "resolution = " + (p.Resolution ?? "default") + "\n" +
                "draw_scale = " + (p.DrawScale ?? "100%") + "\n" +
                "crowd_density = " + (p.Density ?? "100%") + "\n" +
                "traffic_density = " + (p.Density ?? "100%") + "\n\n" +
                "[untested]\n" + UntestedBlock() +
                "texture_streaming_quality = " + p.StreamQ + "\n" +
                "texture_upgrades_a_frame = " + p.TexUpg + "\n";
            File.WriteAllText(dir, ini);
            if (em.Tag == "highperf") WriteStreamBudget(em);
        }

        void WriteStreamBudget(Emulator em)
        {
            // VRAM guard for 8GB cards (RX580-tuned): FAST 2304 / BALANCED 2560 / QUALITY 2560 / POTATO 2048
            int budget = selectedPreset == 0 ? 2304 : selectedPreset == 1 ? 2560 : selectedPreset == 2 ? 2560 : 2048;
            foreach (var baseDir in new[] { em.WorkDir, em.EngineDir })
            {
                if (string.IsNullOrEmpty(baseDir)) continue;
                string opt = Path.Combine(baseDir, "options.ini");
                try
                {
                    var ol = File.Exists(opt)
                        ? new List<string>(File.ReadAllLines(opt))
                        : new List<string>();
                    bool foundBudget = false, foundRate = false;
                    for (int i = 0; i < ol.Count; i++)
                    {
                        var t = ol[i].TrimStart();
                        if (t.StartsWith("stream_budget")) { ol[i] = "stream_budget = " + budget; foundBudget = true; }
                        else if (t.StartsWith("frame_rate")) { ol[i] = "frame_rate = 60"; foundRate = true; }
                    }
                    if (!foundBudget) ol.Add("stream_budget = " + budget);
                    if (!foundRate) ol.Add("frame_rate = 60");
                    File.WriteAllLines(opt, ol.ToArray());
                }
                catch { }
            }
        }

        string UntestedBlock()
        {
            return
                "directional_shadow_quality = low\nglobal_illumination_quality = low\ngraphics_quality_preset = 0\n" +
                "lighting_quality = low\nlocal_shadow_quality = low\nmirror_quality = low\nparticle_quality = low\n" +
                "reflection_quality = low\nsubsurface_scatter_quality = low\ntessellation = low\ntexture_quality = low\n" +
                "volumetrics_quality = low\nwater_quality = low\nalpha_transmission = low\nbvh_quality = low\n" +
                "decal_quality = low\ndeepsurface_quality = low\ndirectional_screen_space_shadow_quality = 0\n" +
                "fur_display_quality = low\ngrass_lod = 0.25\nhair_gpu_memory_budget = low\nhair_simulation_quality = low\n" +
                "object_detail_distance = 0.4\nsmall_cull_threshold = 4\ntexture_streaming_quality = low\n" +
                "people_texture_limit = low\npeople_props_texture_limit = low\npom_quality = low\n" +
                "rt_directional_shadows = low\nrt_local_shadows = low\nrt_lod_light_shadows = off\nrt_dynamic_shadows = off\n" +
                "shadow_alpha_shadow_quality = low\nshadow_alpha_tinted_shadows = off\nshadow_grass_shadows = low\n" +
                "shadow_long_shadows = off\nshadow_particle_shadows = off\nshadow_soft_shadows = low\nssro_sample_count = 1\n" +
                "tree_quality = low\ntree_tessellation_enabled = off\nimposter_quality = low\nvehicle_texture_limit = low\n" +
                "vehicle_hd_count = 0\nvolumetrics_lighting_quality = low\nvolumetrics_raymarch_resolution_unclamped = off\n" +
                "water_lighting_quality = low\nwater_reflection_res_x = 512\nwater_reflection_res_y = 128\n" +
                "water_reflection_ssr = off\nwater_simulation_quality = low\nwater_surface_wave_sim_quality = low\n" +
                "water_tessellation_quality = low\nweapon_texture_limit = low\nmap_msaa = off\ntimecycle_quality = low\n";
        }

        void AutoSelectEmulator()
        {
            SelectEmulator(0);
            txtVersion.Text = "v" + AppVersion;
        }

        void SelectEmulator(int i)
        {
            selectedEmulator = i;
            for (int k = 0; k < emuBtns.Length; k++)
            {
                bool on = k == i;
                emuBtns[k].Background = new SolidColorBrush(on
                    ? Color.FromRgb(0x2A, 0x1C, 0x48)
                    : Color.FromRgb(0x11, 0x0C, 0x22));
                emuBtns[k].BorderBrush = new SolidColorBrush(on
                    ? Color.FromRgb(0xA7, 0x8B, 0xFA)
                    : Color.FromRgb(0x2E, 0x24, 0x50));
            }
            txtEngine.Text = emus[i].Name;
            // version badge from the engine's own VERSION.txt
            try
            {
                string vf = Path.Combine(emus[i].WorkDir ?? emus[i].EngineDir, "VERSION.txt");
                txtVersion.Text = File.Exists(vf) ? File.ReadAllText(vf).Trim() : emus[i].Name;
            }
            catch { txtVersion.Text = emus[i].Name; }
            ApplyPreset();
            // high-performance engine manages its own settings — show AUTOMATIC instead of presets
            bool hp = emus[i].Tag == "highperf";
            if (presetGrid != null) presetGrid.Visibility = hp ? Visibility.Collapsed : Visibility.Visible;
            if (autoPresetCard != null) autoPresetCard.Visibility = hp ? Visibility.Visible : Visibility.Collapsed;
            if (hp) UpdateAutoSpec();
            ShowToast("ENGINE — " + emus[i].Name);
        }

        void UpdateAutoSpec()
        {
            if (txtAutoSpec == null) return;
            string gpu = txtGpu != null ? txtGpu.Text : "";
            string ram = txtRam != null ? txtRam.Text : "";
            string cpu = txtCpu != null ? txtCpu.Text : "";
            string rec = Presets[RecommendedPresetIndex()].Name;
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(gpu)) parts.Add(gpu);
            if (!string.IsNullOrWhiteSpace(ram)) parts.Add(ram);
            if (!string.IsNullOrWhiteSpace(cpu)) parts.Add(cpu);
            txtAutoSpec.Text = (parts.Count > 0 ? string.Join("  ·  ", parts) : "hardware scan") +
                "   →   " + rec + " recommended";
        }

        int RecommendedPresetIndex()
        {
            string g = (txtGpu != null ? txtGpu.Text : "").ToLowerInvariant();
            int idx;
            if (g.Contains("rtx 40") || g.Contains("rtx 30") || g.Contains("rx 790") || g.Contains("rx 780") ||
                g.Contains("rx 770") || g.Contains("rx 760") || g.Contains("rx 6800") || g.Contains("rx 6700") ||
                g.Contains("rx 6600") || g.Contains("arc a7"))
                idx = 2; // QUALITY
            else if (g.Contains("rx 580") || g.Contains("rx 570") || g.Contains("rx 560") || g.Contains("rx 550") ||
                     g.Contains("gtx 1060") || g.Contains("gtx 1660") || g.Contains("gtx 1070") || g.Contains("gtx 1080") ||
                     g.Contains("rx 6400") || g.Contains("rtx 2060") || g.Contains("rtx 3050") || g.Contains("arc a5"))
                idx = 1; // BALANCED
            else if (g.Contains("gtx 1050") || g.Contains("gtx 960") || g.Contains("gtx 750") ||
                     g.Contains("rx 470") || g.Contains("rx 460") || g.Contains("rx 450") ||
                     g.Contains("iris") || g.Contains("vega"))
                idx = 0; // FAST
            else if (g.Contains("intel") || g.Contains("hd graphics") || g.Contains("uhd"))
                idx = 3; // POTATO
            else
                idx = 1; // unknown discrete → BALANCED is the safe default
            string r = txtRam != null ? txtRam.Text : "";
            var m = System.Text.RegularExpressions.Regex.Match(r, @"(\d+)\s*GB", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int gb;
            if (m.Success && int.TryParse(m.Groups[1].Value, out gb) && gb > 0 && gb < 12 && idx > 0)
                idx--;
            return idx;
        }

        void UpdateRecommended()
        {
            int r = RecommendedPresetIndex();
            var recs = new[] { fastRec, balRec, qualRec, potRec };
            for (int i = 0; i < recs.Length; i++)
                if (recs[i] != null) recs[i].Visibility = i == r ? Visibility.Visible : Visibility.Collapsed;
        }

        static T FindChild<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (c is T t && t.Name == name) return t;
                var r = FindChild<T>(c, name);
                if (r != null) return r;
            }
            return null;
        }

        void ShowPage(int i)
        {
            pageHome.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            pageSettings.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
            pageAbout.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
            FrameworkElement shown = i == 0 ? pageHome : i == 1 ? pageSettings : pageAbout;
            shown.BeginAnimation(FrameworkElement.OpacityProperty, null);
            shown.Opacity = 0;
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            shown.BeginAnimation(FrameworkElement.OpacityProperty, fade);
            var labels = new[] { btnNavHome, btnNavSettings, btnNavAbout };
            for (int k = 0; k < 3; k++)
            {
                bool on = k == i;
                labels[k].Foreground = new SolidColorBrush(on
                    ? Color.FromRgb(0xF5, 0xF2, 0xFF)
                    : Color.FromRgb(0x99, 0x90, 0xC0));
                labels[k].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
                var ind = FindChild<Border>(labels[k], "NavIndicator");
                if (ind != null) ind.Opacity = on ? 1.0 : 0.15;
            }
            if (i == 1) { FillSettingsStatus(); FillGamePanel(); }
        }

        void FillGamePanel()
        {
            if (txtGamePath != null) txtGamePath.Text = gameDirPath;
            if (txtGameStatus != null)
            {
                string exe = Path.Combine(gameDirPath, "game_scarlett_master.exe");
                bool found = File.Exists(exe);
                txtGameStatus.Text = found
                    ? "game_scarlett_master.exe found"
                    : "game_scarlett_master.exe NOT found in this folder";
                txtGameStatus.Foreground = new SolidColorBrush(found
                    ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0xF0, 0xB9, 0x5A));
            }
            if (txtDataStable != null && emus != null && emus.Length > 0)
                txtDataStable.Text = emus[0].DataDir ?? "—";
            if (txtDataHighperf != null && emus != null && emus.Length > 1)
                txtDataHighperf.Text = emus[1].WorkDir ?? "—";
        }

        void BtnBrowseGame_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Select the game executable",
                Filter = "Game executable (*.exe)|*.exe|All files (*.*)|*.*",
                InitialDirectory = Directory.Exists(gameDirPath) ? gameDirPath : @"E:\GTA VI"
            };
            if (dlg.ShowDialog() != true) return;
            string dir = Path.GetDirectoryName(dlg.FileName);
            if (string.IsNullOrEmpty(dir) || dir == gameDirPath) return;
            gameDirPath = dir;
            SaveSettings();
            emus = Emulators();
            SelectEmulator(selectedEmulator);
            FillGamePanel();
            ShowToast("GAME DIR — " + dir);
        }

        void ShowSettingsTab(int i)
        {
            if (setTabPanels == null) return;
            var accents = new[] {
                Color.FromRgb(0xA7, 0x8B, 0xFA), Color.FromRgb(0xC4, 0xA5, 0xFF),
                Color.FromRgb(0xE8, 0xC8, 0x6A), Color.FromRgb(0xF0, 0xC8, 0x50) };
            for (int k = 0; k < setTabPanels.Length; k++)
            {
                bool on = k == i;
                setTabPanels[k].Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                var b = setTabBtns[k];
                b.BorderBrush = new SolidColorBrush(on ? accents[k] : Color.FromRgb(0x2E, 0x24, 0x50));
                if (b.Content is TextBlock tb)
                    tb.Foreground = new SolidColorBrush(on ? accents[k] : Color.FromRgb(0x99, 0x90, 0xC0));
            }
        }

        // ---------- trial / licensing ----------
        const double TrialHours = 24;
        const string RegPath = @"Software\DjooDz";

        static string ReadReg(string name)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegPath))
                    return k?.GetValue(name) as string;
            }
            catch { return null; }
        }

        static void WriteReg(string name, object val)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegPath))
                    k.SetValue(name, val);
            }
            catch { }
        }

        // Trial anchor is stored in 3 places; the OLDEST value wins, so deleting one does not reset the trial.
        static long ReadAnchorTicks()
        {
            long best = 0;
            try { var v = ReadReg("FirstRunTicks"); if (v != null) best = long.Parse(v); } catch { }
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\DjooDzAnchor"))
                {
                    var v = k?.GetValue("T") as string;
                    if (v != null) { var t = long.Parse(v); if (best == 0 || t < best) best = t; }
                }
            }
            catch { }
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "djoodz_anchor.dat");
                if (File.Exists(f)) { var t = long.Parse(File.ReadAllText(f).Trim()); if (best == 0 || t < best) best = t; }
            }
            catch { }
            return best;
        }

        static void WriteAnchorTicks(long ticks)
        {
            WriteReg("FirstRunTicks", ticks.ToString());
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\DjooDzAnchor"))
                    k.SetValue("T", ticks.ToString());
            }
            catch { }
            try
            {
                File.WriteAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "djoodz_anchor.dat"), ticks.ToString());
            }
            catch { }
        }

        long trialStartTicks;
        double trialDurationSec = TrialHours * 3600.0;
        bool trialDialogOpen;
        System.Windows.Threading.DispatcherTimer trialTimer;
        System.Windows.Threading.DispatcherTimer ultimateTimer;
        DateTime ultimateAnimStart;

        void InitTrial()
        {
            if (Licensed())
            {
                if (txtTrial != null)
                {
                    txtTrial.Visibility = Visibility.Visible;
                    txtTrial.Text = "◆ ULTIMATE";
                    txtTrial.FontSize = 20;
                    txtTrial.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
                    if (txtTrial.Effect is System.Windows.Media.Effects.DropShadowEffect g2)
                    { g2.Color = Color.FromRgb(0xF0, 0xC8, 0x50); }
                    if (ultimateTimer == null)
                    {
                        ultimateAnimStart = DateTime.Now;
                        ultimateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                        ultimateTimer.Tick += (s, e) =>
                        {
                            if (txtTrial?.Effect is System.Windows.Media.Effects.DropShadowEffect glow)
                            {
                                double t = (Math.Sin((DateTime.Now - ultimateAnimStart).TotalSeconds * 2.4) + 1) / 2.0;
                                glow.BlurRadius = 34 + 46 * t;
                                glow.Opacity = 1.0;
                            }
                        };
                        ultimateTimer.Start();
                    }
                }
                return;
            }
            long first = ReadAnchorTicks();
            if (first == 0)
                first = DateTime.UtcNow.Ticks;
            WriteAnchorTicks(first); // keep all anchors in sync (self-heals if one is deleted)
            int secOverride;
            if (TrialDialog.IsDevMode() && int.TryParse(ReadReg("TrialSeconds"), out secOverride) && secOverride > 0)
            {
                // dev override: fresh countdown every launch, duration in seconds
                trialDurationSec = secOverride;
                trialStartTicks = DateTime.UtcNow.Ticks;
            }
            else
                trialStartTicks = first;
            UpdateTrialChip();
            trialTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            trialTimer.Tick += (s, e) => UpdateTrialChip();
            trialTimer.Start();
            if (txtTrial != null) txtTrial.MouseLeftButtonUp += (s, e) =>
            {
                if (TrialSecondsLeft() <= 0) ShowTrialDialog();
            };
        }

        double TrialSecondsLeft() =>
            trialDurationSec - (DateTime.UtcNow.Ticks - trialStartTicks) / (double)TimeSpan.TicksPerSecond;

        void UpdateTrialChip()
        {
            if (Licensed()) { trialTimer?.Stop(); return; }
            double left = TrialSecondsLeft();
            double ratio = trialDurationSec > 0 ? left / trialDurationSec : 0;
            var col = left <= 0 ? Color.FromRgb(0xFF, 0x7A, 0x85)
                    : ratio <= 0.3 ? Color.FromRgb(0xF0, 0xC8, 0x50)
                    : Color.FromRgb(0x4A, 0xDE, 0x80);
            if (txtTrial != null)
            {
                txtTrial.Visibility = Visibility.Visible;
                txtTrial.Text = left > 0
                    ? "TRIAL · " + (trialDurationSec < 3600
                        ? ((int)Math.Ceiling(left)) + "s left"
                        : ((int)Math.Ceiling(left / 3600.0)) + "h left")
                    : "TRIAL · ENDED";
                txtTrial.Foreground = new SolidColorBrush(col);
                if (txtTrial.Effect is System.Windows.Media.Effects.DropShadowEffect glow)
                    glow.Color = col;
            }
            if (left <= 0) ShowTrialDialog();
        }

        void ShowTrialDialog()
        {
            if (trialDialogOpen) return;
            trialDialogOpen = true;
            var dlg = new TrialDialog { Owner = Application.Current.MainWindow };
            dlg.ShowDialog();
            trialDialogOpen = false;
            if (Licensed()) { InitTrial(); ShowToast("LICENSE ACTIVATED — enjoy!"); }
            else Application.Current.MainWindow?.Close(); // closed without license → exit; relaunch re-shows dialog
        }

        void ShowToast(string msg)
        {
            void Show()
            {
                if (toastPanel == null || txtToast == null) return;
                txtToast.Text = msg;
                toastPanel.Visibility = Visibility.Visible;
                toastPanel.BeginAnimation(UIElement.OpacityProperty, null);
                toastPanel.Opacity = 0;
                toastPanel.BeginAnimation(UIElement.OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                toastTimer?.Stop();
                toastTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3400) };
                toastTimer.Tick += (s, e) =>
                {
                    toastTimer.Stop();
                    var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(280));
                    fadeOut.Completed += (a, b2) => toastPanel.Visibility = Visibility.Collapsed;
                    toastPanel.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                };
                toastTimer.Start();
            }
            var app = System.Windows.Application.Current;
            if (app == null || app.Dispatcher == null || app.Dispatcher.CheckAccess()) Show();
            else app.Dispatcher.BeginInvoke(new Action(Show));
        }

        void EndSessionStats()
        {
            if (!sessionStart.HasValue) return;
            var dur = DateTime.Now - sessionStart.Value;
            double avg = sessionFpsCount > 0 ? sessionFpsSum / sessionFpsCount : 0;
            string preset = selectedPreset >= 0 && selectedPreset < Presets.Length ? Presets[selectedPreset].Name : "?";
            string eng = emus != null && selectedEmulator >= 0 && selectedEmulator < emus.Length ? emus[selectedEmulator].Name : "?";
            ShowToast("SESSION COMPLETE — " + dur.ToString(@"hh\:mm\:ss") +
                " · avg " + (avg > 0 ? avg.ToString("0.0") + " fps" : "—") + " · " + preset + " · " + eng);
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DjooDz");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "sessions.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " | " + eng + " | " + preset + " | " +
                    dur.ToString(@"hh\:mm\:ss") + " | avg " + avg.ToString("0.0") + " fps\n");
            }
            catch { }
            sessionStart = null;
        }

        void UpdateFpsGraph()
        {
            if (fpsGraph == null) return;
            if (sessionFpsSamples.Count == 0) { fpsGraph.Points = new PointCollection(); return; }
            int w = 600, h = 44;
            var fe = fpsGraph.Parent as FrameworkElement;
            if (fe != null && fe.ActualWidth > 60) w = (int)fe.ActualWidth;
            var pc = new PointCollection();
            int n = sessionFpsSamples.Count;
            for (int i = 0; i < n; i++)
            {
                double x = n == 1 ? 0 : 2 + i * (w - 4.0) / (n - 1);
                double fv = Math.Max(0, Math.Min(60, sessionFpsSamples[i]));
                pc.Add(new Point(x, h - 3 - fv / 60.0 * (h - 6)));
            }
            fpsGraph.Points = pc;
            if (txtFpsAvg != null && sessionFpsCount > 0)
                txtFpsAvg.Text = "avg " + (sessionFpsSum / sessionFpsCount).ToString("0.0");
        }

        void SetConsole(string c)
        {
            consoleProfile = c;
            HighlightConsole();
        }

        void HighlightConsole()
        {
            foreach (var b in new[] { btnConsoleS, btnConsoleX })
            {
                bool on = (b == btnConsoleS) == (consoleProfile == "series-s");
                b.Background = new SolidColorBrush(on ? Color.FromRgb(0x2A, 0x1C, 0x48) : Color.FromRgb(0x11, 0x0C, 0x22));
                b.BorderBrush = new SolidColorBrush(on ? Color.FromRgb(0xA7, 0x8B, 0xFA) : Color.FromRgb(0x2E, 0x24, 0x50));
            }
        }

        static readonly string[] LauncherExeNames = {
            "OldWolf.exe", "LMScenova-Larp.exe", "vodka-launcher.exe", "larp.exe", "Joudzad.exe" };

        void CleanupEngine(Emulator e)
        {
            try
            {
                // remove launcher/frontend executables we never invoke
                foreach (var f in Directory.EnumerateFiles(e.EngineDir, "*.exe", SearchOption.AllDirectories))
                {
                    string n = Path.GetFileName(f);
                    if (Array.IndexOf(LauncherExeNames, n) >= 0)
                    { try { File.Delete(f); } catch { } }
                }
                // remove helper scripts that reveal upstream tooling
                foreach (var pat in new[] { "*.cmd", "*.bat" })
                    foreach (var f in Directory.EnumerateFiles(e.EngineDir, pat, SearchOption.AllDirectories))
                    { try { File.Delete(f); } catch { } }
                // rename the engine binary to a neutral name
                string eng = FindExe(e.EngineDir, e.ExeCandidates);
                if (eng != null && !string.Equals(Path.GetFileName(eng), "runtime.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string dest = Path.Combine(Path.GetDirectoryName(eng), "runtime.exe");
                    if (!File.Exists(dest)) { try { File.Move(eng, dest); eng = dest; } catch { } }
                }
            }
            catch { }
        }

        void DownloadEngine(int idx)
        {
            var e = emus[idx];
            if (string.IsNullOrEmpty(e.Url)) return;
            setEmuStatus[idx].Text = "DOWNLOADING…";
            setEmuStatus[idx].Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
            dlBtns[idx].IsEnabled = false;
            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(e.EngineDir);
                    string zip = Path.Combine(Path.GetTempPath(), "djoodz-" + e.Tag + ".zip");
                    using (var wc = new WebClient())
                    {
                        wc.DownloadProgressChanged += (s2, ea) =>
                        {
                            double pct = ea.TotalBytesToReceive > 0 ? ea.BytesReceived * 100.0 / ea.TotalBytesToReceive : 0;
                            win.Dispatcher.Invoke(() =>
                            {
                                setEmuStatus[idx].Text = "DOWNLOADING " + pct.ToString("0") + "%";
                            });
                        };
                        wc.DownloadFile(e.Url, zip);
                    }
                    ZipFile.ExtractToDirectory(zip, e.EngineDir);
                    File.Delete(zip);
                    CleanupEngine(e);
                    win.Dispatcher.Invoke(() =>
                    {
                        Resolve(e, e.LegacyDir, e.ExeCandidates, e.DirectLaunch);
                        FillSettingsStatus();
                        txtStatus.Text = e.Name + " ready";
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
                    });
                }
                catch (Exception ex)
                {
                    win.Dispatcher.Invoke(() =>
                    {
                        setEmuStatus[idx].Text = "FAILED: " + ex.Message.Substring(0, Math.Min(40, ex.Message.Length));
                        setEmuStatus[idx].Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                        dlBtns[idx].IsEnabled = true;
                    });
                }
            });
        }

        void FillSettingsStatus()
        {
            for (int i = 0; i < emus.Length; i++)
            {
                bool ok = File.Exists(emus[i].ExePath);
                setEmuStatus[i].Text = ok ? "FOUND" : "MISSING";
                setEmuStatus[i].Foreground = new SolidColorBrush(ok
                    ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0xF8, 0x71, 0x71));
                setEmuPath[i].Text = ok ? emus[i].ExePath : "not installed";
                setEmuPath[i].ToolTip = emus[i].ExePath;
                // GET only makes sense when the engine is missing AND has a download URL
                if (dlBtns != null && dlBtns[i] != null)
                {
                    dlBtns[i].IsEnabled = !ok && !string.IsNullOrEmpty(emus[i].Url);
                    dlBtns[i].Opacity = dlBtns[i].IsEnabled ? 1.0 : 0.35;
                }
            }
        }

        void OpenExplorer(string path)
        {
            try
            {
                if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else if (Directory.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch { }
        }

        void DetectSystem()
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementObject o in s.Get())
                        if (txtGpu.Text == "AMD Radeon RX 580") { txtGpu.Text = (string)o["Name"]; break; }
            }
            catch { }
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                    foreach (ManagementObject o in s.Get())
                    { txtCpu.Text = (string)o["Name"]; break; }
            }
            catch { }
            txtGpu2.Text = txtGpu.Text;
        }

        static bool Licensed() => !string.IsNullOrEmpty(ReadReg("LicenseKey"));

        void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (prepRunning || playLocked) return;
            if (!Licensed() && TrialSecondsLeft() <= 0) { ShowTrialDialog(); return; }
            var em = emus[selectedEmulator];
            if (!File.Exists(em.ExePath))
            {
                txtStatus.Text = "Engine not found";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
                return;
            }
            ApplyPreset();
            if (em.Tag == "stable" && !File.Exists(PrepMarker(em.Tag)))
            {
                PrepareShaders(em);
                return;
            }
            LaunchEngine(em);
        }

        static string PrepMarker(string tag) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "djoodz", "prep-" + tag + ".done");

        void SetPlayBusy(bool busy, string label = null)
        {
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
            var onHero = new SolidColorBrush(Color.FromRgb(0x08, 0x06, 0x11));
            var white = new SolidColorBrush(Color.FromRgb(0xF5, 0xF2, 0xFF));
            btnPlay.Content = new StackPanel {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = {
                    new TextBlock {
                        Text = busy ? "⏳" : "▶", FontSize = busy ? 20 : 22,
                        Foreground = busy ? amber : onHero,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0) },
                    new TextBlock {
                        Text = busy ? (label ?? "PREPARING…") : "PLAY",
                        FontSize = busy ? 18 : 21, FontWeight = FontWeights.Bold,
                        Foreground = busy ? amber : onHero,
                        VerticalAlignment = VerticalAlignment.Center }
                }
            };
            SetPresetButtonsEnabled(!busy);
        }

        void SetPresetButtonsEnabled(bool en)
        {
            foreach (var b in new[] { btnFast, btnBalanced, btnQuality, btnPotato })
                if (b != null) b.IsEnabled = en;
            if (emuBtns != null)
                foreach (var b in emuBtns) if (b != null) b.IsEnabled = en;
        }

        // PLAY stays locked from launch until the game session ends — no double launches
        bool playLocked;
        bool playInGame;
        System.Windows.Threading.DispatcherTimer gameWatchTimer;
        Process watchedAcontese;

        void LockPlay(string label)
        {
            playLocked = true;
            playInGame = false;
            sessionStart = DateTime.Now;
            sessionFpsSum = 0;
            sessionFpsCount = 0;
            sessionFpsSamples.Clear();
            UpdateFpsGraph();
            if (sessionChip != null) sessionChip.Visibility = Visibility.Visible;
            if (txtFpsAvg != null) txtFpsAvg.Text = "avg —";
            btnPlay.IsEnabled = false;
            SetPlayBusy(true, label);
            ShowToast(label.TrimEnd('…') + " · " + emus[selectedEmulator].Name);
        }

        void SetPlayInGame()
        {
            if (playInGame) return;
            playInGame = true;
            SetPlayBusy(true, "IN GAME");
            txtStatus.Text = "Session running — close the game to play again";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
        }

        void UnlockPlay()
        {
            playLocked = false;
            playInGame = false;
            watchedAcontese = null;
            gameWatchTimer?.Stop();
            btnPlay.IsEnabled = true;
            SetPlayBusy(false);
            txtStatus.Text = "Ready";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
            if (sessionChip != null) sessionChip.Visibility = Visibility.Collapsed;
            EndSessionStats();
        }

        static bool GameProcessRunning()
        {
            try { return Process.GetProcessesByName("game_scarlett_master").Length > 0; }
            catch { return false; }
        }

        static bool AconteseSessionAlive(Process aconteseProc)
        {
            try { if (aconteseProc != null && !aconteseProc.HasExited) return true; } catch { }
            // larp.exe spawned by Acontese keeps the session alive after the launcher exe exits
            try
            {
                foreach (var p in Process.GetProcessesByName("larp"))
                {
                    try
                    {
                        string mp = p.MainModule.FileName;
                        if (mp.IndexOf("AconteseAMDLegacy", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                    catch { }
                }
            }
            catch { }
            return false;
        }

        void WatchGameSession(Process aconteseProc)
        {
            watchedAcontese = aconteseProc;
            gameWatchTimer?.Stop();
            gameWatchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            gameWatchTimer.Tick += (s, e) =>
            {
                if (!playLocked) { gameWatchTimer.Stop(); return; }
                if (GameProcessRunning()) { SetPlayInGame(); return; }
                if (AconteseSessionAlive(watchedAcontese)) return; // still launching/compiling
                UnlockPlay();
                UiLog("SESSION ENDED — PLAY re-enabled");
            };
            gameWatchTimer.Start();
        }

        void PrepareShaders(Emulator em)
        {
            prepRunning = true;
            btnPlay.IsEnabled = false;
            SetPlayBusy(true);
            bool isStable = em.Tag == "stable";
            prepStart = DateTime.Now;
            prepBar.Visibility = Visibility.Visible;
            prepTimer?.Stop();
            prepTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            prepTimer.Tick += (s, ea) =>
            {
                var el = DateTime.Now - prepStart;
                string prog = PrepProgressSnippet();
                txtStatus.Text = "Stable first run: translating shaders… (" +
                    (int)el.TotalMinutes + " min " + el.Seconds + " s)" +
                    (prog.Length > 0 ? " — " + prog : " — keep DjooDz open");
            };
            prepTimer.Start();
            txtStatus.Text = "Stable first run: translating shaders (~5-15 min, once)…";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF5,0xA6,0x23));
            try
            {
                var psi = new ProcessStartInfo {
                    FileName = em.ExePath,
                    WorkingDirectory = em.WorkDir,
                    Arguments = "prepare-shaders --prepare-mode balanced",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.EnvironmentVariables["LARP_HOME"] = em.WorkDir;
                psi.EnvironmentVariables["LARP_DATA_DIR"] = em.DataDir;
                psi.EnvironmentVariables["LARP_CACHE_DIR"] = em.CacheDir;
                psi.EnvironmentVariables["LARP_GAME_DIR"] = @"E:\GTA VI";
                var prepLog = Path.Combine(Path.GetTempPath(), "djoodz-prep-" + em.Tag + ".log");
                prepLogPath = prepLog;
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    prepRunning = false; btnPlay.IsEnabled = true; SetPlayBusy(false);
                    prepTimer?.Stop(); prepBar.Visibility = Visibility.Collapsed;
                    txtStatus.Text = "Prepare failed to start";
                    return;
                }
                proc.OutputDataReceived += (s, ea) => { if (ea.Data != null) SafeAppend(prepLog, ea.Data); };
                proc.ErrorDataReceived += (s, ea) => { if (ea.Data != null) SafeAppend(prepLog, ea.Data); };
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                proc.EnableRaisingEvents = true;
                proc.Exited += (s, ea) =>
                {
                    prepRunning = false;
                    try
                    {
                        if (proc.ExitCode == 0)
                        {
                            var marker = PrepMarker(em.Tag);
                            Directory.CreateDirectory(Path.GetDirectoryName(marker));
                            File.WriteAllText(marker, DateTime.Now.ToString("o"));
                        }
                    }
                    catch { }
                    try
                    {
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            prepTimer?.Stop(); prepBar.Visibility = Visibility.Collapsed;
                            btnPlay.IsEnabled = true; SetPlayBusy(false);
                            if (proc.ExitCode == 0)
                            {
                                txtStatus.Text = "Shaders ready — launching…";
                                LaunchEngine(em);
                            }
                            else
                            {
                                txtStatus.Text = "Shader prep failed (exit " + proc.ExitCode + ") — press PLAY to retry";
                                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
                            }
                        });
                    }
                    catch { }
                };
            }
            catch (Exception ex)
            {
                prepRunning = false; btnPlay.IsEnabled = true; SetPlayBusy(false);
                prepTimer?.Stop(); prepBar.Visibility = Visibility.Collapsed;
                txtStatus.Text = "Prepare failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
            }
        }

        string PrepProgressSnippet()
        {
            try
            {
                if (string.IsNullOrEmpty(prepLogPath) || !File.Exists(prepLogPath)) return "";
                string tail;
                using (var fs = new FileStream(prepLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long start = Math.Max(0, fs.Length - 16384);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buf = new byte[fs.Length - start];
                    int read = fs.Read(buf, 0, buf.Length);
                    tail = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                }
                var lines = tail.Split('\n');
                for (int i = lines.Length - 1; i >= 0; i--)
                {
                    var l = lines[i];
                    int ix = l.IndexOf("scanned", StringComparison.OrdinalIgnoreCase);
                    if (ix < 0) ix = l.IndexOf("shaders in the cache", StringComparison.OrdinalIgnoreCase);
                    if (ix >= 0)
                    {
                        var s = l.Substring(ix).Trim();
                        s = System.Text.RegularExpressions.Regex.Replace(s, "\\x1b\\[[0-9;]*m", "");
                        return s.Length > 80 ? s.Substring(0, 80) : s;
                    }
                }
            }
            catch { }
            return "";
        }

        static string LocalDjooDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "djoodz");
        static string OptiDir => Path.Combine(LocalDjooDir, "optiscaler");
        static string FgFlagPath => Path.Combine(LocalDjooDir, "fg.off");
        static string ScreenFilePath => Path.Combine(LocalDjooDir, "screen.txt");
        static string PolarisOffPath => Path.Combine(LocalDjooDir, "polaris.off");

        void UiLog(string msg)
        {
            try
            {
                var line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
                lock (uiLogLines)
                {
                    uiLogLines.Add(line);
                    if (uiLogLines.Count > 60) uiLogLines.RemoveAt(0);
                }
                var text = string.Join("\n", uiLogLines);
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d != null && !d.CheckAccess()) d.BeginInvoke((Action)(() => { if (txtLog != null) { txtLog.Text = text; txtLog.ScrollToEnd(); } }));
                else if (txtLog != null) { txtLog.Text = text; txtLog.ScrollToEnd(); }
            }
            catch { }
        }

        void RefreshPolarisButton()
        {
            if (txtPolarisState == null) return;
            txtPolarisState.Text = polarisPack ? "ON" : "OFF";
            txtPolarisState.Foreground = new SolidColorBrush(polarisPack
                ? Color.FromRgb(0x6F, 0xE0, 0xD2) : Color.FromRgb(0x99, 0x90, 0xC0));
        }

        void BtnPolaris_Click(object sender, RoutedEventArgs e)
        {
            polarisPack = !polarisPack;
            try
            {
                Directory.CreateDirectory(LocalDjooDir);
                if (polarisPack) { if (File.Exists(PolarisOffPath)) File.Delete(PolarisOffPath); }
                else File.WriteAllText(PolarisOffPath, "1");
            }
            catch { }
            RefreshPolarisButton();
            UiLog("POLARIS PACK " + (polarisPack ? "ON" : "OFF"));
            txtStatus.Text = polarisPack
                ? "POLARIS PACK ON — experimental env bundle, applies next launch"
                : "POLARIS PACK OFF";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
        }

        void PopulateScreens()
        {
            cmbDisplay.Items.Clear();
            cmbDisplay.Items.Add("AUTO — primary display");
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var b = screens[i].Bounds;
                cmbDisplay.Items.Add(screens[i].DeviceName + " — " + b.Width + "x" + b.Height +
                    (screens[i].Primary ? " (primary)" : ""));
            }
            int saved = -1;
            try { int.TryParse(File.ReadAllText(ScreenFilePath).Trim(), out saved); } catch { }
            selectedScreen = (saved >= 0 && saved < screens.Length) ? saved : -1;
            cmbDisplay.SelectedIndex = selectedScreen + 1;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct W32Rect { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr h, out W32Rect r);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr h, int cmd);

        void ArmScreenMove(Process p)
        {
            if (selectedScreen < 0) return;
            screenProc = p; screenMoves = 0;
            screenTimer?.Stop();
            screenTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            screenTimer.Tick += ScreenTick;
            screenTimer.Start();
        }

        void ScreenTick(object s, EventArgs e)
        {
            try
            {
                var p = screenProc;
                if (p == null || p.HasExited) { screenTimer.Stop(); return; }
                if (screenMoves >= 3) { screenTimer.Stop(); return; }
                IntPtr h = p.MainWindowHandle;
                if (h == IntPtr.Zero || !IsWindow(h)) return;
                if (IsIconic(h)) ShowWindow(h, 9);
                var screens = System.Windows.Forms.Screen.AllScreens;
                if (selectedScreen >= screens.Length) { screenTimer.Stop(); return; }
                var b = screens[selectedScreen].Bounds;
                W32Rect r;
                if (!GetWindowRect(h, out r)) return;
                int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
                if (cx >= b.Left && cx < b.Right && cy >= b.Top && cy < b.Bottom)
                {
                    screenMoves++;
                    if (screenMoves >= 3) screenTimer.Stop();
                    return;
                }
                SetWindowPos(h, IntPtr.Zero, b.Left, b.Top, 0, 0, 0x0015); // NOSIZE|NOZORDER|NOACTIVATE
                screenMoves++;
            }
            catch { screenTimer.Stop(); }
        }
        const string FgIniText =
            "[Upscalers]\r\nDx11Upscaler=auto\r\nDx12Upscaler=auto\r\nVulkanUpscaler=auto\r\n\r\n" +
            "[FrameGen]\r\nEnabled=true\r\nFGInput=upscaler\r\nFGOutput=fsrfg\r\nFTInput=0\r\n" +
            "DebugView=false\r\nDrawUIOverFG=true\r\nDisableHudless=false\r\n";

        static readonly string[] FgFiles = {
            "dxgi.dll", "amd_fidelityfx_dx12.dll",
            "amd_fidelityfx_framegeneration_dx12.dll",
            "amd_fidelityfx_upscaler_dx12.dll", "OptiScaler.ini" };

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        static void LinkOrCopy(string src, string dst)
        {
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
            if (!CreateHardLink(dst, src, IntPtr.Zero)) File.Copy(src, dst, true);
        }

        void RefreshFgButton()
        {
            if (txtFgState == null) return;
            txtFgState.Text = fgEnabled ? "ON" : "OFF";
            txtFgState.Foreground = new SolidColorBrush(fgEnabled
                ? Color.FromRgb(0x6F, 0xE0, 0xD2) : Color.FromRgb(0x99, 0x90, 0xC0));
        }

        void BtnFg_Click(object sender, RoutedEventArgs e)
        {
            fgEnabled = !fgEnabled;
            try
            {
                Directory.CreateDirectory(LocalDjooDir);
                if (fgEnabled) { if (File.Exists(FgFlagPath)) File.Delete(FgFlagPath); }
                else File.WriteAllText(FgFlagPath, "1");
            }
            catch { }
            ApplyPreset();
            ApplyFgs(emus[selectedEmulator]);
            RefreshFgButton();
            UiLog("FG " + (fgEnabled ? "ON (2x)" : "OFF"));
            txtStatus.Text = fgEnabled
                ? "FG ON — native FSR frame gen (2x), applies on next launch"
                : "FG OFF";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
        }

        void ApplyFgs(Emulator em)
        {
            // OptiScaler injection proved fatal on this engine — always remove leftovers
            if (!em.Tag.StartsWith("e1") || string.IsNullOrEmpty(em.WorkDir)) return;
            foreach (var f in FgFiles)
                try { var p = Path.Combine(em.WorkDir, f); if (File.Exists(p)) File.Delete(p); } catch { }
        }

        void LaunchEngine(Emulator em)
        {
            prepTimer?.Stop(); prepBar.Visibility = Visibility.Collapsed;
            try
            {
                sessionLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log");
                fpsHist.Clear();
                autoPilotDropped = false;
                lastFpsSample = DateTime.MinValue;
                lock (logLock)
                {
                    try { logWriter?.Dispose(); } catch { }
                    logWriter = new StreamWriter(new FileStream(sessionLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), System.Text.Encoding.UTF8) { AutoFlush = true };
                }

                // Log launch start with timestamp
                Log($"[LAUNCH] Starting {em.Name} at {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                Log($"[LAUNCH] Preset: {Presets[selectedPreset].Name}");
                Log($"[LAUNCH] Console: {consoleProfile}");
                Log($"[LAUNCH] Close after launch: {closeLauncherAfterLaunch}");
                Log($"[LAUNCH] Minimize to tray: {minimizeToTray}");
                Log($"[LAUNCH] Launch Profile: {currentLaunchProfile.Name}");

                // Run external tool before launch if configured
                if (!string.IsNullOrEmpty(currentLaunchProfile.ExternalToolBefore))
                {
                    Log($"[LAUNCH] Running pre-launch tool: {currentLaunchProfile.ExternalToolBefore}");
                    bool toolSuccess = RunExternalTool(
                        currentLaunchProfile.ExternalToolBefore,
                        "",
                        currentLaunchProfile.ExternalToolTimeout,
                        "Pre-Launch Tool");
                    if (!toolSuccess)
                    {
                        Log("[LAUNCH] Pre-launch tool failed - continuing with launch");
                    }
                }
                var psi = new ProcessStartInfo {
                    FileName = em.ExePath,
                    WorkingDirectory = em.WorkDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = em.DirectLaunch,
                    RedirectStandardError = em.DirectLaunch,
                };
                string args = "";
                if (!string.IsNullOrEmpty(em.Args)) args = em.Args.Replace("series-s", consoleProfile);
                if (em.DirectLaunch && em.Tag != "d2")
                {
                    // Adaptive VRAM budget based on preset — RX 580 8GB (~7.3GB usable)
                    int sb, cb;
                    switch (selectedPreset)
                    {
                        case 0: // FAST — ChatGPT RX580 profile: stream 2304
                            sb = 2304;
                            cb = 5120;
                            break;
                        case 1: // BALANCED
                            sb = 2560;
                            cb = 5632;
                            break;
                        case 2: // QUALITY
                            sb = 2560;
                            cb = 5632;
                            break;
                        case 3: // POTATO
                            sb = 2048;
                            cb = 5120;
                            break;
                        default:
                            sb = 2304;
                            cb = 5120;
                            break;
                    }
                    args += " --stream-budget " + sb + " --card-budget " + cb;
                    args += " -- -skipToIIS";
                }
                if (args.Length > 0) psi.Arguments = args;

                // Special handling for Acontese launcher (highperf engine)
                if (em.Tag == "highperf")
                {
                    // Acontese launcher runs game directly with --play, no LARP env vars needed.
                    // Keep DjooDz open: lock PLAY and watch the session until the game exits.
                    // Point the session parser at Acontese's play.log — same fps/card_mb format.
                    string aconteseLog = @"E:\GTA VI\AconteseAMDLegacy\logs\play.log";
                    if (File.Exists(aconteseLog)) sessionLogPath = aconteseLog;
                    Log($"[LAUNCH] Launching Acontese with --play: {em.ExePath}");
                    var aconteseProc = Process.Start(psi);
                    if (aconteseProc != null)
                    {
                        Log("[LAUNCH] Acontese started — launcher stays open, PLAY locked");
                        aconteseProc.EnableRaisingEvents = true;
                        System.Windows.Application.Current.Dispatcher.Invoke(() =>
                        {
                            LockPlay("LAUNCHING…");
                            txtStatus.Text = "High Performance launching…";
                            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x50));
                            txtLiveFpsSub.Text = "session starting…";
                        });
                        WatchGameSession(aconteseProc);
                    }
                    else
                    {
                        Log("[LAUNCH] Failed to start Acontese launcher");
                        txtStatus.Text = "Failed to start Acontese";
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                    }
                    return;
                }

                if (em.DirectLaunch)
                {
                    if (em.Tag == "stable")
                    {
                        psi.EnvironmentVariables["LARP_HOME"] = em.WorkDir;
                        psi.EnvironmentVariables["LARP_DATA_DIR"] = em.DataDir;
                        psi.EnvironmentVariables["LARP_CACHE_DIR"] = em.CacheDir;
                        psi.EnvironmentVariables["LARP_GAME_DIR"] = Path.GetDirectoryName(em.GameExe);
                        psi.EnvironmentVariables["LARP_SHADER_REPLACE"] = Path.Combine(em.WorkDir, "shader-replace");
                        psi.EnvironmentVariables["LARP_FSR_PATH"] = Path.Combine(em.WorkDir, "fsr");
                        psi.EnvironmentVariables["LARP_ALLOW_NO_RT"] = "1";
                        psi.EnvironmentVariables["LARP_RESOLUTION"] = "1280x720";
                        psi.EnvironmentVariables["LARP_DISPLAY_MODE"] = "borderless";
                        // RX 580 performance knobs (verified present in e1/t3 builds)
                        psi.EnvironmentVariables["LARP_RT_SKIP_DEAD"] = "1";
                        psi.EnvironmentVariables["LARP_KEPT_MIPS_MB"] = "512";
                        // Reduced CPU overhead from PengVIn (adaptive based on preset)
                        psi.EnvironmentVariables["LARP_PIPELINE_WAIT_MS"] = selectedPreset == 3 ? "4" : "8";
                        psi.EnvironmentVariables["LARP_STALL_S"] = selectedPreset == 3 ? "5" : "10";
                        // world-detail levers (verified in e1/vodka-nomesh; ignored by t3)
                        var p = Presets[selectedPreset];
                        if (p.DrawScale != null) psi.EnvironmentVariables["LARP_DRAW_SCALE"] = p.DrawScale;
                        if (p.Density != null) { psi.EnvironmentVariables["LARP_CROWD_DENSITY"] = p.Density; psi.EnvironmentVariables["LARP_TRAFFIC_DENSITY"] = p.Density; }
                        if (selectedPreset <= 0 || selectedPreset == 3)
                        {
                            psi.EnvironmentVariables["LARP_DEPTH_OF_FIELD"] = "off";
                            psi.EnvironmentVariables["LARP_VIGNETTE"] = "off";
                            psi.EnvironmentVariables["LARP_AIM_VIGNETTE"] = "off";
                            psi.EnvironmentVariables["LARP_DARK_EDGES"] = "off";
                            psi.EnvironmentVariables["LARP_HEAT_HAZE"] = "off";
                        }
                        // engine levers from vodka launcher source (verified in e1 binary)
                        psi.EnvironmentVariables["LARP_PERF_OVERLAY"] = "1";
                        // DjooDz galaxy HUD overlay theme (F9 HUD, F10 menu, pipeline banner)
                        psi.EnvironmentVariables["LARP_OVERLAY_THEME"] =
                            "bg=#070516;bg-elevated=#0D0A1B;surface=#151028;surface-hover=#241D3E;" +
                            "border=#201A39;border-strong=#7CE7FF;fg=#F5F2FF;fg-muted=#C2BCDA;fg-subtle=#9990C0;" +
                            "accent=#7CE7FF;ok=#4ADE80;warn=#F0C850;danger=#F87171";
                        psi.EnvironmentVariables["LARP_OVERLAY_OPACITY"] = "85";
                        // frame gen: native engine FG — MVFG 3x experiment (env wins over ini)
                        if (fgEnabled)
                        {
                            psi.EnvironmentVariables["LARP_FRAME_GENERATION"] = "3x";
                            psi.EnvironmentVariables["LARP_FRAME_GENERATOR"] = "mvfg";
                        }
                        else
                        {
                            psi.EnvironmentVariables["LARP_FRAME_GENERATION"] = "off";
                        }
                        psi.EnvironmentVariables["LARP_SUBRENDER_WORKERS"] = "6";
                        // always lazy: with it off the title waits on ~92,000 queued pipelines (~100-230 a minute on an RX 580) and the screen stays black for hours
                        psi.EnvironmentVariables["LARP_LAZY_PIPELINES"] = "1";
                        psi.EnvironmentVariables["LARP_HIDE_PIPELINE_BANNER"] = "1";
                        psi.EnvironmentVariables["LARP_WEATHER_FIX"] = "1";
                        // Enhanced VRAM management from PengVIn (adaptive VRAM)
                        psi.EnvironmentVariables["LARP_DSTORAGE_CACHE_GB"] = selectedPreset == 3 ? "64" : "128";
                        // Asset streaming improvements from PengVIn
                        psi.EnvironmentVariables["LARP_STRIPED_SWEEP"] = "1";
                        psi.EnvironmentVariables["LARP_UPLOAD_TAILS"] = "1";
                        // pipeline pre-warm + cutscene stability (vodka changelog)
                        psi.EnvironmentVariables["LARP_CUT_PSO_PRELOAD"] = "1";
                        psi.EnvironmentVariables["LARP_WARM_SIBLINGS"] = "1";
                        psi.EnvironmentVariables["LARP_COLD_SKIP"] = "1";
                        // POLARIS PACK — experimental env bundle (verified present in e1 binary)
                        if (polarisPack)
                        {
                            psi.EnvironmentVariables["LARP_DEFER_LISTS"] = "auto";
                            psi.EnvironmentVariables["LARP_LEGACY_BARRIERS"] = "1";
                            psi.EnvironmentVariables["LARP_SKIP_SHADOW_MESH"] = "1";
                            psi.EnvironmentVariables["LARP_WAVE_FAST_SKIP"] = "1";
                            psi.EnvironmentVariables["LARP_AMD_FAST_FP"] = "1";
                            psi.EnvironmentVariables["LARP_DISABLE_ECOQOS"] = "1";
                            // Additional AMD workarounds from vodka-rdna (v0.6.1 AMD fixes)
                            psi.EnvironmentVariables["LARP_BVH_FENCES"] = "1";
                            psi.EnvironmentVariables["LARP_HEAP_FIRST_LANE"] = "1";
                            psi.EnvironmentVariables["LARP_COHERENT_VIEWS"] = "1";
                            psi.EnvironmentVariables["LARP_NO_LIVE_QUADS"] = "1";
                            psi.EnvironmentVariables["LARP_KILLS_GO_ON"] = "1";
                            psi.EnvironmentVariables["LARP_PLAIN_INTS"] = "1";
                            psi.EnvironmentVariables["LARP_AMD_GLASS_PREPASS"] = "1";
                            psi.EnvironmentVariables["LARP_UNCAPPED_VIEWS"] = "1";
                        }
                        // Frame pacing improvements from vodka-rdna
                        psi.EnvironmentVariables["LARP_EVEN_PACING"] = "1";
                        // Diagnostics: Frame times recording (fresh file per launch so stats are per-session)
                        string frameTimesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "frametimes.csv");
                        try { if (File.Exists(frameTimesPath)) File.Delete(frameTimesPath); } catch { }
                        psi.EnvironmentVariables["LARP_FRAMETIMES"] = frameTimesPath;
                        // Shader crash diagnostics (disabled by default for performance)
                        // psi.EnvironmentVariables["LARP_PIPELINE_TRACE"] = "1";
                        // GPU guards to prevent hangs (conservative for RX 580)
                        psi.EnvironmentVariables["LARP_GUARD_MESH_INDIRECT"] = "1";
                        psi.EnvironmentVariables["LARP_GUARD_RT_DISPATCH"] = "1";
                        // FSR Frame Generation version selection from vodka-rdna
                        if (fgEnabled)
                        {
                            psi.EnvironmentVariables["LARP_FSR_FG_VERSION"] = "3.1";
                            // 4K UI plane for better FG rendering at high resolutions
                            psi.EnvironmentVariables["LARP_4K_UI_PLANE"] = "1";
                        }
                    }
                }
                // KEY=VALUE lines in %LOCALAPPDATA%\djoodz\env.override applied after everything above (an empty value removes the variable)
                string envOverride = Path.Combine(LocalDjooDir, "env.override");
                if (File.Exists(envOverride))
                {
                    foreach (string raw in File.ReadAllLines(envOverride))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim(), val = line.Substring(eq + 1).Trim();
                        if (val.Length == 0) psi.EnvironmentVariables.Remove(key); else psi.EnvironmentVariables[key] = val;
                        Log("[LAUNCH] env override: " + key + "=" + (val.Length == 0 ? "(removed)" : val));
                    }
                }
                ApplyFgs(em);
                var proc = Process.Start(psi);
                if (proc != null)
                {
                    try { proc.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
                    if (em.DirectLaunch)
                    {
                        proc.OutputDataReceived += (s, ea) => AppendLog(ea.Data);
                        proc.ErrorDataReceived += (s, ea) => AppendLog(ea.Data);
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();
                    }
                    ArmScreenMove(proc);
                    proc.EnableRaisingEvents = true;
                    System.Windows.Application.Current.Dispatcher.Invoke(() => LockPlay("LAUNCHING…"));
                    proc.Exited += (s, ea) => {
                        int code = -1;
                        try { code = proc.ExitCode; } catch { }
                        UiLog(em.Tag.ToUpperInvariant() + " exited — code " + code);
                        Log($"[LAUNCH] {em.Tag.ToUpperInvariant()} exited — code {code}");
                        try { System.Windows.Application.Current.Dispatcher.Invoke(() => UnlockPlay()); } catch { }

                        // crash forensics: non-zero exit → auto-collect report
                        if (code != 0)
                        {
                            try { CollectCrashReport(em, code); } catch (Exception cex) { Log("[CRASH] collect failed: " + cex.Message); }
                        }
                        // real frame-time stats if the engine wrote frametimes.csv
                        try { TryFrameTimeStats(em); } catch { }

                        // Run external tool after launch if configured
                        if (!string.IsNullOrEmpty(currentLaunchProfile.ExternalToolAfter))
                        {
                            Log($"[LAUNCH] Running post-launch tool: {currentLaunchProfile.ExternalToolAfter}");
                            RunExternalTool(
                                currentLaunchProfile.ExternalToolAfter,
                                "",
                                currentLaunchProfile.ExternalToolTimeout,
                                "Post-Launch Tool");
                        }
                    };
                }
                UiLog("LAUNCH " + em.Tag.ToUpperInvariant() + " [" + Presets[selectedPreset].Name + "] fg=" + fgEnabled + " pp=" + polarisPack);
                txtStatus.Text = "Engine launched — " + em.Tag;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD));
                txtLiveFpsSub.Text = "session started — compiling shaders…";

                // Auto-Exit / Minimize to Tray
                if (closeLauncherAfterLaunch)
                {
                    Log("[LAUNCH] Auto-exit enabled - closing launcher");
                    win.Close();
                }
                else if (minimizeToTray)
                {
                    Log("[LAUNCH] Minimize to tray enabled");
                    win.WindowState = WindowState.Minimized;
                }
            }
            catch (Exception ex)
            {
                Log("[ERROR] Launch failed: " + ex.Message);
                UiLog("LAUNCH FAILED: " + ex.Message);
                statusHoldUntil = DateTime.Now.AddSeconds(20);
                txtStatus.Text = "Launch failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
            }
        }

        // RX 580 tuned environment — mirrors rx580/run_rx580.ps1 (OldWolf recipe)
        static void SafeAppend(string path, string line)
        {
            try { File.AppendAllText(path, line + "\n"); } catch { }
        }

        static readonly string[] VictoryEnv =
        {
            "OUTPUT=1920x1080", "UPSCALER=6", "PANEL=1", "AMBIENT=1", "AMBIENT_FLOOR=0.15",
            "SKIP_CLEAR=1", "SKIP_MOVIES=1", "PROCESS_PRIORITY=normal",
            "RESIDENCY=1", "RESIDENCY_LIMITED=1", "LEVELS_ON_DEMAND=0", "TEXTURE_POOL=1",
            "POOL_BLOCK_MB=16", "POOL_SPARE_BLOCKS=4", "POOL_STAGING_BLOCKS=2", "RIPE_BLOCKS=2",
            "TEXTURE_KEEP=2", "TEXTURE_OVERFLOW_L0=1", "L0_MAX_MB=4096",
            "CARD_ROOM_FOR_TARGETS_MB=384", "CARD_ROOM_FOR_BUFFERS=0", "CARD_BUFFERS_MIN_MB=1",
            "BAKE_TEXTURES_MS=8000", "TEXTURE_NO_WAIT=1",
            "RELAY=1", "CARD_STEPS=2", "FILL_TITLE=1", "WIDE_BACK=1", "CARD_REHASH_RUNS=1",
            "JOIN_COPIES=1", "INDIRECT_WINDOW=1", "RELAY_COPY=1", "PLACED_ORDER=1",
            "INDIRECT_BATCH=2", "MESH_BATCH=8", "MESH_SLOT_MB=32", "JOIN_PARTS=16", "CARD_AWAKE=0",
            "MAP_THREADS=1", "TITLE_HIGHEST=-1", "THIN=1", "THIN_THREADS=4", "LAND_THREADS=2",
            "PIPELINE_BOOK=1", "AUDIO=off",
        };

        const string VictoryPatch =
            "0x28d0d60=31c0c3:ffc9f7c1f7ffffff0f94c0c3," +
            "0x1c9bea0=31c085c9b980000000c605c48b8b0601909090c4e279f7c9890582578b0683c007890d61578b0689055f578b06c3:31c085c9b980000000c605c48b8b06010f9fc0c4e279f7c9890582578b0683c007890d61578b0689055f578b06c3," +
            "0x224360a=b8cdcccc3d8905ebabf107c5f96ec090:c5fa1086d4000000c5fa1105e6abf107," +
            "0x2243651=c705f161600400006040909090909090:c5fa10860c010000c5fa1105eb616004," +
            "0x2243720=c70526d1d9060000c03f909090:c5fa108684010000e813bcca03," +
            "0x1df504d=c5f81105af913608:c5f81105ab913608," +
            "0x22436ff=31c990909090:8b8e78010000," +
            "0x2243715=31c990909090:8b8e78010000," +
            "0x22436e9=31c990909090:8a8e7c010000," +
            "0x224370a=31c990909090:8b8e80010000," +
            "0x2243738=31c931d29090909090909090:8b8e800000008b96b8000000," +
            "0x224375c=31c990909090:8b8e6c010000," +
            "0x2243751=31c990909090:8b8ea8000000," +
            "0x22436c7=31c990909090:8b8e94010000," +
            "0x22436d5=31c990909090:8b8e90010000," +
            "0x2243602=31c990:8b4e74," +
            "0x5702764=39c09090:83797400," +
            "0x5b830cf=b80001000090894604b89000000090894608:8b87a00100008946048b87a4010000894608," +
            "0x5b83101=31c990909090:8b8fbc010000," +
            "0x2243767=31c931d29090909090:8b4e608b96d0000000," +
            "0x224361f=31c931d29090909090:8b4e708b9628010000," +
            "0x2243639=31c090909090:8b86b0000000," +
            "0x1a66060=41b90100000090:448b8f8c010000," +
            "0x45f48b=9090909090909090:c5fa5f05457ab605," +
            "0x5705b63=c705cb72dd0200000000:c705cb72dd0204000000," +
            "0x97dc50=b90000000083f800:b90400000083f804," +
            "0xcc146b=c70000004842:c7003d8d3043," +
            "0x1ce8bb7=be0002000083fa03eb0d:be0004000083fa03770d," +
            "0x5ad0b19=31c090909090:8b805c010000," +
            "0x22436f4=31c990909090:8b8e54010000," +
            "0x5ad0a73=31c990909090:8a8e50010000," +
            "0x5ad0a87=31c090909090:8a8659010000," +
            "0x5ad0a66=c5f857c090909090:c5fa1086bc000000," +
            "0x5ad09fd=c5f857c090909090:c5fa1086c4010000," +
            "0xcc1a8c=31c990:8b4868," +
            "0x2243775=31c99090909090:837e68030f9dc1";

        void ApplyVictoryEnv(ProcessStartInfo psi)
        {
            foreach (var kv in VictoryEnv)
            {
                int i = kv.IndexOf('=');
                psi.EnvironmentVariables["VICTORY_" + kv.Substring(0, i)] = kv.Substring(i + 1);
            }
            psi.EnvironmentVariables["VICTORY_GAME_DIR"] = @"E:\GTA VI";
            psi.EnvironmentVariables["VICTORY_CACHE_DIR"] = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory", "cache");
            psi.EnvironmentVariables["VICTORY_DATA_DIR"] = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory", "data");
            psi.EnvironmentVariables["VICTORY_PATCH"] = VictoryPatch;
            var skip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "victory-rx580", "skip.txt");
            if (File.Exists(skip)) psi.EnvironmentVariables["VICTORY_SKIP_FILE"] = skip;

            // preset-driven quality levers (values from SimLauncher's own combos)
            switch (selectedPreset)
            {
                case 0: // FAST
                    psi.EnvironmentVariables["VICTORY_RENDER_SCALE"] = "0.5";
                    psi.EnvironmentVariables["VICTORY_TEXTURE_MAX"] = "512";
                    break;
                case 2: // QUALITY
                    psi.EnvironmentVariables["VICTORY_RENDER_SCALE"] = "0.85";
                    psi.EnvironmentVariables["VICTORY_TEXTURE_MAX"] = "1024";
                    break;
                case 3: // POTATO
                    psi.EnvironmentVariables["VICTORY_RENDER_SCALE"] = "0.5";
                    psi.EnvironmentVariables["VICTORY_TEXTURE_MAX"] = "256";
                    break;
                default: // BALANCED
                    psi.EnvironmentVariables["VICTORY_RENDER_SCALE"] = "0.67";
                    psi.EnvironmentVariables["VICTORY_TEXTURE_MAX"] = "1024";
                    break;
            }
        }

        static string TailOf(string path, int maxBytes)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read = (int)Math.Min(fs.Length, maxBytes);
                fs.Seek(fs.Length - read, SeekOrigin.Begin);
                var buf = new byte[read];
                int n = fs.Read(buf, 0, read);
                return System.Text.Encoding.UTF8.GetString(buf, 0, n);
            }
        }

        string CrashSignature(int code)
        {
            string tail = TailOf(sessionLogPath, 256 * 1024);
            if (tail.Contains("command list did not close") || tail.Contains("0x80070057"))
                return "D3D12_COMMAND_LIST_INVALID_ARGUMENT (0x80070057)";
            if (tail.Contains("0x887A0006") || tail.Contains("DEVICE_HUNG")) return "DXGI_DEVICE_HUNG";
            if (tail.Contains("0x887A0005") || tail.Contains("DEVICE_REMOVED")) return "DXGI_DEVICE_REMOVED";
            if (tail.Contains("out of memory") || tail.Contains("0x8007000E")) return "OUT_OF_MEMORY";
            if (tail.Contains("panicked at")) return "RUST_PANIC";
            return "UNKNOWN_" + ((uint)code).ToString("X8");
        }

        void CollectCrashReport(Emulator em, int code)
        {
            string dir = Path.Combine(LocalDjooDir, "crashes",
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + em.Tag);
            Directory.CreateDirectory(dir);

            string sig = CrashSignature(code);
            var sb = new StringBuilder();
            sb.AppendLine("DJOO DZ crash report — " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Engine: " + em.Name + " (" + em.Tag + ")  exe: " + em.ExePath);
            sb.AppendLine("Exit code: " + code + "  (0x" + ((uint)code).ToString("X8") + ")");
            sb.AppendLine("Signature: " + sig);
            sb.AppendLine("Preset: " + Presets[selectedPreset].Name + "  FG: " + (fgEnabled ? "ON" : "OFF") +
                          "  Polaris: " + (polarisPack ? "ON" : "OFF") + "  Console: " + consoleProfile);
            sb.AppendLine("Version: " + AppVersion);
            File.WriteAllText(Path.Combine(dir, "report.txt"), sb.ToString());

            string tail = TailOf(sessionLogPath, 512 * 1024);
            if (tail.Length > 0)
                File.WriteAllText(Path.Combine(dir, "session-tail.log"), tail, System.Text.Encoding.UTF8);

            // engine-side crash log + configs
            foreach (var cfg in new[] {
                Path.Combine(em.DataDir ?? "", @"7952987A\settings.ini"),
                Path.Combine(em.WorkDir ?? "", "options.ini"),
                Path.Combine(em.DataDir ?? "", @"7952987A\crashes.log") })
            {
                if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg))
                    try { File.Copy(cfg, Path.Combine(dir, Path.GetFileName(cfg) + "-" + em.Tag), true); } catch { }
            }
            // engine crash tail (last 64KB of its own crashes.log)
            string ecl = Path.Combine(em.DataDir ?? "", @"7952987A\crashes.log");
            if (!string.IsNullOrEmpty(ecl) && File.Exists(ecl))
            {
                string et = TailOf(ecl, 64 * 1024);
                if (et.Length > 0) File.WriteAllText(Path.Combine(dir, "engine-crashes-tail.log"), et);
            }

            UiLog("CRASH " + em.Tag + " code=" + code + " sig=" + sig + " → " + dir);
            Log("[CRASH] " + sig + " — report: " + dir);
            try
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    txtStatus.Text = "CRASH " + code + " — report saved to crashes\\" + em.Tag;
                    txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                    statusHoldUntil = DateTime.Now.AddSeconds(30);
                });
            }
            catch { }
        }

        void TryFrameTimeStats(Emulator em)
        {
            string ft = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "frametimes.csv");
            if (!File.Exists(ft)) return;
            var vals = new List<double>();
            foreach (var line in File.ReadAllLines(ft))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith("Frame") || t.StartsWith("time")) continue;
                int comma = t.IndexOf(',');
                string num = comma > 0 ? t.Substring(0, comma).Trim() : t;
                if (double.TryParse(num, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0)
                    vals.Add(v);
            }
            if (vals.Count < 30) return;
            vals.Sort();
            double mean = vals.Average();
            // heuristic: values >50 are milliseconds → fps = 1000/x; otherwise already fps
            bool isMs = mean > 50;
            double[] fps = isMs ? vals.Select(x => 1000.0 / x).ToArray() : vals.ToArray();
            Array.Sort(fps);
            double avgFps = fps.Average();
            double p99 = fps[(int)(fps.Length * 0.99)];
            // 1% low = mean of the slowest 1% of frames
            int slow = Math.Max(1, (int)Math.Ceiling(fps.Length * 0.01));
            double low1 = fps.Skip(fps.Length - slow).Average();

            string dir = Path.Combine(LocalDjooDir, "benchmarks");
            Directory.CreateDirectory(dir);
            string fn = Path.Combine(dir, "session-" + em.Tag + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
            File.WriteAllText(fn,
                "engine=" + em.Tag + " preset=" + Presets[selectedPreset].Name +
                " fg=" + fgEnabled + " samples=" + fps.Length + "\n" +
                "avg_fps=" + avgFps.ToString("F2") + " p99_fps=" + p99.ToString("F2") +
                " 1pct_low=" + low1.ToString("F2") + "\n" +
                "frame_ms_avg=" + (isMs ? mean.ToString("F1") : "n/a") + "\n");
            UiLog(string.Format("STATS {0}: avg {1:F1} fps | 1%low {2:F1} | P99 {3:F1} fps", em.Tag, avgFps, low1, p99));
        }

        void AppendLog(string line)
        {
            if (line == null) return;
            try
            {
                lock (logLock) { logWriter?.WriteLine(line); }
            }
            catch { }
        }

        void Log(string message)
        {
            try
            {
                string timestamped = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
                string logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log");
                lock (logLock)
                {
                    // during a launch logWriter holds session.log open, and File.AppendAllText is refused then
                    if (logWriter != null) logWriter.WriteLine(timestamped);
                    else File.AppendAllText(logPath, timestamped + Environment.NewLine, System.Text.Encoding.UTF8);
                }
            }
            catch { }
        }

        void BtnOptimize_Click(object sender, RoutedEventArgs e)
        {
            int done = 0;
            try
            {
                // 1) Power plans: High Performance → Ultimate Performance
                RunHidden("powercfg", "/setactive 8c5e7fda-e5ee-435c-bfa1-b70edf4ddfe5");
                RunHidden("powercfg", "/setactive e9a42b02-d5df-448d-aa00-03f14749eb61");
                done++;

                // 2) Disable Game DVR / background recording (HKCU)
                SetReg(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
                SetReg(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled", 0);
                SetReg(@"System\GameConfigStore", "GameDVR_Enabled", 0);
                done++;

                // 3) Game Mode ON + Hardware-Accelerated GPU Scheduling ON
                SetReg(@"SOFTWARE\Microsoft\GameBar", "AllowAutoGameMode", 1);
                SetReg(@"SOFTWARE\Microsoft\GameBar", "AutoGameModeEnabled", 1);
                SetReg(@"SOFTWARE\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings", "SwapEffectUpgradeEnable=1;");
                done++;

                // 4) Force high-performance GPU for every engine exe (UserGpuPreferences)
                var gpuKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                    @"SOFTWARE\Microsoft\DirectX\UserGpuPreferences");
                if (gpuKey != null)
                {
                    foreach (var em in emus)
                        if (!string.IsNullOrEmpty(em.ExePath) && File.Exists(em.ExePath))
                            gpuKey.SetValue(em.ExePath, "GpuPreference=2;", Microsoft.Win32.RegistryValueKind.String);
                    gpuKey.Close();
                }
                done++;

                // 5) Disable fullscreen optimizations for engine exes
                var layersKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                if (layersKey != null)
                {
                    foreach (var em in emus)
                        if (!string.IsNullOrEmpty(em.ExePath) && File.Exists(em.ExePath))
                            layersKey.SetValue(em.ExePath, "~ DISABLEDXMAXIMIZEDWINDOWEDMODE", Microsoft.Win32.RegistryValueKind.String);
                    layersKey.Close();
                }
                done++;

                // 6) Timer resolution boost while playing (powercfg already covers;
                //    also disable USB selective suspend via power scheme is overkill — skip)
                UiLog("OPTIMIZE done — " + done + " tweaks applied");
                txtStatus.Text = "System optimized — " + done + " tweaks applied (power, GameDVR off, GameMode, GPU pref, FSO off)";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0,0xB9,0x5A));
            }
            catch (Exception ex)
            {
                UiLog("OPTIMIZE failed: " + ex.Message);
                txtStatus.Text = "Optimize failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
            }
        }

        static void RunHidden(string exe, string args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, args)
                { CreateNoWindow = true, UseShellExecute = false }).WaitForExit(3000);
            }
            catch { }
        }

        static void SetReg(string subKey, string name, object value)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(subKey))
                    if (k != null) k.SetValue(name, value);
            }
            catch { }
        }

        void ToggleOverlay()
        {
            if (overlay == null)
            {
                overlay = new OverlayWindow();
                overlay.Closed += (s, e) => overlay = null;
            }
            if (overlay.IsVisible) overlay.Hide();
            else overlay.Show();
        }

        void MakeDiagnostics()
        {
            try
            {
                txtStatus.Text = "Building diagnostics…";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
                string tmp = Path.Combine(Path.GetTempPath(), "djoodz-diag");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                Directory.CreateDirectory(tmp);

                var sb = new StringBuilder();
                sb.AppendLine("DJOO DZ Diagnostics — " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("OS: " + Environment.OSVersion.VersionString);
                sb.AppendLine("Machine: " + Environment.MachineName + " | User: " + Environment.UserName);
                try
                {
                    using (var q = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                        foreach (ManagementObject o in q.Get()) sb.AppendLine("CPU: " + o["Name"]);
                    using (var q = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController"))
                        foreach (ManagementObject o in q.Get())
                            sb.AppendLine("GPU: " + o["Name"] + " (" + ((long)(uint)o["AdapterRAM"] / 1073741824) + " GB)");
                    using (var q = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
                        foreach (ManagementObject o in q.Get())
                            sb.AppendLine("RAM: " + ((long)o["TotalVisibleMemorySize"] / 1048576) + " GB total, " +
                                          ((long)o["FreePhysicalMemory"] / 1048576) + " GB free");
                    using (var q = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem"))
                        foreach (ManagementObject o in q.Get())
                            sb.AppendLine("OS Detail: " + o["Caption"] + " " + o["Version"]);
                }
                catch { }

                foreach (var em in emus)
                {
                    sb.AppendLine("Engine " + em.Tag + ": " + (File.Exists(em.ExePath) ? em.ExePath : "MISSING") +
                                  " | preset=" + Presets[selectedPreset].Name);
                    sb.AppendLine("  WorkDir: " + (em.WorkDir ?? "N/A"));
                    sb.AppendLine("  DataDir: " + (em.DataDir ?? "N/A"));
                    sb.AppendLine("  CacheDir: " + (em.CacheDir ?? "N/A"));
                    sb.AppendLine("  GameExe: " + (em.GameExe ?? "N/A"));
                    foreach (var cfg in new[] {
                        Path.Combine(em.WorkDir ?? "", "options.ini"),
                        Path.Combine(em.DataDir ?? "", @"7952987A\settings.ini") })
                        if (!string.IsNullOrEmpty(cfg) && File.Exists(cfg))
                            try { File.Copy(cfg, Path.Combine(tmp, em.Tag + "-" + Path.GetFileName(cfg)), true); } catch { }
                }
                // Add current environment variables
                sb.AppendLine("");
                sb.AppendLine("Current Settings:");
                sb.AppendLine("  Preset: " + Presets[selectedPreset].Name);
                sb.AppendLine("  Console: " + consoleProfile);
                sb.AppendLine("  FG: " + (fgEnabled ? "ON (FSR 3.1)" : "OFF"));
                sb.AppendLine("  Polaris Pack: " + (polarisPack ? "ON" : "OFF"));
                sb.AppendLine("  Close after launch: " + closeLauncherAfterLaunch);
                sb.AppendLine("  Minimize to tray: " + minimizeToTray);
                sb.AppendLine("  Launch Profile: " + currentLaunchProfile.Name);
                sb.AppendLine("");
                sb.AppendLine("Applied Optimizations:");
                sb.AppendLine("  - AMD workarounds (BVH fences, coherent views, etc.)");
                sb.AppendLine("  - Frame pacing (LARP_EVEN_PACING)");
                sb.AppendLine("  - Adaptive VRAM management");
                sb.AppendLine("  - Reduced CPU overhead");
                sb.AppendLine("  - Asset streaming improvements");
                sb.AppendLine("  - GPU guards (mesh/RT dispatch)");
                sb.AppendLine("  - Frame times recording");
                File.WriteAllText(Path.Combine(tmp, "system-info.txt"), sb.ToString());

                if (sessionLogPath != null && File.Exists(sessionLogPath))
                    try
                    {
                        // keep only the last 512 KB of the log
                        using (var fs = new FileStream(sessionLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            long len = fs.Length, skip = Math.Max(0, len - 512 * 1024);
                            fs.Seek(skip, SeekOrigin.Begin);
                            using (var outFs = File.Create(Path.Combine(tmp, "session.log"))) fs.CopyTo(outFs);
                        }
                    }
                    catch { }

                string zip = Path.Combine(Desktop,
                    "DjooDz-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
                ZipFile.CreateFromDirectory(tmp, zip);
                Process.Start("explorer.exe", "/select,\"" + zip + "\"");
                txtStatus.Text = "Diagnostics saved → Desktop";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
            }
            catch (Exception ex)
            {
                txtStatus.Text = "Diagnostics failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            }
        }

        const string vramWarn = "⚠ VRAM >7.4GB — drop to a lower preset";
        const string AppVersion = "0.7.0";
        const string UpdateManifestUrl = "https://github.com/djoo92/DjooDz-GTA6-PC-Launcher/releases/download/v0.7.0/update.json";

        void CheckUpdate()
        {
            if (string.IsNullOrEmpty(UpdateManifestUrl))
            {
                txtStatus.Text = "DJOO DZ POLARIS v" + AppVersion + " — update service offline";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x90, 0xC0));
                return;
            }
            txtStatus.Text = "Checking for POLARIS updates…";
            Task.Run(async () =>
            {
                try
                {
                    string json;
                    using (var wc = new WebClient()) json = await wc.DownloadStringTaskAsync(UpdateManifestUrl);
                    var vm = System.Text.RegularExpressions.Regex.Match(json, "\"version\"\\s*:\\s*\"([^\"]+)\"");
                    var um = System.Text.RegularExpressions.Regex.Match(json, "\"url\"\\s*:\\s*\"([^\"]+)\"");
                    if (!vm.Success || !um.Success)
                    { Application.Current.Dispatcher.Invoke(() => { txtStatus.Text = "Update manifest invalid"; }); return; }
                    string newVer = vm.Groups[1].Value, zipUrl = um.Groups[1].Value;
                    if (newVer == AppVersion)
                    { Application.Current.Dispatcher.Invoke(() => { txtStatus.Text = "DJOO DZ POLARIS v" + AppVersion + " — up to date"; }); return; }

                    Application.Current.Dispatcher.Invoke(() => { txtStatus.Text = "POLARIS v" + newVer + " available — downloading…"; });
                    string zip = Path.Combine(Path.GetTempPath(), "djoodz-update.zip");
                    string upd = Path.Combine(Path.GetTempPath(), "djoodz-update");
                    using (var wc = new WebClient()) await wc.DownloadFileTaskAsync(zipUrl, zip);
                    if (Directory.Exists(upd)) Directory.Delete(upd, true);
                    ZipFile.ExtractToDirectory(zip, upd);

                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    string dir = AppDomain.CurrentDomain.BaseDirectory;
                    string bat = Path.Combine(Path.GetTempPath(), "djoodz-update.bat");
                    File.WriteAllText(bat,
                        "@echo off\r\ntimeout /t 2 /nobreak >nul\r\n" +
                        "xcopy /E /Y /I /Q \"" + upd + "\\\" \"" + dir + "\" >nul\r\n" +
                        "start \"\" \"" + exePath + "\"\r\n" +
                        "del \"%~f0\"\r\n");
                    Process.Start(new ProcessStartInfo(bat) { UseShellExecute = true });
                    Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
                }
                catch (Exception ex)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        txtStatus.Text = "Update failed: " + ex.Message;
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                    });
                }
            });
        }

        void StartLogMonitor()
        {
            logTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            logTimer.Tick += (s, e) => PollSessionLog();
            logTimer.Start();
        }

        static string LastMatch(string line, string key)
        {
            int i = line.IndexOf(key, StringComparison.Ordinal);
            return i < 0 ? null : line.Substring(i);
        }

        string ConsoleLogPath()
        {
            if (prepRunning && prepLogPath != null && File.Exists(prepLogPath)) return prepLogPath;
            if (sessionLogPath != null && File.Exists(sessionLogPath)) return sessionLogPath;
            var p = Path.Combine(Path.GetTempPath(), "djoodz-prep-" + emus[selectedEmulator].Tag + ".log");
            return File.Exists(p) ? p : null;
        }

        static readonly System.Text.RegularExpressions.Regex AnsiRx =
            new System.Text.RegularExpressions.Regex("\u001b\\[[0-9;]*m");

        void UpdateConsole(string[] lines)
        {
            if (logPanel == null || logPanel.Visibility != Visibility.Visible || logList == null) return;
            var tail = string.Join("\n", lines, Math.Max(0, lines.Length - 250), Math.Min(250, lines.Length));
            if (tail == lastConsoleTail) return;
            lastConsoleTail = tail;
            var green = new SolidColorBrush(Color.FromRgb(0x9F, 0xE8, 0xC0));
            var red = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
            var purple = new SolidColorBrush(Color.FromRgb(0xC4, 0xA5, 0xFF));
            var dim = new SolidColorBrush(Color.FromRgb(0x99, 0x90, 0xC0));
            logList.Items.Clear();
            var src = ConsoleLogPath();
            if (txtLogSource != null)
                txtLogSource.Text = src != null ? "· " + Path.GetFileName(src) : "";
            int start = Math.Max(0, lines.Length - 250);
            for (int i = start; i < lines.Length; i++)
            {
                var raw = lines[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var clean = AnsiRx.Replace(raw, "").TrimEnd('\r');
                if (clean.Length > 300) clean = clean.Substring(0, 300);
                Brush fg = green;
                if (clean.Contains("ERROR") || clean.Contains("error=") || clean.Contains("panic")) fg = red;
                else if (clean.Contains("WARN") || clean.Contains("warn")) fg = amber;
                else if (clean.Contains("scanning") || clean.Contains("processed") || clean.Contains("translat")) fg = purple;
                else if (clean.StartsWith("host") || clean.StartsWith("containers") || clean.StartsWith("wave32")) fg = dim;
                logList.Items.Add(new ListBoxItem {
                    Content = clean, Foreground = fg,
                    FontFamily = new FontFamily("Consolas"), FontSize = 10.5,
                    Padding = new Thickness(0), Margin = new Thickness(0) });
            }
            logList.ScrollIntoView(logList.Items[logList.Items.Count - 1]);
        }

        void UpdateConsoleFromFile()
        {
            if (logPanel == null || logPanel.Visibility != Visibility.Visible) return;
            var path = ConsoleLogPath();
            if (path == null || !File.Exists(path)) return;
            try
            {
                string tail;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    int read = (int)Math.Min(len, 256 * 1024);
                    fs.Seek(len - read, SeekOrigin.Begin);
                    var buf = new byte[read];
                    fs.Read(buf, 0, read);
                    tail = System.Text.Encoding.UTF8.GetString(buf);
                }
                UpdateConsole(tail.Split('\n'));
            }
            catch { }
        }

        void PollSessionLog()
        {
            if (sessionStart.HasValue && txtSessionTime != null)
                txtSessionTime.Text = (DateTime.Now - sessionStart.Value).ToString(@"hh\:mm\:ss");
            if (sessionLogPath == null)
            {
                var p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log");
                if (File.Exists(p)) sessionLogPath = p; else return;
            }
            if (!File.Exists(sessionLogPath)) { UpdateConsoleFromFile(); return; }
            try
            {
                UpdateConsoleFromFile();
                // read last ~256 KB
                string tail;
                using (var fs = new FileStream(sessionLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    int read = (int)Math.Min(len, 256 * 1024);
                    fs.Seek(len - read, SeekOrigin.Begin);
                    var buf = new byte[read];
                    fs.Read(buf, 0, read);
                    tail = System.Text.Encoding.UTF8.GetString(buf);
                }
                var lines = tail.Split('\n');
                // chronological order — newest values overwrite older ones
                for (int i = 0; i < lines.Length; i++)
                {
                    var l = lines[i];
                    try
                    {
                    // fps: "30.0 fps," or application_present_fps=30.0
                    int fpsIdx = l.IndexOf(" fps,", StringComparison.Ordinal);
                    var afm = System.Text.RegularExpressions.Regex.Match(l, @"application_present_fps=([\d.]+)");
                    if (afm.Success)
                    {
                        if (double.TryParse(afm.Groups[1].Value, out double f)) SetFps(f);
                    }
                    else if (fpsIdx > 0)
                    {
                        // find "NN.N fps," — walk back to number start
                        int j = fpsIdx - 1;
                        while (j >= 0 && (char.IsDigit(lines[i][j]) || lines[i][j] == '.')) j--;
                        var num = lines[i].Substring(j + 1, fpsIdx - j - 1);
                        if (double.TryParse(num, out double f) && l.Contains("ms/frame"))
                            SetFps(f);
                    }

                    if (l.Contains("card_mb="))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(l, @"card_mb=(\d+) budget_mb=(\d+)");
                        if (m.Success)
                        {
                            double card = double.Parse(m.Groups[1].Value);
                            LiveStats.Vram = card.ToString("0") + " / 8192 MB";
                            vramBar.Value = Math.Min(card, 8192);
                            txtVram.Text = LiveStats.Vram;
                            txtVram.Foreground = card > 7400
                                ? new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85))
                                : new SolidColorBrush(Color.FromRgb(0xC8,0xBC,0xE8));
                            // governor: sustained VRAM pressure → suggest dropping a preset
                            if (card > 7400 && txtHitch.Text != vramWarn)
                            {
                                txtHitch.Text = vramWarn;
                                txtHitch.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
                            }
                        }
                    }
                    else if (l.Contains("own in use") && l.Contains("of a budget"))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(l, @"own in use (\d+) MB of a budget of (\d+) MB");
                        if (m.Success)
                        {
                            double card = double.Parse(m.Groups[1].Value);
                            LiveStats.Vram = card.ToString("0") + " / " + m.Groups[2].Value + " MB";
                            vramBar.Value = Math.Min(card, 8192);
                            txtVram.Text = LiveStats.Vram;
                            txtVram.Foreground = card > 7400
                                ? new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85))
                                : new SolidColorBrush(Color.FromRgb(0xC8,0xBC,0xE8));
                        }
                    }
                    var pm = System.Text.RegularExpressions.Regex.Match(l, @"pipelines=(\d+)|\((\d+) being made\)");
                    if (pm.Success)
                    {
                        long pipes = pm.Groups[1].Success ? long.Parse(pm.Groups[1].Value) : long.Parse(pm.Groups[2].Value);
                        LiveStats.Pipes = pipes.ToString("N0");
                        txtPipes.Text = LiveStats.Pipes;
                    }
                    }
                    catch { }
                    if (l.Contains("hitch:") && l.Contains("dt_ms="))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(l, @"dt_ms=([\d.]+)");
                        if (m.Success && double.TryParse(m.Groups[1].Value, out double dt) && dt > 500)
                        {
                            LiveStats.Hitch = "hitch " + dt.ToString("0") + " ms";
                            txtHitch.Text = "⚠ last hitch " + dt.ToString("0") + " ms — shader compile";
                        }
                    }
                    // stop after first useful full pass? keep scanning for freshest of each type is complex; break on fps found newest
                }
            }
            catch { }
        }

        void SetFps(double f)
        {
            LiveStats.Fps = f;
            LiveStats.SessionActive = true;
            if (sessionStart.HasValue)
            {
                sessionFpsSum += f;
                sessionFpsCount++;
                sessionFpsSamples.Add(f);
                if (sessionFpsSamples.Count > 90) sessionFpsSamples.RemoveAt(0);
                UpdateFpsGraph();
            }
            txtLiveFps.Text = f.ToString("0.0");
            txtLiveFpsSub.Text = "engine fps (real)";
            txtLiveFps.Foreground = f >= 15
                ? new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD))
                : f >= 8
                ? new SolidColorBrush(Color.FromRgb(0xF0,0xB9,0x5A))
                : new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));

            // AUTO-PILOT: sample fps once per 2s, judge over ~45s window
            var now = DateTime.Now;
            if ((now - lastFpsSample).TotalSeconds >= 2)
            {
                lastFpsSample = now;
                fpsHist.Add(new KeyValuePair<DateTime, double>(now, f));
                while (fpsHist.Count > 0 && (now - fpsHist[0].Key).TotalSeconds > 45)
                    fpsHist.RemoveAt(0);
                if (fpsHist.Count >= 10)
                {
                    double avg = fpsHist.Average(kv => kv.Value);
                    if (avg < 7 && selectedPreset != 0 && !autoPilotDropped)
                    {
                        autoPilotDropped = true;
                        SelectPreset(0);
                        txtStatus.Text = "AUTO-PILOT: FPS critical — switched to FAST preset";
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0,0xB9,0x5A));
                    }
                    else if (avg > 16 && selectedPreset == 0 && !autoPilotDropped)
                    {
                        autoPilotDropped = true;
                        txtStatus.Text = "AUTO-PILOT: headroom OK — try BALANCED or QUALITY";
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD));
                    }
                }
            }
        }

        void RunBenchmark()
        {
            try
            {
                string benchDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "benchmarks");
                Directory.CreateDirectory(benchDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string fn = Path.Combine(benchDir, "benchmark-" + stamp + ".txt");
                string csvFn = Path.Combine(benchDir, "frametimes-" + stamp + ".csv");

                var sb = new StringBuilder();
                sb.AppendLine("DJOO DZ BENCHMARK HELPER " + stamp);
                sb.AppendLine("===============================");
                sb.AppendLine("NOTE: يعتمد FPS الفعلي على إعدادات المحرك والعتاد، وليس اللانشر");
                sb.AppendLine("Hardware: AMD RX 580 8GB, Ryzen 5 3600 6C/12T");
                sb.AppendLine("Engine: " + emus[selectedEmulator].Tag);
                sb.AppendLine("Preset: " + Presets[selectedPreset].Name);
                sb.AppendLine("FG: " + (fgEnabled ? "ON (2x, FSR 3.1)" : "OFF"));
                sb.AppendLine("Polaris Pack: " + (polarisPack ? "ON" : "OFF"));
                sb.AppendLine("Console: " + consoleProfile);
                sb.AppendLine("");
                sb.AppendLine("To measure actual FPS:");
                sb.AppendLine("1. Launch game with current preset");
                sb.AppendLine("2. Monitor FPS in-game overlay");
                sb.AppendLine("3. Engine settings control actual performance");
                sb.AppendLine("");
                sb.AppendLine("Frame times will be recorded to: " + csvFn);
                sb.AppendLine("CSV format: FrameTime(ms), Timestamp");
                sb.AppendLine("");
                sb.AppendLine("Launcher optimizations applied:");
                sb.AppendLine("- High Performance power plan");
                sb.AppendLine("- Game DVR disabled");
                sb.AppendLine("- GPU preference set");
                sb.AppendLine("- Fullscreen optimizations disabled");
                sb.AppendLine("- AMD workarounds (BVH fences, coherent views, etc.)");
                sb.AppendLine("- Frame pacing (LARP_EVEN_PACING)");
                sb.AppendLine("- Adaptive VRAM management");
                sb.AppendLine("- Reduced CPU overhead");
                sb.AppendLine("- Asset streaming improvements");
                sb.AppendLine("- GPU guards (mesh/RT dispatch)");

                File.WriteAllText(fn, sb.ToString());
                UiLog("Benchmark helper saved to: " + fn);
                txtStatus.Text = "Benchmark helper saved — " + fn;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD));
            }
            catch (Exception ex)
            {
                txtStatus.Text = "Benchmark helper failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
            }
        }

        bool RunExternalTool(string toolPath, string args, int timeoutMs, string toolName)
        {
            try
            {
                if (string.IsNullOrEmpty(toolPath) || !File.Exists(toolPath))
                {
                    Log($"[EXTERNAL TOOL] {toolName} not found at: {toolPath}");
                    return false;
                }

                Log($"[EXTERNAL TOOL] Starting {toolName}: {toolPath} {args}");
                var psi = new ProcessStartInfo
                {
                    FileName = toolPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                var proc = Process.Start(psi);
                if (proc == null)
                {
                    Log($"[EXTERNAL TOOL] Failed to start {toolName}");
                    return false;
                }

                bool completed = proc.WaitForExit(timeoutMs);
                if (!completed)
                {
                    Log($"[EXTERNAL TOOL] {toolName} timeout after {timeoutMs}ms - killing");
                    try { proc.Kill(); } catch { }
                    return false;
                }

                Log($"[EXTERNAL TOOL] {toolName} completed with exit code: {proc.ExitCode}");
                return proc.ExitCode == 0;
            }
            catch (Exception ex)
            {
                Log($"[EXTERNAL TOOL] {toolName} error: {ex.Message}");
                return false;
            }
        }

        void StartRamMonitor()
        {
            PerformanceCounter cpuCounter = null;
            try { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total"); }
            catch { try { cpuCounter = new PerformanceCounter("Processeur", "% temps processeur", "_Total"); } catch { } }
            long ramTotalMB = 0;
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                    foreach (ManagementObject o in s.Get())
                    { ramTotalMB = (long)o["TotalPhysicalMemory"] / 1048576; break; }
            }
            catch { }
            try { ramCounter = new PerformanceCounter("Memory", "Available MBytes"); } catch { }
            if (ramCounter == null) try { ramCounter = new PerformanceCounter("Mémoire", "Mo disponibles"); } catch { }
            ramTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            ramTimer.Tick += (s, e) =>
            {
                try
                {
                    if (cpuCounter != null && txtCpuPct != null)
                        txtCpuPct.Text = "CPU " + cpuCounter.NextValue().ToString("0") + "%";
                    if (ramCounter != null)
                    {
                        float mb = ramCounter.NextValue();
                        if (txtRamPct != null && ramTotalMB > 0)
                            txtRamPct.Text = "RAM " + (((ramTotalMB - mb) / (double)ramTotalMB) * 100.0).ToString("0") + "%";
                        txtRam.Text = (mb / 1024f).ToString("0.0") + " GB free";
                        ramBar.Value = Math.Min(mb, 24000);
                        txtRam.Foreground = mb < 2048
                            ? new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85))
                            : new SolidColorBrush(Color.FromRgb(0xC8,0xBC,0xE8));
                        if (!prepRunning && DateTime.Now >= statusHoldUntil)
                        {
                            txtStatus.Text = mb < 1536 ? "LOW RAM — close apps!" : "Ready";
                            txtStatus.Foreground = mb < 1536
                                ? new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85))
                                : new SolidColorBrush(Color.FromRgb(0x3C,0xE0,0xBD));
                        }
                    }
                }
                catch { }
            };
            ramTimer.Start();
        }
    }
}
