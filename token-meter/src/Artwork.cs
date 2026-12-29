using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace TokenMeter
{
    internal static class Artwork
    {
        static readonly CultureInfo Culture=CultureInfo.InvariantCulture;
        const string Ui="Segoe UI";
        const string Cn="Microsoft YaHei UI";
        static string Compact(long n)
        {
            if (n<1000) return n.ToString(Culture);
            double div=n<999950 ? 1000.0 : 1000000.0;
            return (n/div).ToString("0.#",Culture)+(div==1000?"k":"M");
        }
        static string Number(long? n) { return n.HasValue?n.Value.ToString("N0",Culture):"—"; }
        internal static string Rate(Reading r)
        {
            if (r==null || (!r.StreamSpeed.HasValue && !r.Speed.HasValue)) return "—";
            double value=(r.StreamSpeed??r.Speed).Value;
            return (r.StreamSpeed.HasValue?"≈":"均") + value.ToString(value>=100?"0":"0.0",Culture);
        }
        static void Text(Graphics g,string value,string family,float size,Color color,float x,float center,bool right=false)
        {
            using (var font=new Font(family,size,FontStyle.Regular,GraphicsUnit.Pixel))
            using (var b=new SolidBrush(color))
            using (var fmt=new StringFormat(StringFormat.GenericTypographic))
            {
                fmt.Alignment=right ? StringAlignment.Far : StringAlignment.Near;
                fmt.LineAlignment=StringAlignment.Center; fmt.FormatFlags|=StringFormatFlags.NoWrap;
                g.DrawString(value,font,b,new PointF(x,center),fmt);
            }
        }
        static void Line(Graphics g,Color color,float w,params PointF[] points)
        {
            using (var p=new Pen(color,w) { StartCap=LineCap.Round, EndCap=LineCap.Round, LineJoin=LineJoin.Round })
                g.DrawLines(p,points);
        }
        static void Trend(Graphics g,Reading r,float x,float y,Color c)
        {
            if (r==null || !r.StreamSpeed.HasValue || r.History.Count<2)
            {
                using(var pen=new Pen(c,1.25f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                {
                    g.DrawArc(pen,x+3,y-6,13,13,150,240);
                    g.DrawLine(pen,x+9.5f,y+1,x+13,y-2.5f);
                }
                return;
            }
            var values=r.History; double lo=values.Min(),hi=values.Max();
            var range=Math.Max(5,hi-lo);
            var pts=values.Select((v,i)=>new PointF(x+i*21f/(values.Count-1),
                y+(float)(((lo+hi)*0.5-v)*9/range))).ToArray();
            Line(g,c,1.25f,pts);
            using (var b=new SolidBrush(c)) g.FillEllipse(b,x+19.55f,pts[pts.Length-1].Y-1.45f,2.9f,2.9f);
        }
        static GraphicsPath Rounded(float x,float y,float w,float h,float rad)
        {
            var path=new GraphicsPath();
            path.AddArc(x,y,2*rad,2*rad,180,90); path.AddArc(x+w-2*rad,y,2*rad,2*rad,270,90);
            path.AddArc(x+w-2*rad,y+h-2*rad,2*rad,2*rad,0,90); path.AddArc(x,y+h-2*rad,2*rad,2*rad,90,90);
            path.CloseFigure(); return path;
        }
        static string Percent(double? value,bool cache=false)
        {
            if (!value.HasValue) return "—";
            var v=value.Value;
            if (cache && v>=99.5 && v<100) return Math.Min(v,99.9).ToString("0.0",Culture)+"%";
            return Math.Round(v,MidpointRounding.AwayFromZero).ToString(Culture)+"%";
        }
        static string K(long? n)
        {
            if (!n.HasValue) return "—";
            if (n<1000) return Number(n);
            double d=n<999950?1000.0:1000000.0;
            return (n.Value/d).ToString(n/d<100?"0.#":"0",Culture)+(d==1000?"K":"M");
        }
        static string Latency(Reading v)
        {
            if (v.Ttft.Count==0) return "—";
            string min=(v.Ttft.Min()/1000.0).ToString("0.0",Culture);
            string max=(v.Ttft.Max()/1000.0).ToString("0.0",Culture);
            return (min==max?min:min+"–"+max)+" s";
        }
        static void Segment(Graphics g,Color color,float x,float y,float w,float h)
        {
            if (w<.4f) return;
            using (var b=new SolidBrush(color))
            using (var path=Rounded(x,y,w,h,Math.Min(w,h)/2f))
                g.FillPath(b,path);
        }
        static void Breakdown(Graphics g,WindowStats a,float x,float y,float w,Color main,Color secondary,bool dark)
        {
            var colors=new[]{Color.FromArgb(213,153,12),Color.FromArgb(61,138,246),
                Color.FromArgb(6,172,130),Color.FromArgb(233,108,37)};
            string[] labels={"首轮","读取","思考","写入"};
            long?[] values={a.First,a.Read,a.Reasoning,a.Written};
            Segment(g,dark?Color.FromArgb(67,68,72):Color.FromArgb(229,230,233),x,y,w,5);
            if (a.Read.HasValue && a.Limit>0)
            {
                float p=x;
                for (int i=0;i<4;i++)
                {
                    float n=Math.Min(x+w-p,w*values[i].Value/a.Limit.Value);
                    Segment(g,colors[i],p,y,Math.Max(.5f,n-1.5f),5);
                    p+=n;
                }
            }
            else if (a.Used>0 && a.Limit>0)
                Segment(g,secondary,x,y,Math.Min(w,w*a.Used.Value/a.Limit.Value),5);
            for (int i=0;i<4;i++)
            {
                float l=x+i*(w+7)/4;
                Segment(g,colors[i],l,y+17,2.5f,32);
                Text(g,labels[i],Cn,11.5f,secondary,l+8,y+23);
                Text(g,a.Read.HasValue?K(values[i]):"—",Ui,13,main,l+8,y+42);
            }
        }
        static bool HasData(Slot slot)
        {
            return slot.Stats!=null && (slot.Stats.Window.Used.HasValue || slot.Stats.Measured.HasValue);
        }
        static void Details(Graphics g,Slot slot,float x,float y,float w,float h,bool dark,Color text,Color secondary)
        {
            var v=slot.Stats;
            var bg=dark?Color.FromArgb(30,30,33):Color.White;
            for (int i=5;i>=1;i--)
                using (var shade=new SolidBrush(Color.FromArgb(6,0,0,0)))
                using (var blur=Rounded(x-i*.7f,y-i*.45f+1,w+i*1.4f,h+i*1.15f,12+i*.6f))
                    g.FillPath(shade,blur);
            using (var fill=new SolidBrush(bg))
            using (var border=new Pen(dark?Color.FromArgb(65,65,67):Color.FromArgb(222,223,226),.75f))
            using (var box=Rounded(x,y,w,h,12))
            { g.FillPath(fill,box); g.DrawPath(border,box); }
            float l=x+14,rr=x+w-14;
            if (!HasData(slot))
            {
                Text(g,"Token Meter",Ui,13,text,l,y+19);
                Text(g,v!=null ? "等待本轮第一条用量记录" : slot.Title==null ? "发出消息后开始统计" : "无法唯一匹配当前会话",
                    Cn,12,secondary,l,y+42);
                return;
            }
            var a=v.Window;
            string cache="缓存 "+Percent(a.CachePercent,true);
            if (a.Calls>0 && a.Misses.HasValue) cache+="  ("+a.Misses+" 未命中)";
            Text(g,cache,Cn,12.5f,text,l,y+20);
            Text(g,a.Calls+" 次响应",Cn,11,secondary,rr,y+20,true);
            foreach (int dy in new[]{38,140,245})
                Line(g,Color.FromArgb(56,secondary),.75f,new PointF(l,y+dy),new PointF(rr,y+dy));
            Text(g,Percent(a.Percent)+" 已用",Cn,13.5f,text,l,y+57);
            Text(g,K(a.Used)+" / "+K(a.Limit),Ui,13.5f,secondary,rr,y+57,true);
            Breakdown(g,a,l,y+73,rr-l,text,secondary,dark);
            bool stream=v.StreamSpeed.HasValue;
            string streamInfo=stream ? Number(v.StreamTokens-v.StreamParts)+" / "+v.StreamSeconds.Value.ToString("0.00",Culture)+" s" :
                v.StreamState=="short_sample"?"样本过短":v.StreamState=="pending_timing"?"匹配计时中":
                v.Measured.HasValue?"缺少计时记录":"等待输出";
            Text(g,"流式速度",Cn,12,text,l,y+158);
            Text(g,streamInfo,stream?Ui:Cn,10.5f,secondary,l+60,y+158);
            Text(g,stream?"≈ "+v.StreamSpeed.Value.ToString("0.0",Culture)+" tok/s":"—",
                "Segoe UI Semibold",13.5f,text,rr,y+158,true);
            Text(g,"有效速度",Cn,12,text,l,y+182);
            Text(g,v.Seconds>0?Number(v.LastOutput)+" / "+v.Seconds.ToString("0.00",Culture)+" s":"",Ui,10.5f,secondary,l+60,y+182);
            Text(g,v.Speed.HasValue?v.Speed.Value.ToString("0.0",Culture)+" tok/s":"—",Ui,13,text,rr,y+182,true);
            Text(g,"本次 TTFT",Cn,12,text,l,y+206);
            Text(g,v.FirstOutputSeconds.HasValue ? "≈ "+v.FirstOutputSeconds.Value.ToString("0.00",Culture)+" s":"—",
                Ui,13,text,rr,y+206,true);
            Text(g,v.Ttft.Count>0?"最近 "+v.Ttft.Count+" 轮 TTFT":"已完成轮次 TTFT",Cn,11,secondary,l,y+228);
            Text(g,Latency(v),Ui,12,secondary,rr,y+228,true);
            Text(g,"本轮输入  "+K(v.TurnInput),Cn,11.5f,secondary,l,y+262);
            Text(g,"本轮输出  "+K(v.TurnOutput),Cn,11.5f,secondary,rr,y+262,true);
            Text(g,"其中缓存  "+K(v.Cached),Cn,11.5f,secondary,l,y+281);
            Text(g,"其中推理  "+K(v.Reasoning),Cn,11.5f,secondary,rr,y+281,true);
            string time=v.Measured.HasValue ? v.Measured.Value.ToLocalTime().ToString("HH:mm:ss") : "等待更新";
            Text(g,"上下文构成估算",Cn,10.5f,secondary,l,y+305);
            Text(g,(v.Done ? "已结束  ":"采样  ")+time,Cn,10.5f,secondary,rr,y+305,true);
        }
        internal static int Width(Slot slot,bool small)
        {
            float room=slot.Bounds.Width/slot.Scale;
            bool count=!small && slot.Stats!=null && slot.Stats.TurnOutput.HasValue;
            int logical=!small && HasData(slot) && room>=202 ? (room>=282?282:202)
                : count && room>=157 ? 157 : room>=98 ? 98 : 72;
            return (int)Math.Floor(logical*slot.Scale);
        }
        // Align the visible numerals instead of the line boxes. Using a fixed reference
        // glyph also prevents a vertical jump when the number of digits or decimals changes.
        const float RowSize=12.8f;
        const string Strong="Segoe UI Semibold";
        static float Label(Graphics g,string str,string family,float size,Color c,float right,float y,string reference="0")
        {
            using (var font=new Font(family,size,FontStyle.Regular,GraphicsUnit.Pixel))
            using (var fmt=new StringFormat(StringFormat.GenericTypographic))
            using (var brush=new SolidBrush(c))
            using (var shape=new GraphicsPath())
            using (var face=font.FontFamily)
            {
                fmt.Alignment=StringAlignment.Far;
                fmt.LineAlignment=StringAlignment.Center;
                fmt.FormatFlags|=StringFormatFlags.NoWrap;
                shape.AddString(reference,face,(int)font.Style,size,PointF.Empty,fmt);
                var ink=shape.GetBounds();
                shape.Reset();
                shape.AddString(str,face,(int)font.Style,size,new PointF(right,y-(ink.Top+ink.Bottom)/2f),fmt);
                g.FillPath(brush,shape);
                return right-g.MeasureString(str,font,Int32.MaxValue,fmt).Width;
            }
        }
        static float RateLabel(Graphics g,Reading v,Color c,float right,float y,float size,bool unit)
        {
            string rate=Rate(v);
            string prefix=rate.Substring(0,1);
            if (rate.Length>1) right=Label(g,rate.Substring(1)+(unit?" tok/s":""),Strong,size,c,right,y);
            else if (unit) right=Label(g," tok/s",Strong,size,c,right,y);
            return Label(g,prefix,prefix=="均"?Cn:Strong,size,c,right,y,prefix);
        }
        static void Summary(Graphics g,Reading v,float right,float y,Color muted,Color soft,bool full)
        {
            var a=v.Window;
            float gap=full ? 18f : 13f;
            float end=RateLabel(g,v,muted,right,y,RowSize,true);
            using (var dot=new SolidBrush(soft))
            {
                g.FillEllipse(dot,end-gap*.5f-1.15f,y-1.15f,2.3f,2.3f);
                end-=gap;
                if (full && a.Calls>0 && a.Misses.HasValue)
                {
                    end=Label(g,")",Ui,RowSize,soft,end,y,")");
                    end=Label(g,"未命中",Cn,11.7f,soft,end,y,"未命中");
                    end=Label(g,a.Misses.Value.ToString(Culture),Ui,RowSize,soft,end-3,y);
                    end=Label(g,"(",Ui,RowSize,soft,end,y,"(")-5;
                }
                end=Label(g,Percent(a.CachePercent,true),Ui,RowSize,muted,end,y);
                end=Label(g,"缓存",Cn,12.2f,muted,end-3,y,"缓存");
                g.FillEllipse(dot,end-gap*.5f-1.15f,y-1.15f,2.3f,2.3f);
                end=Label(g,Percent(a.Percent),Ui,RowSize,muted,end-gap,y);
            }
            float x=end-16;
            if (x<1) return;
            using (var p=new Pen(soft,1.05f) {StartCap=LineCap.Round,EndCap=LineCap.Round})
            {
                g.DrawEllipse(p,x,y-5.7f,10,3.7f);
                g.DrawLine(p,x,y-3.8f,x,y+3.7f); g.DrawLine(p,x+10,y-3.8f,x+10,y+3.7f);
                g.DrawArc(p,x,y-1.9f,10,3.8f,0,180);
                g.DrawArc(p,x,y+1.9f,10,3.8f,0,180);
            }
        }
        internal static Rectangle Hit(Slot slot,bool small)
        {
            var b=slot.Bounds; int w=Width(slot,small);
            return new Rectangle(b.Right-w,b.Top,w,b.Height);
        }
        internal static Bitmap Draw(Slot slot,bool dark,bool small,bool hover)
        {
            var v=slot.Stats;
            float s=slot.Scale;
            float panelH=HasData(slot)?322:60;
            int width=Width(slot,small);
            var bmp=new Bitmap(hover?(int)Math.Ceiling(292*s):width,
                slot.Bounds.Height+(hover?(int)Math.Ceiling((panelH+15)*s):0),PixelFormat.Format32bppPArgb);
            using (var g=Graphics.FromImage(bmp))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias; g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(s,s);
                var main=dark?Color.FromArgb(232,232,232):Color.FromArgb(44,45,48);
                var muted=dark?Color.FromArgb(174,175,178):Color.FromArgb(106,108,112);
                var soft=dark?Color.FromArgb(154,156,159):Color.FromArgb(125,127,131);
                if (hover) Details(g,slot,5,5,282,panelH,dark,main,muted);
                float y=(bmp.Height-slot.Bounds.Height/2f)/s;
                float right=bmp.Width/s-1;
                if (width/s>=200)
                {
                    Summary(g,v,right,y,muted,soft,width/s>=280);
                    return bmp;
                }
                if (width/s>=150)
                {
                    string count=Compact(v.TurnOutput.Value);
                    Label(g,count,Ui,RowSize,muted,right,y);
                    float x=right-(count.Length>5 ? 44 : 38);
                    Line(g,soft,1.15f,new PointF(x,y+4.4f),new PointF(x,y-4.5f));
                    Line(g,soft,1.15f,new PointF(x-3.1f,y-1.4f),new PointF(x,y-4.5f),new PointF(x+3.1f,y-1.4f));
                    using (var dot=new SolidBrush(soft)) g.FillEllipse(dot,x-14,y-1,2,2);
                    right=x-22;
                }
                string rate=Rate(v);
                RateLabel(g,v,muted,right-32,y,width/s<80 && rate.Length>=5?11.2f:RowSize,false);
                Label(g,"tok/s",Ui,12,muted,right,y);
                if (width/s>=97) Trend(g,v,right-(rate.Length>4?95:90),y,soft);
            }
            return bmp;
        }

        internal static Icon TrayIcon()
        {
            using (var b=new Bitmap(48,48))
            using (var g=Graphics.FromImage(b))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.DimGray,1,1,46,46);
                using (var p=new Pen(Color.White,3.5f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                { g.DrawArc(p,9,10,30,30,152,236); g.DrawLine(p,24,26,33,17); }
                g.FillEllipse(Brushes.White,21,23,6,6);
                IntPtr handle=b.GetHicon();
                try { using (var icon=Icon.FromHandle(handle)) return (Icon)icon.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    }
}
