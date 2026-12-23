import json, pathlib,struct,subprocess,sys
root=pathlib.Path(__file__).resolve().parents[1]; dll=pathlib.Path(sys.argv[1]); dotnet=sys.argv[2]; extid=(root/'NativeHost/extension-id.txt').read_text().strip(); origin='chrome-extension://'+extid+'/'; token='a'*32; count=0

def start(arg=origin):return subprocess.Popen([dotnet,str(dll),arg],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
def send(p,m):
 b=json.dumps(m,separators=(',',':')).encode();p.stdin.write(struct.pack('<I',len(b))+b);p.stdin.flush()
def recv(p):
 h=p.stdout.read(4);assert len(h)==4,h;return json.loads(p.stdout.read(struct.unpack('<I',h)[0]))
def done(p,expected):p.stdin.close();assert p.wait(timeout=5)==expected;assert p.stdout.read()==b''
def hello(p):send(p,{'op':'hello','session':token,'protocol':1})
def answer(p,i,n,session=token):send(p,{'op':'result','seq':i,'session':session,'count':n})
def command(p,i,expected):assert recv(p)=={'op':expected,'seq':i,'session':token}
def test(name,f):
 global count;f();count+=1;print('PASS',name)
def valid():
 p=start();hello(p);command(p,1,'observe');answer(p,1,0);command(p,2,'click');answer(p,2,1);command(p,3,'observe');answer(p,3,1);command(p,4,'stop');send(p,{'op':'stopped','seq':4,'session':token});command(p,4,'done');done(p,0)
def wrong_origin():
 p=start('chrome-extension://bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/');p.stdin.close();assert p.wait(timeout=5)!=0;assert p.stdout.read()==b''
def wrong_count():
 p=start();hello(p);command(p,1,'observe');answer(p,1,1);done(p,1)
def wrong_token():
 p=start();hello(p);command(p,1,'observe');answer(p,1,0,'b'*32);done(p,1)
def oversized():
 p=start();p.stdin.write(struct.pack('<I',4097));p.stdin.flush();done(p,1)
def unknown_op():
 p=start();send(p,{'op':'exec','session':token,'protocol':1});done(p,1)
def extra_keys():
 p=start();send(p,{'op':'hello','session':token,'protocol':1,'cmd':'something'});done(p,1)
def click_uncertain():
 p=start();hello(p);command(p,1,'observe');answer(p,1,0);command(p,2,'click');send(p,{'op':'failed','seq':2,'session':token});done(p,1)
for name,fn in [('valid fixed one-click sequence',valid),('foreign origin refused',wrong_origin),('nonzero start refused',wrong_count),('wrong token refused',wrong_token),('oversized frame refused',oversized),('unknown operation refused',unknown_op),('unexpected fields refused',extra_keys),('click refusal never retried',click_uncertain)]:test(name,fn)
print(count,'host checks')
