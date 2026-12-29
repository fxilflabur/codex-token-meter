using System;
using System.Drawing;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TokenMeter
{
    // Temporary QA sampling: keep only timing, geometry and categorized states, never user text.
    static class Observer
    {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr w,uint mode);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int count);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
        [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc,IntPtr param);
        delegate bool EnumProc(IntPtr w,IntPtr p);
        static string Class(IntPtr w)
        {
            var name=new StringBuilder(128); GetClassName(w,name,128); return name.ToString();
        }
        static string Describe(IntPtr w,IntPtr client)
        {
            if (w==client) return "host";
            if (w==IntPtr.Zero) return "none";
            int pid;
            GetWindowThreadProcessId(w,out pid);
            string exe="";
            try { using (var p=Process.GetProcessById(pid)) exe=p.ProcessName; } catch (ArgumentException) {}
            string cls=Class(w), k=(exe+"/"+cls).ToLowerInvariant();
            if (k.Contains("sogou")||k.Contains("ime")||k.Contains("inputhost")||k.Contains("candidate")||
                k.Contains("pinyin")||k.Contains("weasel")||k.Contains("chatgpt")||k.Contains("codex")||k.Contains("tokenmeter"))
                return exe+"/"+cls+":"+Composer.WindowRect(w).ToString();
            return "other";
        }
        static string Inspect(IntPtr host,Rectangle b)
        {
            int y=b.Top+b.Height/2;
            return Describe(GetAncestor(WindowFromPoint(new Point(b.Left+2,y)),2),host)+"|"+
                Describe(GetAncestor(WindowFromPoint(new Point(b.Right-2,y)),2),host);
        }
        public static void Run(int seconds)
        {
            var timer=Stopwatch.StartNew();
            var c=new Composer();
            var host=Composer.AnyWindow();
            string prev="",prevTitle=null,reason="",ime="";int sequence=0;
            long next=0, nextWin=0;
            var last=Rectangle.Empty;
            while(timer.Elapsed.TotalSeconds<seconds)
            {
                IntPtr fg=Composer.GetForegroundWindow();
                bool active=fg==host;
                if (active && timer.ElapsedMilliseconds>=next)
                {
                    var start=timer.ElapsedMilliseconds;
                    var slot=c.Poll(host);
                    if (slot!=null)
                    {
                        if (prevTitle!=slot.Title) { sequence++;prevTitle=slot.Title; }
                        last=Artwork.Hit(slot,Settings.SpeedOnly);
                    }
                    var took=timer.ElapsedMilliseconds-start;
                    reason=c.State+(took>=130?" slow="+took:"");
                    next=timer.ElapsedMilliseconds+210;
                }
                if (active && timer.ElapsedMilliseconds>=nextWin)
                {
                    ime="";
                    EnumWindows(delegate(IntPtr w,IntPtr p)
                    {
                        if(w==host) return false;
                        if(!Composer.IsWindowVisible(w)) return true;
                        var r=Composer.WindowRect(w);
                        if(r.Width<5 || r.Height<5 || r.Bottom<=last.Top-400 || !r.IntersectsWith(Composer.WindowRect(host)))return true;
                        var d=Describe(w,host);
                        if (d!="other"&&!d.Contains("TokenMeter")) ime+=" "+d;
                        return true;
                    },IntPtr.Zero);
                    nextWin=timer.ElapsedMilliseconds+180;
                }
                var meter=FindWindow(null,"Token Meter");
                int pid;
                var layout=GetKeyboardLayout(GetWindowThreadProcessId(host,out pid));
                var line=active?("chat#"+sequence+" "+reason+" layout="+layout.ToInt64().ToString("x")+" meter="+
                    (Composer.IsWindowVisible(meter)?Composer.WindowRect(meter).ToString():"off")+" hit="+
                    (last.IsEmpty?"n/a":Inspect(host,last))+ime):"inactive:"+Describe(fg,host);
                if (line!=prev) {Console.WriteLine(timer.ElapsedMilliseconds+" "+line); prev=line;}
                Thread.Sleep(60);
            }
        }
    }
}
