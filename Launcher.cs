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
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DjooDz
{
    class Emulator
    {
        public string Name, ExePath, WorkDir, Args, DataDir, CacheDir, Tag, Url, EngineDir, LegacyDir, GameExe;
        public string Sha256;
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
                Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x0D, 0x0A, 0x16)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x21, 0x48)),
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
                Text = "✕", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x84, 0xA8)),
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
                Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x84, 0xA8)),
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
                ? new SolidColorBrush(Color.FromRgb(0x3C, 0xE0, 0xBD))
                : LiveStats.Fps >= 8
                ? new SolidColorBrush(Color.FromRgb(0xF0, 0xB9, 0x5A))
                : new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
            tVramVal.Text = LiveStats.Vram;
            tPipesVal.Text = LiveStats.Pipes;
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
        static string ResolvedGameDir = @"E:\GTA VI";
        static string GamePathFile => Path.Combine(LocalDjooDir, "game-path.txt");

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
            // E1 = stable v0.8.8 fallback; E1X = experimental v0.8.9 (diagnostics only).
            string dz1 = FirstExistingDir(Path.Combine(BundledRoot, "e1-v0.8.8-stable"), Path.Combine(EnginesRoot, "e1-v0.8.8-stable"),
                                          Path.Combine(BundledRoot, "e1"), Path.Combine(EnginesRoot, "e1"));
            string dz1x = FirstExistingDir(Path.Combine(BundledRoot, "e1"), Path.Combine(EnginesRoot, "e1"));
            string dz2 = FirstExistingDir(Path.Combine(BundledRoot, "d2"), Path.Combine(EnginesRoot, "d2"));
            string dz3 = FirstExistingDir(Path.Combine(BundledRoot, "t3"), Path.Combine(EnginesRoot, "t3"));

            var e1 = new Emulator {
                Name = "DJOO E1", Tag = "e1", EngineDir = dz1,
                Url = "https://github.com/cgz12345/vodka-legacy/releases/download/v0.8.8/vodka-nomesh-v0.8.8-win64.zip",
                Sha256 = "5bae52410780a4f5446ac9d705e174f38271b0d4c90e0e66b4303fff6812b8cd",
                Args = "run --execute --console series-s \"E:\\GTA VI\\game_scarlett_master.exe\"",
                DirectLaunch = true,
                ExeCandidates = new[] { "runtime.exe", "vodka.exe" },
            };
            var e1x = new Emulator {
                Name = "DJOO E1X", Tag = "e1x", EngineDir = dz1x,
                Url = "",
                Args = "run --execute --console series-s \"E:\\GTA VI\\game_scarlett_master.exe\"",
                DirectLaunch = true,
                ExeCandidates = new[] { "runtime.exe", "vodka.exe" },
            };
            var e2 = new Emulator {
                Name = "DJOO D2", Tag = "d2", EngineDir = dz2,
                Url = "https://github.com/bymsec/victory-rx580/releases/download/v0.3.5/OldWolf-rx580-simo.zip",
                Args = "run --execute --console series-s \"E:\\GTA VI\\game_scarlett_master.exe\"",
                DirectLaunch = true,
                ExeCandidates = new[] { "runtime.exe", "victory.exe" },
            };
            var e3 = new Emulator {
                Name = "DJOO T3", Tag = "t3", EngineDir = dz3,
                Url = "https://github.com/mateuspserra/LMScenova-Larp/releases/download/v1.2.0/LMScenova-Larp-1.2.0.zip",
                Sha256 = "109d4f83521217d02dfaa8799101fa90233ee21bcff4bbd6fdf8e7322e14fb3d",
                Args = "run --execute --console series-s \"E:\\GTA VI\\game_scarlett_master.exe\"",
                DirectLaunch = true,
                ExeCandidates = new[] { "runtime.exe", "Scenova-Larp.exe", "LMScenova-Larp.exe" },
            };

            // Prefer C:\GTA VI so a moved SSD copy wins over an old HDD copy on E:.
            var gameDirs = new List<string>();
            try
            {
                if (File.Exists(GamePathFile))
                {
                    string savedPath = File.ReadAllText(GamePathFile).Trim();
                    if (savedPath.Length > 0) gameDirs.Add(savedPath);
                }
            }
            catch { }
            gameDirs.AddRange(new[] {
                @"C:\GTA VI", @"E:\GTA VI",
                Path.Combine(Base2026, "GTA VI"), Path.Combine(Desktop, "GTA VI")
            });
            string gamePath = gameDirs[0];
            string gameExe = Path.Combine(gamePath, "game_scarlett_master.exe");
            foreach (string candidate in gameDirs)
            {
                string candidateExe = Path.Combine(candidate, "game_scarlett_master.exe");
                if (File.Exists(candidateExe))
                {
                    gamePath = candidate;
                    gameExe = candidateExe;
                    break;
                }
            }
            ResolvedGameDir = gamePath;

            // Update args with validated path
            string validatedArgs = $"run --execute --console series-s \"{gameExe}\"";
            e1.Args = validatedArgs;
            e1x.Args = validatedArgs;
            e2.Args = validatedArgs;
            e3.Args = validatedArgs;

            // prefer bundled engines; fall back to dev-machine legacy paths
            string l1 = Path.Combine(Base2026, @"VodkaLegacy-v0.8.8");
            string l2 = Path.Combine(Base2026, @"OldWolf-v0.3.5");
            string l3 = Path.Combine(Base2026, @"Joudzad\Joudzad-v1.0");

            e1.LegacyDir=l1; Resolve(e1, l1, new[] { "runtime.exe", "vodka.exe" }, true);
            // e1x must never fall back to the v0.8.8 legacy dir — its own engine dir is the only valid source
            e1x.LegacyDir=dz1x; Resolve(e1x, dz1x, new[] { "runtime.exe", "vodka.exe" }, true);
            e2.LegacyDir=l2; Resolve(e2, l2, new[] { "runtime.exe", "victory.exe", "OldWolf.exe" }, true);
            e3.LegacyDir=l3; Resolve(e3, l3, new[] { "runtime.exe", "Scenova-Larp.exe", "LMScenova-Larp.exe" }, true);
            return new[] { e1, e2, e3, e1x };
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
        bool prepRunning;
        DateTime prepStart;
        string prepLogPath;
        System.Windows.Threading.DispatcherTimer prepTimer;
        TextBlock txtLiveFps, txtLiveFpsSub, txtVram, txtPipes, txtHitch;
        ProgressBar prepBar;
        ProgressBar vramBar;
        FrameworkElement pageHome, pageSettings, pageAbout;
        Button btnNavHome, btnNavSettings, btnNavAbout, btnConsoleS, btnConsoleX;
        Button btnOpenEngine, btnOpenLogs, btnOpenGame, btnBrowseGame, btnOverlay, btnReport, btnUpdate, btnUpdateBanner;
        TextBlock txtGamePath;
        Button btnBenchmark;
        CheckBox chkCloseAfterLaunch, chkMinimizeToTray;
        OverlayWindow overlay;
        string pendingUpdateVersion;
        Button[] socialBtns;
        Button[] dlBtns;
        TextBlock[] setEmuStatus;
        TextBlock[] setEmuPath;
        Image imgLogoAbout, imgHeroBg;
        string consoleProfile = "series-s";
        Emulator[] emus;
        // RX 580 2048SP + reported single-digit FPS: start with the lowest workload.
        int selectedPreset = 3;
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
        LaunchProfile[] launchProfiles;
        LaunchProfile currentLaunchProfile;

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
                json += "  \"MinimizeToTray\": " + minimizeToTray.ToString().ToLower() + "\n";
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
            emus = Emulators();
            using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                win = (Window)XamlReader.Load(s);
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

            LoadSettings();
            Wire();
            LoadLogo();
            DetectSystem();
            AutoSelectEmulator();
            SelectPreset(3);
            ShowPage(0);
            HighlightConsole();
            StartRamMonitor();
            StartLogMonitor();
            string existingLog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log");
            if (File.Exists(existingLog)) sessionLogPath = existingLog;

            app.MainWindow = win;
            app.Run(win);
        }

        void Wire()
        {
            emuBtns = new[] { (Button)win.FindName("BtnEmu0"), (Button)win.FindName("BtnEmu1"), (Button)win.FindName("BtnEmu2"), (Button)win.FindName("BtnEmu3") };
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
            btnBrowseGame = (Button)win.FindName("BtnBrowseGame");
            txtGamePath = (TextBlock)win.FindName("TxtGamePath");
            txtGamePath.Text = ResolvedGameDir;
            btnBrowseGame.Click += (s, e) => BrowseGameDirectory();
            btnOverlay = (Button)win.FindName("BtnOverlay");
            btnReport = (Button)win.FindName("BtnReport");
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
                (Button)win.FindName("BtnSocialGh"), (Button)win.FindName("BtnDonate") };
            setEmuStatus = new[] {
                (TextBlock)win.FindName("SetEmu0Status"), (TextBlock)win.FindName("SetEmu1Status"),
                (TextBlock)win.FindName("SetEmu2Status"), (TextBlock)win.FindName("SetEmu3Status") };
            setEmuPath = new[] {
                (TextBlock)win.FindName("SetEmu0Path"), (TextBlock)win.FindName("SetEmu1Path"),
                (TextBlock)win.FindName("SetEmu2Path"), (TextBlock)win.FindName("SetEmu3Path") };
            imgHeroBg = (Image)win.FindName("ImgHeroBg");
            dlBtns = new[] { (Button)win.FindName("BtnDl0"), (Button)win.FindName("BtnDl1"), (Button)win.FindName("BtnDl2"), (Button)win.FindName("BtnDl3") };
            imgLogoAbout = (Image)win.FindName("ImgLogoAbout");
            fastSel = (Border)win.FindName("FastSel");
            balSel = (Border)win.FindName("BalSel");
            qualSel = (Border)win.FindName("QualSel");
            potSel = (Border)win.FindName("PotSel");
            fastBadge = (Border)win.FindName("FastBadge");
            balBadge = (Border)win.FindName("BalBadge");
            qualBadge = (Border)win.FindName("QualBadge");
            potBadge = (Border)win.FindName("PotBadge");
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
            btnOpenEngine.Click += (s, e) => OpenExplorer(emus[selectedEmulator].WorkDir);
            btnOpenLogs.Click += (s, e) => OpenExplorer(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "session.log"));
            btnOpenGame.Click += (s, e) => OpenExplorer(ResolvedGameDir);
            btnOverlay.Click += (s, e) => ToggleOverlay();
            btnReport.Click += (s, e) => MakeDiagnostics();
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
                            if (tb != null) tb.Text = "UPDATE v" + pendingUpdateVersion + " AVAILABLE";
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
            string hp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hero_user2.jpg");
            if (!File.Exists(hp)) hp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hero_user.jpg");
            if (!File.Exists(hp)) hp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hero_band.png");
            if (!File.Exists(hp)) hp = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hero.jpg");
            if (File.Exists(hp) && imgHeroBg != null)
            {
                var hb = new BitmapImage();
                hb.BeginInit(); hb.UriSource = new Uri(hp); hb.CacheOption = BitmapCacheOption.OnLoad; hb.EndInit();
                imgHeroBg.Source = hb;
            }
        }

        void HighlightPreset()
        {
            var sel = new[] { fastSel, balSel, qualSel, potSel };
            var badge = new[] { fastBadge, balBadge, qualBadge, potBadge };
            for (int i = 0; i < sel.Length; i++)
            {
                sel[i].BorderThickness = new Thickness(i == selectedPreset ? 2 : 0);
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
            UiLog("PRESET " + Presets[i].Name);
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
            if (em.Tag == "t3") WriteStreamBudget(em);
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
            // The user's recorded comparison favored T3 (~11 FPS vs. 7–10 on E1).
            // Prefer it when installed; fall back to E1 rather than silently downloading
            // or assuming that community benchmarks predict this PC's performance.
            int preferred = File.Exists(emus[2].ExePath) ? 2 : 0;
            if (!File.Exists(emus[preferred].ExePath))
            {
                // Never auto-pick E1X: it is an experimental/diagnostic build.
                int installed = Array.FindIndex(emus, 0, 3, em => File.Exists(em.ExePath));
                if (installed >= 0) preferred = installed;
            }
            SelectEmulator(preferred);
            txtVersion.Text = "v0.3.0";
            UiLog(preferred == 2
                ? "Default engine T3 selected (previous user-reported comparison; performance may vary)"
                : "Default engine selected from installed engines; T3 was not available locally");
        }

        void SelectEmulator(int i)
        {
            selectedEmulator = i;
            for (int k = 0; k < emuBtns.Length; k++)
            {
                bool on = k == i;
                emuBtns[k].Background = new SolidColorBrush(on
                    ? Color.FromRgb(0x2A, 0x1F, 0x4D)
                    : Color.FromRgb(0x14, 0x10, 0x20));
                emuBtns[k].BorderBrush = new SolidColorBrush(on
                    ? Color.FromRgb(0xA7, 0x8B, 0xFA)
                    : Color.FromRgb(0x2B, 0x21, 0x48));
            }
            txtEngine.Text = emus[i].Tag;
            // version badge from the engine's own VERSION.txt
            try
            {
                string vf = Path.Combine(emus[i].WorkDir ?? emus[i].EngineDir, "VERSION.txt");
                txtVersion.Text = File.Exists(vf) ? File.ReadAllText(vf).Trim() : emus[i].Name;
            }
            catch { txtVersion.Text = emus[i].Name; }
            ApplyPreset();
        }

        void ShowPage(int i)
        {
            pageHome.Visibility = i == 0 ? Visibility.Visible : Visibility.Collapsed;
            pageSettings.Visibility = i == 1 ? Visibility.Visible : Visibility.Collapsed;
            pageAbout.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
            var labels = new[] { btnNavHome, btnNavSettings, btnNavAbout };
            for (int k = 0; k < 3; k++)
            {
                bool on = k == i;
                labels[k].Foreground = new SolidColorBrush(on
                    ? Color.FromRgb(0xF5, 0xF2, 0xFF)
                    : Color.FromRgb(0x8B, 0x84, 0xA8));
                labels[k].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (i == 1) FillSettingsStatus();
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
                b.Background = new SolidColorBrush(on ? Color.FromRgb(0x2A, 0x1F, 0x4D) : Color.FromRgb(0x14, 0x10, 0x20));
                b.BorderBrush = new SolidColorBrush(on ? Color.FromRgb(0xA7, 0x8B, 0xFA) : Color.FromRgb(0x2B, 0x21, 0x48));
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

        static void VerifyArchiveHash(string archivePath, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(expectedSha256)) return;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var stream = File.OpenRead(archivePath))
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 check failed; the engine archive was not installed.");
            }
        }

        void DownloadEngine(int idx)
        {
            var e = emus[idx];
            if (string.IsNullOrEmpty(e.Url)) return;
            setEmuStatus[idx].Text = "DOWNLOADING…";
            setEmuStatus[idx].Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xB9, 0x5A));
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
                    VerifyArchiveHash(zip, e.Sha256);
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
                        setEmuStatus[idx].Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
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
                    ? Color.FromRgb(0x3C, 0xE0, 0xBD) : Color.FromRgb(0xFF, 0x7A, 0x85));
                setEmuPath[i].Text = ok ? emus[i].ExePath : "not installed";
                setEmuPath[i].ToolTip = emus[i].ExePath;
            }
        }

        void BrowseGameDirectory()
        {
            try
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Select the folder containing game_scarlett_master.exe. An SSD can reduce asset-streaming hitches.";
                    dialog.SelectedPath = ResolvedGameDir;
                    dialog.ShowNewFolderButton = false;
                    if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

                    string exe = Path.Combine(dialog.SelectedPath, "game_scarlett_master.exe");
                    if (!File.Exists(exe))
                    {
                        MessageBox.Show("That folder does not contain game_scarlett_master.exe.",
                            "Invalid game folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }

                    ResolvedGameDir = Path.GetFullPath(dialog.SelectedPath);
                    Directory.CreateDirectory(LocalDjooDir);
                    File.WriteAllText(GamePathFile, ResolvedGameDir);
                    string args = "run --execute --console series-s \"" + exe + "\"";
                    foreach (var em in emus)
                    {
                        em.Args = args;
                        Resolve(em, em.LegacyDir, em.ExeCandidates, em.DirectLaunch);
                    }
                    txtGamePath.Text = ResolvedGameDir;
                    FillSettingsStatus();
                    ApplyPreset();
                    UiLog("GAME PATH set to " + ResolvedGameDir);
                    txtStatus.Text = "Game folder updated";
                    txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C, 0xE0, 0xBD));
                }
            }
            catch (Exception ex)
            {
                txtStatus.Text = "Could not set game folder: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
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

        void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (prepRunning) return;
            var em = emus[selectedEmulator];
            if (!File.Exists(em.ExePath))
            {
                txtStatus.Text = "Engine not found";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85));
                return;
            }
            ApplyPreset();
            if ((em.Tag == "d2" || em.Tag.StartsWith("e1")) && !File.Exists(PrepMarker(em.Tag)))
            {
                PrepareShaders(em);
                return;
            }
            LaunchEngine(em);
        }

        static string PrepMarker(string tag) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "djoodz", "prep-" + tag + ".done");

        void SetPlayBusy(bool busy)
        {
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
            var purple = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
            var white = new SolidColorBrush(Color.FromRgb(0xF5, 0xF2, 0xFF));
            btnPlay.Content = new StackPanel {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = {
                    new TextBlock {
                        Text = busy ? "⏳" : "▶", FontSize = busy ? 20 : 22,
                        Foreground = busy ? amber : purple,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0) },
                    new TextBlock {
                        Text = busy ? "PREPARING…" : "PLAY",
                        FontSize = busy ? 18 : 21, FontWeight = FontWeights.Bold,
                        Foreground = busy ? amber : white,
                        VerticalAlignment = VerticalAlignment.Center }
                }
            };
        }

        void PrepareShaders(Emulator em)
        {
            prepRunning = true;
            btnPlay.IsEnabled = false;
            SetPlayBusy(true);
            bool isD2 = em.Tag == "d2";
            prepStart = DateTime.Now;
            prepBar.Visibility = Visibility.Visible;
            prepTimer?.Stop();
            prepTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            prepTimer.Tick += (s, ea) =>
            {
                var el = DateTime.Now - prepStart;
                string prog = PrepProgressSnippet();
                txtStatus.Text = (isD2 ? "D2" : "E1") + " first run: translating shaders… (" +
                    (int)el.TotalMinutes + " min " + el.Seconds + " s)" +
                    (prog.Length > 0 ? " — " + prog : " — keep DjooDz open");
            };
            prepTimer.Start();
            txtStatus.Text = (isD2 ? "D2" : "E1") + " first run: translating shaders (~5-15 min, once)…";
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF5,0xA6,0x23));
            try
            {
                var psi = new ProcessStartInfo {
                    FileName = em.ExePath,
                    WorkingDirectory = em.WorkDir,
                    Arguments = isD2
                        ? "shaders --jobs 6 \"" + Path.GetDirectoryName(em.GameExe) + "\""
                        : "prepare-shaders --prepare-mode balanced",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                if (isD2)
                {
                    psi.EnvironmentVariables["VICTORY_GAME_DIR"] = Path.GetDirectoryName(em.GameExe);
                    psi.EnvironmentVariables["VICTORY_CACHE_DIR"] = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory", "cache");
                    psi.EnvironmentVariables["VICTORY_DATA_DIR"] = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory", "data");
                }
                else
                {
                    psi.EnvironmentVariables["LARP_HOME"] = em.WorkDir;
                    psi.EnvironmentVariables["LARP_DATA_DIR"] = em.DataDir;
                    psi.EnvironmentVariables["LARP_CACHE_DIR"] = em.CacheDir;
                    psi.EnvironmentVariables["LARP_GAME_DIR"] = Path.GetDirectoryName(em.GameExe);
                }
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
                ? Color.FromRgb(0x5E, 0xEA, 0xD4) : Color.FromRgb(0x8B, 0x84, 0xA8));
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
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xB9, 0x5A));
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
                ? Color.FromRgb(0x5E, 0xEA, 0xD4) : Color.FromRgb(0x8B, 0x84, 0xA8));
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
            txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xB9, 0x5A));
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
                if (em.DirectLaunch)
                {
                    if (em.Tag == "d2")
                        ApplyVictoryEnv(psi);
                    else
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
                        // DjooDz purple/gold overlay theme (F9 HUD, F10 menu, pipeline banner)
                        psi.EnvironmentVariables["LARP_OVERLAY_THEME"] =
                            "bg=#080C14;bg-elevated=#0D0A18;surface=#141020;surface-hover=#1D1733;" +
                            "border=#2B2148;border-strong=#4A3A7A;fg=#F5F2FF;fg-muted=#C4BCE4;fg-subtle=#8B84A8;" +
                            "accent=#A78BFA;ok=#5EEAD4;warn=#F0B95A;danger=#FF7A85";
                        psi.EnvironmentVariables["LARP_OVERLAY_OPACITY"] = "85";
                        // Frame generation: conservative native MVFG 2x setting (env wins over ini).
                        if (fgEnabled)
                        {
                            // Keep the multiplier conservative on Polaris; 3x was experimental and
                            // can worsen latency/frame pacing when native FPS is low.
                            psi.EnvironmentVariables["LARP_FRAME_GENERATION"] = "2x";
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
                    proc.Exited += (s, ea) => {
                        int code = -1;
                        try { code = proc.ExitCode; } catch { }
                        UiLog(em.Tag.ToUpperInvariant() + " exited — code " + code);
                        Log($"[LAUNCH] {em.Tag.ToUpperInvariant()} exited — code {code}");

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
            psi.EnvironmentVariables["VICTORY_GAME_DIR"] = Path.GetDirectoryName(emus[selectedEmulator].GameExe);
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
                    txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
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
            // fps is sorted ascending: the slowest 1% are at the start of the array.
            int slow = Math.Max(1, (int)Math.Ceiling(fps.Length * 0.01));
            double low1 = fps.Take(slow).Average();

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
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x3C, 0xE0, 0xBD));
            }
            catch (Exception ex)
            {
                txtStatus.Text = "Diagnostics failed: " + ex.Message;
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
            }
        }

        const string vramWarn = "⚠ VRAM >7.4GB — drop to a lower preset";
        const string AppVersion = "0.6.0";
        const string UpdateManifestUrl = "https://github.com/djoo92/DjooDz-GTA6-PC-Launcher/releases/latest/download/update.json";

        void CheckUpdate()
        {
            if (string.IsNullOrEmpty(UpdateManifestUrl))
            {
                txtStatus.Text = "You're on v" + AppVersion + " — auto-update not configured yet";
                txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x84, 0xA8));
                return;
            }
            txtStatus.Text = "Checking for updates…";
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
                    { Application.Current.Dispatcher.Invoke(() => { txtStatus.Text = "Up to date — v" + AppVersion; }); return; }

                    Application.Current.Dispatcher.Invoke(() => { txtStatus.Text = "Update v" + newVer + " found — downloading…"; });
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
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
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
            var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x85));
            var amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xA6, 0x23));
            var purple = new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD));
            var dim = new SolidColorBrush(Color.FromRgb(0x8B, 0x84, 0xA8));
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
                                : new SolidColorBrush(Color.FromRgb(0xB9,0xC8,0xE4));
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
                                : new SolidColorBrush(Color.FromRgb(0xB9,0xC8,0xE4));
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
                    if (avg < 7 && !autoPilotDropped)
                    {
                        // Do not rewrite game settings mid-session; recommend the next safe step.
                        autoPilotDropped = true;
                        txtStatus.Text = selectedPreset == 3
                            ? "LOW FPS on POTATO: investigate HDD streaming, thermals and shader compilation"
                            : "LOW FPS: try POTATO on the next launch; current session unchanged";
                        txtStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xF0,0xB9,0x5A));
                    }
                    else if (avg > 16 && (selectedPreset == 0 || selectedPreset == 3) && !autoPilotDropped)
                    {
                        autoPilotDropped = true;
                        txtStatus.Text = "FPS headroom detected — try FAST next launch if frame pacing stays smooth";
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
            try { ramCounter = new PerformanceCounter("Memory", "Available MBytes"); } catch { }
            ramTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            ramTimer.Tick += (s, e) =>
            {
                try
                {
                    if (ramCounter != null)
                    {
                        float mb = ramCounter.NextValue();
                        txtRam.Text = (mb / 1024f).ToString("0.0") + " GB free";
                        ramBar.Value = Math.Min(mb, 24000);
                        txtRam.Foreground = mb < 2048
                            ? new SolidColorBrush(Color.FromRgb(0xFF,0x7A,0x85))
                            : new SolidColorBrush(Color.FromRgb(0xB9,0xC8,0xE4));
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
