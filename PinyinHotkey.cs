// PinyinHotkey
// Single-key shortcuts for Chinese IME in design apps.
// Keep Chinese input on. Keep design shortcuts alive.
// Pinyin stays. Shortcuts work.
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading.Tasks;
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
[assembly: AssemblyFileVersion("1.5.0.0")]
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
    // PS 2020 和 2023 的两个文字工具组会在选项栏与 PSCtlStorage 间换位。
    // 只配对同一主窗口中的直接子控件。每次按键重新读取，不缓存上一次的编辑状态。
    internal class PsControls {
        internal enum Mode { Unknown, OtherTool, TypeIdle, Editing }
        [DllImport("user32", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern H FindWindowExW(H parent,H after,string className,string title);

        // 把只读 Win32 访问与判定分开，便于用实际窗口树回放同一份逻辑。
        internal virtual H Child(H parent,H after,string type) {
            return FindWindowExW(parent,after,type,null);
        }
        internal virtual string Kind(H h) { return Class(h); }
        internal virtual int Id(H h) { return GetDlgCtrlID(h); }
        internal virtual bool Visible(H h) { return IsWindowVisible(h); }
        internal virtual H VisibleBar(H root) {
            H bar=H.Zero;
            EnumChildWindows(root,(child,data)=>{
                if (IsWindowVisible(child) && Class(child)=="OWL.ControlBar") {
                    if (bar!=H.Zero) { bar=H.Zero; return false; }
                    bar=child;
                }
                return true;
            },H.Zero);
            return bar;
        }

        sealed class Group {
            internal readonly int[] Combo=new int[3], Edit=new int[3];
            internal readonly H[] Handles=new H[6];
            internal bool Valid() {
                Array.Sort(Edit);
                return Edit[0]>0 && Edit[0]<Edit[1] && Edit[1]<Edit[2] &&
                    Combo[0]>0 && Combo[1]>0 && Combo[2]>0 &&
                    Combo[0]!=Combo[1] && Combo[0]!=Combo[2] && Combo[1]!=Combo[2];
            }
            internal bool SameCombo(Group b) {
                for(int i=0;i<3;i++) if(Combo[i]!=b.Combo[i]) return false;
                return true;
            }
            internal Mode Compare(Group stored) {
                int delta=Edit[0]-stored.Edit[0];
                if (delta==0 || Edit[1]-stored.Edit[1]!=delta || Edit[2]-stored.Edit[2]!=delta)
                    return Mode.Unknown;
                // 两份采样中，编辑组的三个编号全部小于空闲组，且两组没有交叠。
                if (Edit[2]<stored.Edit[0]) return Mode.Editing;
                if (Edit[0]>stored.Edit[2]) return Mode.TypeIdle;
                return Mode.Unknown;
            }
        }

        // 两个实测版本均按此顺序枚举。隐藏的下拉框也是结构的一部分。
        static readonly string[] Pattern={"ComboBox","ComboBox","Edit","ComboBox","Edit","Edit"};
        Group ReadGroup(H parent,H first,bool active) {
            var group=new Group();
            H h=first;
            int combo=0,edit=0;
            for(int i=0;i<Pattern.Length;i++) {
                if(i>0) h=Child(parent,h,null);
                if(h==H.Zero || Kind(h)!=Pattern[i]) return null;
                bool isEdit=Pattern[i]=="Edit";
                if(Visible(h)!=(active && (i==0 || isEdit))) return null;
                group.Handles[i]=h;
                if(isEdit) group.Edit[edit++]=Id(h);
                else group.Combo[combo++]=Id(h);
            }
            return group.Valid()?group:null;
        }
        // 读取结束后复核同一组仍在原侧：可见组留在选项栏，隐藏组留在存储区。
        bool InPlace(Group group,bool active) {
            for(int i=0;i<6;i++)
                if(Visible(group.Handles[i])!=(active && (i==0 || Pattern[i]=="Edit")))
                    return false;
            return true;
        }
        // 仅在找不到配对组时扫描隐藏区，判断是否已经出现任意完整的文字工具形状。
        // 2027-01-01 实测：PS 2020 首次进入文字编辑前，隐藏区只有零散的
        // ComboBox#3708 等不完整控件，不能把这个当作完整配对组。
        bool HasStoredTextGroup(H storage) {
            var recent=new string[Pattern.Length];
            int count=0;
            H h=H.Zero;
            for(int i=0;;i++) {
                if(i>=2048) return true;
                h=Child(storage,h,null);
                if(h==H.Zero) return false;
                recent[count%Pattern.Length]=Kind(h);
                count++;
                if(count<Pattern.Length) continue;
                bool match=true;
                for(int j=0;j<Pattern.Length;j++)
                    if(recent[(count-Pattern.Length+j)%Pattern.Length]!=Pattern[j]) { match=false; break; }
                if(match) return true;
            }
        }

        internal Mode Inspect(H root) {
            if(root==H.Zero) return Mode.Unknown;
            H bar=VisibleBar(root);
            if(bar==H.Zero) return Mode.Unknown;
            H view=H.Zero,child=H.Zero;
            for(int i=0;;i++) {
                if(i>=64) return Mode.Unknown;
                child=Child(bar,child,"PSViewC");
                if(child==H.Zero) break;
                if(!Visible(child)) continue;
                if(view!=H.Zero) return Mode.Unknown;
                view=child;
            }
            if(view==H.Zero) return Mode.Unknown;

            Group current=null;
            int combos=0,visibleCombos=0,edits=0;
            bool partial=false;
            child=H.Zero;
            for(int i=0;;i++) {
                if(i>=256) return Mode.Unknown;
                child=Child(view,child,null);
                if(child==H.Zero) break;
                string c=Kind(child);
                if(c=="") return Mode.Unknown;
                if(c=="Edit" && Visible(child)) edits++;
                if(c!="ComboBox") continue;
                combos++;
                if(!Visible(child)) continue;
                visibleCombos++;
                H next=Child(view,child,null);
                if(next==H.Zero || Kind(next)!="ComboBox" || Visible(next)) continue;
                H third=Child(view,next,null);
                if(third==H.Zero || Kind(third)!="Edit" || !Visible(third)) continue;
                partial=true;
                var g=ReadGroup(view,child,true);
                if(g==null) continue;
                if(current!=null) return Mode.Unknown;
                current=g;
            }
            if(current==null) {
                // 常规画笔等也有数值框。PS 2023 的图章工具选项栏有 3 个 ComboBox
                // （其中 2 个可见）和 3 个 Edit，不能仅凭数量当作残缺文字组。
                // 文字组的 3 个 ComboBox 只有首个可见，因此仅在可见下拉框不超过
                // 1 个时才按残缺文字组保守放行。
                return partial || (combos>=3 && edits==3 && visibleCombos<=1) ? Mode.Unknown : Mode.OtherTool;
            }

            H storage=Child(root,H.Zero,"PSCtlStorage");
            if(storage==H.Zero || Visible(storage) || Child(root,storage,"PSCtlStorage")!=H.Zero)
                return Mode.Unknown;
            // 存储区可含数百个控件。仅展开与当前组首个下拉框编号相同的候选组。
            Group partner=null;
            child=H.Zero;
            for(int i=0;;i++) {
                if(i>=512) return Mode.Unknown;
                child=Child(storage,child,"ComboBox");
                if(child==H.Zero) break;
                if(Id(child)!=current.Combo[0]) continue;
                Group candidate=ReadGroup(storage,child,false);
                if(candidate==null || !current.SameCombo(candidate)) continue;
                if(partner!=null) return Mode.Unknown;
                partner=candidate;
            }
            if(partner==null) {
                // PS 2020 首次进入文字编辑前只构建了可见的空闲组；隐藏区没有完整的
                // 配对组，只有零散控件（实测含一个后接 Static 的 ComboBox#3708）。
                // 这种状态是文字工具空闲，不能因为配对失败把 V/B 等首键交给输入法。
                // 若隐藏区已有任意完整文字形状组、存储区不可用或读取期间换位，仍放行原按键。
                if(HasStoredTextGroup(storage)) return Mode.Unknown;
                return InPlace(current,true) ? Mode.TypeIdle : Mode.Unknown;
            }
            Mode result=current.Compare(partner);
            if(result==Mode.TypeIdle) {
                // 枚举期间若两组发生换位，不得依据旧的空闲状态转发。
                if(!InPlace(current,true) || !InPlace(partner,false)) return Mode.Unknown;
            }
            return result;
        }

        internal static bool CanIntercept(Mode mode) {
            return mode==Mode.OtherTool || mode==Mode.TypeIdle;
        }
    }
    static readonly PsControls photoshop=new PsControls();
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
    [DllImport("kernel32")] internal static extern H OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", CharSet=CharSet.Unicode)]
    internal static extern bool QueryFullProcessImageName(H process, uint flags, System.Text.StringBuilder path, ref int size);
    [DllImport("kernel32")] internal static extern bool CloseHandle(H handle);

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

    internal static bool IsForegroundProcess(H window,uint expected) {
        uint pid;
        return GetForegroundWindow()==window && GetWindowThreadProcessId(window,out pid)!=0 && pid==expected;
    }

    static bool Shortcut(Gui g, bool isPunctuation) {
        string app=Class(g.active), focus=Class(g.focus);
        // 标点只在设计软件中作为单键快捷键转发。Windows 列表仍只处理 A–Z 首字母定位。
        if (isPunctuation && !SupportsPunctuation(app)) return false;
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
            // 表示正在编辑，此时把字母和标点都交给输入法；否则继续作为工具快捷键。
            bool inCanvas = focus=="illustrator";
            H h=g.focus;
            for (int i=0; i<8 && !inCanvas && h!=H.Zero; i++) {
                if (Class(h)=="OWL.Document") { inCanvas=true; break; }
                h=GetParent(h);
            }
            if (!inCanvas) return false;
            uint pid;
            if (GetWindowThreadProcessId(g.active,out pid)==0 || !AiBridge.CanIntercept(g.active,pid)) return false;
            // 等待期间可能切换版本或进入文本框。旧焦点的结果不能用于新窗口。
            var now=new Gui { size=g.size };
            return GetGUIThreadInfo(0,ref now) && now.active==g.active && now.focus==g.focus &&
                   now.caret==H.Zero && IsForegroundProcess(g.active,pid);
        }
        if (app!="Photoshop") return false;
        // 两类焦点共用文字输入保护，主窗口焦点也不直接接管。
        if (g.focus!=g.active && (focus!="PSViewC" || Class(GetParent(g.focus))!="OWL.Document"))
            return false;
        if (!PsControls.CanIntercept(photoshop.Inspect(g.active))) return false;
        var check=new Gui { size=g.size };
        return GetGUIThreadInfo(0,ref check) && check.active==g.active && check.focus==g.focus &&
            check.caret==H.Zero && GetForegroundWindow()==g.active;
    }
    // 主键盘上的无修饰标点键，按 VK_OEM_* 物理键位转发。不含 Shift 产生的符号，
    // 也不含小键盘运算符、空格、回车、Esc、Tab 等编辑/候选窗控制键。
    internal static bool IsPunctuationKey(int key) {
        switch(key) {
            case 0xBA: // ; :
            case 0xBB: // = +
            case 0xBC: // , <
            case 0xBD: // - _
            case 0xBE: // . >
            case 0xBF: // / ?
            case 0xC0: // ` ~
            case 0xDB: // [ {
            case 0xDC: // \ |
            case 0xDD: // ] }
            case 0xDE: // ' "
            case 0xE2: // ISO 额外键（部分键盘的 \ |）
                return true;
            default:
                return false;
        }
    }
    internal static bool IsShortcutKey(int key) {
        return (key>=65 && key<=90) || IsPunctuationKey(key);
    }
    // 只对具有单键工具快捷键的设计软件启用标点；Shell、桌面、任务管理器
    // 仍保持 A–Z 首字母定位，避免向列表投递无意义的标点。
    internal static bool SupportsPunctuation(string app) {
        return app=="Photoshop" || app=="illustrator" || app=="ZBrush";
    }
    internal static bool IsUnmodifiedShortcutKey(int key,bool modifierDown) {
        return !modifierDown && IsShortcutKey(key);
    }
    static readonly int[] Modifiers = { 16, 17, 18, 91, 92 };
    static H Route(int code,H msg,H data) {
        if (code == 0 && msg == (H)0x100) {
            int key = Marshal.ReadInt32(data);
            // Shift、Ctrl、Alt、Win 仍保留原路径；标点只处理无修饰单键。
            bool modifierDown = Array.Exists(Modifiers, k => GetAsyncKeyState(k) < 0);
            if (IsUnmodifiedShortcutKey(key,modifierDown)) {
                var g = new Gui { size = Marshal.SizeOf(typeof(Gui)) };
                bool valid = GetGUIThreadInfo(0, ref g) && g.caret == H.Zero && g.focus != H.Zero;
                if (valid && Shortcut(g,IsPunctuationKey(key)) &&
                    PostMessageW(g.focus, 0x100, (H)key, (H)(1 | (Marshal.ReadInt32(data,4) << 16))))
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
            const string trayTitle = "PinyinHotkey 1.5.0";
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
            if (!first) {
                MessageBox.Show("PinyinHotkey 已在运行。\n\n请右键单击任务栏托盘中的 PinyinHotkey 图标并选择「退出」。\n如果托盘没有显示图标，请点击任务栏右下角的「^」展开隐藏图标，找到 PinyinHotkey 后再右键退出。", "PinyinHotkey");
                return;
            }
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

// 每个前台 Illustrator 进程独立持有 COM 连接、请求和重试计时。
// 钩子只等待本次请求。即使上一次查询超时，迟到的结果也不能交给下一键。
static class AiBridge {
    [DllImport("oleaut32.dll", PreserveSig=false)]
    static extern void GetActiveObject(ref Guid clsid, IntPtr reserved, [MarshalAs(UnmanagedType.IUnknown)] out object ppunk);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(H handle, uint timeout);

    const string ProgId="Illustrator.Application";
    const int TimeoutMs=150;
    const uint WaitTimeout=258;
    static readonly object gate=new object();
    static readonly Dictionary<uint,Worker> workers=new Dictionary<uint,Worker>();
    static bool stopping;

    internal enum State { Unknown, Editing, NotEditing }

    internal static string RegistryValue(string path) {
        using (var key=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(path,false))
            return key==null ? null : key.GetValue(null) as string;
    }

    // 只读查询注册表。未注册的版本不能盲目回退到最后安装的 Illustrator。
    internal static Guid Resolve(string exe, int major, Func<string,string> read) {
        if (major<=0 || String.IsNullOrEmpty(exe) ||
            !String.Equals(System.IO.Path.GetFileName(exe),"Illustrator.exe",StringComparison.OrdinalIgnoreCase))
            return Guid.Empty;
        var version=major.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string value=read(ProgId+"."+version+@"\CLSID");
        Guid id;
        if (!String.IsNullOrEmpty(value)) return Guid.TryParse(value,out id) ? id : Guid.Empty;

        // 某些安装只登记通用接口。必须能证明其本地服务器正是前台 EXE。
        if (!Guid.TryParse(read(ProgId+@"\CLSID"),out id) || id==Guid.Empty) return Guid.Empty;
        string command=read(@"CLSID\"+id.ToString("B")+@"\LocalServer32");
        if (String.IsNullOrWhiteSpace(command)) return Guid.Empty;
        command=command.TrimStart();
        string prefix=command.StartsWith("\"",StringComparison.Ordinal) ? "\""+exe+"\"" : exe;
        if (!command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
            (command.Length>prefix.Length && !Char.IsWhiteSpace(command[prefix.Length]))) return Guid.Empty;
        return id;
    }

    internal static object Attach(Guid id) {
        object obj;
        GetActiveObject(ref id,H.Zero,out obj);
        return obj;
    }

    // 版本检查和原有的选区检查合并在同一个只读调用中。
    internal sealed class Connection : IDisposable {
        readonly string exe,script;
        readonly int major;
        readonly Func<string,string> read;
        readonly Func<Guid,object> attach;
        readonly Stopwatch retry=new Stopwatch();
        object app;

        internal Connection(string path,int version,Func<string,string> registry,Func<Guid,object> connect) {
            exe=path; major=version; read=registry; attach=connect;
            script="(function(){try{if(parseInt(app.version,10)!="+
                major.ToString(System.Globalization.CultureInfo.InvariantCulture)+")return 'V';"+
                "var s=app.selection;if(!s)return '0';"+
                "if(s.typename=='TextRange')return '1';"+
                "try{if(s.parent&&s.parent.typename=='Story')return '1';}catch(e){}"+
                "return '0';}catch(e){return 'E';}})()";
        }

        public void Dispose() {
            object old=app;
            app=null;
            if (old!=null && Marshal.IsComObject(old)) {
                try { Marshal.ReleaseComObject(old); } catch (InvalidComObjectException) {}
            }
        }

        internal State Query(Func<bool> current) {
            try {
                if (app==null) {
                    if (retry.IsRunning && retry.ElapsedMilliseconds<1000) return State.Unknown;
                    retry.Restart();
                    Guid id=Resolve(exe,major,read);
                    if (id==Guid.Empty || !current()) return State.Unknown;
                    app=attach(id);
                    if (app==null) return State.Unknown;
                    retry.Reset();
                }
                if (!current()) return State.Unknown;
                object result=app.GetType().InvokeMember("DoJavaScript",BindingFlags.InvokeMethod,null,app,new object[]{script});
                string code=Convert.ToString(result).Trim();
                if (code=="0") return State.NotEditing;
                if (code=="1") return State.Editing;
                if (code=="V") { Dispose(); retry.Restart(); }
            } catch {
                Dispose();
                retry.Restart();
            }
            return State.Unknown;
        }
    }

    sealed class Request {
        internal readonly TaskCompletionSource<State> Done=new TaskCompletionSource<State>();
        internal readonly Stopwatch Age=Stopwatch.StartNew();
        internal readonly H Window;
        internal Request(H window) { Window=window; }
    }

    sealed class Worker {
        readonly uint pid;
        internal Request Pending;
        internal Worker(uint id) { pid=id; }

        internal void Run() {
            H process=H.Zero;
            try {
                // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION。保留句柄以识别退出和 PID 重用。
                process=PinyinHotkey.OpenProcess(0x101000,false,pid);
                if (process==H.Zero) return;
                var path=new System.Text.StringBuilder(32768);
                int size=path.Capacity;
                if (!PinyinHotkey.QueryFullProcessImageName(process,0,path,ref size)) return;
                string exe=path.ToString();
                if (!exe.EndsWith(@"\Illustrator.exe",StringComparison.OrdinalIgnoreCase)) return;
                int major=FileVersionInfo.GetVersionInfo(exe).FileMajorPart;
                if (major<=0) return;
                using (var connection=new Connection(exe,major,RegistryValue,Attach)) {
                    while (WaitForSingleObject(process,0)==WaitTimeout) {
                        Request item;
                        lock (gate) {
                            if (stopping) return;
                            item=Pending;
                            if (item==null) { Monitor.Wait(gate,1000); continue; }
                        }
                        State result=connection.Query(()=>item.Age.ElapsedMilliseconds<TimeoutMs &&
                            WaitForSingleObject(process,0)==WaitTimeout && PinyinHotkey.IsForegroundProcess(item.Window,pid));
                        if (WaitForSingleObject(process,0)!=WaitTimeout) return;
                        lock (gate) {
                            Pending=null;
                            item.Done.TrySetResult(result);
                        }
                    }
                }
            } catch {
                // 权限不足、进程消失或版本不可读时均保留原按键。
            } finally {
                if (process!=H.Zero) PinyinHotkey.CloseHandle(process);
                lock (gate) {
                    workers.Remove(pid);
                    if (Pending!=null) Pending.Done.TrySetResult(State.Unknown);
                }
            }
        }
    }

    public static void Stop() {
        lock (gate) { stopping=true; Monitor.PulseAll(gate); }
    }

    public static bool CanIntercept(H window,uint pid) {
        if (pid==0) return false;
        var item=new Request(window);
        lock (gate) {
            if (stopping) return false;
            Worker worker;
            if (!workers.TryGetValue(pid,out worker)) {
                worker=new Worker(pid);
                var thread=new Thread(worker.Run) { IsBackground=true, Name="PinyinHotkey-AI-"+pid };
                thread.SetApartmentState(ApartmentState.MTA);
                workers.Add(pid,worker);
                try { thread.Start(); }
                catch { workers.Remove(pid); return false; }
            }
            if (worker.Pending!=null) return false;
            worker.Pending=item;
            Monitor.PulseAll(gate);
        }
        int remaining=TimeoutMs-(int)item.Age.ElapsedMilliseconds;
        return remaining>0 && item.Done.Task.Wait(remaining) && item.Done.Task.Result==State.NotEditing;
    }
}
