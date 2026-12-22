namespace OpsDock.App.Services;

// Palette is independent of the saved user accent. Theme mode remains user-controlled.
internal sealed record ConsumerSeasonalPalette(string Kind, string Ru, string En, string Accent,
    string DarkStart, string DarkMiddle, string DarkEnd, string LightStart, string LightMiddle, string LightEnd)
{
    internal bool Active => Kind != "none";
    internal static ConsumerSeasonalPalette Resolve(DateOnly date, bool enabled)
    {
        if (!enabled) return None;
        if (date.Month is 12 or 1) return new("winter","❄ Новый год","❄ New Year","#63E6CB",
            "#081E29","#153D45","#101A33","#F2FFFF","#CDE9E7","#E4ECFC");
        bool Near(int month,int day)=>Math.Abs(date.DayNumber-new DateOnly(date.Year,month,day).DayNumber)<=10;
        if(Near(10,31)) return new("halloween","◇ Хэллоуин","◇ Halloween","#FF9C43",
            "#1D1027","#472818","#160C1A","#FFF3DE","#FFD7A5","#FAE8DB");
        if(Near(2,14)) return new("valentine","♥ День святого Валентина","♥ Valentine's Day","#F58DAD",
            "#251527","#462137","#21192F","#FFF5F9","#FAD4E4","#F2E0F5");
        if(Near(4,22)) return new("earth","◈ День Земли","◈ Earth Day","#73D89F",
            "#0D2523","#174438","#112C3B","#F4FFF1","#CCEBD7","#DEF0F3");
        return None;
    }
    private static ConsumerSeasonalPalette None { get; } = new("none","","","#000000",
        "#000000","#000000","#000000","#FFFFFF","#FFFFFF","#FFFFFF");
}
