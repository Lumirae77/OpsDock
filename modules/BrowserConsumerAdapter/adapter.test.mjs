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
