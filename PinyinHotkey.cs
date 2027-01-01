// PinyinHotkey
// Single-key shortcuts for Chinese IME in design apps.
// Keep Chinese input on. Keep design shortcuts alive.
// Pinyin stays. Shortcuts work.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using H = System.IntPtr;

[assembly: AssemblyTitle("PinyinHotkey")]
[assembly: AssemblyProduct("PinyinHotkey")]
[assembly: AssemblyFileVersion("1.4.0.0")]
[assembly: AssemblyDescription("Single-key shortcuts for Chinese IME in design apps.")]

class PinyinHotkey {
    static bool taskManagerOnly;
    static bool taskManagerEnabled;
    static bool serviceDesktop;
    const string InstanceName = @"Local\PinyinHotkey.Desktop.v1";

    struct Gui { public int size, flags; public H active, focus, capture, menu, move, caret; public int l,t,r,b; }
    delegate H Filter(int code, H msg, H data); delegate bool Visit(H window, H data);
    [DllImport("user32")] static extern H SetWindowsHookExW(int kind, Filter fn, H module, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(H hook);
    [DllImport("user32")] static extern H CallNextHookEx(H hook, int code, H msg, H data);
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint id, ref Gui g);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(H h, System.Text.StringBuilder buf, int n);
    [DllImport("user32")] static extern bool EnumChildWindows(H parent, Visit fn, H arg);
    [DllImport("user32")] static extern bool IsWindowVisible(H h);
    [DllImport("user32")] static extern int GetDlgCtrlID(H h);
    [DllImport("user32")] static extern H GetParent(H h);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern bool PostMessageW(H h, int message, H key, H flags);
    [DllImport("user32")] static extern H SendMessageTimeoutW(H window, int message, H wParam, H lParam,
        uint flags, uint timeout, out H result);
    static string Class(H h) { var b=new System.Text.StringBuilder(80); GetClassName(h,b,80); return b.ToString(); }
    // Photoshop 2023 区分“文字工具已选中”和“真正在编辑文字”：
    // - 仅选中文字工具：选项栏是 ComboBox 3708 + Edit 6320/6321/6323；
    // - 点进文字层开始编辑后：Edit 变成 6316/6317/6319，并出现提交/取消勾选。
    // 3708 在两种状态下都存在，不能作为文字编辑的判据；否则选中文字工具但
    // 未编辑时 B/V/E 会被错误地交给输入法。移动工具是 ComboBox 950，画笔工具
    // 是 ComboBox 801 + Edit 6079–6082，都不包含以下编辑态 ID。
    // 3089 保留给旧版 Photoshop 兼容。
    static readonly int[] PsTextEditingIds = { 3089, 6316, 6317, 6319 };
    static bool InControlBar(H h) {
        for (int i=0;i<5;i++) {
            h=GetParent(h);
            if (h==H.Zero) return false;
            if (Class(h)=="OWL.ControlBar") return true;
        }
        return false;
    }
    // Windows 10 任务管理器。多个页面共用 DirectUIHWND，单凭焦点无法排除性能页。
    static bool TaskManagerList(Gui g, string focus) {
        const int menuFlags = 0x04 | 0x08 | 0x10; // GUI_INMENUMODE / SYSTEMMENUMODE / POPUPMENUMODE
        if ((g.flags & menuFlags) != 0 || !IsWindowVisible(g.focus)) return false;

        H content = g.focus;
        if (focus == "SysListView32") {
            // 详细信息、服务使用原生列表。编辑控件及其余子窗口均不匹配。
            H sink = GetParent(g.focus);
            if (Class(sink) != "CtrlNotifySink") return false;
            content = GetParent(sink);
        }
        if (Class(content) != "DirectUIHWND") return false;
        H host = GetParent(content);
        if (Class(host) != "NativeHWNDHost" || GetParent(host) != g.active) return false;
        if (focus == "SysListView32") return true;

        H tabs = H.Zero;
        EnumChildWindows(content, (child, data) => {
            if (GetDlgCtrlID(child) != 30100 || !IsWindowVisible(child) || Class(child) != "SysTabControl32")
                return true;
            tabs = child;
            return false;
        }, H.Zero);
        if (tabs == H.Zero) return false;

        const int TCM_GETCURSEL = 0x130B;
        const uint SMTO_ABORTIFHUNG = 2;
        H page;
        if (SendMessageTimeoutW(tabs, TCM_GETCURSEL, H.Zero, H.Zero, SMTO_ABORTIFHUNG, 15, out page) == H.Zero)
            return false;
        // 进程、应用历史记录、启动、用户。查询超时或页面未知时交回原按键。
        return page == (H)0 || page == (H)2 || page == (H)3 || page == (H)4;
    }

