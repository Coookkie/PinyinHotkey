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
[assembly: AssemblyFileVersion("1.6.0.0")]
[assembly: AssemblyDescription("Single-key shortcuts for Chinese IME in design apps.")]

class PinyinHotkey {
    // Photoshop 冷启动：工具加载时短暂出现的 PSFloatC 可能接走前台焦点。
    // 轻量观察线程只维护“此前非文字画布来源”和同一浮窗的证明，不记录键值或内容。
    sealed class Origin {
        internal H Root,Document,Canvas;
        internal uint Pid;
        internal int Time;
    }
    sealed class FloatProof {
        internal H Panel,Focus;
        internal Origin Previous;
    }
    static volatile Origin beforeType;
    static volatile FloatProof currentPanel;
    static volatile uint watched;
    static volatile bool watchRunning;
    static Thread watchThread;
    static readonly object watchGate=new object();
    static readonly int[] cancelButtons={1,2,4,5,6,16,17,18,91,92};
    static bool Interaction(){return Array.Exists(cancelButtons,k=>GetAsyncKeyState(k)<0);}
    static bool FormClear(Gui g){
        return g.focus!=H.Zero && g.menu==H.Zero && g.move==H.Zero && g.caret==H.Zero &&
            g.capture==H.Zero && (g.flags & 0x1e)==0 && IsWindowEnabled(g.active) &&
            GetForegroundWindow()==g.active;
    }
    static bool FreshGui(out Gui g){
        g=new Gui{size=Marshal.SizeOf(typeof(Gui))};
        return GetGUIThreadInfo(0,ref g) && FormClear(g);
    }
    static bool InDocument(Origin o){
        return o!=null && watched==o.Pid && photoshop.ProcessId(o.Root)==o.Pid &&
            photoshop.ProcessId(o.Document)==o.Pid && photoshop.ProcessId(o.Canvas)==o.Pid &&
            Class(o.Root)=="Photoshop" && IsWindowVisible(o.Root) && IsWindowEnabled(o.Root) &&
            Class(o.Canvas)=="PSViewC" && GetParent(o.Canvas)==o.Document &&
            Class(o.Document)=="OWL.Document" && IsWindowVisible(o.Document) && IsWindowVisible(o.Canvas);
    }
    static void ObservePrevious(PsControls reader,H root,Gui g){
        Origin prior=beforeType;
        if(g.active!=root) {
            if(Class(g.active)!="PSFloatC" || GetWindow(g.active,4)!=root)beforeType=null;
            return;
        }
        if(!FormClear(g) || g.focus==root || Class(g.focus)!="PSViewC")return;
        H doc=GetParent(g.focus);
        if(Class(doc)!="OWL.Document")return;
        if(prior!=null && (prior.Document!=doc || prior.Root!=root))beforeType=null;
        if(!reader.BeforeType(root))return;
        beforeType=new Origin{Root=root,Document=doc,Canvas=g.focus,Pid=watched,Time=Environment.TickCount};
    }
    static bool Panel(Gui g,Origin o){
        if(!FormClear(g) || Class(g.active)!="PSFloatC" || GetWindow(g.active,4)!=o.Root ||
           Class(g.focus)!="PSViewC" || GetParent(g.focus)!=g.active ||
           !IsWindowVisible(g.focus) || !IsWindowEnabled(g.focus) ||
           photoshop.Child(g.active,H.Zero,null)!=g.focus ||
           photoshop.Child(g.active,g.focus,null)!=H.Zero)return false;
        uint pid;
        uint main=GetWindowThreadProcessId(o.Root,out pid);
        if(main==0 || pid!=o.Pid || GetWindowThreadProcessId(g.active,out pid)!=main || pid!=o.Pid ||
            GetWindowThreadProcessId(g.focus,out pid)!=main || pid!=o.Pid)return false;
        bool editable=false;
        EnumChildWindows(g.active,(h,arg)=>{
            if(!IsWindowVisible(h))return true;
            string kind=Class(h);
            editable=kind=="" || kind=="Edit" || kind.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase)
                || kind.StartsWith("ComboBox",StringComparison.OrdinalIgnoreCase);
            return !editable;
        },H.Zero);
        return !editable;
    }
    static bool ActivePanel(Origin o,Gui g){
        FloatProof proof=currentPanel;
        return o!=null && ((proof!=null && proof.Previous==o && proof.Panel==g.active && proof.Focus==g.focus)
            || unchecked((uint)(Environment.TickCount-o.Time))<250);
    }
    static void FollowPanel(H root,Gui g,string bar) {
        Origin o=beforeType;
        if(o==null || o.Root!=root || !bar.StartsWith("text-") || g.active==root ||
            Class(g.active)!="PSFloatC" || GetWindow(g.active,4)!=root ||
            g.caret!=H.Zero || g.menu!=H.Zero || Class(g.focus)!="PSViewC" || GetParent(g.focus)!=g.active) {
            currentPanel=null;
            if(g.active==root && bar.StartsWith("text-") && o!=null &&
                unchecked((uint)(Environment.TickCount-o.Time))>=600)beforeType=null;
            return;
        }
        FloatProof proof=currentPanel;
        if(proof!=null && proof.Panel==g.active && proof.Focus==g.focus && proof.Previous==o)return;
        currentPanel=null;
        if(unchecked((uint)(Environment.TickCount-o.Time))<600 && InDocument(o))
            currentPanel=new FloatProof{Panel=g.active,Focus=g.focus,Previous=o};
    }
    static bool AcceptTransition(Gui g,int key,H data){
        // 冷启动直发只处理无修饰 A–Z 工具快捷键，且不改变 F 的现有重绘语义。
        if(key<65 || key>90 || key=='F')return false;
        if(watched==0 || Class(g.active)!="PSFloatC" || photoshop.ProcessId(g.active)!=watched)return false;
        Origin o=beforeType;
        try {
            if(o==null || !ActivePanel(o,g) || !InDocument(o))return false;
            if(!Panel(g,o) || Interaction())return false;
            H first;
            if(!photoshop.ColdType(o.Root,out first))return false;
            Gui after;
            if(!FreshGui(out after) || after.active!=g.active || after.focus!=g.focus ||
                !Panel(after,o) || !InDocument(o) || Interaction())return false;
            if(VisibleAiDocument(o.Root,o.Pid)!=o.Document ||
                !IsWindowEnabled(o.Canvas) || !ActivePanel(o,after) ||
                !FreshGui(out after) || after.active!=g.active || after.focus!=g.focus ||
                !IsForegroundProcess(g.active,o.Pid) || !InDocument(o) || Interaction())return false;
            // 不改变前台，不模拟输入；只在已复核的同一文档原画布投递一次。
            return PostMessageW(o.Canvas,0x100,(H)key,(H)(1|(Marshal.ReadInt32(data,4)<<16)));
        } catch(Exception){ return false; }
    }
    static void StartPsWatch(){
        lock(watchGate){
            if(watchRunning)return;
            try {
                watchRunning=true;
                watchThread=new Thread(PsWatchLoop){IsBackground=true,Name="PinyinHotkey-PsWatch"};
                watchThread.Start();
            } catch(Exception) {
                watchThread=null;watchRunning=false;
            }
        }
    }
    static void StopPsWatch(){
        Thread t;
        lock(watchGate){
            if(!watchRunning)return;
            watchRunning=false;t=watchThread;watchThread=null;
        }
        if(t!=null && t!=Thread.CurrentThread)t.Join(1500);
        beforeType=null;currentPanel=null;watched=0;
    }
    static void PsWatchLoop(){
        var check=new PsControls();
        H root=H.Zero;
        bool away=false;
        try {
            while(watchRunning){
                try {
                    H fg=GetForegroundWindow();
                    H fgRoot=H.Zero;
                    if(Class(fg)=="Photoshop")fgRoot=fg;
                    else if(Class(fg)=="PSFloatC")fgRoot=GetWindow(fg,4);
                    // 多个 Photoshop 并存时跟随当前前台窗口所属进程，不按版本筛选。
                    if(fgRoot!=root && fgRoot!=H.Zero && Class(fgRoot)=="Photoshop" && check.Visible(fgRoot)){
                        beforeType=null;currentPanel=null;watched=0;root=H.Zero;away=false;
                    }
                    if(root==H.Zero || watched==0 || check.ProcessId(root)!=watched || Class(root)!="Photoshop"){
                        beforeType=null;currentPanel=null;watched=0;root=H.Zero;away=false;
                        if(fgRoot!=H.Zero && Class(fgRoot)=="Photoshop" && check.Visible(fgRoot)){
                            root=fgRoot;watched=check.ProcessId(root);
                        } else {
                            H h=H.Zero;
                            for(int i=0;i<16;i++){
                                h=check.Child(H.Zero,h,"Photoshop");
                                if(h==H.Zero)break;
                                if(check.Visible(h)){root=h;watched=check.ProcessId(root);break;}
                            }
                        }
                    }
                    int delay=180;
                    if(root!=H.Zero){
                        var g=new Gui{size=Marshal.SizeOf(typeof(Gui))};
                        uint pid;
                        if(GetGUIThreadInfo(0,ref g) && GetWindowThreadProcessId(g.active,out pid)!=0 && pid==watched){
                            away=false;
                            string bar=check.TextSignature(root);
                            if(bar=="other")ObservePrevious(check,root,g);
                            FollowPanel(root,g,bar);
                            delay=(bar.StartsWith("text-") && Class(g.active)=="PSFloatC")?10:35;
                        } else if(!away){
                            away=true;beforeType=null;currentPanel=null;
                        }
                    }
                    Thread.Sleep(delay);
                } catch(Exception) {
                    root=H.Zero;away=false;beforeType=null;currentPanel=null;watched=0;
                    Thread.Sleep(200);
                }
            }
        } finally {
            watchRunning=false;beforeType=null;currentPanel=null;watched=0;
        }
    }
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
    // Photoshop 的两个文字工具组会在选项栏与 PSCtlStorage 间换位。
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
        [DllImport("user32")] static extern int GetWindowLongW(H h,int index);
        internal virtual H Parent(H h) { return GetParent(h); }
        internal virtual uint ProcessId(H h) {
            uint id;
            return GetWindowThreadProcessId(h,out id)==0 ? 0 : id;
        }
        internal virtual bool FullScreen(H root) {
            int style=GetWindowLongW(root,-16); // GWL_STYLE, WS_CAPTION
            return style!=0 && (style & 0x00C00000)==0;
        }
        // F 后选项栏在同一进程的独立顶层 Dock 下。只认属于本主窗口的
        // ShadowView，不能用另一个 PS 版本、文档或残留的浮动面板来决定是否转发。
        sealed class Layout {
            internal H Dock,Container,Bar,View;
            internal bool Hidden;
        }
        bool OwnedDock(H root,H dock,uint pid) {
            H owner=Parent(dock);
            return owner!=H.Zero && Kind(owner)=="OWL.ShadowView" && Parent(owner)==root &&
                ProcessId(owner)==pid && ProcessId(dock)==pid;
        }
        Layout FindLayout(H root) {
            uint pid=ProcessId(root);
            if(pid==0) return null;
            bool full=FullScreen(root);
            Layout found=null;
            // 标准窗口的 Dock 是子窗口。全屏时还要查询顶层窗口，包括隐藏窗口。
            for(int pass=0;pass<=(full?1:0);pass++) {
                H parent=pass==0 ? root : H.Zero;
                H dock=H.Zero;
                for(int i=0;;i++) {
                    if(i>=128) return null;
                    dock=Child(parent,dock,"OWL.Dock");
                    if(dock==H.Zero) break;
                    if(pass==1 && !OwnedDock(root,dock,pid)) continue;
                    H container=Child(dock,H.Zero,"OWL.ControlBarContainer");
                    if(container==H.Zero) continue;
                    if(Child(dock,container,"OWL.ControlBarContainer")!=H.Zero) return null;
                    H bar=Child(container,H.Zero,"OWL.ControlBar");
                    if(bar==H.Zero) continue;
                    if(found!=null || Child(container,bar,"OWL.ControlBar")!=H.Zero) return null;
                    bool hidden=!Visible(bar);
                    if(hidden && (pass==0 || Visible(dock) || Visible(container))) return null;
                    H view=Child(bar,H.Zero,"PSViewC");
                    if(view==H.Zero || Visible(view)==hidden || Child(bar,view,"PSViewC")!=H.Zero ||
                        ProcessId(view)!=pid || ProcessId(bar)!=pid || ProcessId(container)!=pid ||
                        ProcessId(dock)!=pid) return null;
                    found=new Layout { Dock=dock,Container=container,Bar=bar,View=view,Hidden=hidden };
                }
            }
            return found;
        }

        sealed class Group {
            internal readonly int[] Combo=new int[3], Edit=new int[3];
            internal readonly H[] Handles=new H[6];
            internal readonly int[] Ids=new int[6];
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
                group.Ids[i]=Id(h);
                if(isEdit) group.Edit[edit++]=group.Ids[i];
                else group.Combo[combo++]=group.Ids[i];
            }
            return group.Valid()?group:null;
        }
        // 无菜单全屏时两侧控件全部隐藏。必须复核父窗口、顺序、句柄和 ID。
        bool StillStored(H parent,Group group) {
            for(int i=0;i<6;i++) {
                H h=group.Handles[i];
                if(Parent(h)!=parent || Kind(h)!=Pattern[i] || Id(h)!=group.Ids[i] ||
                    (i>0 && Child(parent,group.Handles[i-1],null)!=h) ||
                    Visible(h)) return false;
            }
            return true;
        }

        // 首次选中 T 时编辑组可能尚未排成一组。只用一套通用结构证据：
        // 当前是完整文字空闲组；隐藏区没有第二个完整控件组，唯一的文字
        // 组合框 3708 后依次出现 9011、ScrollBar 和编辑框，链上的编辑框
        // 编号比当前最小编辑编号小 1，由它锚定同偏移的三个隐藏编辑。
        // 不按软件版本、绝对编号或整段碎片顺序判断。
        sealed class ColdProof {
            internal H Combo;
            internal readonly H[] Handles=new H[3];
            internal readonly int[] Ids=new int[3];
        }
        readonly HashSet<int> textEditIds=new HashSet<int>();
        uint textEditPid;
        static bool IsTextGroup(Group group) {
            return group!=null && group.Combo[0]==3708 && group.Combo[1]==3703 &&
                group.Combo[2]==3702;
        }
        void RememberTextGroup(Group group) {
            if(!IsTextGroup(group)) return;
            for(int i=0;i<3;i++) textEditIds.Add(group.Edit[i]);
        }
        ColdProof InitialIdle(H storage,Group current) {
            if(!IsTextGroup(current)) return null;
            var editHandles=new Dictionary<int,List<H>>();
            var types=new List<string>();
            var ids=new List<int>();
            var childHandles=new List<H>();
            H combo=H.Zero,h=H.Zero;
            int comboIndex=-1;
            var recent=new string[Pattern.Length];
            int count=0;
            for(;count<2048;count++) {
                h=Child(storage,h,null);
                if(h==H.Zero) break;
                if(Visible(h) || Parent(h)!=storage) return null;
                string type=Kind(h);
                if(type=="") return null;
                int id=Id(h);
                types.Add(type);ids.Add(id);childHandles.Add(h);
                if(type=="Edit") {
                    List<H> editList;
                    if(!editHandles.TryGetValue(id,out editList)) {
                        editList=new List<H>();
                        editHandles[id]=editList;
                    }
                    editList.Add(h);
                } else if(type=="ComboBox" && id==3708) {
                    // 两个同编号文字组合框说明存储区不是唯一的初始碎片。
                    if(combo!=H.Zero) return null;
                    combo=h;comboIndex=count;
                }
                // 隐藏区一旦出现完整控件组，就不是“首次单组空闲”形态。
                recent[count%Pattern.Length]=type;
                if(count<Pattern.Length-1) continue;
                bool complete=true;
                for(int j=0;j<Pattern.Length;j++) {
                    if(recent[(count+1+j)%Pattern.Length]!=Pattern[j]) { complete=false; break; }
                }
                if(complete) return null;
            }
            if(h!=H.Zero || combo==H.Zero) return null;

            // 隐藏文字碎片必须具有 3708 → 9011 → ScrollBar → 编辑框 的链。
            // 链上编辑编号与当前空闲组只差 1；这排除了存储区内大量无关编辑字段。
            bool saw9011=false,sawScroll=false;
            H chainHandle=H.Zero;
            int chainId=0;
            for(int i=comboIndex+1;i<types.Count && i<=comboIndex+8;i++) {
                if(types[i]=="ComboBox" && ids[i]==9011) saw9011=true;
                else if(types[i]=="ScrollBar") sawScroll=true;
                else if(types[i]=="Edit") {
                    if(saw9011 && sawScroll) { chainHandle=childHandles[i];chainId=ids[i]; }
                    break;
                }
            }
            if(chainHandle==H.Zero || chainId!=current.Edit[0]-1) return null;

            // 用链上编辑框锚定隐藏编辑组；三个编辑编号必须同偏移且唯一。
            var deltas=new HashSet<int>();
            for(int i=0;i<3;i++) {
                int delta=current.Edit[i]-chainId;
                if(delta>0) deltas.Add(delta);
            }
            int found=0,foundDelta=0;
            H[] foundHandles=null;
            foreach(int delta in deltas) {
                var matchHandles=new H[3];
                bool ok=true;
                for(int i=0;i<3;i++) {
                    List<H> list;
                    if(!editHandles.TryGetValue(current.Edit[i]-delta,out list) || list.Count!=1) {
                        ok=false;break;
                    }
                    matchHandles[i]=list[0];
                }
                if(!ok) continue;
                bool anchored=false;
                for(int i=0;i<3;i++) if(matchHandles[i]==chainHandle) anchored=true;
                if(!anchored) continue;
                found++;
                if(found>1) return null;
                foundHandles=matchHandles;foundDelta=delta;
            }
            if(found!=1 || foundDelta<=0) return null;

            RememberTextGroup(current);
            // 扫描存储区期间控件可能被换父、改号或隐藏；接受前重新核对原始证据。
            if(!HiddenChild(storage,combo,"ComboBox",3708)) return null;
            for(int i=0;i<3;i++)
                if(!HiddenChild(storage,foundHandles[i],"Edit",current.Edit[i]-foundDelta)) return null;
            var proof=new ColdProof{Combo=combo};
            for(int i=0;i<3;i++) {
                proof.Handles[i]=foundHandles[i];
                proof.Ids[i]=current.Edit[i]-foundDelta;
                textEditIds.Add(proof.Ids[i]);
            }
            return proof;
        }
        // 首次按键时从隐藏文字碎片学习邻近编辑编号，作为文字残片的通用角色证据。
        // 只学习，不改变当前模式；学不到的编号仍由安全放行路径处理。
        void LearnStoredText(H storage) {
            var types=new List<string>();
            var ids=new List<int>();
            H combo=H.Zero,h=H.Zero;
            int comboIndex=-1;
            for(int count=0;count<2048;count++) {
                h=Child(storage,h,null);
                if(h==H.Zero) break;
                if(Visible(h) || Parent(h)!=storage) return;
                string type=Kind(h);
                if(type=="") return;
                int id=Id(h);
                types.Add(type);ids.Add(id);
                if(type=="ComboBox" && id==3708) {
                    if(combo!=H.Zero) return;
                    combo=h;comboIndex=count;
                }
            }
            if(h!=H.Zero || combo==H.Zero) return;
            bool saw9011=false,sawScroll=false,sawEdit=false;
            for(int i=comboIndex+1;i<types.Count && i<=comboIndex+8;i++) {
                if(types[i]=="ComboBox" && ids[i]==9011) saw9011=true;
                else if(types[i]=="ScrollBar") sawScroll=true;
                else if(types[i]=="Edit" && saw9011 && sawScroll) { sawEdit=true;break; }
            }
            if(!sawEdit) return;
            int lo=Math.Max(0,comboIndex-8),hi=Math.Min(types.Count-1,comboIndex+8);
            for(int i=lo;i<=hi;i++)
                if(types[i]=="Edit") textEditIds.Add(ids[i]);
        }

        struct Field {
            internal H Handle;
            internal int Id;
            internal string Type;
            internal bool Visible;
        }
        // 文字工具换入时可能先移除旧控件。其它工具也要在转发前确认视图未换组。
        bool SameFields(H view,List<Field> fields,bool checkVisibility) {
            H previous=H.Zero;
            foreach(Field field in fields) {
                H h=Child(view,previous,null);
                if(h!=field.Handle || Parent(h)!=view || Kind(h)!=field.Type ||
                    (checkVisibility && Visible(h)!=field.Visible) || Id(h)!=field.Id) return false;
                previous=h;
            }
            return Child(view,previous,null)==H.Zero;
        }

        // F 重绘时 Dock 会换父窗口，整栏的可见性也会变化。保留上次实际投递
        // F 时的控件身份，后续按键仍现场核对，文字组换位就必须重新判定。
        sealed class Screen {
            internal H Root,Focus,Document,Storage;
            internal uint Pid;
            internal Layout Layout;
            internal List<Field> Fields;
            internal Mode Mode;
            internal long Posted;
        }
        Screen previous,pending;
        static readonly Stopwatch clock=Stopwatch.StartNew();
        internal const int RecentNonEditMs=300;
        internal const int TransitionBudgetMs=60;
        internal const int TransitionMaxReads=8;
        internal const int TransitionWaitMs=8;
        sealed class Reading {
            internal Mode Mode;
            internal H Root,Focus,Storage;
            internal H Document;
            internal uint Pid;
            internal H Dock,Container,Bar,View;
            internal bool Hidden;
            internal List<Field> Fields;
            internal Group Current,Partner;
            internal H InitialMatch;
            internal bool TextResidue,Cold;
        }
        Reading lastReading;
        bool unknownRetryable;
        H lastInitialMatch;
        Group lastPartner,startingType;
        H startingStorage;
        ColdProof startingProof;
        bool coldType;
        H recentRoot,recentFocus;
        Mode recentMode;
        long recentAt;
        bool recentValid;
        internal bool Rechecked {get; private set;}
        internal bool HasColdCandidate {get {return startingType!=null && startingProof!=null;}}
        internal void BeginDecision(){Rechecked=false;}
        internal void MarkRechecked(){Rechecked=true;}
        internal void RememberAccepted(H root,H focus,Mode mode){
            if(mode==Mode.Editing){recentValid=false;return;}
            if(mode!=Mode.OtherTool && mode!=Mode.TypeIdle)return;
            recentRoot=root;recentFocus=focus;recentMode=mode;recentAt=Now();recentValid=true;
        }
        internal void InvalidateRecent(){recentValid=false;}
        internal virtual long Now() { return clock.ElapsedMilliseconds; }
        internal virtual void Pause(int milliseconds) {
            if(milliseconds>0) Thread.Sleep(milliseconds);
        }

        internal void Finish(bool posted) {
            previous=posted ? pending : null;
            pending=null;
            if(previous!=null) previous.Posted=Now();
        }
        bool SameTool(Screen s,H root,H focus) {
            if(root!=s.Root || focus!=s.Focus || Now()-s.Posted>=500 ||
                ProcessId(root)!=s.Pid || ProcessId(focus)!=s.Pid ||
                Parent(focus)!=s.Document || Parent(s.Storage)!=root || Visible(s.Storage) ||
                Child(root,H.Zero,"PSCtlStorage")!=s.Storage || Child(root,s.Storage,"PSCtlStorage")!=H.Zero)
                return false;
            Layout l=s.Layout;
            if(Parent(l.View)!=l.Bar || Parent(l.Bar)!=l.Container || Parent(l.Container)!=l.Dock ||
                ProcessId(l.View)!=s.Pid || ProcessId(l.Dock)!=s.Pid ||
                Kind(l.View)!="PSViewC" || Kind(l.Bar)!="OWL.ControlBar" ||
                Kind(l.Container)!="OWL.ControlBarContainer" || Kind(l.Dock)!="OWL.Dock") return false;
            H owner=Parent(l.Dock);
            if(owner!=root && !OwnedDock(root,l.Dock,s.Pid)) return false;
            return SameFields(l.View,s.Fields,false);
        }
        internal Mode Inspect(H root) { return Inspect(root,H.Zero,0); }
        internal Mode Inspect(H root,H focus,int key) {
            startingType=null;startingStorage=H.Zero;startingProof=null;coldType=false;
            lastReading=null;lastPartner=null;lastInitialMatch=H.Zero;unknownRetryable=true;
            if(root!=H.Zero) {
                uint pid=ProcessId(root);
                if(pid!=0 && pid!=textEditPid) {
                    textEditIds.Clear();textEditPid=pid;
                }
            }
            return InspectCore(root,focus,key);
        }
        Mode InspectCore(H root,H focus,int key) {
            Screen last=previous;
            previous=pending=null;
            if(root==H.Zero) {unknownRetryable=false;return Mode.Unknown;}
            if(last!=null && SameTool(last,root,focus)) {
                if(key=='F') pending=last;
                return last.Mode;
            }
            Layout layout=FindLayout(root);
            if(layout==null) return Mode.Unknown;
            H view=layout.View;
            bool shown=!layout.Hidden;
            Group current=null;
            var fields=new List<Field>(8);
            bool partial=false;
            H child=H.Zero;
            for(;;) {
                if(fields.Count>=256) {unknownRetryable=false;return Mode.Unknown;}
                child=Child(view,child,null);
                if(child==H.Zero) break;
                string c=Kind(child);
                if(c=="" || Parent(child)!=view) return Mode.Unknown;
                var field=new Field { Handle=child,Id=Id(child),Type=c,Visible=Visible(child) };
                fields.Add(field);
                if(c!="ComboBox") continue;
                if(field.Visible!=shown) continue;
                H next=Child(view,child,null);
                if(next==H.Zero || Kind(next)!="ComboBox" || Visible(next)) continue;
                H third=Child(view,next,null);
                if(third==H.Zero || Kind(third)!="Edit" || Visible(third)!=shown) continue;
                var g=ReadGroup(view,child,shown);
                if(g==null) { partial=true; continue; }
                if(current!=null) return Mode.Unknown;
                current=g;
            }
            if(fields.Count==0 || partial) return Mode.Unknown;

            H storage=Child(root,H.Zero,"PSCtlStorage");
            if(storage==H.Zero || Visible(storage) || Child(root,storage,"PSCtlStorage")!=H.Zero)
                return Mode.Unknown;
            if(ProcessId(storage)!=ProcessId(root)) {unknownRetryable=false;return Mode.Unknown;}
            Mode result=current==null ? Mode.OtherTool : TextMode(root,storage,current);
            if(result==Mode.OtherTool && HasTextResidue(fields)) return Mode.Unknown;
            if(!CanIntercept(result)) return result;
            Layout after=FindLayout(root);
            if(after==null || after.View!=view || after.Bar!=layout.Bar || after.Dock!=layout.Dock ||
                after.Container!=layout.Container || after.Hidden!=layout.Hidden ||
                Parent(storage)!=root || Visible(storage) ||
                !SameFields(view,fields,true)) return Mode.Unknown;
            if(key=='F' && focus!=H.Zero)
                pending=new Screen { Root=root,Focus=focus,Document=Parent(focus),Pid=ProcessId(root),
                    Layout=layout,Storage=storage,Fields=fields,Mode=result };
            lastReading=new Reading { Mode=result,Root=root,Focus=focus,Storage=storage,
                Document=focus!=H.Zero?Parent(focus):H.Zero,Pid=ProcessId(root),
                Dock=layout.Dock,Container=layout.Container,Bar=layout.Bar,View=layout.View,
                Hidden=layout.Hidden,Fields=fields,Current=current,Partner=lastPartner,
                InitialMatch=lastInitialMatch,TextResidue=HasTextResidue(fields),Cold=coldType };
            return result;
        }

        Mode TextMode(H root,H storage,Group current) {
            RememberTextGroup(current);
            // 存储区可含数百个控件。仅展开与当前组首个下拉框编号相同的候选组。
            Group partner=null;
            H child=H.Zero;
            for(int i=0;;i++) {
                if(i>=512) {unknownRetryable=false;return Mode.Unknown;}
                child=Child(storage,child,"ComboBox");
                if(child==H.Zero) break;
                if(Id(child)!=current.Combo[0]) continue;
                Group candidate=ReadGroup(storage,child,false);
                if(candidate==null || !current.SameCombo(candidate)) continue;
                if(partner!=null) return Mode.Unknown;
                partner=candidate;
            }
            lastPartner=partner;
            if(partner==null) {
                ColdProof proof=InitialIdle(storage,current);
                if(proof==null) return Mode.Unknown;
                startingType=current;startingStorage=storage;startingProof=proof;coldType=true;
                lastInitialMatch=proof.Combo;
                return Mode.TypeIdle;
            }
            lastInitialMatch=H.Zero;
            RememberTextGroup(partner);
            Mode result=current.Compare(partner);
            if(result==Mode.TypeIdle && !StillStored(storage,partner)) return Mode.Unknown;
            return result;
        }

        bool HasTextResidue(List<Field> fields) {
            foreach(Field f in fields) {
                if(f.Type=="ComboBox" && (f.Id==3708 || f.Id==3703 || f.Id==3702)) return true;
                if(f.Type=="Edit" && textEditIds.Contains(f.Id)) return true;
            }
            return false;
        }

        bool RecentNonEdit(H root,H focus) {
            if(!recentValid || recentRoot!=root || recentFocus!=focus) return false;
            if(recentMode!=Mode.OtherTool && recentMode!=Mode.TypeIdle) return false;
            long age=Now()-recentAt;
            return age>=0 && age<=RecentNonEditMs;
        }

        // 首次 Unknown 后的 OtherTool 必须是可见的非文字工具快照，不能只凭“没读到完整文字组”。
        static bool PositiveOther(Reading reading) {
            if(reading==null || reading.Hidden || reading.TextResidue) return false;
            foreach(Field f in reading.Fields) {
                // 只剩一组 Edit（可能是文字切换残片）不算普通工具的正向证据。
                if(f.Visible && f.Id!=660 && f.Type!="Edit") return true;
            }
            return false;
        }

        static bool SameGroup(Group a,Group b) {
            if(a==null || b==null) return a==b;
            for(int i=0;i<6;i++)
                if(a.Handles[i]!=b.Handles[i] || a.Ids[i]!=b.Ids[i]) return false;
            return true;
        }

        // 两次可拦截结果还必须具有相同的完整控件快照，不能只比较 Mode。
        static bool SameReading(Reading a,Reading b) {
            if(a==null || b==null || a.Mode!=b.Mode || a.Root!=b.Root || a.Focus!=b.Focus ||
                a.Storage!=b.Storage || a.Document!=b.Document || a.Pid!=b.Pid ||
                a.Dock!=b.Dock || a.Container!=b.Container ||
                a.Bar!=b.Bar || a.View!=b.View || a.Hidden!=b.Hidden ||
                a.InitialMatch!=b.InitialMatch || a.TextResidue!=b.TextResidue || a.Cold!=b.Cold)
                return false;
            if(a.Fields==null || b.Fields==null || a.Fields.Count!=b.Fields.Count) return false;
            for(int i=0;i<a.Fields.Count;i++) {
                Field x=a.Fields[i],y=b.Fields[i];
                if(x.Handle!=y.Handle || x.Id!=y.Id || x.Type!=y.Type || x.Visible!=y.Visible)
                    return false;
            }
            return SameGroup(a.Current,b.Current) && SameGroup(a.Partner,b.Partner);
        }

        // 仅在首次 Unknown、最近同一画布有非编辑稳定判定且仍安全时，做有界的稳定重读。
        internal Mode RecoverUnknown(H root,H focus,int key,long started,Func<bool> stillSafe) {
            Rechecked=false;
            if(key=='F' || !unknownRetryable || stillSafe==null) return Mode.Unknown;
            long deadline=started+TransitionBudgetMs;
            if(Now()>=deadline || !RecentNonEdit(root,focus)) return Mode.Unknown;
            if(!stillSafe()) {InvalidateRecent();return Mode.Unknown;}
            if(textEditIds.Count==0) {
                H storage=Child(root,H.Zero,"PSCtlStorage");
                if(storage!=H.Zero) LearnStoredText(storage);
            }
            Reading candidate=null;
            int reads=1;
            bool first=true;
            while(Now()<deadline && reads<TransitionMaxReads) {
                if(!first) {
                    long remain=deadline-Now();
                    if(remain<=0) break;
                    Pause((int)Math.Min(TransitionWaitMs,remain));
                }
                first=false;
                if(Now()>=deadline) return Mode.Unknown;
                if(!stillSafe()) {InvalidateRecent();return Mode.Unknown;}
                Rechecked=true;
                Mode mode=Inspect(root,focus,key);reads++;
                if(mode==Mode.Editing) return mode;
                if(mode==Mode.Unknown) {
                    if(!unknownRetryable) return Mode.Unknown;
                    candidate=null;
                    continue;
                }
                Reading reading=lastReading;
                if(reading==null) {candidate=null;continue;}
                if(mode==Mode.OtherTool && !PositiveOther(reading)) {candidate=null;continue;}
                if(candidate!=null && candidate.Mode==mode && SameReading(candidate,reading)) {
                    if(!stillSafe()) {InvalidateRecent();return Mode.Unknown;}
                    return mode;
                }
                candidate=reading;
            }
            return Mode.Unknown;
        }

        bool HiddenChild(H parent,H h,string type,int id) {
            return h!=H.Zero && Parent(h)==parent && !Visible(h) &&
                Kind(h)==type && Id(h)==id;
        }
        // 冷启动首读命中完整单组后，收尾复核又发现控件换组：用连续两次完整
        // 快照确认新状态；普通工具还须原单组、原始隐藏证据和正向非文字字段。
        internal Mode RetryAfterColdSwitch(H root,H focus,int key) {
            Group old=startingType;
            H storage=startingStorage;
            ColdProof proof=startingProof;
            if(old==null || storage==H.Zero || proof==null)return Mode.Unknown;
            Mode fresh=Inspect(root,focus,key);
            if(fresh==Mode.Editing)return fresh;
            Reading first=lastReading;
            if(first==null || (fresh!=Mode.TypeIdle && fresh!=Mode.OtherTool))return Mode.Unknown;
            Pause(TransitionWaitMs);
            Mode confirm=Inspect(root,focus,key);
            if(confirm==Mode.Editing)return confirm;
            if(confirm!=fresh || lastReading==null || !SameReading(first,lastReading))return Mode.Unknown;
            if(fresh==Mode.OtherTool) {
                if(Child(root,H.Zero,"PSCtlStorage")!=storage ||
                   Parent(storage)!=root || Visible(storage) || ProcessId(storage)!=ProcessId(root) ||
                   Child(root,storage,"PSCtlStorage")!=H.Zero || !StillStored(storage,old) ||
                   !HiddenChild(storage,proof.Combo,"ComboBox",3708))return Mode.Unknown;
                for(int i=0;i<3;i++)
                    if(!HiddenChild(storage,proof.Handles[i],"Edit",proof.Ids[i]))return Mode.Unknown;
                if(!PositiveOther(lastReading))return Mode.Unknown;
            }
            return fresh;
        }

        internal string TextSignature(H root) {
            Layout l=FindLayout(root);
            if(l==null)return "missing";
            H next=H.Zero;
            bool type=false;
            int edit=0, n=0;
            for(;n<24;n++) {
                next=Child(l.View,next,null);
                if(next==H.Zero)break;
                int id=Id(next);
                if(id==3708 || id==3702 || id==3703)type=true;
                if(edit==0 && Kind(next)=="Edit")edit=id;
            }
            if(!type)return n>0?"other":"empty";
            return "text-controls="+n+" first-edit-id="+edit;
        }
        internal bool BeforeType(H root){
            Layout l=FindLayout(root);
            if(l==null || l.Hidden)return false;
            H h=H.Zero;
            for(int i=0;i<64;i++){
                h=Child(l.View,h,null);
                if(h==H.Zero)return i>0 && Inspect(root)==Mode.OtherTool;
                int n=Id(h);
                if(n==3708 || n==3703 || n==3702)return false;
            }
            return false;
        }
        internal bool ColdType(H root,out H first){
            first=H.Zero;
            Layout l=FindLayout(root);
            if(l==null || l.Hidden)return false;
            first=Child(l.View,H.Zero,null);
            if(first==H.Zero || Id(first)!=3708 || Kind(first)!="ComboBox")return false;
            return Inspect(root)==Mode.TypeIdle && coldType && Child(l.View,H.Zero,null)==first;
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

    // Illustrator 有时把焦点留给主窗口。只认该进程中唯一可见的文档，
    // 分屏或文档缺失时继续逐键查询，不能把主窗口句柄用作文档身份。
    internal static H VisibleAiDocument(H root,uint pid) {
        if(root==H.Zero || pid==0) return H.Zero;
        H document=H.Zero;
        bool ambiguous=false;
        EnumChildWindows(root,(h,unused)=>{
            if(!IsWindowVisible(h) || Class(h)!="OWL.Document") return true;
            uint owner;
            if(document!=H.Zero || GetWindowThreadProcessId(h,out owner)==0 || owner!=pid) {
                ambiguous=true;
                return false;
            }
            document=h;
            return true;
        },H.Zero);
        return ambiguous ? H.Zero : document;
    }

    // WinEvent 和两个低级钩子回调都在同一消息线程。仅在 AI 画布使用后、
    // 且它仍是前台时监听鼠标按下/松开。不读取坐标或保存输入内容。
    static class AiEvents {
        delegate void EventProc(H hook,uint id,H window,int obj,int child,uint thread,uint time);
        [DllImport("user32")] static extern H SetWinEventHook(uint first,uint last,H module,
            EventProc proc,uint process,uint thread,uint flags);
        [DllImport("user32")] static extern bool UnhookWinEvent(H hook);
        static readonly EventProc events=Changed;
        static readonly Filter mouse=Mouse;
        static H foreground,focus,action,buttons,root;
        static uint pid;
        static System.Windows.Forms.Timer refresh;
        static readonly AiBridge.Selection cache=AiBridge.Cache;
        internal static void Leave() { if(root!=H.Zero) Stop(); }

        static bool Watch(AiBridge.Target target) {
            if(root!=H.Zero && root==target.Window && pid==target.Pid) return true;
            Stop();
            // OUTOFCONTEXT | SKIPOWNPROCESS。对象事件只订阅当前 AI 进程。
            foreground=SetWinEventHook(3,3,H.Zero,events,0,0,0);
            focus=SetWinEventHook(0x8005,0x8005,H.Zero,events,target.Pid,0,2);
            action=SetWinEventHook(0x8011,0x8011,H.Zero,events,target.Pid,0,2);
            buttons=SetWindowsHookExW(14,mouse,Marshal.GetHINSTANCE(typeof(PinyinHotkey).Module),0);
            if(foreground==H.Zero || focus==H.Zero || action==H.Zero || buttons==H.Zero) {
                Stop();
                return false;
            }
            pid=target.Pid; root=target.Window;
            refresh=new System.Windows.Forms.Timer { Interval=60 };
            refresh.Tick+=Refresh;
            return true;
        }

        internal static void Stop() {
            cache.Invalidate();
            root=H.Zero; pid=0;
            if(refresh!=null) { refresh.Dispose(); refresh=null; }
            if(buttons!=H.Zero) UnhookWindowsHookEx(buttons);
            if(action!=H.Zero) UnhookWinEvent(action);
            if(focus!=H.Zero) UnhookWinEvent(focus);
            if(foreground!=H.Zero) UnhookWinEvent(foreground);
            buttons=action=focus=foreground=H.Zero;
        }
        internal static void Reset(bool warm) {
            cache.Invalidate();
            if(refresh==null) return;
            refresh.Stop();
            if(warm) refresh.Start();
        }
        static H Mouse(int code,H msg,H data) {
            if(code==0) {
                switch((int)msg) {
                    case 0x201: case 0x204: case 0x207: case 0x20B: Reset(false); break;
                    case 0x202: case 0x205: case 0x208: case 0x20C: Reset(true); break;
                }
            }
            return CallNextHookEx(H.Zero,code,msg,data);
        }
        static bool Target(Gui g,out AiBridge.Target target) {
            target=new AiBridge.Target();
            if(g.active==H.Zero || g.focus==H.Zero || g.caret!=H.Zero || g.capture!=H.Zero ||
                g.menu!=H.Zero || g.move!=H.Zero || (g.flags & 0x1e)!=0 ||
                GetForegroundWindow()!=g.active || Class(g.active)!="illustrator" ||
                GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0 || GetAsyncKeyState(4)<0 ||
                GetAsyncKeyState(5)<0 || GetAsyncKeyState(6)<0) return false;
            H doc=H.Zero;
            if(g.focus!=g.active) {
                H h=g.focus;
                for(int i=0;i<8 && h!=H.Zero;i++,h=GetParent(h)) {
                    string kind=Class(h);
                    if(kind=="Edit" || kind=="ComboBox" || kind.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase))
                        return false;
                    if(kind=="OWL.Document") { doc=h; break; }
                }
                if(doc==H.Zero) return false;
            }
            uint process,owner;
            if(GetWindowThreadProcessId(g.active,out process)==0 || process==0 ||
                GetWindowThreadProcessId(g.focus,out owner)==0 || process!=owner) return false;
            if(g.focus==g.active) doc=VisibleAiDocument(g.active,process);
            target=new AiBridge.Target(process,g.active,g.focus,doc);
            return true;
        }
        static bool Current(out AiBridge.Target target) {
            target=new AiBridge.Target();
            var g=new Gui { size=Marshal.SizeOf(typeof(Gui)) };
            return GetGUIThreadInfo(0,ref g) && Target(g,out target);
        }
        static void Changed(H hook,uint id,H window,int obj,int child,uint thread,uint time) {
            if(root==H.Zero) return;
            if(hook==foreground) {
                if(window!=root || GetForegroundWindow()!=root) Stop();
            } else if(hook==action) {
                // 0x8011 在进入、退出以及编辑过程中均可能成组出现，只标记失效。
                Reset(true);
            } else if(hook==focus) {
                AiBridge.Target current;
                // F 重绘产生的对象焦点通知并不一定改变实际画布焦点。
                if(!Current(out current) || !cache.Matches(current)) Reset(true);
            }
        }
        static void Refresh(object sender,EventArgs e) {
            if(sender!=refresh || refresh==null) return;
            refresh.Stop();
            AiBridge.Target target;
            if(Current(out target) && target.Pid==pid && target.Window==root && target.Document!=H.Zero)
                cache.Warm(target);
        }
        internal static bool Allow(Gui g) {
            AiBridge.Target target,after;
            if(!Target(g,out target)) { Reset(false); return false; }
            bool reuse=target.Document!=H.Zero && Watch(target);
            if(refresh!=null) refresh.Stop();
            AiBridge.State state=cache.Read(target,reuse);
            if(!Current(out after) || !target.Same(after)) { Reset(false); return false; }
            return state==AiBridge.State.NotEditing;
        }
        internal static void Forwarded(int key) {
            cache.Forwarded(key);
            if(key=='T' && root!=H.Zero) Reset(true);
        }
    }

    static bool PhotoshopRecheckSafe(Gui g,bool allowMainWindow,H document) {
        if(Interaction()) return false;
        if(g.focus==H.Zero || Class(g.active)!="Photoshop") return false;
        if(g.focus==g.active) {
            if(!allowMainWindow) return false;
        } else {
            if(Class(g.focus)!="PSViewC") return false;
            H doc=GetParent(g.focus);
            if(doc==H.Zero || doc!=document || Class(doc)!="OWL.Document" ||
                !IsWindowVisible(doc) || !IsWindowVisible(g.focus)) return false;
            uint a=photoshop.ProcessId(g.active), f=photoshop.ProcessId(g.focus);
            if(a==0 || a!=f) return false;
        }
        var cur=new Gui{size=g.size};
        if(!GetGUIThreadInfo(0,ref cur) || cur.active!=g.active || cur.focus!=g.focus) return false;
        if(cur.caret!=H.Zero || cur.menu!=H.Zero || cur.capture!=H.Zero || cur.move!=H.Zero ||
            (cur.flags & 0x1e)!=0) return false;
        if(!IsWindowEnabled(g.active) || !IsWindowVisible(g.active) || IsIconic(g.active) ||
            GetForegroundWindow()!=g.active) return false;
        if(g.focus==g.active && VisibleAiDocument(g.active,photoshop.ProcessId(g.active))==H.Zero)
            return false;
        return true;
    }
    static bool Shortcut(Gui g, int key) {
        bool isPunctuation=IsPunctuationKey(key);
        string app=Class(g.active), focus=Class(g.focus);
        if(!taskManagerOnly && app!="illustrator") AiEvents.Leave();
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
        if (app=="illustrator") return AiEvents.Allow(g);
        if (app!="Photoshop" || g.menu!=H.Zero || (g.flags & 0x1e)!=0 ||
            !IsWindowEnabled(g.active) || g.active!=GetForegroundWindow()) return false;
        // 两类焦点共用文字输入保护，主窗口焦点也不直接接管。
        if (g.focus!=g.active && (focus!="PSViewC" || Class(GetParent(g.focus))!="OWL.Document"))
            return false;
        H document=g.focus!=g.active?GetParent(g.focus):H.Zero;
        photoshop.BeginDecision();
        long started=photoshop.Now();
        var inspected=photoshop.Inspect(g.active,g.focus,key);
        bool coldRechecked=false;
        if(inspected==PsControls.Mode.Unknown && photoshop.HasColdCandidate && key!='F') {
            Gui again;
            if(!FreshGui(out again) || again.active!=g.active || again.focus!=g.focus || Interaction()) {
                photoshop.InvalidateRecent();
                return false;
            }
            coldRechecked=true;
            inspected=photoshop.RetryAfterColdSwitch(g.active,g.focus,key);
            if(PsControls.CanIntercept(inspected)) photoshop.MarkRechecked();
        }
        // 快速 T/V 换组时 Photoshop 常把焦点留在主窗口本身；两种已核对焦点都允许稳定重读。
        // 冷启动单组状态可一直持续到首次进入编辑；冷复核未解决时仍需进入通用稳定重读。
        if(inspected==PsControls.Mode.Unknown && key!='F' &&
            (g.focus==g.active || (focus=="PSViewC" && Class(GetParent(g.focus))=="OWL.Document"))) {
            inspected=photoshop.RecoverUnknown(g.active,g.focus,key,started,
                delegate { return PhotoshopRecheckSafe(g,g.focus==g.active,document); });
        }
        if(inspected==PsControls.Mode.Editing) photoshop.InvalidateRecent();
        if (!PsControls.CanIntercept(inspected)) {
            return false;
        }
        var check=new Gui { size=g.size };
        if (!(GetGUIThreadInfo(0,ref check) && check.active==g.active && check.focus==g.focus &&
            check.caret==H.Zero && check.menu==H.Zero && (check.flags & 0x1e)==0 &&
            IsWindowEnabled(g.active) && GetForegroundWindow()==g.active)) {
            photoshop.InvalidateRecent();
            return false;
        }
        if(photoshop.Rechecked && !PhotoshopRecheckSafe(g,coldRechecked || g.focus==g.active,document)) {
            photoshop.InvalidateRecent();
            return false;
        }
        if(key!='F') photoshop.RememberAccepted(g.active,g.focus,inspected);
        return true;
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
        if(code==0 && (msg==(H)0x100 || msg==(H)0x104)) {
            int key=Marshal.ReadInt32(data);
            bool modified=msg==(H)0x104 || Array.Exists(Modifiers,k=>GetAsyncKeyState(k)<0);
            if(IsUnmodifiedShortcutKey(key,modified)) {
                var g=new Gui { size=Marshal.SizeOf(typeof(Gui)) };
                if(!GetGUIThreadInfo(0,ref g) || g.caret!=H.Zero || g.focus==H.Zero) {
                    if(!taskManagerOnly) AiEvents.Reset(false);
                } else if(Shortcut(g,key)) {
                    if(PostMessageW(g.focus,0x100,(H)key,(H)(1 | (Marshal.ReadInt32(data,4)<<16)))) {
                        if(!taskManagerOnly) {
                            photoshop.Finish(true);
                            AiEvents.Forwarded(key);
                        }
                        return (H)1;
                    }
                    if(!taskManagerOnly) {
                        photoshop.InvalidateRecent();
                        AiEvents.Reset(false);
                    }
                } else if(!taskManagerOnly && AcceptTransition(g,key,data)) {
                    photoshop.Finish(false);
                    return (H)1;
                }
            } else if(!taskManagerOnly) {
                // Esc、回车、菜单、组合键等可能进出编辑、切换文档或改变选区。
                AiEvents.Reset(key==27 || key==13);
            }
            if(!taskManagerOnly) photoshop.Finish(false);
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
            const string trayTitle = "PinyinHotkey 1.6.0";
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
            StartPsWatch();
            try { Application.Run(); }
            finally {
                StopPsWatch();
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
            try { RunTray(tray); } finally { AiEvents.Stop(); AiBridge.Stop(); UnhookWindowsHookEx(hook); GC.KeepAlive(handler); }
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
                    if (!taskManager) StartPsWatch();
                    Application.Run();
                } finally {
                    if (!taskManager) {
                        StopPsWatch();
                        if (ownsDesktop) ready.ReleaseMutex();
                        AiEvents.Stop();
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
                    if (id==Guid.Empty) return State.Unknown;
                    // 焦点变化或请求被取消不表示连接失败，下一键仍可立刻重试。
                    if (!current()) { retry.Reset(); return State.Unknown; }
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

    internal struct Target {
        internal readonly uint Pid;
        internal readonly H Window,Focus,Document;
        internal Target(uint pid,H window,H focus,H document) {
            Pid=pid; Window=window; Focus=focus; Document=document;
        }
        internal bool Same(Target other) {
            return Pid==other.Pid && Window==other.Window && Focus==other.Focus && Document==other.Document;
        }
    }

    static readonly Stopwatch clock=Stopwatch.StartNew();
    internal sealed class Request {
        internal readonly TaskCompletionSource<State> Done=new TaskCompletionSource<State>();
        internal readonly Target Canvas;
        internal readonly long Started;
        internal volatile bool Cancelled;
        internal Request(Target canvas,long start) { Canvas=canvas; Started=start; }
        internal bool Current(long now) { return !Cancelled && now-Started<TimeoutMs; }
        internal void Complete(State result,long now) {
            Done.TrySetResult(Current(now) ? result : State.Unknown);
        }
    }

    // 只由安装键盘钩子的消息线程访问。后台工作线程只能完成它拿到的请求，
    // 不能向缓存写回结果。每次失效即撤销该请求，包括正在等待中的 COM 调用。
    internal sealed class Selection {
        const int FreshMs=650,MaxBurstMs=5000,RenewAfterMs=3200;
        readonly Func<long> now;
        readonly Action<Request> submit;
        Request last,renewal;
        long expires,nextAttempt;
        internal Selection(Func<long> time,Action<Request> start) { now=time; submit=start; }
        internal bool Matches(Target canvas) { return last!=null && canvas.Same(last.Canvas); }
        internal void Invalidate() {
            if(last!=null) last.Cancelled=true;
            if(renewal!=null) renewal.Cancelled=true;
            last=renewal=null;
            nextAttempt=0;
        }
        Request Get(Target canvas) {
            long time=now();
            if(renewal!=null && renewal.Done.Task.IsCompleted) {
                // 只有同一画布的、按时完成的新查询才能接替原结果。Editing 立即生效。
                if(Matches(canvas) && !renewal.Cancelled && renewal.Done.Task.Result!=State.Unknown &&
                    time-renewal.Started<FreshMs) {
                    last.Cancelled=true;
                    last=renewal;
                    expires=last.Started+FreshMs;
                }
                renewal=null;
            }
            if(Matches(canvas) && time<expires &&
                (last.Done.Task.IsCompleted ? last.Done.Task.Result!=State.Unknown : last.Current(time)))
                return last;
            Invalidate();
            var request=new Request(canvas,time);
            last=request;
            expires=time+FreshMs;
            submit(request);
            return request;
        }
        internal void Warm(Target canvas) { Get(canvas); }
        internal State Read(Target canvas,bool reuse) {
            if(!reuse) Invalidate();
            Request r=Get(canvas);
            var done=r.Done.Task;
            int left=TimeoutMs-(int)(now()-r.Started);
            if(!done.IsCompleted && (left<=0 || !done.Wait(left))) {
                if(last==r) Invalidate();
                return State.Unknown;
            }
            if(last!=r || r.Cancelled || now()>=expires) return State.Unknown;
            State result=done.Result;
            if(!reuse || result==State.Unknown) Invalidate();
            return result;
        }
        internal void Forwarded(int key) {
            if(last==null) return;
            if(key=='T') { Invalidate(); return; }
            // F 自身已按非编辑状态投递。覆盖重绘期内的任意下一键，连续 F 也有总上限。
            if(key!='F') return;
            long time=now();
            expires=Math.Min(last.Started+MaxBurstMs,time+FreshMs);
            // 连续切屏接近上限时提前异步更新，避免下一键正好撞上同步查询。
            // 未完成、超时或失效的预查均不能延长原结果的有效期。
            if(time-last.Started>=RenewAfterMs && renewal==null && time>=nextAttempt) {
                nextAttempt=time+400;
                renewal=new Request(last.Canvas,time);
                submit(renewal);
            }
        }
    }

    internal static readonly Selection Cache=new Selection(()=>clock.ElapsedMilliseconds,Submit);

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
                            Pending=null;
                        }
                        State result=State.Unknown;
                        try {
                            Func<bool> valid=()=>item.Current(clock.ElapsedMilliseconds) &&
                                WaitForSingleObject(process,0)==WaitTimeout &&
                                PinyinHotkey.IsForegroundProcess(item.Canvas.Window,pid);
                            if(valid()) result=connection.Query(valid);
                            if(!valid()) result=State.Unknown;
                        } finally {
                            item.Complete(result,clock.ElapsedMilliseconds);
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

    static void Submit(Request item) {
        uint pid=item.Canvas.Pid;
        lock(gate) {
            if(stopping || pid==0) { item.Done.TrySetResult(State.Unknown); return; }
            Worker worker;
            if(!workers.TryGetValue(pid,out worker)) {
                worker=new Worker(pid);
                var thread=new Thread(worker.Run) { IsBackground=true, Name="PinyinHotkey-AI-"+pid };
                thread.SetApartmentState(ApartmentState.MTA);
                workers.Add(pid,worker);
                try { thread.Start(); }
                catch { workers.Remove(pid); item.Done.TrySetResult(State.Unknown); return; }
            }
            // 最多一个执行中、一个待执行。输入变化后只保留最新的请求。
            if(worker.Pending!=null) worker.Pending.Done.TrySetResult(State.Unknown);
            worker.Pending=item;
            Monitor.PulseAll(gate);
        }
    }
}
