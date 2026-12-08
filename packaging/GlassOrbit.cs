using System.Drawing;
using System.Drawing.Drawing2D;

namespace OpsDock.Brand
{
 public static class GlassOrbit
 {
  public static void Paint(Graphics g, int size, Color ink, Color accent, Color background, bool rich = false, bool outline = true)
  {
   var saved = g.Save();
   try {
    g.SmoothingMode=SmoothingMode.AntiAlias; g.PixelOffsetMode=PixelOffsetMode.HighQuality;
    g.ScaleTransform(size/256f,size/256f);
    bool light=background.GetBrightness()>.53f;
    using(var upper=new GraphicsPath())
    using(var lower=new GraphicsPath()){
     upper.AddBezier(44,139,19,96,57,38,107,30);
     upper.AddBezier(107,30,162,20,212,59,214,106);
     upper.AddBezier(214,106,217,129,206,149,190,159);
     lower.AddBezier(62,95,34,120,40,169,73,199);
     lower.AddBezier(73,199,112,233,171,229,205,186);
     lower.AddBezier(205,186,219,168,225,146,224,132);
     if (rich) {
      DrawPrism(g,upper,accent,light,132f);
      DrawPrism(g,lower,Mix(accent,light ? Color.FromArgb(63,101,135) : Color.FromArgb(123,181,212),.31),light,306f);
      return;
     }
     var outer=light ? Color.FromArgb(188,63,69,75) : Color.FromArgb(202,23,29,39);
     var bright=light ? Color.FromArgb(247,249,250,250) : Color.FromArgb(255,235,243,250);
     var middle=light ? Color.FromArgb(255,116,124,132) : Color.FromArgb(255,102,122,142);
     var tone=Mix(middle,accent,.26);
     DrawRibbon(g,upper,outer,bright,tone,120f,outline);
     DrawRibbon(g,lower,outer,Mix(middle,accent,.49),bright,32f,outline);
     using (var lip=new Pen(Color.FromArgb(150,ink),2.2f)){
      lip.StartCap=lip.EndCap=LineCap.Round;
      g.DrawBezier(lip,56,95,71,65,112,43,142,50);
      g.DrawBezier(lip,105,205,133,217,163,202,176,194);
     }
    }
   } finally {g.Restore(saved);}
  }
  static void DrawPrism(Graphics g, GraphicsPath path, Color accent, bool light, float angle)
  {
   var pearl = Mix(Color.FromArgb(248,251,255),accent,light ? .26 : .16);
   var jewel = Mix(accent,light ? Color.FromArgb(42,57,79) : Color.FromArgb(197,218,249),light ? .28 : .13);
   var pool = Mix(accent,light ? Color.FromArgb(34,48,70) : Color.FromArgb(34,50,73), light ? .61 : .37);
   var outline = Mix(accent,light ? Color.FromArgb(51,57,69) : Color.FromArgb(19,24,34),light ? .72 : .70);
   var softerRim = Color.FromArgb(light ? 101 : 91, outline);
   var denseRim = Color.FromArgb(light ? 210 : 226, outline);
   var neutralEnd = light ? Color.FromArgb(217,222,228) : Color.FromArgb(223,230,238);
   var neutralFace = light ? Color.FromArgb(239,241,239) : Color.FromArgb(241,244,246);
   var silver = Color.FromArgb(250,250,245);
   using(var soft = new Pen(softerRim,35f))
   using(var rim = new Pen(denseRim,31.2f))
   using(var stripe = new LinearGradientBrush(new Rectangle(0,0,256,256),pool,pearl,angle)) {
    stripe.InterpolationColors = new ColorBlend {
     Positions = new [] { 0f, .32f, .42f, .49f, .56f, .65f, .79f, 1f },
     Colors = new [] { neutralEnd, neutralFace, jewel, pearl, jewel, neutralFace, silver, neutralEnd }
    };
    using(var body = new Pen(stripe,26.8f)) {
     soft.StartCap = soft.EndCap = rim.StartCap = rim.EndCap = body.StartCap = body.EndCap = LineCap.Round;
     soft.LineJoin = rim.LineJoin = body.LineJoin = LineJoin.Round;
     g.DrawPath(soft,path);
     g.DrawPath(rim,path);
     g.DrawPath(body,path);
    }
   }
  }
  static void DrawRibbon(Graphics g,GraphicsPath path,Color outer,Color a,Color b,float angle,bool outline)
  {
   using(var rim=new Pen(outer,32f))
   using(var stripe=new LinearGradientBrush(new Rectangle(0,0,256,256),a,b,angle))
   using(var prism=new Pen(stripe,25f)){
    rim.StartCap=rim.EndCap=prism.StartCap=prism.EndCap=LineCap.Round;
    rim.LineJoin=prism.LineJoin=LineJoin.Round;
    g.DrawPath(rim,path);g.DrawPath(prism,path);
   }
  }
  static Color Mix(Color a,Color b,double t){
   return Color.FromArgb((int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
  }
 }
}
