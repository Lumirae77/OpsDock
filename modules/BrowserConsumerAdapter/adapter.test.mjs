import test from 'node:test';
import assert from 'node:assert/strict';
import { BrowserAdapter } from './adapter.mjs';
const a={id:3,windowId:1,url:'https://example.test/a',title:'Fixture',incognito:false};
const b={id:4,windowId:1,url:'https://other.test',title:'Other',incognito:false};
const token='a'.repeat(32),ref='b'.repeat(32),doc='d1';
function setup(){let tab={...a},granted=true,actions=0,stopped=0,holds=null;
 const adapter=new BrowserAdapter({
  list:async()=>[tab,b],get:async id=>id===tab.id?tab:b,
  granted:async t=>t.id===3&&granted,random:()=>token,now:()=>1000,
  dom:async(t,documentId,op,arg)=>{
    assert.equal(t.id,3);
    if(holds&&op==='action')await holds;
    if(op==='observe')return {documentId:doc,result:{ok:true,controls:[{ref,name:'Add',actions:['invoke']}]}};
    if(op==='action'){assert.equal(documentId,doc);actions++;return {documentId:doc,result:{ok:true,status:'dispatched_unverified'}}}
    if(op==='stop'){stopped++;return {documentId:doc,result:{ok:true}}}
  }
 });
 return {adapter,change:t=>tab=t,deny:()=>granted=false,count:()=>actions,hold:p=>holds=p,stops:()=>stopped};
}
async function bind(ad){const r=await ad.handle({op:'bind',tabId:3,windowId:1,url:a.url});assert.equal(r.ok,true);assert.equal(r.session,token)}
async function start(ad){await bind(ad);assert.equal((await ad.handle({op:'start',session:token})).ok,true)}
const observe={op:'observe',session:token,seq:1};
const action={op:'action',session:token,seq:2,ref,kind:'invoke'};
test('list selects permitted browser tabs locally, not arbitrary remote target',async()=>{const {adapter}=setup();const r=await adapter.handle({op:'list'});assert.equal(r.tabs.length,1);assert.equal(r.tabs[0].id,3);assert.equal((await adapter.handle({op:'bind',tabId:4,windowId:1,url:b.url})).ok,false);assert.equal((await adapter.handle(observe)).ok,false)});
test('selected tab starts, observes and invokes once then stops',async()=>{const {adapter,count}=setup();await start(adapter);assert.equal((await adapter.handle(observe)).controls[0].ref,ref);assert.equal((await adapter.handle(action)).ok,true);assert.equal(count(),1);assert.equal((await adapter.handle(action)).ok,false);assert.equal((await adapter.handle({op:'stop',session:token})).status,'stopped');assert.equal((await adapter.handle({op:'observe',session:token,seq:3})).ok,false)});
test('wrong tab or revoked permission refuses before executing',async()=>{for(const modify of [x=>x.change({...a,url:'https://other.test'}),x=>x.deny()]){const x=setup();await start(x.adapter);await x.adapter.handle(observe);modify(x);assert.equal((await x.adapter.handle(action)).ok,false);assert.equal(x.count(),0)}});
test('stop with no session is denied, valid local stop is terminal',async()=>{const {adapter,count}=setup();await start(adapter);await adapter.handle(observe);assert.equal((await adapter.handle({op:'stop',session:'wrong'})).ok,false);adapter.revoke();assert.equal((await adapter.handle(action)).ok,false);assert.equal(count(),0)});
function scrollSetup({kind='scroll_down',result={ok:true,status:'verified_scroll',mustObserveAgain:true},hold=null,returnedDoc=doc,witnessDoc=doc,witnessHold=null}={}){let calls=0;const ad=new BrowserAdapter({list:async()=>[a],get:async()=>a,granted:async()=>true,random:()=>token,now:()=>1000,dom:async(t,d,op,arg)=>{if(op==='observe')return{documentId:doc,result:{ok:true,controls:[{ref,name:'Page scroll',actions:[kind]}]}};if(op==='document_probe'){assert.equal(d,null);if(witnessHold)await witnessHold;return{documentId:witnessDoc,result:{ok:true,status:'document_current'}}}assert.equal(d,doc);calls++;if(hold)await hold;return{documentId:returnedDoc,result}}});return {ad,count:()=>calls}}
test('typed scroll receipt only, one native action and no replay',async()=>{const {ad,count}=scrollSetup();await start(ad);await ad.handle(observe);const r=await ad.handle({...action,kind:'scroll_down'});assert.deepEqual(r,{ok:true,status:'verified_scroll',mustObserveAgain:true});assert.equal(count(),1);assert(!(await ad.handle({...action,kind:'scroll_down'})).ok);assert.equal(count(),1)});
test('scroll receipt cannot promote invoke or malformed/uncertain result',async()=>{for(const x of [{kind:'invoke'},{result:{ok:true,status:'verified_scroll',mustObserveAgain:true,private:'forbidden'}},{result:{ok:true,status:'verified_scroll',mustObserveAgain:false}},{result:{ok:true,status:'dispatched_unverified',mustObserveAgain:true}}]){const {ad}=scrollSetup(x);await start(ad);await ad.handle(observe);assert.equal((await ad.handle({...action,kind:x.kind||'scroll_down'})).status,'dispatched_unverified')}});
test('Stop during pending scroll suppresses result; wrong document revokes',async()=>{let release;const hold=new Promise(r=>release=r);const {ad,count}=scrollSetup({hold});await start(ad);await ad.handle(observe);const p=ad.handle({...action,kind:'scroll_down'});while(!count())await new Promise(r=>setTimeout(r,1));assert((await ad.handle({op:'stop',session:token})).ok);release();assert.equal((await p).status,'outcome_unknown');assert(!(await ad.handle({...action,kind:'scroll_down'})).ok);const {ad:b}=scrollSetup({returnedDoc:'other'});await start(b);await b.handle(observe);assert.equal((await b.handle({...action,kind:'scroll_down'})).status,'outcome_unknown')});
test('permission/URL changes during verified scroll query refuse delivery',async()=>{let n=0;const ad=new BrowserAdapter({list:async()=>[a],get:async()=>++n>=5?{...a,url:'https://other.test/'}:a,granted:async()=>true,random:()=>token,now:()=>1000,dom:async(t,d,op)=>op==='observe'?{documentId:doc,result:{ok:true,controls:[{ref,name:'Page scroll',actions:['scroll_down']}]}}:{documentId:doc,result:{ok:true,status:'verified_scroll',mustObserveAgain:true}}});await start(ad);await ad.handle(observe);assert.equal((await ad.handle({...action,kind:'scroll_down'})).status,'outcome_unknown');assert(!ad.session)});

test('same URL with changed top-level document refuses verified scroll',async()=>{const {ad,count}=scrollSetup({witnessDoc:'new-doc'});await start(ad);await ad.handle(observe);assert.equal((await ad.handle({...action,kind:'scroll_down'})).status,'outcome_unknown');assert.equal(count(),1);assert(!ad.session)});
test('Stop while current document probe pending suppresses verified receipt',async()=>{let release;const witnessHold=new Promise(r=>release=r);const {ad,count}=scrollSetup({witnessHold});await start(ad);await ad.handle(observe);const p=ad.handle({...action,kind:'scroll_down'});while(!count())await new Promise(r=>setTimeout(r,1));await new Promise(r=>setTimeout(r,1));assert((await ad.handle({op:'stop',session:token})).ok);release();assert.equal((await p).status,'outcome_unknown');assert.equal(count(),1)});
