using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

// Oblique terrain export. Each mesh vertex has an observed geographic position
// and sampled elevation. The flat map, including the railway overlays, is its texture.
internal static class RailPerspective
{
    private const int Columns = 445, Rows = 265;
    private static readonly Lazy<short[]> heights = new Lazy<short[]>(Load);
    private static short[] Load()
    {
        var values = new short[Rows * Columns];
        using (var stream = typeof(RailPerspective).Assembly.GetManifestResourceStream("china-elevation.bin"))
        using (var reader = new BinaryReader(stream))
            for (int i = 0; i < values.Length; i++) values[i] = reader.ReadInt16();
        return values;
    }

    private static double Height(PointF geo)
    {
        double x = (geo.X - 68) * 6, y = (geo.Y - 14) * 6;
        if (x < 0 || y < 0 || x >= Columns-1 || y >= Rows-1) return 0;
        int i = (int)y * Columns + (int)x;
        double a = x - (int)x, b = y - (int)y;
        var z = heights.Value;
        return (1-b) * ((1-a)*z[i]+a*z[i+1]) + b*((1-a)*z[i+Columns]+a*z[i+Columns+1]);
    }

    private struct Vertex
    {
        internal double X,Y,U,V;
        internal PointF Point { get { return new PointF((float)X,(float)Y); } }
    }

    private static void Triangle(Vertex a,Vertex b,Vertex c,byte[] source,byte[] dest,int stride,int width,int height)
    {
        double det=(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
        if(Math.Abs(det)<.001) return;
        int l=Math.Max(0,(int)Math.Floor(Math.Min(a.X, Math.Min(b.X,c.X))));
        int r=Math.Min(width-1,(int)Math.Ceiling(Math.Max(a.X,Math.Max(b.X,c.X))));
        int top=Math.Max(0,(int)Math.Floor(Math.Min(a.Y,Math.Min(b.Y,c.Y))));
        int bottom=Math.Min(height-1,(int)Math.Ceiling(Math.Max(a.Y,Math.Max(b.Y,c.Y))));
        for(int y=top;y<=bottom;y++)
        for(int x=l;x<=r;x++)
        {
            double dx=x+.5-a.X, dy=y+.5-a.Y;
            double s=(dx*(c.Y-a.Y)-dy*(c.X-a.X))/det, t=((b.X-a.X)*dy-(b.Y-a.Y)*dx)/det;
            if(s<-.00001 || t<-.00001 || s+t>1.00001)continue;
            double u=a.U+s*(b.U-a.U)+t*(c.U-a.U), v=a.V+s*(b.V-a.V)+t*(c.V-a.V);
            int sx=(int)u, sy=(int)v, pos=sy*stride+sx*3, to=y*stride+x*3;
            int fx=(int)((u-sx)*256), fy=(int)((v-sy)*256);
            for(int k=0;k<3;k++,pos++)
            {
                int upper=source[pos]*(256-fx)+source[pos+3]*fx;
                int lower=source[pos+stride]*(256-fx)+source[pos+stride+3]*fx;
                dest[to+k]=(byte)((upper*(256-fy)+lower*fy+32768)>>16);
            }
        }
    }

    internal static void SavePng(ReachabilityDrawing drawing,string path)
    {
        var size=drawing.ExportSize;
        if((long)size.Width*size.Height>12000000) throw new InvalidOperationException("站点索引较长，请用 SVG 保存完整地图。");
        float factor=(long)size.Width*size.Height<4800000 ? 1.5f : 1f;
        int width=(int)Math.Ceiling(size.Width*factor), height=(int)Math.Ceiling(size.Height*factor);
        var map=drawing.MapArea;
        int left=(int)(map.Left*factor), top=(int)(map.Top*factor), w=(int)(map.Width*factor), h=(int)(map.Height*factor);
        using(var image=new Bitmap(width,height,PixelFormat.Format24bppRgb))
        {
            using(var g=Graphics.FromImage(image))
            {
                g.ScaleTransform(factor,factor);
                drawing.DrawExport(g,true);
            }
            var bits=image.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadWrite,PixelFormat.Format24bppRgb);
            var lip = new System.Collections.Generic.List<PointF>();
            try
            {
                int stride=bits.Stride;
                var src=new byte[stride*height]; Marshal.Copy(bits.Scan0,src,0,src.Length);
                var dst=(byte[])src.Clone();
                for(int y=top;y<top+h;y++)
                for(int i=y*stride+left*3,end=i+w*3;i<end;i+=3)
                { dst[i]=242; dst[i+1]=249; dst[i+2]=250; }

                PointF p=drawing.GeoAt(map.Left,map.Top+map.Height/2), q=drawing.GeoAt(map.Right,map.Top+map.Height/2);
                double metresPerPixel=111320*Math.Cos(p.Y*Math.PI/180)*Math.Abs(q.X-p.X)/w;
                double lift=Math.Min(h*.11/6200,9/Math.Max(1,metresPerPixel));
                int cols=(w+15)/16, rows=(h+15)/16;
                Vertex[] previous=null;
                for(int row=0;row<=rows;row++)
                {
                    double v=(double)row/rows;
                    var current=new Vertex[cols+1];
                    for(int col=0;col<=cols;col++)
                    {
                        double u=(double)col/cols;
                        var geo=drawing.GeoAt(map.Left+map.Width*u,map.Top+map.Height*v);
                        current[col]=new Vertex { U=left+(w-1)*u,V=top+(h-1)*v,
                            X=left+w*(.02+.11*(1-v)+u*(.84+.12*v)),
                            Y=top+h*(.12+.78*v)-lift*Height(geo) };
                    }
                    if(previous!=null)
                        for(int col=0;col<cols;col++)
                        {
                            Triangle(previous[col],previous[col+1],current[col+1],src,dst,stride,width,height);
                            Triangle(previous[col],current[col+1],current[col],src,dst,stride,width,height);
                        }
                    previous=current;
                }
                foreach(var vertex in previous) lip.Add(vertex.Point);
                float baseY=top+(float)(h*.916);
                lip.Add(new PointF(lip[lip.Count-1].X,baseY)); lip.Add(new PointF(lip[0].X,baseY));
                Marshal.Copy(dst,0,bits.Scan0,dst.Length);
            }
            finally { image.UnlockBits(bits); }
            using(var g=Graphics.FromImage(image))
            using(var rim=new SolidBrush(Color.FromArgb(176,185,170)))
            {
                g.FillPolygon(rim,lip.ToArray());
            }
            string dest=Path.GetFullPath(path);
            string pending=Path.Combine(Path.GetDirectoryName(dest),Path.GetRandomFileName());
            try
            {
                using(var stream=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    image.Save(stream,ImageFormat.Png);
                if(File.Exists(dest)) File.Replace(pending,dest,null); else File.Move(pending,dest);
            }
            finally { if(File.Exists(pending))File.Delete(pending); }
        }
    }
}
