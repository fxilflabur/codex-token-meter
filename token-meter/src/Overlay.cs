using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TokenMeter
{
    // Per-pixel alpha, no input, no focus, no taskbar button. The app window is never modified.
    internal sealed class Overlay : Form
    {
        [StructLayout(LayoutKind.Sequential,Pack=1)]
        struct Blend { public byte operation,flags,alpha,format; }
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h,IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc,int x,int y);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h,IntPtr dest,ref Point p,ref Size size,
            IntPtr source,ref Point origin,int color,ref Blend blend,int flags);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint kind);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int limit);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp=base.CreateParams;
                cp.ExStyle|=0x00080000|0x00000020|0x08000000|0x00000080;
                return cp;
            }
        }
        public Overlay()
        {
            FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false; TopMost=true; AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            Text="Token Meter";
        }
        internal static IntPtr RootAt(Point p) { return GetAncestor(WindowFromPoint(p),2); }
        internal static bool ClearAt(IntPtr h,Rectangle b,Func<Point,IntPtr> rootAt,Func<IntPtr,bool> isCandidate)
        {
            // Input-method UI is transparent to our placement policy. Never read its rectangle,
            // shrink the row or re-show the overlay above the candidate list.
            IntPtr ignored=IntPtr.Zero;
            for (int i=0;i<=4;i++)
            {
                int x=b.Left+2+(b.Width-4)*i/4;
                var w=rootAt(new Point(x,b.Top+b.Height/2));
                if (w==IntPtr.Zero) return false;
                if (w==h || w==ignored) continue;
                if (!isCandidate(w)) return false;
                ignored=w;
            }
            return true;
        }
        static readonly Func<Point,IntPtr> Lookup=RootAt;
        static readonly Func<IntPtr,bool> Candidate=IsCandidate;
        public static bool ClearAt(IntPtr h,Rectangle b) { return ClearAt(h,b,Lookup,Candidate); }

        internal static bool IsCandidateClass(string cls)
        {
            return cls.StartsWith("SoPY_",StringComparison.OrdinalIgnoreCase) ||
                cls.IndexOf("CandidateWindow",StringComparison.OrdinalIgnoreCase)>=0 ||
                cls.StartsWith("Weasel",StringComparison.OrdinalIgnoreCase) ||
                cls=="MSCTFIME UI" || cls=="IME";
        }

        static bool IsCandidate(IntPtr w)
        {
            var name=new StringBuilder(128);
            if (GetClassName(w,name,128)==0) return false;
            // Sogou creates SoPY_Comp *in ChatGPT's process*. PID comparison misses it.
            if (IsCandidateClass(name.ToString())) return true;
            int pid; GetWindowThreadProcessId(w,out pid);
            try
            {
                using (var p=Process.GetProcessById(pid))
                    return p.ProcessName=="TextInputHost" || p.ProcessName=="ChsIME" || p.ProcessName=="SogouImeBroker";
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        public static bool Dark(IntPtr host,Rectangle b,bool previous)
        {
            // One background pixel, in the padding next to the readout. No screen image is stored.
            var p=new Point(b.Right+2,b.Top+b.Height/2);
            if (RootAt(p)!=host) return previous;
            IntPtr screen=GetDC(IntPtr.Zero);
            try
            {
                uint rgb=GetPixel(screen,p.X,p.Y);
                return ((rgb&255)+2*((rgb>>8)&255)+(rgb>>16&255))<520;
            }
            finally { ReleaseDC(IntPtr.Zero,screen); }
        }
        public void PaintSlot(Slot slot,bool dark,bool small,bool details)
        {
            using (var art=Artwork.Draw(slot,dark,small,details))
            {
                var point=new Point(slot.Bounds.Right-art.Width,slot.Bounds.Bottom-art.Height);
                var size=art.Size; var origin=Point.Empty;
                var blend=new Blend {alpha=255,format=1};
                var dc=CreateCompatibleDC(IntPtr.Zero);
                var bitmap=art.GetHbitmap(Color.FromArgb(0));
                var before=SelectObject(dc,bitmap);
                try
                {
                    if (Composer.GetForegroundWindow()!=slot.Window) { Hide(); return; }
                    if (!Visible) { Bounds=new Rectangle(point,size); Show(); }
                    if (!UpdateLayeredWindow(Handle,IntPtr.Zero,ref point,ref size,dc,ref origin,0,ref blend,2)) Hide();
                }
                finally { SelectObject(dc,before); DeleteObject(bitmap); DeleteDC(dc); }
            }
        }
    }

    // All mutations run on the form thread. Workers return new snapshots, never live UI objects.
    internal sealed class MeterView
    {
        public Slot Current { get; private set; }
        public long Generation { get; private set; }
        public bool Bridging { get; private set; }
        public Rectangle HostRect { get; private set; }
        public long Confirmed { get; private set; }
        public const int BridgeMs=1800;

        public void Clear()
        {
            if (Current!=null) Generation++;
            Current=null; Bridging=false;
        }
        public void Layout(IntPtr h,Rectangle hostRect,Slot slot,string reason,long now)
        {
            bool same=Current!=null && Current.Window==h && HostRect==hostRect;
            if (slot==null)
            {
                bool transient=reason=="no_composer" || reason=="no_model_or_space" || reason=="no_codex_header" ||
                    reason.StartsWith("unavailable_",StringComparison.Ordinal);
                if (!same || !transient || now-Confirmed>BridgeMs) { Clear(); return; }
                if (!Bridging)
                {
                    // Detach every value from the previous thread, including its hover details.
                    Generation++; Bridging=true;
                    var lane=Current.Bounds;
                    // Leave room for the new model picker, whose label can be wider than the old one.
                    lane.Width-=Math.Min(2*lane.Height,Math.Max(0,lane.Width-(int)Math.Ceiling(98*Current.Scale)));
                    Current=new Slot {Window=h,Bounds=lane,Scale=Current.Scale,Loading=true};
                }
                return;
            }
            if (!same || Bridging || !slot.Matches(Current))
            {
                Generation++;
                slot.Loading=!String.IsNullOrWhiteSpace(slot.Title);
            }
            else
            {
                slot.Path=Current.Path; slot.Stats=Current.Stats; slot.Loading=Current.Loading;
            }
            HostRect=hostRect; Confirmed=now; Current=slot; Bridging=false;
        }

        public bool Apply(long generation,Slot sample)
        {
            if (Current==null || Bridging || Generation!=generation || !Current.Matches(sample)) return false;
            var slot=Current.Copy(); slot.Loading=false;
            slot.Stats=sample.Stats; slot.Path=sample.Path; Current=slot;
            return true;
        }
    }

    internal sealed class LayoutResult
    {
        public Slot Main,Side;
        public Rectangle Rect;
        public string State,SideState;
        public IntPtr Host;
        public long When;
    }

    internal sealed class MeterPane : IDisposable
    {
        readonly Overlay overlay=new Overlay();
        readonly MeterView view=new MeterView();
        readonly SessionReader data=new SessionReader();
        long lastCheck=-10000,hoverStart,nextRead;
        bool dark,expanded;
        int reading;
        sealed class DataResult { public Slot Slot; public long Generation; }
        DataResult dataResult;
        Slot displayed;
        public bool IsWaiting { get { return view.Bridging; } }
        public bool HasSlot { get { return view.Current!=null; } }

        public MeterPane(bool side) { if (side) overlay.Text="Token Meter (side)"; }
        public void Dispose() { overlay.Dispose(); }
        public void Clear()
        {
            if (overlay.Visible) overlay.Hide();
            displayed=null; expanded=false; hoverStart=0;
        }

        void ProbeUsage(long now)
        {
            var slot=view.Current;
            if (slot==null || view.Bridging || String.IsNullOrWhiteSpace(slot.Title) || now<nextRead ||
                Interlocked.CompareExchange(ref reading,1,0)!=0) return;
            nextRead=now+450;
            var result=new DataResult { Slot=slot.Copy(), Generation=view.Generation };
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    result.Slot.Stats=null; result.Slot.Path=null;
                    data.Fill(result.Slot);
                    Volatile.Write(ref dataResult,result);
                }
                finally { Interlocked.Exchange(ref reading,0); }
            });
        }

        public void Update(IntPtr h,Rectangle rect,long now,LayoutResult incoming,bool side,bool small)
        {
            if (view.Current!=null && (view.Current.Window!=h || view.HostRect!=rect || Composer.IsIconic(h)))
                view.Clear();
            if (incoming!=null)
            {
                long generation=view.Generation;
                view.Layout(h,rect,side?incoming.Side:incoming.Main,side?incoming.SideState:incoming.State,incoming.When);
                if (generation!=view.Generation) { nextRead=0; hoverStart=0; }
            }
            if (view.Current!=null && now-view.Confirmed>MeterView.BridgeMs) view.Clear();
            var sample=Interlocked.Exchange(ref dataResult,null);
            if (sample!=null) view.Apply(sample.Generation,sample.Slot);
            ProbeUsage(now);

            if (view.Current==null || Composer.IsIconic(h)) { Clear(); return; }
            var slot=view.Current;
            var hit=Artwork.Hit(slot,small);
            if (!Overlay.ClearAt(h,hit)) { Clear(); return; }
            var cursor=Cursor.Position;
            bool over=!slot.Loading && hit.Contains(cursor) && Control.MouseButtons==MouseButtons.None &&
                Overlay.RootAt(cursor)==h;
            if (!over) hoverStart=0;
            else if (hoverStart==0) hoverStart=now;
            bool details=over && now-hoverStart>=270 &&
                slot.Bounds.Bottom-367*slot.Scale>=rect.Top && slot.Bounds.Right-292*slot.Scale>=rect.Left;
            bool repaint=displayed==null || !overlay.Visible || details!=expanded;
            if (now-lastCheck>1200 || displayed==null || displayed.Bounds!=slot.Bounds)
            {
                bool value=Overlay.Dark(h,hit,dark); lastCheck=now;
                if (value!=dark) { dark=value; repaint=true; }
            }
            if (!repaint && displayed!=slot)
            {
                var old=displayed; var a=old.Stats; var b=slot.Stats;
                repaint=slot.Bounds!=old.Bounds || !slot.Matches(old) || slot.Loading!=old.Loading || (a==null)!=(b==null) ||
                    (a!=null && b!=null && (a.Measured!=b.Measured || a.Done!=b.Done || a.Speed!=b.Speed ||
                     a.StreamSpeed!=b.StreamSpeed || a.StreamState!=b.StreamState || a.FirstOutputSeconds!=b.FirstOutputSeconds ||
                     a.Window.Used!=b.Window.Used || a.Window.Limit!=b.Window.Limit));
            }
            if (repaint) overlay.PaintSlot(slot,dark,small,details);
            expanded=details; displayed=slot;
        }
    }

    internal sealed class MeterContext : ApplicationContext
    {
        readonly EventWaitHandle stop;
        readonly MeterPane main=new MeterPane(false),side=new MeterPane(true);
        readonly Composer composer=new Composer();
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer { Interval=55 };
        readonly NotifyIcon tray=new NotifyIcon();
        readonly Stopwatch elapsed=Stopwatch.StartNew();
        bool small;
        long lastAlive=-10000,lastSeen,nextProbe;
        int inspecting;
        LayoutResult layoutResult;
        readonly Icon icon=Artwork.TrayIcon();
        readonly ContextMenuStrip menu=new ContextMenuStrip();

        public MeterContext(EventWaitHandle signal)
        {
            stop=signal;
            small=Settings.SpeedOnly;
            var speedOnly=new ToolStripMenuItem("只显示速度") { Checked=small,CheckOnClick=true };
            speedOnly.CheckedChanged+=delegate { small=speedOnly.Checked; Settings.SpeedOnly=small; main.Clear(); side.Clear(); };
            menu.Items.Add(new ToolStripLabel("Token Meter"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(speedOnly);
            menu.Items.Add("退出并停用",null,delegate { Settings.Enabled=false; signal.Set(); });
            tray.Icon=icon; tray.ContextMenuStrip=menu; tray.Text="Token Meter · 悬停读数查看详情";
            tray.Visible=true;
            timer.Tick+=delegate { Tick(); }; timer.Start();
        }

        void ProbeLayout(IntPtr h,long now)
        {
            if (now<nextProbe || Interlocked.CompareExchange(ref inspecting,1,0)!=0) return;
            nextProbe=now+(main.IsWaiting?70:!main.HasSlot?480:195);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var frame=new LayoutResult {Host=h,Rect=Composer.WindowRect(h)};
                    frame.Main=composer.Inspect(h); frame.State=composer.State;
                    frame.Side=composer.Side; frame.SideState=composer.SideState;
                    frame.When=elapsed.ElapsedMilliseconds;
                    Volatile.Write(ref layoutResult,frame);
                }
                finally { Interlocked.Exchange(ref inspecting,0); }
            });
        }

        void Tick()
        {
            if (stop.WaitOne(0)) { ExitThread(); return; }
            long now=elapsed.ElapsedMilliseconds;
            var h=Composer.GetForegroundWindow();
            if (now-lastAlive>3000)
            {
                lastAlive=now;
                if (Composer.AnyWindow()!=IntPtr.Zero) lastSeen=now;
                else if (now-lastSeen>15000) { ExitThread(); return; }
            }
            var rect=Composer.WindowRect(h);
            var incoming=Interlocked.Exchange(ref layoutResult,null);
            if (incoming!=null && (incoming.Host!=h || incoming.Rect!=rect || now-incoming.When>MeterView.BridgeMs))
                incoming=null;
            main.Update(h,rect,now,incoming,false,small);
            side.Update(h,rect,now,incoming,true,small);
            if (main.IsWaiting) nextProbe=0;
            ProbeLayout(h,now);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Stop(); timer.Dispose(); tray.Visible=false; tray.Dispose();
                menu.Dispose(); icon.Dispose(); main.Dispose(); side.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
