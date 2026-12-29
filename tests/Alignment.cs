using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;

namespace TokenMeter
{
    internal static class Alignment
    {
        static Slot Fixture(int height,int logicalWidth)
        {
            float s=height/28f;
            var r=new Reading{StreamSpeed=50,Speed=41.1,StreamSeconds=10,StreamTokens=501,StreamParts=1,
                FirstOutputSeconds=1.8, Measured=DateTime.UtcNow,TurnOutput=1234};
            r.Window.Limit=1000;
            r.Window.Add(100,99,320,20,420);
            return new Slot{Bounds=new Rectangle(0,0,(int)Math.Ceiling(logicalWidth*s),height),Stats=r,Scale=s};
        }

        // Logical x-ranges of independent ink groups in the user's 42%, 99%, 0, 50.0 example.
        static void CheckRow(Bitmap row,float s)
        {
            int[,] ranges={{28,40},{44,69},{76,81},{87,112},{115,139},{148,154},{158,192},{204,208},{215,223},{224,248}};
            var bottoms=new int[ranges.GetLength(0)];
            var centers=new double[bottoms.Length];
            for (int i=0;i<bottoms.Length;i++)
            {
                int top=row.Height,bottom=-1;
                for (int x=(int)Math.Round(ranges[i,0]*s);x<(int)Math.Round(ranges[i,1]*s);x++)
                for (int y=0;y<row.Height;y++)
                {
                    if (row.GetPixel(x,y).A<75) continue;
                    top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                }
                if (bottom<top) throw new Exception("Missing ink group "+i);
                bottoms[i]=bottom;
                centers[i]=(top+bottom)*.5;
            }
            int[] digits={bottoms[1],bottoms[4],bottoms[5],bottoms[9]};
            Console.WriteLine("scale {0:P0}   digit bottoms {1}   group centers {2}",s,String.Join(",",digits),String.Join(",",centers));
            if (digits.Max()-digits.Min()>1 || centers.Max()-centers.Min()>1)
                throw new Exception("Footer baselines or centers differ by more than one pixel");
        }
        public static void Run(string folder)
        {
            System.IO.Directory.CreateDirectory(folder);
            foreach (int height in new[]{28,35,42,49,56,63,70,84})
            {
                var slot=Fixture(height,330);
                using(var row=Artwork.Draw(slot,false,false,false))
                {
                    CheckRow(row,slot.Scale);
                    row.Save(folder+"/row-"+height+".png",ImageFormat.Png);
                    if (height==70)
                    using (var bg=new Bitmap(row.Width,row.Height))
                    using (var g=Graphics.FromImage(bg))
                    {
                        g.Clear(Color.White);g.DrawImageUnscaled(row,0,0);
                        bg.Save(folder+"/sample.png",ImageFormat.Png);
                    }
                }
                foreach(int width in new[]{72,98,157,202,282})
                foreach(bool dark in new[]{false,true})
                foreach(bool average in new[]{false,true})
                {
                    var variant=Fixture(height,width);
                    variant.Stats.Window.TotalInput=10000;
                    variant.Stats.Window.Cached=9960;
                    if (average) variant.Stats.StreamSpeed=null;
                    using(var row=Artwork.Draw(variant,dark,false,false))
                    using(var hovered=Artwork.Draw(variant,dark,false,true))
                    {
                        if(row.Width>variant.Bounds.Width)throw new Exception("Beyond reserved space");
                        if (width>=202)
                            for(int y=0;y<height;y++)
                                if(row.GetPixel(0,y).A>64)throw new Exception("Clipped summary icon");
                        if(height==70&&dark==false) row.Save(folder+"/"+(average?"avg":"rate")+width+".png",ImageFormat.Png);
                    }
                }
            }
            Console.WriteLine("PASS 8 scales, 5 widths, light/dark, stream/average, normal/hover");
        }
    }
}
