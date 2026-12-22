using OpsDock.App.Services;
var dates = new (DateOnly Date, string Expected)[]
{
    (new(2026,11,30),""),
    (new(2026,12,1),"❄ New Year"),
    (new(2026,12,15),"❄ New Year"),
    (new(2026,12,22),"❄ New Year"),
    (new(2026,12,31),"❄ New Year"),
    (new(2027,1,1),"❄ New Year"),
    (new(2027,1,31),"❄ New Year"),
    (new(2027,2,1),""),
    (new(2026,10,20),""),
    (new(2026,10,21),"◇ Halloween"),
    (new(2026,10,31),"◇ Halloween"),
    (new(2026,11,10),"◇ Halloween"),
    (new(2026,11,11),""),
    (new(2026,2,3),""),
    (new(2026,2,4),"♥ Valentine's Day"),
    (new(2026,2,14),"♥ Valentine's Day"),
    (new(2026,2,24),"♥ Valentine's Day"),
    (new(2026,2,25),""),
    (new(2026,2,26),""),
    (new(2028,2,26),""),
    (new(2028,2,27),""),
    (new(2028,2,29),""),
    (new(2026,3,8),""),
    (new(2026,3,18),""),
    (new(2026,3,19),""),
    (new(2026,4,11),""),
    (new(2026,4,12),"◈ Earth Day"),
    (new(2026,4,22),"◈ Earth Day"),
    (new(2026,5,2),"◈ Earth Day"),
    (new(2026,5,3),""),
    (new(2026,7,10),"")
};
foreach (var (date, expected) in dates)
{
    var season=ConsumerSeasonalPalette.Resolve(date,true);
    if(season.En!=expected||season.Active!=(expected.Length>0)||(season.Active&&string.IsNullOrEmpty(season.Ru)))
        throw new Exception($"Auto: {date} expected {expected} got {season}");
    if(ConsumerSeasonalPalette.Resolve(date,false).Active)
        throw new Exception($"Off: {date}");
}
var palettes=new[]{new DateOnly(2026,12,22),new(2026,10,31),new(2026,2,14),new(2026,4,22)}
    .Select(d=>ConsumerSeasonalPalette.Resolve(d,true)).ToArray();
if(palettes.Select(p=>p.Kind).Distinct().Count()!=4 || palettes.Select(p=>p.Accent).Distinct().Count()!=4)
    throw new Exception("Holiday themes must use independent colors.");
if(palettes[1].Accent!="#FF9C43" || palettes[0].Accent!="#63E6CB")
    throw new Exception("Winter or Halloween accent changed unexpectedly.");
foreach(var p in palettes)
{
    if(new[]{p.Accent,p.DarkStart,p.DarkMiddle,p.DarkEnd,p.LightStart,p.LightMiddle,p.LightEnd}
        .Any(c=>c.Length!=7||c[0]!='#'||!c[1..].All(Uri.IsHexDigit)))
        throw new Exception("Palette must contain valid colors.");
}
Console.WriteLine($"PASS {dates.Length * 2} Auto/Off date cases and 4 independent palette checks");
