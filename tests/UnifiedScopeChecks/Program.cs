using OpsDock.App.Services;
void Verify(bool condition,string message){if(!condition)throw new Exception(message);}
Verify(ConsumerScopePolicy.ShowAdvanced(false,false),"Dev diagnostics lost");
Verify(!ConsumerScopePolicy.ShowAdvanced(true,false),"Consumer exposes extra scopes");
Verify(ConsumerScopePolicy.ShowAdvanced(true,true),"Fixture diagnostics lost");
Verify(ConsumerScopePolicy.Choose(true,false,"window",false,true,true,true,"thorium")==ConsumerControlRoute.Browser,"Thorium routes to local tab choice");
Verify(ConsumerScopePolicy.Choose(true,false,"window",false,true,true,true,"chrome")==ConsumerControlRoute.Browser,"Chrome routes to local tab choice");
Verify(ConsumerScopePolicy.Choose(true,false,"window",false,true,true,true,"notepad")==ConsumerControlRoute.Hybrid,"Notepad gets semantic and image capability");
Verify(ConsumerScopePolicy.Choose(true,false,"window",false,true,true,false,"thorium")==ConsumerControlRoute.Hybrid,"No browser extension uses only selected window");
Verify(ConsumerScopePolicy.Choose(true,false,"window",true,false,true,true,"chrome")==ConsumerControlRoute.Semantic,"Local remains local");
Verify(ConsumerScopePolicy.Choose(true,false,"windows",false,true,true,true,"chrome")==ConsumerControlRoute.Semantic,"Multiple selected windows must not change to tab");
Verify(ConsumerScopePolicy.Choose(true,false,"monitor",false,true,true,true,"chrome")==ConsumerControlRoute.Semantic,"Monitor must not change to tab");
Verify(ConsumerScopePolicy.Choose(true,false,"desktop",false,true,true,true,null)==ConsumerControlRoute.Semantic,"Desktop uses existing scoped UIA");
Verify(ConsumerScopePolicy.Choose(true,true,"window",false,true,true,true,"chrome")==ConsumerControlRoute.Semantic,"Fixture remains isolated");
Verify(ConsumerScopePolicy.Choose(true,false,"window",false,true,false,true,"chrome")==ConsumerControlRoute.Semantic,"No Web origin remains semantic");
Console.WriteLine("PASS 13 unified scope and route checks");