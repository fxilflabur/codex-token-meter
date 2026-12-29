using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;

namespace TokenMeter
{
    static class Transitions
    {
        static readonly IntPtr Host=new IntPtr(10);
        static readonly Rectangle Screen=new Rectangle(0,0,3840,2040);
        static Slot Layout(string title)
        {
            var slot=new Slot {Window=Host,Title=title,Bounds=new Rectangle(1623,1910,979,70),Scale=2.5f};
            return slot;
        }
        static Slot Result(string title)
        {
            var slot=Layout(title);
            slot.Stats=new Reading {Speed=41.2,Measured=DateTime.UtcNow,TurnOutput=1111};
            slot.Stats.Window.Limit=80000; slot.Stats.Window.Add(10000,4000,1000,100,11000);
            return slot;
        }
        static void Check(bool ok,string name)
        {
            if(!ok) throw new InvalidOperationException(name);
        }
        static Rectangle Parse(string s)
        {
            var d=Regex.Matches(s,@"-?\d+");
            return new Rectangle(int.Parse(d[0].Value),int.Parse(d[1].Value),int.Parse(d[2].Value),int.Parse(d[3].Value));
        }
        static void Candidate(Slot slot,Rectangle popup)
        {
            var ime=new IntPtr(42);
            foreach (bool small in new[]{false,true})
            {
                var original=Artwork.Hit(slot,small);
                Check(Overlay.ClearAt(Host,original,p=>popup.Contains(p)?ime:Host,
                    w=>w==ime && Overlay.IsCandidateClass("SoPY_Comp")),"IME must not hide the meter");
                Check(Artwork.Hit(slot,small)==original && original.Right==slot.Bounds.Right,"stable anchor");
                Check(original.Width==(small?245:705),"stable width");
            }
        }
        public static void Run()
        {
            var m=new MeterView();
            m.Layout(Host,Screen,Layout("A"),"located",0);
            Check(m.Current.Loading && m.Current.Stats==null,"neutral initial");
            long a=m.Generation;
            Check(m.Apply(a,Result("A")) && !m.Current.Loading,"A loaded");
            m.Layout(Host,Screen,null,"unavailable_ElementNotAvailableException",220);
            Check(m.Current!=null && m.Bridging && m.Current.Loading && m.Current.Stats==null &&
                  m.Current.Path==null && m.Current.Title==null,"neutral during remount");
            using (var bmp=Artwork.Draw(m.Current,false,false,false))
                Check(bmp.Width==245,"placeholder width");
            Check(!m.Apply(a,Result("A")),"reject stale while waiting");
            m.Layout(Host,Screen,Layout("B"),"located",435);
            long b=m.Generation;
            Check(!m.Apply(a,Result("A")) && m.Current.Stats==null,"reject A in B");
            m.Layout(Host,Screen,Layout("A"),"located",600);
            Check(!m.Apply(b,Result("B")) && !m.Apply(a,Result("A")),"reject stale A-B-A results");
            Check(m.Apply(m.Generation,Result("A")),"fresh A");
            m.Layout(Host,Screen,Layout("B"),"located",850);
            for (int t=900;t<5000;t+=200) m.Layout(Host,Screen,Layout("B"),"located",t);
            Check(m.Current.Loading && m.Current.Stats==null,"keeps placeholder during slow reads");
            Check(m.Apply(m.Generation,Result("B")),"B loads");
            m.Layout(Host,Screen,null,"menu_open",5050);
            Check(m.Current==null,"hidden on menu");
            m.Layout(Host,Screen,Layout("B"),"located",5100);
            m.Layout(new IntPtr(42),Screen,null,"no_foreground_codex",5300);
            Check(m.Current==null,"hidden in other app");
            m.Layout(Host,Screen,Layout("B"),"located",5400);
            m.Layout(Host,Screen,null,"no_composer",5600);
            m.Layout(Host,Screen,null,"no_composer",7500);
            Check(m.Current==null,"expire removed composer");
            var tabs=new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<Rectangle,string>>();
            tabs.Add(new System.Collections.Generic.KeyValuePair<Rectangle,string>(new Rectangle(2382,205,1458,1835),"tab-A"));
            Check(Composer.PanelFor(new Rectangle(727,1755,1613,245),tabs)==null,"main composer in split window");
            Check(Composer.PanelFor(new Rectangle(2422,1755,1378,245),tabs)=="tab-A","side composer");
            var parent=Layout("Shared");
            var left=new MeterView();var right=new MeterView();
            var panelA=Layout("Shared");panelA.PanelId="tab-A";
            var panelB=Layout("Shared");panelB.PanelId="tab-B";
            left.Layout(Host,Screen,parent,"located",0);
            right.Layout(Host,Screen,panelA,"located",0);
            long old=right.Generation;
            Check(!right.Apply(old,Result("Shared")) && !left.Apply(left.Generation,panelA),"no cross-pane samples");
            Check(left.Apply(left.Generation,Result("Shared")),"main independent");
            right.Layout(Host,Screen,panelB,"located",100);
            Check(!right.Apply(old,panelA) && !right.Apply(right.Generation,panelA),"discard stale side results");
            right.Layout(Host,Screen,null,"no_side",200);
            Check(right.Current==null && left.Current.Stats.Speed==41.2,"closing side leaves main intact");
            Console.WriteLine("PASS main + side geometry, independent samples, tab switching and closing");
            var slot=Result("B");
            Check(Artwork.Rate(slot.Stats)=="均41.2","distinct effective fallback");
            slot.Stats.StreamSpeed=57.4;
            Check(Artwork.Rate(slot.Stats)=="≈57.4","stream estimate has priority");
            Check(Artwork.Rate(null)=="—","no stale number");
            Candidate(slot,new Rectangle(1368,1833,855,156));
            Candidate(slot,new Rectangle(2166,1832,819,156));
            Candidate(slot,new Rectangle(2583,1832,866,156));
            Candidate(slot,new Rectangle(1550,1832,1190,156));
            Check(!Overlay.ClearAt(Host,slot.Bounds,p=>new IntPtr(42),w=>Overlay.IsCandidateClass("Chrome_WidgetWin_1")),"unrelated popup");
            Check(!Overlay.ClearAt(Host,slot.Bounds,p=>IntPtr.Zero,w=>true),"no hit");
            Check(!Overlay.ClearAt(Host,slot.Bounds,p=>p.X<2100?new IntPtr(42):new IntPtr(43),w=>w==new IntPtr(42)),"IME and second popup");
            Console.WriteLine("PASS start, remount, fast A-B-A, slow data, menu, foreign window, expiry, fixed left/right/full IME, separate occlusion");
            int samples=0;
            foreach (string line in File.ReadLines("tests/ime-cases.txt"))
            {
                foreach(Match match in Regex.Matches(line,@"SoPY_Comp:(\{[^}]+\})"))
                {
                    Candidate(Result("live"),Parse(match.Groups[1].Value)); samples++;
                }
            }
            Check(samples>=24,"missing recorded IME test cases");
            Console.WriteLine("PASS captured Sogou popup samples: "+samples);
        }
    }
}