    [DllImport("user32")] static extern H GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(H window, out uint pid);
    [DllImport("user32")] static extern bool IsWindowEnabled(H window);
    [DllImport("user32")] static extern bool IsIconic(H window);
    [DllImport("user32")] static extern H GetWindow(H window, uint cmd);
    [DllImport("kernel32")] static extern H OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(H process, uint flags, System.Text.StringBuilder path, ref int size);
    [DllImport("kernel32")] static extern bool CloseHandle(H handle);

    // 只查询当前窗口所属的进程，允许 ZBrush 在工具启动之后打开或重启。
    static bool IsZBrushProcess(H window) {
        uint pid;
        if (GetWindowThreadProcessId(window, out pid)==0 || pid==0) return false;
        H process=OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process==H.Zero) return false;
        try {
            var path=new System.Text.StringBuilder(1024);
            int size=path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref size)
                && path.ToString().EndsWith(@"\ZBrush.exe", StringComparison.OrdinalIgnoreCase);
        } finally { CloseHandle(process); }
    }

    static bool ZBrushShortcut(Gui g) {
        H w=g.active;
        if (w!=g.focus || w!=GetForegroundWindow() || g.flags!=0 || g.caret!=H.Zero ||
            g.capture!=H.Zero || g.menu!=H.Zero || g.move!=H.Zero ||
            GetWindow(w,4)!=H.Zero || !IsWindowVisible(w) || !IsWindowEnabled(w) ||
            IsIconic(w) || !IsZBrushProcess(w)) return false;

        // ZBrush 2022 的 SubTool 重命名框可能先获得焦点，稍后才出现插入符。
        bool editor=false;
        EnumChildWindows(w,(child,data)=>{
            if (IsWindowVisible(child)) {
                string c=Class(child);
                editor=c.Length==0 || c=="Edit" || c.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase)
                    || c.StartsWith("ComboBox",StringComparison.OrdinalIgnoreCase);
            }
            return !editor;
        },H.Zero);
        return !editor && GetForegroundWindow()==w;
    }

    static bool Shortcut(Gui g) {
        string app=Class(g.active), focus=Class(g.focus);
        if (app=="TaskManagerWindow") return !serviceDesktop && !taskManagerEnabled && TaskManagerList(g, focus);
        if (taskManagerOnly) return false;
        if (app=="ZBrush") return ZBrushShortcut(g);
        if (app=="WorkerW" || app=="Progman") return focus=="SysListView32";
        if (app=="CabinetWClass") {
            // 右侧文件列表：SHELLDLL_DefView 下的 DirectUIHWND。
            if (focus=="DirectUIHWND" && Class(GetParent(g.focus))=="SHELLDLL_DefView") return true;
            // 左侧导航窗格：Windows 11 的导航树是 NamespaceTreeControl 下的
            // SysTreeView32。选中目录后直接输入字母时，它与右侧文件列表一样用于
            // 按首字母快速定位，因此没有文本光标时也应接管，避免字母进入输入法。
            // 进入 F2 重命名或搜索框时焦点会变成 Edit/DirectUIHWND 并出现光标，
            // 既不会命中这里，也会被 Route 中的 caret 检查挡住，中文输入不受影响。
            if (focus=="SysTreeView32" && Class(GetParent(g.focus))=="NamespaceTreeControl") return true;
            if (focus=="NamespaceTreeControl" && Class(GetParent(g.focus))=="CtrlNotifySink") return true;
            // 控制面板等 Shell 页面：内容区不在 SHELLDLL_DefView 里，而是
            // DUIViewWndClassName 下的 DirectUIHWND。没有文本光标时，字母用于
            // 类别/项目的首字母定位。搜索框是 SearchEditBoxWrapperClass 下的
            // DirectUIHWND，并且有真实 caret，不会命中这里，也不会被 Route 接管。
            if (focus=="DirectUIHWND" && Class(GetParent(g.focus))=="DUIViewWndClassName") return true;
            // 经典 Shell 文件夹视图（例如“程序和功能”）：SHELLDLL_DefView 内是
            // SysListView32，而不是 DirectUIHWND。无文本光标时，字母用于列表首字母
            // 定位；搜索框和重命名输入框有真实 caret，不会命中这里。
            if (focus=="SysListView32" && Class(GetParent(g.focus))=="SHELLDLL_DefView") return true;
            return false;
        }
        if (app=="illustrator") {
            // Illustrator 2023 的画布控件是 OWL.Document 下的 DroverLord；
            // 它在“选中文字对象”和“正在编辑文字”时焦点、caret 都一样，必须向
            // 运行中的 Illustrator 查询 app.selection：只有 TextRange/Story 才
            // 表示正在编辑，此时把字母交给输入法；否则继续作为工具快捷键。
            bool inCanvas = focus=="illustrator";
            H h=g.focus;
            for (int i=0; i<8 && !inCanvas && h!=H.Zero; i++) {
                if (Class(h)=="OWL.Document") { inCanvas=true; break; }
                h=GetParent(h);
            }
            if (!inCanvas) return false;
            return !AiBridge.IsEditing();
        }
        if (app!="Photoshop") return false;
        // 选择文字工具但尚未进入文本编辑时，Photoshop 会把焦点放在主窗口本身。
        // 此时按键应继续作为工具快捷键，投递给这个主窗口即可（实测可切到画笔）。
        // 真正点进文字层后焦点会变成 OWL.Document 下的 PSViewC，再走下面的文本工具保护。
        if (focus=="Photoshop") return true;
        if (focus!="PSViewC" || Class(GetParent(g.focus))!="OWL.Document") return false;
        bool bar=false, font=false;
        EnumChildWindows(g.active,(h,p)=>{ if (IsWindowVisible(h)) {
            bar |= Class(h)=="OWL.ControlBar";
            if (Array.IndexOf(PsTextEditingIds,GetDlgCtrlID(h))>=0 && InControlBar(h)) font=true;
        } return !font; },H.Zero);
        return bar && !font;
    }
    static readonly int[] Modifiers = { 16, 17, 18, 91, 92 };
    static H Route(int code,H msg,H data) {
        if (code == 0 && msg == (H)0x100) {
            int key = Marshal.ReadInt32(data);
            if (key >= 65 && key <= 90 && !Array.Exists(Modifiers, k => GetAsyncKeyState(k) < 0)) {
                var g = new Gui { size = Marshal.SizeOf(typeof(Gui)) };
                bool valid = GetGUIThreadInfo(0, ref g) && g.caret == H.Zero && g.focus != H.Zero;
                if (valid && Shortcut(g) && PostMessageW(g.focus, 0x100, (H)key, (H)(1 | (Marshal.ReadInt32(data,4) << 16))))
                    return (H)1;
            }
        }
        return CallNextHookEx(H.Zero,code,msg,data);
    }
    static bool IsAdministrator() {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    static string ReadyName(int parentId) {
        return @"Local\PinyinHotkey.TaskManager." + parentId;
    }

    // 只在用户从托盘启用后运行。事件只传递启停状态，按键在本进程内判断和投递。
    static void RunTaskManager(int parentId) {
        if (!IsAdministrator()) return;
        taskManagerOnly = true;
        using (var parent = Process.GetProcessById(parentId))
        using (var ready = EventWaitHandle.OpenExisting(ReadyName(parentId)))
        using (var timer = new System.Windows.Forms.Timer { Interval = 250 }) {
            if (parent.HasExited || !String.Equals(parent.MainModule.FileName,
                    Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return;
            Filter handler = Route;
            H hook = SetWindowsHookExW(13, handler, Marshal.GetHINSTANCE(typeof(PinyinHotkey).Module), 0);
            if (hook == H.Zero) return;
            try {
                timer.Tick += delegate {
                    if (parent.HasExited || !ready.WaitOne(0)) Application.ExitThread();
                };
                timer.Start();
                ready.Set();
                Application.Run();
            } finally {
                ready.Reset();
                UnhookWindowsHookEx(hook);
                GC.KeepAlive(handler);
            }
        }
    }

    static void RunTray(NotifyIcon tray) {
        int id = Process.GetCurrentProcess().Id;
        using (var menu = new ContextMenuStrip())
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, ReadyName(id)))
        using (var timer = new System.Windows.Forms.Timer { Interval = 250 })
        using (var launcher = new BackgroundWorker()) {
            const string enable = "启用任务管理器支持（需要管理员权限）";
            const string trayTitle = "PinyinHotkey 1.4.0";
            const string exitHint = " · 右键菜单退出";
            var item = new ToolStripMenuItem(enable);
            menu.Items.Add(item);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Application.Exit(); });
            tray.ContextMenuStrip = menu;
            tray.Text = trayTitle + exitHint;

            Process helper = null;
            // UAC 对话框可能长时间等待，避免阻塞主程序的键盘钩子。
            launcher.DoWork += (sender, args) => {
                args.Result = Process.Start(new ProcessStartInfo(Application.ExecutablePath,
                    "--task-manager " + id) { UseShellExecute = true, Verb = "runas" });
            };
            launcher.RunWorkerCompleted += (sender, args) => {
                if (args.Error != null || args.Result == null) {
                    item.Enabled = true;
                    item.Text = enable;
                    tray.ShowBalloonTip(4000, "任务管理器支持未启用",
                        "未能启动管理员进程。可右键托盘图标重试。", ToolTipIcon.Info);
                    return;
                }
                helper = (Process)args.Result;
                timer.Start();
            };
            item.Click += delegate {
                item.Enabled = false;
                if (taskManagerEnabled) {
                    item.Text = "正在停用任务管理器支持…";
                    ready.Reset();
                } else {
                    item.Text = "正在启动任务管理器支持…";
                    launcher.RunWorkerAsync();
                }
            };
            timer.Tick += delegate {
                if (helper.HasExited) {
                    timer.Stop();
                    helper.Dispose();
                    helper = null;
                    if (!taskManagerEnabled || ready.WaitOne(0))
                        tray.ShowBalloonTip(4000, "任务管理器支持已停止", "可右键托盘图标重试。", ToolTipIcon.Warning);
                    ready.Reset();
                    taskManagerEnabled = false;
                    item.Enabled = true;
                    item.Checked = false;
                    item.Text = enable;
                    tray.Text = trayTitle + exitHint;
                } else if (!taskManagerEnabled && ready.WaitOne(0)) {
                    taskManagerEnabled = true;
                    item.Enabled = true;
                    item.Checked = true;
                    item.Text = "任务管理器支持已启用（点击停用）";
                    tray.Text = trayTitle + " · 任务管理器支持已启用" + exitHint;
                }
            };
            if (IsAdministrator()) {
                item.Enabled = false;
                item.Text = "主程序已以管理员身份运行";
                tray.Text = trayTitle + " · 管理员" + exitHint;
            }
            tray.Visible = true;
            try { Application.Run(); }
            finally {
                tray.Visible = false;
                ready.Reset();
                if (helper != null) helper.Dispose();
            }
        }
    }

    [STAThread] static void Main(string[] args) {
        if (args.Length == 1) {
            if (args[0] == "--service") {
                using (var service = new PinyinHotkey_Service()) ServiceBase.Run(service);
                return;
            }
            if (args[0] == "--service-desktop" || args[0] == "--service-task-manager") {
                RunServiceWorker(args[0] == "--service-task-manager");
                return;
            }
        }
        int parentId;
        if (args.Length == 2 && args[0] == "--task-manager" && int.TryParse(args[1], out parentId)) {
            // 用户可在 Windows 授权窗口仍打开时退出主程序。
            try { RunTaskManager(parentId); }
            catch (ArgumentException) { }
            catch (WaitHandleCannotBeOpenedException) { }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            catch (UnauthorizedAccessException) { }
            return;
        }
        bool first;
        Filter handler=Route;
        using (var single=new Mutex(true, InstanceName,out first))
        using (var tray=new NotifyIcon { Icon=System.Drawing.SystemIcons.Application }) {
            if (!first) { MessageBox.Show("PinyinHotkey 已在运行。请右键单击托盘图标，选择「退出」。", "PinyinHotkey"); return; }
            AiBridge.Start();
            H hook=SetWindowsHookExW(13,handler,Marshal.GetHINSTANCE(typeof(PinyinHotkey).Module),0);
            if (hook==H.Zero) { MessageBox.Show("快捷键过滤器启动失败", "PinyinHotkey"); return; }
            try { RunTray(tray); } finally { AiBridge.Stop(); UnhookWindowsHookEx(hook); GC.KeepAlive(handler); }
        }
    }

    const string DesktopReady = @"Local\PinyinHotkey.ServiceDesktop";

    static bool ServiceActive(ServiceController service, bool allowStarting) {
        try {
            service.Refresh();
            return service.Status == ServiceControllerStatus.Running
                || allowStarting && service.Status == ServiceControllerStatus.StartPending;
        } catch (InvalidOperationException) {
            return false;
        } catch (Win32Exception) {
            return false;
        }
    }

    static bool DesktopIsRunning(Mutex desktop) {
        try {
            if (!desktop.WaitOne(0)) return true;
        } catch (AbandonedMutexException) {
            // The desktop process exited while it owned the mutex.
        }
        desktop.ReleaseMutex();
        return false;
    }

    static Mutex WaitForDesktop(ServiceController service) {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < 15000 && ServiceActive(service, true)) {
            try {
                var ready = Mutex.OpenExisting(DesktopReady);
                if (DesktopIsRunning(ready)) return ready;
                ready.Dispose();
            } catch (WaitHandleCannotBeOpenedException) {
            } catch (UnauthorizedAccessException) {
                return null;
            }
            Thread.Sleep(250);
        }
        return null;
    }

    static void RunServiceWorker(bool taskManager) {
        if (taskManager != IsAdministrator()) return;
        taskManagerOnly = taskManager;
        serviceDesktop = !taskManager;
        bool first;
        using (var service = new ServiceController(PinyinHotkey_Service.Name))
        using (var single = new Mutex(true, taskManager ? @"Local\PinyinHotkey.ServiceTaskManager" : InstanceName, out first)) {
            if (!first || !ServiceActive(service, true)) return;
            using (var ready = taskManager ? WaitForDesktop(service) : new Mutex(false, DesktopReady))
            using (var timer = new System.Windows.Forms.Timer { Interval = 500 }) {
                if (ready == null || !ServiceActive(service, true)) return;
                Filter handler = Route;
                H hook = SetWindowsHookExW(13, handler, Marshal.GetHINSTANCE(typeof(PinyinHotkey).Module), 0);
                if (hook == H.Zero) return;
                bool ownsDesktop = false;
                try {
                    if (!taskManager) {
                        try {
                            ownsDesktop = ready.WaitOne(0);
                        } catch (AbandonedMutexException) {
                            ownsDesktop = true;
                        }
                        if (!ownsDesktop) return;
                        AiBridge.Start();
                    }
                    timer.Tick += delegate {
                        if (!ServiceActive(service, true) || taskManager && !DesktopIsRunning(ready))
                            Application.ExitThread();
                    };
                    timer.Start();
                    Application.Run();
                } finally {
                    if (!taskManager) {
                        if (ownsDesktop) ready.ReleaseMutex();
                        AiBridge.Stop();
                    }
                    UnhookWindowsHookEx(hook);
                    GC.KeepAlive(handler);
                }
            }
        }
    }
}

