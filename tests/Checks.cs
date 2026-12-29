using System;
using System.Diagnostics;
using System.Threading;
using System.IO;
using System.Web.Script.Serialization;
using System.Drawing;
using System.Runtime.InteropServices;
namespace TokenMeter
{
    static class Checks
    {
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int key);
        static void Main(string[] args)
        {
            Composer.SetProcessDpiAwarenessContext(new IntPtr(-4));
            if (args.Length==2 && args[0]=="--alignment") { Alignment.Run(args[1]); return; }
            if (args.Length==1 && args[0]=="--transitions") { Transitions.Run(); return; }
            if (args.Length==2 && args[0]=="--watch") { Observer.Run(Int32.Parse(args[1])); return; }
            var js=new JavaScriptSerializer();
            if (args.Length==2 && args[0]=="--resolve")
            {
                // Only synthetic fixture tests use this entrypoint.
                var main=new Slot{Title=args[1]};
                var child=new Slot{Title=args[1],PanelId="panel-1"};
                var a=new SessionReader();var b=new SessionReader();
                string first=a.Fill(main),second=b.Fill(child);
                Console.WriteLine(js.Serialize(new {main=first,side=second,
                    mainOutput=main.Stats==null?null:main.Stats.TurnOutput,
                    sideOutput=child.Stats==null?null:child.Stats.TurnOutput}));
                return;
            }
            var path=Sessions.Find(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"),true);
            if (path!=null) Console.WriteLine("current tool thread "+js.Serialize(new UsageReader().Update(path).Report()));
            var comp=new Composer(); var timer=Stopwatch.StartNew();
            var slot=comp.Probe();
            if (args.Length==1 && args[0]=="--split-check")
            {
                var first=FindWindow(null,"Token Meter");
                var second=FindWindow(null,"Token Meter (side)");
                var left=Composer.WindowRect(first);var right=Composer.WindowRect(second);
                bool ok=slot!=null && comp.Side!=null && slot.Window==Composer.GetForegroundWindow() &&
                    Composer.IsWindowVisible(first) && Composer.IsWindowVisible(second) && !left.IntersectsWith(right) &&
                    left==Artwork.Hit(slot,Settings.SpeedOnly) && right==Artwork.Hit(comp.Side,Settings.SpeedOnly) &&
                    Overlay.ClearAt(slot.Window,left) && Overlay.ClearAt(slot.Window,right) &&
                    comp.Side.Path!=null && slot.Path!=null && comp.Side.Path!=slot.Path;
                Console.WriteLine(js.Serialize(new {pass=ok,main=comp.State,side=comp.SideState,
                    left=left.ToString(),right=right.ToString(),sideLocated=comp.Side!=null,
                    leftVisible=Composer.IsWindowVisible(first),rightVisible=Composer.IsWindowVisible(second)}));
                if (!ok) {Environment.ExitCode=1; return;}
                if (Math.Abs(left.Top-right.Top)>3 || Math.Abs(left.Height-right.Height)>3) return;
                int pad=(int)(5*slot.Scale);
                var strip=Rectangle.Intersect(Composer.WindowRect(slot.Window),Rectangle.FromLTRB(
                    slot.Bounds.Left-25*pad,left.Top-pad,comp.Side.Bounds.Right+50*pad,left.Bottom+pad));
                using(var bmp=new Bitmap(strip.Width,strip.Height))
                using(var g=Graphics.FromImage(bmp)) {
                    g.CopyFromScreen(strip.Location,Point.Empty,strip.Size);
                    bmp.Save("split.png",System.Drawing.Imaging.ImageFormat.Png);
                }
                return;
            }
            if (args.Length>0 && args[0]=="--capture")
            {
                var win=FindWindow(null,"Token Meter");
                var rect=Composer.WindowRect(win);
                int styles=GetWindowLong(win,-20);
                Console.WriteLine(js.Serialize(new {state=comp.State, rect=rect.ToString(), visible=Composer.IsWindowVisible(win),
                    noActivate=(styles&0x08000000)!=0,transparent=(styles&0x20)!=0,layered=(styles&0x80000)!=0,
                    foreground=slot!=null && slot.Window==Composer.GetForegroundWindow(),
                    passesHitTest=slot!=null && Overlay.ClearAt(slot.Window,rect)}));
                if (slot==null || slot.Window!=Composer.GetForegroundWindow() || !Composer.IsWindowVisible(win) ||
                    !rect.IntersectsWith(slot.Bounds) || rect.Height!=slot.Bounds.Height) { Environment.ExitCode=1; return; }
                int pad=(int)(6*slot.Scale);
                var area=Rectangle.Intersect(Composer.WindowRect(slot.Window),Rectangle.FromLTRB(slot.Bounds.Left-18*pad,
                    slot.Bounds.Top-pad,Math.Max(slot.Bounds.Left+104*pad,slot.Bounds.Right+39*pad),slot.Bounds.Bottom+pad));
                using (var bmp=new Bitmap(area.Width,area.Height))
                using (var g=Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(area.Location,Point.Empty,area.Size);
                    bmp.Save("composer.png",System.Drawing.Imaging.ImageFormat.Png);
                }
                return;
            }
            if (slot!=null && slot.Stats!=null)
                foreach (bool dark in new[]{false,true})
                using (var art=Artwork.Draw(slot,dark,false,true))
                using (var bg=new Bitmap(art.Width+60,art.Height+60))
                using (var g=Graphics.FromImage(bg))
                {
                    g.Clear(dark?Color.FromArgb(26,26,26):Color.White);
                    g.DrawImageUnscaled(art,30,30);
                    bg.Save(dark?"demo-dark.png":"demo-light.png",System.Drawing.Imaging.ImageFormat.Png);
                }
            for (int i=0;i<4;i++)
            {
                Console.WriteLine(js.Serialize(new { state=comp.State, time=timer.ElapsedMilliseconds,
                    window=slot==null?null:slot.Bounds.ToString(),
                    same=slot!=null&&slot.Path==path, foreground=slot!=null&&slot.Window==Composer.GetForegroundWindow(),
                    stats=slot==null||slot.Stats==null?null:slot.Stats.Report() }));
                Thread.Sleep(200);
                timer.Restart();
                slot=comp.Poll(Composer.AnyWindow());
            }
        }
    }
}
