// AudioExtractor.cs - Extract audio from video with optional AI voice separation
// Mode 1: Audio only (FFmpeg) -> seg.ogg
// Mode 2: Vocals + Background (Python) -> seg.ogg, seg_people.ogg, seg_background.ogg
// Mode 3: Role-separated + Background (Python) -> seg.ogg, seg_male.ogg, seg_female.ogg, seg_background.ogg
//
// UI mode: double-click to open settings dialog
// CLI mode: AudioExtractor.exe <video> <start_ms> <end_ms> <output.ogg> [--mode N]
//
// Compile: csc /out:AudioExtractor.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll AudioExtractor.cs

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

class AudioExtractor
{
    [DllImport("kernel32.dll")] static extern bool AllocConsole();
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    // ==================== Configuration ====================

    class Config
    {
        public int mode = 1;
        public string pythonScript = "";
        public string hfToken = "";
    }

    static string ConfigPath()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AudioExtractor.json");
    }

    static Config LoadConfig()
    {
        Config cfg = new Config();
        string path = ConfigPath();
        if (!File.Exists(path)) return cfg;
        try
        {
            string[] lines = File.ReadAllLines(path);
            foreach (string line in lines)
            {
                string t = line.Trim().TrimEnd(',');
                if (t.Contains("\"mode\""))
                {
                    string v = t.Split(':')[1].Trim();
                    int m; if (int.TryParse(v, out m)) cfg.mode = m;
                }
                else if (t.Contains("\"pythonScript\""))
                {
                    int ci = t.IndexOf(':');
                    cfg.pythonScript = t.Substring(ci + 1).Trim().Trim('"');
                }
                else if (t.Contains("\"hfToken\""))
                {
                    int ci = t.IndexOf(':');
                    cfg.hfToken = t.Substring(ci + 1).Trim().Trim('"');
                }
            }
        }
        catch { }
        return cfg;
    }

    static void SaveConfig(Config cfg)
    {
        string json = "{\r\n" +
            "  \"mode\": " + cfg.mode + ",\r\n" +
            "  \"pythonScript\": \"" + cfg.pythonScript.Replace("\\", "\\\\") + "\",\r\n" +
            "  \"hfToken\": \"" + cfg.hfToken + "\"\r\n" +
            "}";
        File.WriteAllText(ConfigPath(), json);
    }

    // ==================== Entry Point ====================

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ExtractorForm());
            return 0;
        }

        // CLI mode - allocate console for output
        AllocConsole();

        // Load config first - use its mode as default (UI saves it)
        Config cfg = LoadConfig();
        int mode = cfg.mode;
        string hfToken = null;

        // Parse optional flags
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--mode" && i + 1 < args.Length)
            {
                int.TryParse(args[i + 1], out mode);
                Array.Copy(args, i + 2, args, i, args.Length - i - 2);
                Array.Resize(ref args, args.Length - 2);
                i--;
            }
            else if (args[i] == "--hf_token" && i + 1 < args.Length)
            {
                hfToken = args[i + 1];
                Array.Copy(args, i + 2, args, i, args.Length - i - 2);
                Array.Resize(ref args, args.Length - 2);
                i--;
            }
        }

        if (args.Length < 4)
        {
            Console.Error.WriteLine("Usage: AudioExtractor.exe <video> <start_ms> <end_ms> <output.ogg> [--mode N] [--hf_token T]");
            return 1;
        }

        string videoPath = args[0];
        long startMs = long.Parse(args[1]);
        long endMs = long.Parse(args[2]);
        // 4th arg is output path - derive output_dir and seg_name from it
        string outPath = args[3];
        string outputDir = Path.GetDirectoryName(outPath);
        string segName = Path.GetFileNameWithoutExtension(outPath);

        if (mode >= 2)
        {
            if (!File.Exists(cfg.pythonScript))
            {
                Console.Error.WriteLine("ERROR: Python script not found: " + cfg.pythonScript);
                Console.Error.WriteLine("Please run AudioExtractor.exe (double-click) to configure the script path.");
                return 10;
            }
            if (string.IsNullOrEmpty(hfToken)) hfToken = cfg.hfToken;
        }

        try
        {
            var ext = new AudioExtractor();
            return ext.RunExtraction(videoPath, startMs, endMs, outputDir, segName, mode, hfToken, true);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return 9;
        }
    }

    // ==================== Extraction Logic ====================

    int RunExtraction(string videoPath, long startMs, long endMs, string outputDir, string segName, int mode, string hfToken, bool verbose)
    {
        if (!File.Exists(videoPath))
        {
            Console.Error.WriteLine("ERROR: Video file not found: " + videoPath);
            return 2;
        }
        if (endMs <= startMs)
        {
            Console.Error.WriteLine("ERROR: end_ms must be greater than start_ms");
            return 4;
        }
        if (!Directory.Exists(outputDir))
        {
            try { Directory.CreateDirectory(outputDir); }
            catch (Exception e) { Console.Error.WriteLine("ERROR: Cannot create output directory: " + e.Message); return 5; }
        }

        double durationSec = (endMs - startMs) / 1000.0;
        if (verbose)
        {
            Console.WriteLine("AudioExtractor - Mode " + mode);
            Console.WriteLine("  Video: " + videoPath);
            Console.WriteLine("  Range: " + startMs + "ms - " + endMs + "ms (" + durationSec.ToString("F1") + "s)");
            Console.WriteLine("  Segment: " + segName);
            Console.WriteLine("  Output: " + outputDir);
        }

        switch (mode)
        {
            case 1: return ExtractAudioOnly(videoPath, startMs, endMs, outputDir, segName, verbose);
            case 2: return ExtractVocalsBackground(videoPath, startMs, endMs, outputDir, segName, hfToken, verbose);
            case 3: return ExtractRoleSeparated(videoPath, startMs, endMs, outputDir, segName, hfToken, verbose);
            default: Console.Error.WriteLine("ERROR: Unknown mode " + mode); return 11;
        }
    }

    // Mode 1: FFmpeg audio extraction -> OGG
    int ExtractAudioOnly(string videoPath, long startMs, long endMs, string outputDir, string segName, bool verbose)
    {
        string outputPath = Path.Combine(outputDir, segName + ".ogg");
        double startSec = startMs / 1000.0;
        double durationSec = (endMs - startMs) / 1000.0;

        string ffmpegArgs = string.Format(
            "-y -ss {0:F3} -i \"{1}\" -t {2:F3} -vn -acodec libvorbis -q:a 3 -ar 22050 -ac 1 \"{3}\"",
            startSec, videoPath, durationSec, outputPath);

        string ffmpeg = FindFFmpeg();
        if (ffmpeg == null) { Console.Error.WriteLine("ERROR: FFmpeg not found."); return 6; }
        if (verbose) Console.WriteLine("  FFmpeg: " + ffmpeg);

        int rc = RunProcess(ffmpeg, ffmpegArgs);
        if (rc != 0) { Console.Error.WriteLine("ERROR: FFmpeg failed (code " + rc + ")"); return 7; }
        if (!File.Exists(outputPath)) { Console.Error.WriteLine("ERROR: Output not created"); return 8; }

        long kb = new FileInfo(outputPath).Length / 1024;
        Console.WriteLine("SUCCESS: " + outputPath + " (" + kb + " KB)");
        return 0;
    }

    // Mode 2: Vocals + Background
    int ExtractVocalsBackground(string videoPath, long startMs, long endMs, string outputDir, string segName, string hfToken, bool verbose)
    {
        Config cfg = LoadConfig();
        string scriptDir = Path.GetDirectoryName(cfg.pythonScript);

        // Prefer venv Python (has all dependencies)
        string python = FindVenvPython(scriptDir);
        if (python == null) python = FindPython();
        if (python == null) { Console.Error.WriteLine("ERROR: Python not found."); return 12; }

        string extractPy = Path.Combine(scriptDir, "extract.py");
        if (!File.Exists(extractPy)) { Console.Error.WriteLine("ERROR: extract.py not found at: " + extractPy); return 13; }

        string args = string.Format("\"{0}\" {1} {2} \"{3}\" \"{4}\" --mode 2 --hf_token {5}",
            videoPath, startMs, endMs, outputDir, segName, hfToken ?? cfg.hfToken);

        if (verbose) Console.WriteLine("  Python: " + python);
        if (verbose) Console.WriteLine("  Script: " + extractPy);

        int rc = RunProcess(python, "\"" + extractPy + "\" " + args);
        if (rc != 0) { Console.Error.WriteLine("ERROR: Python script failed (code " + rc + ")"); return rc; }

        // Verify outputs
        string segOgg = Path.Combine(outputDir, segName + ".ogg");
        string people = Path.Combine(outputDir, segName + "_people.ogg");
        string bg = Path.Combine(outputDir, segName + "_background.ogg");
        if (!File.Exists(segOgg) || !File.Exists(people) || !File.Exists(bg))
        {
            Console.Error.WriteLine("ERROR: Expected output files not found");
            return 8;
        }
        Console.WriteLine("SUCCESS: " + segOgg);
        Console.WriteLine("SUCCESS: " + people);
        Console.WriteLine("SUCCESS: " + bg);
        return 0;
    }

    // Mode 3: Role-separated
    int ExtractRoleSeparated(string videoPath, long startMs, long endMs, string outputDir, string segName, string hfToken, bool verbose)
    {
        Config cfg = LoadConfig();
        string scriptDir = Path.GetDirectoryName(cfg.pythonScript);

        // Prefer venv Python (has all dependencies)
        string python = FindVenvPython(scriptDir);
        if (python == null) python = FindPython();
        if (python == null) { Console.Error.WriteLine("ERROR: Python not found."); return 12; }

        string extractPy = Path.Combine(scriptDir, "extract.py");
        if (!File.Exists(extractPy)) { Console.Error.WriteLine("ERROR: extract.py not found at: " + extractPy); return 13; }

        string args = string.Format("\"{0}\" {1} {2} \"{3}\" \"{4}\" --mode 3 --hf_token {5}",
            videoPath, startMs, endMs, outputDir, segName, hfToken ?? cfg.hfToken);

        if (verbose) Console.WriteLine("  Python: " + python);
        if (verbose) Console.WriteLine("  Script: " + extractPy);

        int rc = RunProcess(python, "\"" + extractPy + "\" " + args);
        if (rc != 0) { Console.Error.WriteLine("ERROR: Python script failed (code " + rc + ")"); return rc; }

        string segOgg = Path.Combine(outputDir, segName + ".ogg");
        string male = Path.Combine(outputDir, segName + "_male.ogg");
        string female = Path.Combine(outputDir, segName + "_female.ogg");
        string bg = Path.Combine(outputDir, segName + "_background.ogg");
        if (!File.Exists(segOgg) || !File.Exists(male) || !File.Exists(female) || !File.Exists(bg))
        {
            Console.Error.WriteLine("ERROR: Expected output files not found");
            return 8;
        }
        Console.WriteLine("SUCCESS: " + segOgg);
        Console.WriteLine("SUCCESS: " + male);
        Console.WriteLine("SUCCESS: " + female);
        Console.WriteLine("SUCCESS: " + bg);
        return 0;
    }

    // ==================== Process Helpers ====================

    int RunProcess(string fileName, string arguments)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = fileName;
            psi.Arguments = arguments;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            Process proc = Process.Start(psi);
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            if (!string.IsNullOrEmpty(stdout)) Console.WriteLine(stdout);
            if (!string.IsNullOrEmpty(stderr)) Console.Error.WriteLine(stderr);
            return proc.ExitCode;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("ERROR: " + e.Message);
            return -1;
        }
    }

    static string FindFFmpeg()
    {
        string found = FindInPath("ffmpeg.exe");
        if (found != null) return found;
        string[] common = {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"ffmpeg\bin\ffmpeg.exe")
        };
        foreach (string p in common) if (File.Exists(p)) return p;
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("ffmpeg", "-version");
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true;
            Process proc = Process.Start(psi); proc.WaitForExit(3000);
            if (proc.HasExited && proc.ExitCode == 0) return "ffmpeg";
        }
        catch { }
        return null;
    }

    static string FindVenvPython(string scriptDir)
    {
        if (string.IsNullOrEmpty(scriptDir)) return null;
        string venvDir = Path.Combine(scriptDir, "venv");
        string venvPython = Path.Combine(venvDir, @"Scripts\python.exe");
        string pyvenvCfg = Path.Combine(venvDir, "pyvenv.cfg");

        if (!File.Exists(venvPython)) return null;
        if (!File.Exists(pyvenvCfg))
        {
            Console.Error.WriteLine("WARNING: venv is broken (pyvenv.cfg missing). Falling back to system Python.");
            return null;
        }

        // Validate pyvenv.cfg: check that the 'home' path actually exists
        try
        {
            string[] lines = File.ReadAllLines(pyvenvCfg);
            string homePath = null;
            foreach (string line in lines)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("home", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = trimmed.IndexOf('=');
                    if (eq >= 0) homePath = trimmed.Substring(eq + 1).Trim();
                }
            }
            if (homePath != null && !Directory.Exists(homePath))
            {
                Console.Error.WriteLine("WARNING: venv is broken (home path not found: " + homePath + ").");
                Console.Error.WriteLine("  Please delete the venv folder and re-run setup.bat to recreate it.");
                return null;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("WARNING: Cannot read pyvenv.cfg: " + e.Message);
            return null;
        }

        return venvPython;
    }

    static string FindPython()
    {
        string found = FindInPath("python.exe");
        if (found != null) return found;
        string[] common = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python\Python312\python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python\Python311\python.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python\Python310\python.exe"),
            @"C:\Python312\python.exe", @"C:\Python311\python.exe", @"C:\Python310\python.exe"
        };
        foreach (string p in common) if (File.Exists(p)) return p;
        return null;
    }

    static string FindInPath(string exeName)
    {
        string pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
        {
            foreach (string p in pathVar.Split(Path.PathSeparator))
            {
                string candidate = Path.Combine(p.Trim(), exeName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    // ==================== WinForms UI ====================

    class ExtractorForm : Form
    {
        Config _cfg;
        RadioButton _rb1, _rb2, _rb3;
        TextBox _txtPython, _txtToken;
        Button _btnBrowse, _btnRun;
        Label _lblStatus;

        public ExtractorForm()
        {
            _cfg = LoadConfig();
            InitUI();
            UpdateModeUI();
        }

        void InitUI()
        {
            Text = "AudioExtractor";
            Size = new Size(520, 420);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1, Padding = new Padding(12) };
            Controls.Add(panel);

            int y = 0;

            // Mode selection
            AddLabel(panel, "Extraction Mode:", ref y);
            _rb1 = new RadioButton { Text = "1. Audio Only  -> seg.ogg", Checked = true, Location = new Point(5, y), AutoSize = true };
            _rb2 = new RadioButton { Text = "2. Vocals + Background  -> seg + _people + _background", Location = new Point(5, y += 24), AutoSize = true };
            _rb3 = new RadioButton { Text = "3. Role-Separated  -> seg + _male + _female + _bg", Location = new Point(5, y += 24), AutoSize = true };
            panel.Controls.AddRange(new Control[] { _rb1, _rb2, _rb3 });
            _rb1.CheckedChanged += (s, e) => UpdateModeUI();
            _rb2.CheckedChanged += (s, e) => UpdateModeUI();
            _rb3.CheckedChanged += (s, e) => UpdateModeUI();
            y += 32;

            // Python script path
            AddLabel(panel, "Python Script Path (extract.py):", ref y);
            var rowPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, Location = new Point(0, y), Size = new Size(480, 30), WrapContents = false };
            _txtPython = new TextBox { Width = 380 };
            _btnBrowse = new Button { Text = "Browse...", Width = 80 };
            _btnBrowse.Click += OnBrowsePython;
            rowPanel.Controls.AddRange(new Control[] { _txtPython, _btnBrowse });
            panel.Controls.Add(rowPanel);
            y += 35;

            // HF Token
            AddLabel(panel, "HuggingFace Token:", ref y);
            _txtToken = new TextBox { Location = new Point(5, y), Width = 460 };
            panel.Controls.Add(_txtToken);
            y += 32;

            // Save button
            _btnRun = new Button { Text = "Save Config", Location = new Point(5, y), Size = new Size(460, 35), BackColor = Color.FromArgb(70, 130, 70), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            _btnRun.Click += OnRun;
            panel.Controls.Add(_btnRun);
            y += 42;

            // Status
            _lblStatus = new Label { Text = "Ready", Location = new Point(5, y), Size = new Size(460, 60), ForeColor = Color.Gray };
            panel.Controls.Add(_lblStatus);

            // Load config
            _txtPython.Text = _cfg.pythonScript;
            _txtToken.Text = _cfg.hfToken;
            if (_cfg.mode == 2) _rb2.Checked = true;
            else if (_cfg.mode == 3) _rb3.Checked = true;
            else _rb1.Checked = true;
        }

        void AddLabel(Panel parent, string text, ref int y)
        {
            y += 5;
            var lbl = new Label { Text = text, Location = new Point(5, y), AutoSize = true, Font = new Font(Font.FontFamily, 9f, FontStyle.Bold) };
            parent.Controls.Add(lbl);
            y += 22;
        }

        void UpdateModeUI()
        {
            bool needsPython = _rb2.Checked || _rb3.Checked;
            _txtPython.Enabled = needsPython;
            _btnBrowse.Enabled = needsPython;
            _txtToken.Enabled = needsPython;
        }

        int GetMode() { return _rb2.Checked ? 2 : _rb3.Checked ? 3 : 1; }

        void OnBrowsePython(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "Python files (*.py)|*.py|All files (*.*)|*.*";
                dlg.Title = "Select extract.py";
                if (dlg.ShowDialog() == DialogResult.OK)
                    _txtPython.Text = dlg.FileName;
            }
        }

        void OnRun(object sender, EventArgs e)
        {
            // Save config
            _cfg.mode = GetMode();
            _cfg.pythonScript = _txtPython.Text.Trim();
            _cfg.hfToken = _txtToken.Text.Trim();
            SaveConfig(_cfg);

            if ((_cfg.mode == 2 || _cfg.mode == 3) && !File.Exists(_cfg.pythonScript))
            {
                _lblStatus.Text = "Saved. WARNING: Python script path is invalid!";
                _lblStatus.ForeColor = Color.Orange;
                return;
            }
            if ((_cfg.mode == 2 || _cfg.mode == 3) && string.IsNullOrEmpty(_cfg.hfToken))
            {
                _lblStatus.Text = "Saved. WARNING: HuggingFace Token is empty!";
                _lblStatus.ForeColor = Color.Orange;
                return;
            }

            _lblStatus.Text = "Configuration saved.";
            _lblStatus.ForeColor = Color.Green;
        }
    }
}
