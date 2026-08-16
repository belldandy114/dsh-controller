// DSH 控制器
// 启动 / 停止 / 重启 DeepSeek Harness（dsh web），停止时确保端口被释放。
//
// 用法（命令行，dshctl.exe）:
//   dshctl.exe status            查看运行状态（0=运行中，1=已停止）
//   dshctl.exe start             启动 DSH 并等待端口就绪
//   dshctl.exe stop              停止 DSH 并释放端口
//   dshctl.exe restart           重启 DSH
//   dshctl.exe open              打开 DSH 界面
//   dshctl.exe --config <路径>   指定配置文件（默认: 当前目录 dsh-controller.json）
//
// 图形界面（DshController.exe）: 双击运行，提供 启动/停止/重启/打开界面 按钮。
//
// 编译目标: .NET Framework 4.x（C# 5 语法），由 build.ps1 调用 csc.exe 编译。

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshController
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                return Cli.Run(args);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (MainForm form = new MainForm())
            {
                Application.Run(form);
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------------
    // 路径
    // ---------------------------------------------------------------------
    internal static class AppPaths
    {
        // exe 所在目录（GUI/CLI 一致）
        public static string ExeDir
        {
            get
            {
                try
                {
                    string p = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
                    if (!string.IsNullOrEmpty(p)) return p;
                }
                catch
                {
                }
                return Directory.GetCurrentDirectory();
            }
        }

        // 用户数据目录（配置/日志/pid 默认存放处，保证 exe 目录干净）
        public static string DataDir
        {
            get
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(baseDir)) baseDir = ExeDir;
                string dir = Path.Combine(baseDir, "DSHController");
                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                }
                catch
                {
                }
                return dir;
            }
        }
    }

    // ---------------------------------------------------------------------
    // 配置
    // ---------------------------------------------------------------------
    internal sealed class Config
    {
        public string ConfigDir;      // 配置文件所在目录
        public string ConfigFile;     // 配置文件完整路径
        public List<int> Ports = new List<int>();          // 需要监控/释放的端口
        public string Url = "";                            // 界面地址
        public string StartCommand = "npx --yes @deepseek-ai/dsh web";
        public string WorkingDirectory = "";               // 启动命令的工作目录
        public string LogFile = "";                        // DSH 输出日志文件
        public string PidFile = "";                        // 记录启动进程 pid 的文件
        public int StartTimeoutSeconds = 120;
        public int StopTimeoutSeconds = 30;
        public bool OpenBrowserOnStart = true;

        // 配置查找顺序：显式指定 > exe 同目录（便携模式）> 用户数据目录
        public static Config Load(string appDir, string explicitFile)
        {
            Config c = new Config();
            string path;
            if (!string.IsNullOrEmpty(explicitFile))
            {
                path = Path.GetFullPath(explicitFile);
            }
            else
            {
                string local = Path.Combine(appDir, "dsh-controller.json");
                path = File.Exists(local) ? local : Path.Combine(AppPaths.DataDir, "dsh-controller.json");
            }
            c.ConfigDir = Path.GetDirectoryName(path);
            c.ConfigFile = path;

            bool existed = File.Exists(path);
            Dictionary<string, object> d = null;
            if (existed)
            {
                try
                {
                    d = new JavaScriptSerializer()
                        .Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("配置文件解析失败: " + ex.Message);
                }
            }

            if (d != null)
            {
                object v;
                if (d.TryGetValue("ports", out v))
                {
                    ArrayList a = v as ArrayList;
                    if (a != null)
                    {
                        c.Ports.Clear();
                        foreach (object o in a)
                        {
                            int n;
                            if (TryInt(o, out n)) c.Ports.Add(n);
                        }
                    }
                }
                if (d.TryGetValue("url", out v)) c.Url = Convert.ToString(v);
                if (d.TryGetValue("startCommand", out v)) c.StartCommand = Convert.ToString(v);
                if (d.TryGetValue("workingDirectory", out v)) c.WorkingDirectory = Convert.ToString(v);
                if (d.TryGetValue("logFile", out v)) c.LogFile = Convert.ToString(v);
                if (d.TryGetValue("pidFile", out v)) c.PidFile = Convert.ToString(v);
                if (d.TryGetValue("startTimeoutSeconds", out v)) c.StartTimeoutSeconds = Clamp(Convert.ToInt32(v), 5, 900);
                if (d.TryGetValue("stopTimeoutSeconds", out v)) c.StopTimeoutSeconds = Clamp(Convert.ToInt32(v), 5, 120);
                if (d.TryGetValue("openBrowserOnStart", out v)) c.OpenBrowserOnStart = Convert.ToBoolean(v);
            }

            if (c.Ports.Count == 0) c.Ports.Add(3080);
            if (c.Url.Length == 0) c.Url = "http://127.0.0.1:" + c.Ports[0];
            // 工作目录相对路径基于 exe 目录；日志/pid 相对路径基于配置文件所在目录
            if (c.WorkingDirectory.Length == 0) c.WorkingDirectory = appDir;
            else if (!Path.IsPathRooted(c.WorkingDirectory)) c.WorkingDirectory = Resolve(appDir, c.WorkingDirectory);
            c.LogFile = Resolve(c.ConfigDir, c.LogFile.Length == 0 ? "dsh.log" : c.LogFile);
            c.PidFile = Resolve(c.ConfigDir, c.PidFile.Length == 0 ? "dsh.pid" : c.PidFile);

            // 首次运行：自动生成默认配置文件（无硬编码路径，方便分发）
            if (!existed)
            {
                try
                {
                    File.WriteAllText(path, DefaultJson(), new UTF8Encoding(false));
                }
                catch
                {
                }
            }
            return c;
        }

        public string PortsText()
        {
            return string.Join(", ", Ports.ConvertAll(x => x.ToString()).ToArray());
        }

        // 分发给别人时首次运行自动生成的默认配置（不包含任何本机路径）
        private static string DefaultJson()
        {
            return "{\r\n" +
                "  \"ports\": [3080],\r\n" +
                "  \"url\": \"http://127.0.0.1:3080\",\r\n" +
                "  \"startCommand\": \"npx --yes @deepseek-ai/dsh web\",\r\n" +
                "  \"workingDirectory\": \".\",\r\n" +
                "  \"logFile\": \"dsh.log\",\r\n" +
                "  \"pidFile\": \"dsh.pid\",\r\n" +
                "  \"startTimeoutSeconds\": 120,\r\n" +
                "  \"stopTimeoutSeconds\": 30,\r\n" +
                "  \"openBrowserOnStart\": true\r\n" +
                "}\r\n";
        }

        private static string Resolve(string baseDir, string p)
        {
            try
            {
                return Path.IsPathRooted(p) ? p : Path.Combine(baseDir, p);
            }
            catch
            {
                return p;
            }
        }

        private static int Clamp(int v, int lo, int hi)
        {
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        private static bool TryInt(object o, out int n)
        {
            n = 0;
            if (o == null) return false;
            if (o is int) { n = (int)o; return true; }
            if (o is long) { n = (int)(long)o; return true; }
            return int.TryParse(Convert.ToString(o), out n);
        }
    }

    // ---------------------------------------------------------------------
    // 底层操作: 端口查询 / 进程结束 / 轮询
    // ---------------------------------------------------------------------
    internal static class DshOps
    {
        // 找出监听指定端口的全部进程 pid（netstat -ano 解析）
        public static List<int> GetPidsOnPort(int port)
        {
            List<int> pids = new List<int>();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netstat.exe", "-ano");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    Regex re = new Regex(
                        "TCP\\s+\\S*:" + port + "\\s+\\S+\\s+LISTENING\\s+(\\d+)",
                        RegexOptions.IgnoreCase | RegexOptions.Compiled);
                    foreach (Match m in re.Matches(output))
                    {
                        int pid;
                        if (int.TryParse(m.Groups[1].Value, out pid) && !pids.Contains(pid))
                            pids.Add(pid);
                    }
                }
            }
            catch
            {
            }
            return pids;
        }

        public static bool IsPortListening(int port)
        {
            return GetPidsOnPort(port).Count > 0;
        }

        public static bool AnyPortListening(List<int> ports)
        {
            foreach (int p in ports)
            {
                if (IsPortListening(p)) return true;
            }
            return false;
        }

        // 结束进程树（taskkill /T /F），返回是否成功
        public static bool KillTree(int pid)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static int ReadPidFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return 0;
                int pid;
                return int.TryParse(File.ReadAllText(path).Trim(), out pid) ? pid : 0;
            }
            catch
            {
                return 0;
            }
        }

        public static void WritePidFile(string path, int pid)
        {
            try
            {
                File.WriteAllText(path, pid.ToString());
            }
            catch
            {
            }
        }

        // 轮询直到 condition 成立；abort 非空且返回 true 时提前失败
        public static bool PollUntil(Func<bool> condition, Func<bool> abort,
                                     int timeoutSeconds, out string detail)
        {
            int waitedMs = 0;
            int limit = timeoutSeconds * 1000;
            while (waitedMs < limit)
            {
                if (condition()) { detail = ""; return true; }
                if (abort != null)
                {
                    try { if (abort()) { detail = "启动进程已提前退出"; return false; } }
                    catch { }
                }
                Thread.Sleep(500);
                waitedMs += 500;
            }
            detail = "等待超时（" + timeoutSeconds + " 秒）";
            return false;
        }

        // 读取日志文件末尾 n 行
        public static string Tail(string logPath, int n)
        {
            try
            {
                if (!File.Exists(logPath)) return "";
                string[] lines = File.ReadAllLines(logPath);
                int start = Math.Max(0, lines.Length - n);
                StringBuilder sb = new StringBuilder();
                for (int i = start; i < lines.Length; i++) sb.AppendLine(lines[i]);
                return sb.ToString().TrimEnd();
            }
            catch
            {
                return "";
            }
        }
    }

    // ---------------------------------------------------------------------
    // 业务操作: 启动 / 停止 / 重启
    // ---------------------------------------------------------------------
    internal sealed class DshService
    {
        private readonly Config _cfg;
        private readonly Action<string> _log;
        private Process _trackedProc;

        public DshService(Config cfg, Action<string> log)
        {
            _cfg = cfg;
            _log = log;
        }

        public bool Start(out string message, bool openBrowser)
        {
            // 已在运行则视为成功（幂等）
            if (DshOps.AnyPortListening(_cfg.Ports))
            {
                message = "已在运行，端口 " + _cfg.PortsText() + " 处于监听状态";
                return true;
            }

            // 启动命令基于 npx/node，先检测环境（对方机器可能没装 Node.js）
            if (_cfg.StartCommand.IndexOf("npx", StringComparison.OrdinalIgnoreCase) >= 0
                || _cfg.StartCommand.IndexOf("node", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                bool hasNode = IsCommandAvailable("node");
                bool hasNpx = IsCommandAvailable("npx");
                if (!hasNode || !hasNpx)
                {
                    message = "未检测到 " + (hasNode ? "npx" : "Node.js")
                            + "。DSH 需要 Node.js 环境，请先安装：https://nodejs.org"
                            + "（也可以修改 dsh-controller.json 的 startCommand 使用其他方式启动）";
                    return false;
                }
            }

            // 确保工作目录存在
            if (!Directory.Exists(_cfg.WorkingDirectory))
            {
                try { Directory.CreateDirectory(_cfg.WorkingDirectory); }
                catch { }
            }

            string logPath = _cfg.LogFile;
            try
            {
                string dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }
            catch { }

            // cmd /c "startCommand >> "log" 2>&1"（cmd 会剥掉首尾引号，内部引号保留）
            string inner = _cfg.StartCommand + " >> \"" + logPath + "\" 2>&1";
            string arguments = "/c \"" + inner + "\"";

            ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.WorkingDirectory = _cfg.WorkingDirectory;

            Process proc;
            try
            {
                proc = Process.Start(psi);
            }
            catch (Exception ex)
            {
                message = "启动失败: " + ex.Message;
                return false;
            }
            _trackedProc = proc;
            DshOps.WritePidFile(_cfg.PidFile, proc.Id);
            _log("已启动进程 (pid " + proc.Id + "): " + _cfg.StartCommand);
            _log("日志输出: " + logPath);

            string detail;
            bool up = DshOps.PollUntil(
                delegate() { return DshOps.AnyPortListening(_cfg.Ports); },
                delegate()
                {
                    try { return proc.HasExited; }
                    catch { return false; }
                },
                _cfg.StartTimeoutSeconds, out detail);

            if (up)
            {
                message = "启动成功，正在监听端口 " + _cfg.PortsText();
                if (openBrowser && _cfg.Url.Length > 0)
                {
                    try { Process.Start(_cfg.Url); } catch { }
                }
                return true;
            }

            message = "端口未就绪，DSH 可能启动失败。" + detail + Environment.NewLine
                    + "日志文件: " + logPath;
            string tail = DshOps.Tail(logPath, 15);
            if (tail.Length > 0) message += Environment.NewLine + "--- 日志尾部 ---" + Environment.NewLine + tail;
            return false;
        }

        public bool Stop(out string message)
        {
            // 1) 找出当前占用端口的所有进程
            List<int> listeners = new List<int>();
            foreach (int p in _cfg.Ports) listeners.AddRange(DshOps.GetPidsOnPort(p));

            // 2) 找出本工具之前启动的进程（记录在 pid 文件）
            int tracked = DshOps.ReadPidFile(_cfg.PidFile);

            if (listeners.Count == 0 && tracked == 0)
            {
                message = "未在运行（端口 " + _cfg.PortsText() + " 无监听，且无跟踪进程）";
                return true;
            }

            // 3) 结束本工具启动的进程树
            if (tracked != 0)
            {
                _log("结束进程树 pid " + tracked);
                DshOps.KillTree(tracked);
                DshOps.WritePidFile(_cfg.PidFile, 0);
            }
            if (_trackedProc != null)
            {
                try { _trackedProc.Dispose(); } catch { }
                _trackedProc = null;
            }

            // 4) 结束端口上的监听进程（即使 DSH 不是本工具启动的也会被结束）
            foreach (int pid in listeners)
            {
                _log("结束端口占用进程 pid " + pid);
                DshOps.KillTree(pid);
            }

            // 5) 轮询直到端口真正释放
            string detail;
            bool freed = DshOps.PollUntil(
                delegate()
                {
                    foreach (int p in _cfg.Ports)
                    {
                        if (DshOps.IsPortListening(p)) return false;
                    }
                    return true;
                },
                null, _cfg.StopTimeoutSeconds, out detail);

            if (freed)
            {
                message = "已停止，端口 " + _cfg.PortsText() + " 已释放";
                return true;
            }

            StringBuilder remain = new StringBuilder();
            foreach (int p in _cfg.Ports)
            {
                foreach (int pid in DshOps.GetPidsOnPort(p))
                    remain.Append(" 端口 " + p + " → pid " + pid);
            }
            message = "停止超时，端口仍被占用:" + remain.ToString() + "（" + detail + "）";
            return false;
        }

        public bool Restart(out string message, bool openBrowser)
        {
            string m1;
            bool okStop = Stop(out m1);
            Thread.Sleep(1500); // 留出端口释放的余量
            string m2;
            bool okStart = Start(out m2, openBrowser);
            message = (okStop ? "停止成功" : "停止失败") + "；" + m2;
            return okStart;
        }

        // 检测命令是否在 PATH 中（where 命令）
        private static bool IsCommandAvailable(string name)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("where.exe", name);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0 && output.Trim().Length > 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    // ---------------------------------------------------------------------
    // 命令行入口
    // ---------------------------------------------------------------------
    internal static class Cli
    {
        public static int Run(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            string cmd = args[0].ToLowerInvariant();
            if (cmd == "-h" || cmd == "--help" || cmd == "help" || cmd == "/?")
            {
                PrintHelp();
                return 0;
            }

            string explicitFile = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--config" && i + 1 < args.Length)
                    explicitFile = args[++i];
            }

            // --config 支持传文件或目录（目录语义：使用该目录下的 dsh-controller.json）
            string appDir = AppPaths.ExeDir;
            if (explicitFile != null && Directory.Exists(explicitFile))
            {
                appDir = Path.GetFullPath(explicitFile);
                explicitFile = null;
            }

            Config cfg;
            try
            {
                cfg = Config.Load(appDir, explicitFile);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("配置加载失败: " + ex.Message);
                return 2;
            }

            DshService svc = new DshService(cfg, delegate(string s)
            {
                Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s);
            });

            string message;
            bool ok;

            switch (cmd)
            {
                case "status":
                {
                    bool running = DshOps.AnyPortListening(cfg.Ports);
                    Console.WriteLine("DSH 状态: " + (running ? "RUNNING" : "STOPPED"));
                    foreach (int p in cfg.Ports)
                    {
                        List<int> pids = DshOps.GetPidsOnPort(p);
                        Console.WriteLine("  端口 " + p + ": " +
                            (pids.Count > 0
                                ? "监听中 (pid " + string.Join(", ", pids.ConvertAll(x => x.ToString()).ToArray()) + ")"
                                : "空闲"));
                    }
                    Console.WriteLine("界面地址: " + cfg.Url);
                    return running ? 0 : 1;
                }
                case "start":
                    ok = svc.Start(out message, false);
                    Console.WriteLine(message);
                    return ok ? 0 : 1;
                case "stop":
                    ok = svc.Stop(out message);
                    Console.WriteLine(message);
                    return ok ? 0 : 1;
                case "restart":
                    ok = svc.Restart(out message, false);
                    Console.WriteLine(message);
                    return ok ? 0 : 1;
                case "open":
                    if (DshOps.AnyPortListening(cfg.Ports))
                    {
                        try { Process.Start(cfg.Url); Console.WriteLine("已打开 " + cfg.Url); return 0; }
                        catch (Exception ex) { Console.Error.WriteLine("打开失败: " + ex.Message); return 1; }
                    }
                    Console.WriteLine("DSH 未运行，无法打开界面");
                    return 1;
                default:
                    Console.Error.WriteLine("未知命令: " + args[0]);
                    PrintHelp();
                    return 2;
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine("DSH 控制器 - 启动 / 停止 / 重启 DeepSeek Harness");
            Console.WriteLine();
            Console.WriteLine("用法:");
            Console.WriteLine("  dshctl status             查看运行状态");
            Console.WriteLine("  dshctl start              启动 DSH 并等待端口就绪");
            Console.WriteLine("  dshctl stop               停止 DSH 并释放端口");
            Console.WriteLine("  dshctl restart            重启 DSH");
            Console.WriteLine("  dshctl open               打开 DSH 界面");
            Console.WriteLine("  dshctl --config <路径>    指定配置文件");
            Console.WriteLine();
            Console.WriteLine("配置: dsh-controller.json（与 exe 同目录，缺失时使用默认值）");
        }
    }

    // ---------------------------------------------------------------------
    // 图形界面
    // ---------------------------------------------------------------------
    internal sealed class MainForm : Form
    {
        private readonly Config _cfg;
        private Label _lblDot;
        private Label _lblStatus;
        private Button _btnStart;
        private Button _btnStop;
        private Button _btnRestart;
        private Button _btnOpen;
        private CheckBox _chkOpen;
        private ListBox _logBox;
        private System.Windows.Forms.Timer _timer;
        private volatile bool _busy;

        public MainForm()
        {
            string dir = AppPaths.ExeDir;
            _cfg = Config.Load(dir, null);

            BuildUi();
            Log("配置文件: " + _cfg.ConfigFile);
            Log("日志/pid 目录: " + Path.GetDirectoryName(_cfg.LogFile));
            Log("监控端口: " + _cfg.PortsText());
            Log("启动命令: " + _cfg.StartCommand);
            Log("点击「启动」开始运行 DSH。");

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 2000;
            _timer.Tick += delegate { UpdateStatus(); };
            _timer.Start();
            UpdateStatus();
        }

        private void BuildUi()
        {
            Text = "DSH 控制器";
            Font = new Font("Microsoft YaHei UI", 9F);
            ClientSize = new Size(560, 430);
            MinimumSize = new Size(560, 430);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;

            _lblDot = new Label();
            _lblDot.Text = "\u25CF";
            _lblDot.Font = new Font("Microsoft YaHei UI", 15F);
            _lblDot.ForeColor = Color.FromArgb(158, 158, 158);
            _lblDot.Location = new Point(14, 14);
            _lblDot.AutoSize = true;

            _lblStatus = new Label();
            _lblStatus.Text = "状态: 检查中…";
            _lblStatus.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            _lblStatus.Location = new Point(38, 14);
            _lblStatus.AutoSize = true;

            Label lblPort = new Label();
            lblPort.Text = "端口 " + _cfg.PortsText() + " · " + _cfg.Url;
            lblPort.Location = new Point(38, 40);
            lblPort.ForeColor = Color.FromArgb(96, 96, 96);
            lblPort.AutoSize = true;

            int y = 70;
            _btnStart = NewButton("启动", 100, y, 90, 34, delegate { RunOp("启动", delegate() {
                string m;
                bool ok = new DshService(_cfg, Log).Start(out m, _chkOpen.Checked);
                Log(m);
            }); });
            _btnStop = NewButton("停止", 200, y, 90, 34, delegate { RunOp("停止", delegate() {
                string m;
                bool ok = new DshService(_cfg, Log).Stop(out m);
                Log(m);
            }); });
            _btnRestart = NewButton("重启", 300, y, 90, 34, delegate { RunOp("重启", delegate() {
                string m;
                bool ok = new DshService(_cfg, Log).Restart(out m, _chkOpen.Checked);
                Log(m);
            }); });
            _btnOpen = NewButton("打开界面", 400, y, 100, 34, delegate {
                try { Process.Start(_cfg.Url); }
                catch (Exception ex) { Log("打开界面失败: " + ex.Message); }
            });

            _chkOpen = new CheckBox();
            _chkOpen.Text = "启动后自动打开界面";
            _chkOpen.Location = new Point(14, y + 42);
            _chkOpen.AutoSize = true;
            _chkOpen.Checked = _cfg.OpenBrowserOnStart;

            Label lblLog = new Label();
            lblLog.Text = "操作日志";
            lblLog.Location = new Point(14, y + 74);
            lblLog.AutoSize = true;

            _logBox = new ListBox();
            _logBox.Location = new Point(14, y + 96);
            _logBox.Size = new Size(532, 210);
            _logBox.HorizontalScrollbar = true;
            _logBox.IntegralHeight = false;

            Button btnLog = new Button();
            btnLog.Text = "打开日志文件";
            btnLog.Location = new Point(14, 388);
            btnLog.Size = new Size(110, 30);
            btnLog.Click += delegate {
                try { Process.Start(_cfg.LogFile); }
                catch (Exception ex) { Log("打开日志失败: " + ex.Message); }
            };

            Button btnCfg = new Button();
            btnCfg.Text = "编辑配置";
            btnCfg.Location = new Point(134, 388);
            btnCfg.Size = new Size(90, 30);
            btnCfg.Click += delegate {
                try { Process.Start("notepad.exe", _cfg.ConfigFile); }
                catch (Exception ex) { Log("打开配置失败: " + ex.Message); }
            };

            Label lblCfg = new Label();
            lblCfg.Text = _cfg.ConfigFile;
            lblCfg.Location = new Point(234, 395);
            lblCfg.AutoSize = true;
            lblCfg.ForeColor = Color.FromArgb(140, 140, 140);

            Controls.Add(_lblDot);
            Controls.Add(_lblStatus);
            Controls.Add(lblPort);
            Controls.Add(_btnStart);
            Controls.Add(_btnStop);
            Controls.Add(_btnRestart);
            Controls.Add(_btnOpen);
            Controls.Add(_chkOpen);
            Controls.Add(lblLog);
            Controls.Add(_logBox);
            Controls.Add(btnLog);
            Controls.Add(btnCfg);
            Controls.Add(lblCfg);
        }

        private static Button NewButton(string text, int x, int y, int w, int h, EventHandler onClick)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, h);
            b.UseVisualStyleBackColor = true;
            b.Click += onClick;
            return b;
        }

        private void UpdateStatus()
        {
            bool running = DshOps.AnyPortListening(_cfg.Ports);
            _lblStatus.Text = running
                ? "运行中 · 端口 " + _cfg.PortsText()
                : "已停止 · 端口 " + _cfg.PortsText() + " 空闲";
            _lblDot.ForeColor = running
                ? Color.FromArgb(46, 125, 50)
                : Color.FromArgb(158, 158, 158);
            _btnStart.Enabled = !_busy && !running;
            _btnStop.Enabled = !_busy;
            _btnRestart.Enabled = !_busy;
            _btnOpen.Enabled = !_busy && running;
        }

        private void RunOp(string name, Action op)
        {
            if (_busy) return;
            _busy = true;
            SetBusy(true);
            Log("—— 开始" + name + " ——");
            Thread t = new Thread(delegate()
            {
                try
                {
                    op();
                }
                catch (Exception ex)
                {
                    Log("操作异常: " + ex.Message);
                }
                finally
                {
                    BeginInvoke(new Action(delegate()
                    {
                        SetBusy(false);
                        _busy = false;
                        UpdateStatus();
                        Log("—— " + name + "结束 ——");
                    }));
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void SetBusy(bool busy)
        {
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
            _btnStart.Enabled = !busy;
            _btnStop.Enabled = !busy;
            _btnRestart.Enabled = !busy;
            _btnOpen.Enabled = !busy;
            _chkOpen.Enabled = !busy;
        }

        private void Log(string text)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Log), text);
                return;
            }
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + text;
            _logBox.Items.Add(line);
            while (_logBox.Items.Count > 400) _logBox.Items.RemoveAt(0);
            _logBox.TopIndex = _logBox.Items.Count - 1;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy)
            {
                if (MessageBox.Show("正在执行操作，确定要退出吗？", "DSH 控制器",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            base.OnFormClosing(e);
        }
    }
}
