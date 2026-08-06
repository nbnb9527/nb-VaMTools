// PlayerBridge.exe - 本地播放器控制桥接服务 v2.0
// 编译: csc /out:PlayerBridge.exe PlayerBridge.cs
// 运行: PlayerBridge.exe [端口号]  (默认 9876)
// 功能: 监听 TCP 端口，接收文本命令，通过 Win32 API 控制 PotPlayer
// 协议: 每行一个命令，参考 MultiFunPlayer PotPlayerMediaSource.cs
//
// 命令列表:
//   PLAY        - 播放
//   PAUSE       - 暂停
//   NEXT        - 下一个 (快进)
//   PREV        - 上一个 (快退)
//   SEEK <ms>   - 跳转到指定毫秒位置
//   POSITION    - 查询: 当前时间/总时间/播放状态
//   QUIT        - 退出桥接程序

using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.IO;

class PlayerBridge
{
    // ═══════ Win32 API ═══════
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    const uint PROCESS_QUERY_INFORMATION = 0x0400;
    const uint PROCESS_VM_READ = 0x0010;

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // ═══════ PotPlayer WM_USER 协议 (参考 MultiFunPlayer) ═══════
    const uint WM_USER = 0x0400;
    const uint WM_KEYDOWN = 0x0100;
    const uint WM_KEYUP = 0x0101;

    // WM_USER wParam 命令 ID
    const int CMD_GET_TOTAL_TIME  = 0x5002;  // 返回总时长(ms)
    const int CMD_GET_CURRENT_TIME = 0x5004; // 返回当前时间(ms)
    const int CMD_SET_CURRENT_TIME = 0x5005; // lParam=目标时间(ms)
    const int CMD_GET_PLAY_STATE  = 0x5006;  // 返回: 0=停止 1=暂停 2=播放
    const int CMD_SET_PLAY_STATE  = 0x5007;  // lParam: 1=暂停 2=播放

    // 按键模拟
    const int VK_B = 0x42;  // 'B' 键 = 单个循环切换

    static IntPtr _potHwnd = IntPtr.Zero;
    static DateTime _lastFind = DateTime.MinValue;
    static int _port = 9876;
    static volatile bool _running = true;

    // 脚本缓存
    static string _cachedScriptPath = null;
    static string _cachedScriptJson = null;

    // 脚本搜索目录列表(可通过命令行参数或 SETDIR 命令添加)
    static List<string> _searchDirs = new List<string>();

    static void Main(string[] args)
    {
        if (args.Length > 0) int.TryParse(args[0], out _port);
        // args[1..] 视为脚本搜索目录
        for (int i = 1; i < args.Length; i++)
        {
            if (Directory.Exists(args[i]))
            {
                _searchDirs.Add(Path.GetFullPath(args[i]));
                Console.WriteLine("[INFO] Search dir: " + args[i]);
            }
        }

        Console.WriteLine("========================================");
        Console.WriteLine("  PlayerBridge v2.0 (PotPlayer)");
        Console.WriteLine("  Protocol: WM_USER (MultiFunPlayer)");
        Console.WriteLine("========================================");
        Console.WriteLine("[INFO] Listening on 127.0.0.1:" + _port);
        Console.WriteLine("[INFO] Commands: PLAY PAUSE NEXT PREV SEEK<ms> POSITION FILENAME OPEN<file> LOADSCRIPT LOADAXIS SETDIR QUIT");
        Console.WriteLine();

        TcpListener listener = new TcpListener(IPAddress.Loopback, _port);
        listener.Start();

        while (_running)
        {
            try
            {
                TcpClient client = listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(HandleClient, client);
            }
            catch (Exception e)
            {
                if (_running) Console.WriteLine("[ERROR] Accept: " + e.Message);
            }
        }
        listener.Stop();
    }

