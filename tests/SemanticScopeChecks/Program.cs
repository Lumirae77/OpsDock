using OpsDock.App;
using System.Drawing;
var left=new Rectangle(-1920,0,1920,1080);
var right=new Rectangle(0,0,2560,1440);
var top=new Rectangle(0,-900,1600,900);
var cases=new (Rectangle Rect, Rectangle[] Screens,bool Expected)[]
{
(new(-1900,10,20,20),[left],true),
(new(-2,20,4,20),[left],false),
(new(-2,20,4,20),[left,right],true),
(new(-2,1079,4,2),[left,right],false),
(new(5,-1,20,2),[top,right],true),
(new(1601,-1,20,2),[top,right],false),
(new(2560,10,1,1),[right],false),
(new(2559,1439,1,1),[right],true),
(new(0,0,0,1),[right],false),
(new(0,0,1,1),[],false),
(new(-2000,5,100,20),[left],false),
(new(-1,-1,3,3),[left,right,top],false),
(new(50,50,100,100),[right,right],true)
};
foreach(var item in cases)
 if(SemanticScopeGeometry.Contains(item.Rect,item.Screens)!=item.Expected)
  throw new Exception($"Scope case failed: {item.Rect}");
Console.WriteLine($"PASS {cases.Length} physical monitor scope cases");
