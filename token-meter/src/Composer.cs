using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using A = System.Windows.Automation.AutomationElement;
using CT = System.Windows.Automation.ControlType;

namespace TokenMeter
{
    internal sealed class Slot
    {
        public IntPtr Window;
        public Rectangle Bounds;
        public float Scale;
        public string Title;
        public string PanelId;
        public bool IsSide { get { return !String.IsNullOrEmpty(PanelId); } }
        public bool Compact;
        public bool Loading;
        public string Path;
        public Reading Stats;

        public Slot Copy() { return (Slot)MemberwiseClone(); }

        public bool Matches(Slot other)
        {
            return other!=null && Window==other.Window && Title==other.Title && PanelId==other.PanelId;
        }
    }

    internal sealed class Composer
    {
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int id);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out RECT rect);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int left, top, right, bottom; }
        internal static Rectangle WindowRect(IntPtr h)
        {
            RECT r;
            return GetWindowRect(h,out r) ? Rectangle.FromLTRB(r.left,r.top,r.right,r.bottom) : Rectangle.Empty;
        }
        internal static bool IsClient(IntPtr h)
        {
            if (h==IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h)) return false;
            int pid; GetWindowThreadProcessId(h,out pid);
            try
            {
                using (var p=Process.GetProcessById(pid))
                    return p.ProcessName.Equals("ChatGPT",StringComparison.OrdinalIgnoreCase) ||
                        p.ProcessName.Equals("Codex",StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        public static IntPtr AnyWindow()
        {
            var foreground=GetForegroundWindow();
            if (IsClient(foreground)) return foreground;
            int session;
            using (var self=Process.GetCurrentProcess()) session=self.SessionId;
            foreach (var name in new[]{"ChatGPT","Codex"})
            {
                IntPtr found=IntPtr.Zero;
                foreach (Process p in Process.GetProcessesByName(name))
                    using (p) if (p.MainWindowHandle!=IntPtr.Zero && p.SessionId==session)
                        found=p.MainWindowHandle;
                if (found!=IntPtr.Zero) return found;
            }
            return IntPtr.Zero;
        }

        A title, body, sideBody, tabPanel;
        string panelId;
        Rectangle lastMain;
        IntPtr window;
        DateTime lastScan;
        readonly SessionReader reader=new SessionReader();
        readonly SessionReader sideReader=new SessionReader();
        public Slot Side { get; private set; }
        public string SideState { get; private set; }
        public string State="no_foreground_codex";

        static Condition Kind(CT type) { return new PropertyCondition(A.ControlTypeProperty,type); }
        static CacheRequest Cache(params AutomationProperty[] props)
        {
            var req=new CacheRequest();
            foreach (var p in props) req.Add(p);
            return req;
        }
        static Rectangle Bounds(System.Windows.Rect r)
        {
            if (r.IsEmpty || r.Width<=0 || r.Height<=0) return Rectangle.Empty;
            return Rectangle.FromLTRB((int)Math.Ceiling(r.Left),(int)Math.Ceiling(r.Top),
                (int)Math.Floor(r.Right),(int)Math.Floor(r.Bottom));
        }
        void Locate(IntPtr h)
        {
            lastScan=DateTime.UtcNow; window=h; body=null; title=null; sideBody=null; tabPanel=null; panelId=null; lastMain=Rectangle.Empty;
            var root=A.FromHandle(h);
            if (root==null) return;
            var req=Cache(A.ClassNameProperty,A.IsOffscreenProperty,A.ControlTypeProperty,
                A.BoundingRectangleProperty,A.AutomationIdProperty);
            AutomationElementCollection items;
            using (req.Activate())
                items=root.FindAll(TreeScope.Descendants,new OrCondition(Kind(CT.Edit),Kind(CT.Button),Kind(CT.Menu),Kind(CT.Pane)));
            var panels=new List<KeyValuePair<Rectangle,string>>();
            var bodies=new List<A>();
            var headers=new List<A>();
            foreach (A item in items)
            {
                var info=item.Cached;
                if (info.IsOffscreen) continue;
                if (info.ControlType==CT.Menu) { body=null; State="menu_open"; return; }
                var cls=info.ClassName??"";
                if (info.ControlType==CT.Pane && (info.AutomationId??"").StartsWith("app-shell-tab-panel-",StringComparison.Ordinal))
                {
                    panels.Add(new KeyValuePair<Rectangle,string>(Bounds(info.BoundingRectangle),info.AutomationId));
                    tabPanel=item;
                }
                if (info.ControlType==CT.Button && cls.Contains("conversation-header-control") &&
                    cls.Contains("conversation-title")) headers.Add(item);
                if (info.ControlType!=CT.Edit || !cls.Contains("ProseMirror")) continue;
                var node=item;
                for (int n=0;n<5 && node!=null;n++)
                {
                    node=TreeWalker.RawViewWalker.GetParent(node);
                    if (node!=null && (node.Current.ClassName??"").Contains("ComposerLayoutBody"))
                    { bodies.Add(node); break; }
                }
            }
            title=headers.OrderBy(a=>a.Cached.BoundingRectangle.Left).FirstOrDefault();
            foreach (var node in bodies)
            {
                var box=Bounds(node.Current.BoundingRectangle);
                if (box.IsEmpty) continue;
                string panel=PanelFor(box,panels);
                if (panel!=null)
                {
                    sideBody=node;panelId=panel;
                }
                else if (body==null || box.Left<lastMain.Left)
                {
                    body=node;lastMain=box;
                }
            }
        }

        internal static string PanelFor(Rectangle box,List<KeyValuePair<Rectangle,string>> panels)
        {
            var center=new Point(box.Left+box.Width/2,box.Top+box.Height/2);
            foreach (var panel in panels) if (panel.Key.Contains(center)) return panel.Value;
            return null;
        }

        bool TabChanged()
        {
            if (tabPanel==null) return false;
            try { return tabPanel.Current.IsOffscreen || tabPanel.Current.AutomationId!=tabPanel.Cached.AutomationId; }
            catch (ElementNotAvailableException) { return true; }
            catch (System.Runtime.InteropServices.COMException) { return true; }
        }

        internal sealed class Control
        {
            public Rectangle Box;
            public string Label;
            public bool Button;
        }
        static bool Model(string s)
        {
            string n=s.Trim();
            return n.StartsWith("GPT-",StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("GPT ",StringComparison.OrdinalIgnoreCase) ||
                n.IndexOf("Astra",StringComparison.OrdinalIgnoreCase)>=0 ||
                n.IndexOf("模型",StringComparison.Ordinal)>=0 ||
                n.IndexOf("model",StringComparison.OrdinalIgnoreCase)>=0 ||
                n.IndexOf("编辑器选项",StringComparison.Ordinal)>=0 ||
                n.IndexOf("composer options",StringComparison.OrdinalIgnoreCase)>=0 ||
                n.IndexOf("editor options",StringComparison.OrdinalIgnoreCase)>=0;
        }
        internal static Slot Fit(List<Control> items, Rectangle area)
        {
            var anchor=items.Where(x=>x.Button && Model(x.Label) && x.Box.Height>=15 &&
                area.Contains(x.Box.Left+1,x.Box.Top+x.Box.Height/2))
                .OrderByDescending(x=>x.Box.Bottom).ThenByDescending(x=>x.Box.Left).FirstOrDefault();
            if (anchor==null) return null;
            int height=anchor.Box.Height, mid=anchor.Box.Top+height/2;
            var scale=height/28f;
            int left=area.Left+height/2, right=anchor.Box.Left;
            // Adjacent small controls (e.g. the context indicator) belong to the right-hand cluster.
            foreach (var c in items.Where(x=>x!=anchor && x.Box.Top<mid && x.Box.Bottom>mid && x.Box.Right<=anchor.Box.Left+1)
                .OrderByDescending(x=>x.Box.Right))
            {
                if (right-c.Box.Right<height*0.72) right=Math.Min(right,c.Box.Left);
                else { left=Math.Max(left,c.Box.Right); break; }
            }
            left+=(int)Math.Ceiling(6*scale);
            right-=(int)Math.Ceiling(9*scale);
            if (right-left<scale*72) return null;
            return new Slot {Bounds=new Rectangle(left,anchor.Box.Top,right-left,height),Scale=scale,
                Compact=anchor.Box.Width<=height*1.45};
        }

        static Slot LocateRow(A container,IntPtr h,string parentTitle,string panel,Rectangle area,out string status)
        {
            status="no_composer";
            if (container==null || area.IsEmpty || !area.IntersectsWith(WindowRect(h))) return null;
            var controls=new List<Control>();
            using (Cache(A.BoundingRectangleProperty,A.ControlTypeProperty,A.NameProperty,A.IsOffscreenProperty).Activate())
            {
                var filter=new OrCondition(Kind(CT.Button),Kind(CT.Image),Kind(CT.ComboBox));
                foreach (A child in container.FindAll(TreeScope.Children,filter))
                {
                    var c=child.Cached;
                    var box=Bounds(c.BoundingRectangle);
                    if (!box.IsEmpty && !c.IsOffscreen)
                        controls.Add(new Control{Box=box,Button=c.ControlType!=CT.Image,Label=c.Name??""});
                }
            }
            status="no_model_or_space";
            var slot=Fit(controls,area);
            if (slot==null) return null;
            slot.Window=h; slot.Title=parentTitle; slot.PanelId=panel;
            if (String.IsNullOrWhiteSpace(slot.Title))
            {
                if (!controls.Any(c=>c.Label.Contains("权限") || c.Label.ToLowerInvariant().Contains("permission")))
                { status="no_codex_header"; return null; }
                status="new_chat";return slot;
            }
            status="located";return slot;
        }

        // Discover both panes in one UIA scan; each pane owns its slot and its reading.
        public Slot Inspect(IntPtr h)
        {
            State="no_foreground_codex"; Side=null; SideState="no_side";
            if (!IsClient(h)) return null;
            try
            {
                State="no_composer";
                if (h!=window || body==null || TabChanged() ||
                    (DateTime.UtcNow-lastScan).TotalSeconds>(title==null || (tabPanel!=null && sideBody==null)?1:4))
                    Locate(h);
                if (State=="menu_open") return null;
                if (body==null || body.Current.IsOffscreen) { body=null; return null; }
                var area=Bounds(body.Current.BoundingRectangle);
                if (area.Left!=lastMain.Left || area.Width!=lastMain.Width)
                {
                    lastMain=area;
                    // Rescan once the splitter settles, rather than traversing the tree on each pixel.
                    if ((DateTime.UtcNow-lastScan).TotalMilliseconds>400) lastScan=DateTime.MinValue;
                }
                string name=title!=null && !title.Current.IsOffscreen?title.Current.Name:null;
                var main=LocateRow(body,h,name,null,area,out State);
                if (sideBody!=null && !String.IsNullOrWhiteSpace(name))
                {
                    try
                    {
                        var sideArea=Bounds(sideBody.Current.BoundingRectangle);
                        if (!sideBody.Current.IsOffscreen && !sideArea.IntersectsWith(area))
                        {
                            string status;
                            Side=LocateRow(sideBody,h,name,panelId,sideArea,out status);
                            SideState=status;
                        }
                        else { sideBody=null; lastScan=DateTime.MinValue; }
                    }
                    catch (Exception)
                    {
                        sideBody=null;lastScan=DateTime.MinValue;Side=null;SideState="no_side";
                    }
                }
                return main;
            }
            catch (Exception e)
            {
                body=null; title=null; sideBody=null;
                State="unavailable_"+e.GetType().Name;
                return null;
            }
        }

        public Slot Poll(IntPtr h)
        {
            var slot=Inspect(h);
            if (slot!=null && !String.IsNullOrWhiteSpace(slot.Title)) State=reader.Fill(slot);
            if (Side!=null) SideState=sideReader.Fill(Side);
            return slot;
        }
        public Slot Probe()
        {
            var h=AnyWindow();
            for (int i=0;i<4;i++)
            {
                var result=Poll(h);
                if (result!=null || h==IntPtr.Zero) return result;
                System.Threading.Thread.Sleep(220);
            }
            return null;
        }
    }

    // One consumer at a time. Cache just four incremental readers across tab switches.
    internal sealed class SessionReader
    {
        readonly Dictionary<string,UsageReader> readers=new Dictionary<string,UsageReader>();
        readonly List<string> recent=new List<string>();
        string lastTitle,lastPath;
        DateTime lastMatch;
        public string Fill(Slot slot)
        {
            try
            {
                if (slot.IsSide || slot.Title!=lastTitle || lastPath==null || (DateTime.UtcNow-lastMatch).TotalSeconds>3)
                {
                    lastPath=Sessions.Find(slot.Title,false,slot.IsSide); lastTitle=slot.Title; lastMatch=DateTime.UtcNow;
                }
                slot.Path=lastPath;
                if (slot.Path==null) return "unmatched_or_duplicate_title";
                recent.Remove(slot.Path); recent.Add(slot.Path);
                if (recent.Count>4) { readers.Remove(recent[0]); recent.RemoveAt(0); }
                UsageReader reader;
                if (!readers.TryGetValue(slot.Path,out reader)) readers[slot.Path]=reader=new UsageReader();
                slot.Stats=reader.Update(slot.Path).Copy();
                return slot.Stats.Measured.HasValue?"ready":"waiting_for_usage";
            }
            catch (Exception e)
            {
                lastPath=null; slot.Path=null; slot.Stats=null;
                return "unavailable_"+e.GetType().Name;
            }
        }
    }
}
