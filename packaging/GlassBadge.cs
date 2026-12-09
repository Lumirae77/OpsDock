using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
public static class OpsDockGlassBadge {
 static GraphicsPath Round(float x,float y,float w,float h,float r) {
  float d=r*2; var p=new GraphicsPath();
  p.AddArc(x,y,d,d,180,90); p.AddArc(x+w-d,y,d,d,270,90);
  p.AddArc(x+w-d,y+h-d,d,d,0,90); p.AddArc(x,y+h-d,d,d,90,90); p.CloseFigure(); return p;
 }
 static Color C(int a,int r,int g,int b) { return Color.FromArgb(a,r,g,b); }
 static Bitmap DrawIcon(bool rich, int size, bool outline = true) {
  var tile=new Bitmap(size,size,PixelFormat.Format32bppArgb);
  using(var g=Graphics.FromImage(tile)) {
   g.Clear(Color.Transparent);
   if(rich) {
    g.TranslateTransform(size/2f,size/2f); g.ScaleTransform(1.115f,1.115f); g.TranslateTransform(-size/2f,-size/2f);
   }
   OpsDock.Brand.GlassOrbit.Paint(g,size,Color.WhiteSmoke,Color.FromArgb(95,165,227),Color.FromArgb(19,22,27),rich,outline);
  }
  return tile;
 }
 public static void Generate(string root) {
  root = Path.Combine(root, "assets", "brand");
  Directory.CreateDirectory(root);
  int[] dims={16,20,24,32,40,48,64,96,128,256};
  byte[][] frames=new byte[dims.Length][];
  if(!File.Exists(Path.Combine(root,"OpsDock.png")))
   using(var master=DrawIcon(false,256)) master.Save(Path.Combine(root,"OpsDock.png"),ImageFormat.Png);
  var original = Path.Combine(root,"OpsDock.png");
  using(var master=new Bitmap(original)) {
   for(int i=0;i<dims.Length;i++) {
    int size = dims[i];
    if (master.Width == size && master.Height == size) {
     frames[i] = File.ReadAllBytes(original);
     continue;
    }
    using(var bitmap=new Bitmap(size,size,PixelFormat.Format32bppArgb))
    using(var graphics=Graphics.FromImage(bitmap))
    using(var data=new MemoryStream()) {
     graphics.Clear(Color.Transparent);
     graphics.CompositingMode=CompositingMode.SourceCopy;
     graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
     graphics.PixelOffsetMode=PixelOffsetMode.HighQuality;
     graphics.DrawImage(master,new Rectangle(0,0,size,size));
     bitmap.Save(data,ImageFormat.Png);
     frames[i]=data.ToArray();
    }
   }
  }
  WriteIco(Path.Combine(root,"OpsDock.ico"),dims,frames);
 }
 public static void GenerateHero(string root) {
  using(var master=DrawIcon(false,256,false))
   master.Save(Path.Combine(root,"OpsDock.Hero.png"),ImageFormat.Png);
 }
 public static void GenerateTaskbar(string root) {
  int[] dims={16,20,24,28,30,32,36,40,44,48,56,60,64,72,80,96,128,256};
  var frames=new byte[dims.Length][];
  using(var source=new Bitmap(Path.Combine(root,"OpsDock.png"))) {
   if(source.Width!=256 || source.Height!=256)throw new InvalidDataException("Expected 256px original artwork");
   for(int i=0;i<dims.Length;i++) {
    int size=dims[i];
    using(var resized=new Bitmap(size,size,PixelFormat.Format32bppArgb))
    using(var crisp=new Bitmap(size,size,PixelFormat.Format32bppArgb))
    using(var data=new MemoryStream()) {
     using(var g=Graphics.FromImage(resized)) {
      g.CompositingMode=CompositingMode.SourceCopy;
      g.InterpolationMode=InterpolationMode.HighQualityBicubic;
      g.PixelOffsetMode=PixelOffsetMode.HighQuality;
      // Center the existing silhouette and reclaim its transparent margins.
      g.DrawImage(source,new Rectangle(0,0,size,size),new Rectangle(13,9,234,234),GraphicsUnit.Pixel);
     }
     for(int y=0;y<size;y++)for(int x=0;x<size;x++) {
      var c=resized.GetPixel(x,y);
      if(c.A==0)continue;
      double d=0;
      if(c.A>=245 && x>0 && y>0 && x<size-1 && y<size-1) {
       var l=resized.GetPixel(x-1,y);var r=resized.GetPixel(x+1,y);
       var t=resized.GetPixel(x,y-1);var b=resized.GetPixel(x,y+1);
       // Slight luminance-only sharpening of the embossed detail, never a halo on transparency.
       if(l.A>=220 && r.A>=220 && t.A>=220 && b.A>=220)
        d=Math.Max(-12,Math.Min(12,(Luma(c)-(Luma(l)+Luma(r)+Luma(t)+Luma(b))/4)*.50));
      }
      crisp.SetPixel(x,y,C(c.A,Byte(c.R+d),Byte(c.G+d),Byte(c.B+d)));
     }
     crisp.Save(data,ImageFormat.Png);
     frames[i]=data.ToArray();
    }
   }
  }
  WriteIco(Path.Combine(root,"OpsDock.Taskbar.ico"),dims,frames);
  // Retain the exact 32px PNG the Windows shell formerly supplied to NotifyIcon.
  var old=File.ReadAllBytes(Path.Combine(root,"OpsDock.ico"));
  for(int i=0;i<BitConverter.ToUInt16(old,4);i++) {
   int entry=6+i*16;
   if(old[entry]!=32 || old[entry+1]!=32)continue;
   using(var tray=File.Create(Path.Combine(root,"OpsDock.Tray.png")))
    tray.Write(old,BitConverter.ToInt32(old,entry+12),BitConverter.ToInt32(old,entry+8));
   return;
  }
  throw new InvalidDataException("Original artwork has no 32px tray frame");
 }
 static double Luma(Color c) { return .2126*c.R+.7152*c.G+.0722*c.B; }
 static int Byte(double n) { return (int)Math.Max(0,Math.Min(255,Math.Round(n))); }
 static void WriteIco(string path,int[] dims,byte[][] frames) {
  using(var stream=File.Create(path))
  using(var writer=new BinaryWriter(stream)){
    writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)dims.Length);
    int offset=6+16*dims.Length;
    for(int i=0;i<dims.Length;i++){
      byte d=(byte)(dims[i]==256?0:dims[i]);
      writer.Write(d);writer.Write(d);writer.Write((byte)0);writer.Write((byte)0);
      writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(frames[i].Length);writer.Write(offset);
      offset+=frames[i].Length;
    }
    foreach(var item in frames)writer.Write(item);
  }
  using(var verify=new Icon(path,32,32)){
    if(verify.Width!=32 || verify.Height!=32)throw new InvalidDataException("32px frame not present");
  }
 }
}