    static void HandleClient(object obj)
    {
        TcpClient client = (TcpClient)obj;
        try
        {
            NetworkStream stream = client.GetStream();
            client.ReceiveTimeout = 5000;
            byte[] buf = new byte[4096];
            // 单次请求-响应模式：读取一批命令，处理后关闭连接
            int n = stream.Read(buf, 0, buf.Length);
            if (n > 0)
            {
                string raw = Encoding.UTF8.GetString(buf, 0, n).Trim();
                string[] lines = raw.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    string trimmed = line.Trim();
                    // LOADSCRIPT/LOADAXIS/SETDIR/OPEN 保留原始大小写(文件路径敏感)
                    string response;
                    if (trimmed.StartsWith("LOADSCRIPT ", StringComparison.OrdinalIgnoreCase))
                        response = ProcessCommand("LOADSCRIPT " + trimmed.Substring(11));
                    else if (trimmed.StartsWith("LOADAXIS ", StringComparison.OrdinalIgnoreCase))
                        response = ProcessCommand("LOADAXIS " + trimmed.Substring(9));
                    else if (trimmed.StartsWith("SETDIR ", StringComparison.OrdinalIgnoreCase))
                        response = ProcessCommand("SETDIR " + trimmed.Substring(7));
                    else if (trimmed.StartsWith("OPEN ", StringComparison.OrdinalIgnoreCase))
                        response = ProcessCommand("OPEN " + trimmed.Substring(5));
                    else
                        response = ProcessCommand(trimmed.ToUpper());
                    if (response != null)
                    {
                        byte[] resp = Encoding.UTF8.GetBytes(response + "\n");
                        stream.Write(resp, 0, resp.Length);
                    }
                }
                stream.Flush();
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("[WARN] Client: " + e.Message);
        }
        finally
        {
            client.Close();
        }
    }

    static string ProcessCommand(string cmd)
    {
        Console.WriteLine("[CMD] " + cmd);

        if (cmd == "QUIT")
        {
            _running = false;
            return "OK BYE";
        }

        IntPtr hwnd = GetPotPlayerWindow();
        if (hwnd == IntPtr.Zero)
        {
            Console.WriteLine("[WARN] PotPlayer window not found");
            return "ERR NO_WINDOW";
        }

        // PLAY
        if (cmd == "PLAY")
        {
            SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_PLAY_STATE, (IntPtr)2);
            return "OK";
        }