// Read-only Illustrator bridge. COM is queried on this worker thread (never on the
// keyboard-hook thread), with a short bounded wait. Any error/timeout is treated as
// "not safe to intercept": original keys pass through, so keyboard input never hangs.
static class AiBridge {
    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coInit);
    [DllImport("oleaut32.dll", PreserveSig=false)]
    static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);

    const string Script =
        "(function(){try{var s=app.selection;if(!s)return '0';" +
        "if(s.typename=='TextRange')return '1';" +
        "try{if(s.parent&&s.parent.typename=='Story')return '1';}catch(e){}" +
        "return '0';}catch(e){return 'E';}})()";

    static readonly object gate=new object();
    static readonly AutoResetEvent request=new AutoResetEvent(false);
    static readonly ManualResetEvent completed=new ManualResetEvent(false);
    static Thread worker;
    static bool pending;
    static string result="E";
    static volatile bool stopping;
    static object illustrator;
    static DateTime lastAttach=DateTime.MinValue;

    public static void Start() {
        lock (gate) {
            if (worker!=null) return;
            stopping=false;
            worker=new Thread(Loop);
            worker.IsBackground=true;
            worker.Name="PinyinHotkey-AiBridge";
            worker.Start();
        }
        request.Set(); // best-effort warm-up so the first AI shortcut is not delayed by attach
    }

    public static void Stop() {
        stopping=true;
        try { request.Set(); } catch { }
    }

    public static bool IsEditing() {
        Start();
        lock (gate) {
            if (pending) return true; // a previous COM query is still stuck: fail safe
            pending=true;
            completed.Reset();
            request.Set();
        }
        if (!completed.WaitOne(150)) return true; // timeout/error: pass keys to the IME
        lock (gate) {
            pending=false;
            return result!="0";
        }
    }

    static void Loop() {
        try { CoInitializeEx(IntPtr.Zero,0); } catch { }
        while (!stopping) {
            if (!request.WaitOne(500)) continue;
            if (stopping) break;
            string r=Query();
            lock (gate) {
                result=r;
                pending=false;
                completed.Set();
            }
        }
    }

    static string Query() {
        try {
            if (illustrator==null) {
                if ((DateTime.UtcNow-lastAttach).TotalMilliseconds<1000) return "E";
                lastAttach=DateTime.UtcNow;
                Type t=Type.GetTypeFromProgID("Illustrator.Application");
                if (t==null) return "E";
                Guid clsid=t.GUID;
                object obj;
                GetActiveObject(ref clsid,IntPtr.Zero,out obj);
                if (obj==null) return "E";
                illustrator=obj;
            }
            object r=illustrator.GetType().InvokeMember("DoJavaScript",BindingFlags.InvokeMethod,null,illustrator,new object[]{Script});
            string s=r==null ? "E" : r.ToString().Trim();
            return (s=="0" || s=="1") ? s : "E";
        } catch {
            illustrator=null;
            return "E";
        }
    }
}
