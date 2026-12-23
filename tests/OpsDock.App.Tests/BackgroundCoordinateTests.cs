using System.Diagnostics;
namespace OpsDock.App.Tests;
public sealed class BackgroundCoordinateTests
{
    const string Id="12345678-1234-1234-1234-123456789abc";
    static string Json(string kind,string tail="")=>$"{{\"op\":\"coordinate\",\"frame_id\":\"{Id}\",\"kind\":\"{kind}\",\"x\":12,\"y\":34{tail}}}";
    [Theory]
    [InlineData("click","")]
    [InlineData("double_click","")]
    [InlineData("scroll",",\"wheel\":120")]
    [InlineData("scroll",",\"wheel\":-360")]
    [InlineData("drag",",\"to_x\":90,\"to_y\":100")]
    public void StrictWireAcceptsOnlyTypedGestures(string kind,string tail)
    {
        var r=SemanticRequest.Parse(Json(kind,tail));Assert.NotNull(r);Assert.NotNull(r.Coordinate);Assert.Equal(Guid.Parse(Id),r.Coordinate.FrameId);
    }
    [Theory]
    [InlineData("click",",\"wheel\":120")]
    [InlineData("click",",\"hwnd\":123")]
    [InlineData("click",",\"x\":12")]
    [InlineData("scroll","")]
    [InlineData("scroll",",\"wheel\":0")]
    [InlineData("scroll",",\"wheel\":121")]
    [InlineData("scroll",",\"wheel\":480")]
    [InlineData("scroll",",\"wheel\":-480")]
    [InlineData("scroll",",\"wheel\":\"120\"")]
    [InlineData("drag",",\"to_x\":90")]
    [InlineData("drag",",\"to_x\":12,\"to_y\":34")]
    [InlineData("drag",",\"to_x\":1280,\"to_y\":10")]
    [InlineData("drag",",\"to_x\":-1,\"to_y\":10")]
    [InlineData("right_click","")]
    public void MalformedWireRejected(string kind,string tail)=>Assert.Null(SemanticRequest.Parse(Json(kind,tail)));
    [Fact] public void CanonicalIdAndCoordinates()
    {
        Assert.Null(SemanticRequest.Parse(Json("click").Replace(Id,Id.ToUpperInvariant())));
        Assert.Null(SemanticRequest.Parse(Json("click").Replace(Id,Guid.Empty.ToString())));
        Assert.Null(SemanticRequest.Parse(Json("click").Replace("\"x\":12","\"x\":-1")));
        Assert.Null(SemanticRequest.Parse(Json("click").Replace("\"x\":12","\"x\":12.5")));
        Assert.Null(SemanticRequest.Parse(Json("click").Replace("\"x\":12","\"x\":\"12\"")));
    }
    [Fact] public void PixelMappingExactCenterNoClamp()
    {
        Assert.True(BackgroundCoordinateBackend.TryMap(0,0,100,50,200,100,out var p));Assert.Equal(new ScopedCoordinateInput.Point(1,1),p);
        Assert.True(BackgroundCoordinateBackend.TryMap(99,49,100,50,200,100,out p));Assert.Equal(new ScopedCoordinateInput.Point(199,99),p);
        Assert.True(BackgroundCoordinateBackend.TryMap(10,11,100,50,100,50,out p));Assert.Equal(new ScopedCoordinateInput.Point(10,11),p);
        Assert.False(BackgroundCoordinateBackend.TryMap(100,50,100,50,200,100,out _));
        Assert.False(BackgroundCoordinateBackend.TryMap(-1,0,100,50,200,100,out _));
        Assert.False(BackgroundCoordinateBackend.TryMap(0,0,100,50,99,50,out _));
        Assert.False(BackgroundCoordinateBackend.TryMap(0,0,1281,50,1281,50,out _));
    }
    [Fact] public void CoordinateChildAndUiaIdentityMustStayExact()
    {
        var e=new FakeEndpoint();var w=new ScopedCoordinateInput.Witness(Guid.NewGuid(),200,120,Stopwatch.GetTimestamp());
        var request=new ScopedCoordinateInput.Request(w.Id,ScopedCoordinateInput.Kind.Drag,new(10,10),new(100,10));
        Assert.Equal("not_dispatched:input_blocked",ScopedCoordinateInput.Run(w,request,e,()=>true,()=>true,default));Assert.Equal(0,e.Sends);
        Assert.Equal("not_dispatched:invalid_request",ScopedCoordinateInput.Run(w,request,e,()=>true,()=>true,default));Assert.Equal(0,e.Sends);
    }
    private sealed class FakeEndpoint:ScopedCoordinateInput.IEndpoint
    {
        internal int Sends;
        public bool IsCurrent()=>true;
        public ScopedCoordinateInput.Route? Resolve(ScopedCoordinateInput.Point p)=>new("same_hwnd_ancestry",11,p,p,true,p.X<50?"UIA-A":"UIA-B");
        public bool Deliver(ScopedCoordinateInput.Route r,ScopedCoordinateInput.Message m){Sends++;return true;}
        public bool Cancel(ScopedCoordinateInput.Route r)=>true;
    }
}