        // PAUSE
        if (cmd == "PAUSE")
        {
            SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_PLAY_STATE, (IntPtr)1);
            return "OK";
        }

        // PLAYPAUSE (自动切换)
        if (cmd == "PLAYPAUSE")
        {
            long st = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_PLAY_STATE, IntPtr.Zero);
            if (st == 2)
                SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_PLAY_STATE, (IntPtr)1); // playing -> pause
            else
                SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_PLAY_STATE, (IntPtr)2); // paused/stopped -> play
            return "OK";
        }

        // FWD5 (快进5秒)
        if (cmd == "FWD5")
        {
            long cur = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_CURRENT_TIME, IntPtr.Zero);
            long total = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_TOTAL_TIME, IntPtr.Zero);
            long target = cur + 5000;
            if (total > 0 && target > total) target = total;
            Console.WriteLine("[FWD5] cur=" + cur + " total=" + total + " target=" + target);
            SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_CURRENT_TIME, (IntPtr)target);
            return "OK cur=" + cur + " total=" + total + " target=" + target;
        }

        // BACK5 (后遤5秒)
        if (cmd == "BACK5")
        {
            long cur = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_CURRENT_TIME, IntPtr.Zero);
            long total = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_TOTAL_TIME, IntPtr.Zero);
            long target = cur - 5000;
            if (target < 0) target = 0;
            Console.WriteLine("[BACK5] cur=" + cur + " total=" + total + " target=" + target);
            SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_CURRENT_TIME, (IntPtr)target);
            return "OK cur=" + cur + " total=" + total + " target=" + target;
        }

        // SEEK <ms> (拖动进度条 - 毫秒)
        if (cmd.StartsWith("SEEK "))
        {
            string msStr = cmd.Substring(5).Trim();
            long ms;
            if (long.TryParse(msStr, out ms))
            {
                SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_CURRENT_TIME, (IntPtr)ms);
                return "OK " + ms;
            }
            return "ERR BAD_SEEK_VALUE";
        }

        // SEEKPCT <percent> (按百分比跳转, 0-100)
        if (cmd.StartsWith("SEEKPCT "))
        {
            string pctStr = cmd.Substring(8).Trim();
            float pct;
            if (float.TryParse(pctStr, out pct))
            {
                long total = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_TOTAL_TIME, IntPtr.Zero);
                if (total > 0)
                {
                    long target = (long)(total * pct / 100f);
                    SendMessage(hwnd, WM_USER, (IntPtr)CMD_SET_CURRENT_TIME, (IntPtr)target);
                    return "OK " + target + "/" + total;
                }
                return "ERR NO_DURATION";
            }
            return "ERR BAD_PCT";
        }

        // POSITION (查询当前时间/总时间/状态)
        if (cmd == "POSITION")
        {
            long state = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_PLAY_STATE, IntPtr.Zero);
            long current = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_CURRENT_TIME, IntPtr.Zero);
            long total = (long)SendMessage(hwnd, WM_USER, (IntPtr)CMD_GET_TOTAL_TIME, IntPtr.Zero);
            // 返回格式: POSITION state current_ms total_ms
            return "POSITION " + state + " " + current + " " + total;
        }

        // REPEAT (切换单个循环播放, 模拟快捷键 B)
        if (cmd == "REPEAT")
        {
            SendMessage(hwnd, WM_KEYDOWN, (IntPtr)VK_B, IntPtr.Zero);
            SendMessage(hwnd, WM_KEYUP, (IntPtr)VK_B, IntPtr.Zero);
            return "OK REPEAT_TOGGLED";
        }

        // FILENAME (获取当前播放文件完整路径)
        if (cmd == "FILENAME")
        {
            // 优先从进程命令行获取完整路径
            string fullPath = GetPotPlayerFilePath(hwnd);
            if (!string.IsNullOrEmpty(fullPath))
                return "FILENAME " + fullPath;

            // 回退: 窗口标题
            StringBuilder sb = new StringBuilder(2048);
            GetWindowText(hwnd, sb, sb.Capacity);
            string title = sb.ToString();
            int idx = title.IndexOf(" - PotPlayer", StringComparison.OrdinalIgnoreCase);
            if (idx > 0) title = title.Substring(0, idx);
            return "FILENAME " + title;
        }

        // SETDIR <path> (添加脚本搜索目录)
        if (cmd.StartsWith("SETDIR "))
        {
            string dir = cmd.Substring(7).Trim();
            if (Directory.Exists(dir))
            {
                string full = Path.GetFullPath(dir);
                if (!_searchDirs.Contains(full)) _searchDirs.Add(full);
                Console.WriteLine("[INFO] Added search dir: " + full);
                return "OK SETDIR " + full;
            }
            return "ERR INVALID_DIR";
        }

        // LOADSCRIPT <video_filename> (在多候选目录中查找同名.funscript)
        if (cmd.StartsWith("LOADSCRIPT "))
        {
            string videoName = cmd.Substring(11).Trim();
            string baseName = Path.GetFileNameWithoutExtension(videoName);
            Console.WriteLine("[LOADSCRIPT] video=" + videoName + " base=" + baseName);

            // 候选脚本路径: 视频同目录 + 配置搜索目录 + 当前目录
            List<string> candidatePaths = new List<string>();
            string vidDir = Path.GetDirectoryName(videoName);
            if (!string.IsNullOrEmpty(vidDir))
                candidatePaths.Add(Path.Combine(vidDir, baseName + ".funscript"));
            foreach (string sd in _searchDirs)
                candidatePaths.Add(Path.Combine(sd, baseName + ".funscript"));
            candidatePaths.Add(Path.Combine(Directory.GetCurrentDirectory(), baseName + ".funscript"));

            // 查找第一个存在的 .funscript
            string scriptPath = null;
            foreach (string p in candidatePaths)
            {
                Console.WriteLine("[LOADSCRIPT] try: " + p);
                try { if (File.Exists(p)) { scriptPath = p; break; } }
                catch (Exception ex) { Console.WriteLine("[LOADSCRIPT] access err: " + ex.Message); }
            }

            if (scriptPath == null)
            {
                Console.WriteLine("[WARN] Script not found for: " + baseName);
                return "ERR NO_SCRIPT";
            }

            // 使用缓存
            if (_cachedScriptPath == scriptPath && _cachedScriptJson != null)
                return "SCRIPT " + _cachedScriptJson;

            try
            {
                _cachedScriptJson = File.ReadAllText(scriptPath).TrimStart('\uFEFF', '\u200B');
                _cachedScriptPath = scriptPath;
                Console.WriteLine("[INFO] Loaded script: " + scriptPath + " (" + _cachedScriptJson.Length + " bytes)");
                return "SCRIPT " + _cachedScriptJson;
            }
            catch (Exception e)
            {
                return "ERR READ_FAILED " + e.Message;
            }
        }

        // LOADAXIS <videoPath> <axisName> - 加载单轴文件 videoBaseName.axisName.funscript
        if (cmd.StartsWith("LOADAXIS "))
        {
            string args2 = cmd.Substring(9).Trim();
            int lastSpace = args2.LastIndexOf(' ');
            if (lastSpace < 0) return "ERR BAD_ARGS";
            string videoPath = args2.Substring(0, lastSpace).Trim();
            string axisName = args2.Substring(lastSpace + 1).Trim().ToLower();
            string baseName = Path.GetFileNameWithoutExtension(videoPath);
            string axisFileName = baseName + "." + axisName + ".funscript";
            Console.WriteLine("[LOADAXIS] axis=" + axisName + " file=" + axisFileName);

            List<string> candidates = new List<string>();
            string vidDir = Path.GetDirectoryName(videoPath);
            if (!string.IsNullOrEmpty(vidDir))
                candidates.Add(Path.Combine(vidDir, axisFileName));
            foreach (string sd in _searchDirs)
                candidates.Add(Path.Combine(sd, axisFileName));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), axisFileName));

            string found = null;
            foreach (string p in candidates)
            {
                try { if (File.Exists(p)) { found = p; break; } }
                catch (Exception ex) { Console.WriteLine("[LOADAXIS] err: " + ex.Message); }
            }
            if (found == null) return "ERR NO_AXIS";
            try
            {
                string json = File.ReadAllText(found).TrimStart('\uFEFF', '\u200B');
                Console.WriteLine("[INFO] Loaded axis script: " + found + " (" + json.Length + " bytes)");
                return "SCRIPT " + json;
            }
            catch (Exception e) { return "ERR READ_FAILED " + e.Message; }
        }

        // OPEN <filepath> (在PotPlayer当前实例中打开指定视频文件)
        if (cmd.StartsWith("OPEN "))
        {
            string filePath = cmd.Substring(5).Trim();
            if (!File.Exists(filePath))
                return "ERR FILE_NOT_FOUND";
            try
            {
                // 通过 WM_COPYDATA + SetFilename(0x03e8) 在当前PotPlayer实例中打开文件
                const int CMD_SET_FILENAME = 0x03e8;
                byte[] pathBytes = Encoding.Unicode.GetBytes(filePath);
                IntPtr unmanagedBytes = Marshal.AllocCoTaskMem(pathBytes.Length);
                Marshal.Copy(pathBytes, 0, unmanagedBytes, pathBytes.Length);
                COPYDATASTRUCT cds = new COPYDATASTRUCT();
                cds.dwData = (IntPtr)CMD_SET_FILENAME;
                cds.cbData = pathBytes.Length;
                cds.lpData = unmanagedBytes;
                IntPtr unmanagedData = Marshal.AllocCoTaskMem(Marshal.SizeOf(typeof(COPYDATASTRUCT)));
                Marshal.StructureToPtr(cds, unmanagedData, false);
                SendMessage(hwnd, (uint)WM_COPYDATA, IntPtr.Zero, unmanagedData);
                Marshal.FreeCoTaskMem(unmanagedBytes);
                Marshal.FreeCoTaskMem(unmanagedData);
                Console.WriteLine("[INFO] Opened in current instance: " + filePath);
                return "OK OPEN";
            }
            catch (Exception e)
            {
                return "ERR OPEN_FAILED " + e.Message;
            }
        }

        return "ERR UNKNOWN_CMD";
    }

    // 通过进程ID获取可执行文件路径
    static string GetProcessPath(uint pid)
    {
        try
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (hProc == IntPtr.Zero) return null;
            StringBuilder sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (QueryFullProcessImageName(hProc, 0, sb, ref size))
            {
                CloseHandle(hProc);
                return sb.ToString();
            }
            CloseHandle(hProc);
        }
        catch (Exception e)
        {
            Console.WriteLine("[WARN] GetProcessPath: " + e.Message);
        }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    static IntPtr GetPotPlayerWindow()
    {
        // 验证缓存的句柄是否仍有效
        if (_potHwnd != IntPtr.Zero)
        {
            if ((DateTime.Now - _lastFind).TotalSeconds < 5 && IsWindow(_potHwnd))
                return _potHwnd;
            _potHwnd = IntPtr.Zero;
        }

        _lastFind = DateTime.Now;

        // 尝试常见窗口类名
        string[] classNames = { "PotPlayer64", "PotPlayer", "PotPlayerMini64", "PotPlayerMini" };
        foreach (string cls in classNames)
        {
            IntPtr h = FindWindow(cls, null);
            if (h != IntPtr.Zero)
            {
                _potHwnd = h;
                Console.WriteLine("[INFO] Found PotPlayer window: class=" + cls + " hwnd=0x" + h.ToString("X"));
                return h;
            }
        }

        // 备选：枚举所有窗口
        EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
        {
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hWnd, sb, sb.Capacity);
            if (sb.ToString().IndexOf("PotPlayer", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                _potHwnd = hWnd;
                Console.WriteLine("[INFO] Found PotPlayer via enum: class=" + sb + " hwnd=0x" + hWnd.ToString("X"));
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return _potHwnd;
    }

    // ═══════ WM_COPYDATA 获取当前播放文件完整路径 (参考 MultiFunPlayer) ═══════
    const int WM_COPYDATA = 0x004A;
    const int CMD_GET_FILENAME = 0x6020; // WM_USER wParam: 获取当前文件路径
    static readonly IntPtr HWND_MESSAGE = (IntPtr)(-3);

    delegate IntPtr NativeWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll")]
    static extern ushort RegisterClass(ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int w, int h, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    static extern IntPtr GetModuleHandle(string lpModuleName);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int pt_x;
        public int pt_y;
    }

    const uint WM_APP_REQUEST = 0x8001; // 内部: 请求获取文件名

    static IntPtr _msgHwnd = IntPtr.Zero;
    static string _receivedPath = null;
    static IntPtr _reqPotHwnd = IntPtr.Zero;
    static NativeWndProc _wndProcRef; // 防止委托被 GC
    static readonly object _reqLock = new object();
    static ManualResetEvent _doneEvent = new ManualResetEvent(false);
    static bool _msgThreadStarted = false;

    static void EnsureMsgThread()
    {
        if (_msgThreadStarted) return;
        _msgThreadStarted = true;
        Thread t = new Thread(MsgThreadMain);
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        // 等待窗口创建
        for (int i = 0; i < 100 && _msgHwnd == IntPtr.Zero; i++)
            Thread.Sleep(10);
    }

    static void MsgThreadMain()
    {
        _wndProcRef = MsgWndProc;
        WNDCLASS wc = new WNDCLASS();
        wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcRef);
        wc.hInstance = GetModuleHandle(null);
        wc.lpszClassName = "PlayerBridgeMsgWnd";
        RegisterClass(ref wc);
        _msgHwnd = CreateWindowEx(0, "PlayerBridgeMsgWnd", "", 0, 0, 0, 0, 0,
            HWND_MESSAGE, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        MSG msg;
        while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    static IntPtr MsgWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_COPYDATA)
        {
            COPYDATASTRUCT cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
            if (cds.dwData == (IntPtr)CMD_GET_FILENAME && cds.lpData != IntPtr.Zero && cds.cbData > 0)
            {
                byte[] bytes = new byte[cds.cbData];
                Marshal.Copy(cds.lpData, bytes, 0, cds.cbData);
                _receivedPath = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
            }
            return IntPtr.Zero;
        }
        if (msg == WM_APP_REQUEST)
        {
            _receivedPath = null;
            if (_reqPotHwnd != IntPtr.Zero)
                SendMessage(_reqPotHwnd, WM_USER, (IntPtr)CMD_GET_FILENAME, _msgHwnd);
            _doneEvent.Set();
            return IntPtr.Zero;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    // 通过 WM_COPYDATA 获取 PotPlayer 当前播放文件完整路径
    static string GetPotPlayerFilePath(IntPtr hwnd)
    {
        try
        {
            EnsureMsgThread();
            if (_msgHwnd == IntPtr.Zero) return null;
            lock (_reqLock)
            {
                _reqPotHwnd = hwnd;
                _doneEvent.Reset();
                PostMessage(_msgHwnd, WM_APP_REQUEST, IntPtr.Zero, IntPtr.Zero);
                if (!_doneEvent.WaitOne(2000))
                    return null;
                return _receivedPath;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("[WARN] GetPotPlayerFilePath: " + e.Message);
            return null;
        }
    }
}
