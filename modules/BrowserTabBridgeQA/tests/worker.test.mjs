import assert from 'node:assert/strict';import {QA_URL} from '../extension/session.mjs';
class Event { handlers=[];addListener(f){this.handlers.push(f)} async fire(...args){await Promise.all(this.handlers.map(f=>f(...args)))}}
let ports=[],calls=[],badge='',count=0,currentTab={id:7,windowId:3,url:QA_URL,active:true},doc='doc-A';
const action=new Event,updated=new Event,removed=new Event,activated=new Event;
const newPort=()=>{const p={onDisconnect:new Event,onMessage:new Event,posted:[],closed:false,postMessage(m){if(this.closed)throw Error('closed');this.posted.push(m)},disconnect(){if(!this.closed){this.closed=true;void this.onDisconnect.fire()}}};ports.push(p);return p};
globalThis.chrome={action:{onClicked:action,setBadgeText:async x=>badge=x.text},runtime:{connectNative:n=>{assert.equal(n,'com.lumirae.opsdock.bridgeqa');return newPort()}},tabs:{get:async()=>currentTab,onUpdated:updated,onRemoved:removed,onActivated:activated},scripting:{executeScript:async req=>{calls.push(req);assert.equal(req.target.tabId,7);assert.equal(req.world,'ISOLATED');if(req.target.documentIds&&req.target.documentIds[0]!==doc)throw Error('changed doc');if(req.args[0]==='click')count++;return [{frameId:0,documentId:doc,result:{ok:true,count}}]}}};
await import('../extension/worker.mjs');let pass=0;
function report(n){console.log('PASS',n);pass++}function reset(){count=0;calls=[];currentTab={id:7,windowId:3,url:QA_URL,active:true};doc='doc-A'}
async function start(){reset();await action.fire(currentTab);const p=ports.at(-1),token=p.posted[0].session;assert.equal(p.posted[0].op,'hello');return [p,token]}
const msg=(op,seq,session)=>({op,seq,session});
assert.equal(ports.length,0);assert.equal(calls.length,0);report('no action at startup');
await action.fire({...currentTab,url:'https://example.com/'});assert.equal(ports.length,0);assert.equal(badge,'NO');report('wrong tab does not connect');
{const [p,t]=await start();await p.onMessage.fire(msg('observe',1,t));await p.onMessage.fire(msg('click',2,t));await p.onMessage.fire(msg('observe',3,t));await p.onMessage.fire(msg('stop',4,t));assert.equal(count,1);assert.equal(calls.length,3);assert.deepEqual(calls[0].target.frameIds,[0]);assert.deepEqual(calls[1].target.documentIds,['doc-A']);assert.equal(p.closed,false);assert.notEqual(badge,'PASS');await p.onMessage.fire(msg('done',4,t));assert.equal(badge,'PASS');assert.equal(p.closed,true);report('full scoped one-click sequence with explicit host acknowledgement')}
{const [p,t]=await start();await p.onMessage.fire(msg('observe',1,t));await updated.fire(7,{status:'loading'});await p.onMessage.fire(msg('click',2,t));assert.equal(count,0);assert.equal(p.closed,true);report('navigation revokes')}
{const [p,t]=await start();await p.onMessage.fire(msg('observe',1,t));await action.fire(currentTab);await p.onMessage.fire(msg('click',2,t));assert.equal(count,0);assert.equal(p.closed,true);report('second toolbar action stops')}
{const [p,t]=await start();await p.onMessage.fire(msg('observe',1,t));doc='doc-B';await p.onMessage.fire(msg('click',2,t));assert.equal(count,0);assert.equal(p.closed,true);report('document replacement refuses click')}
{const [p,t]=await start();await p.onMessage.fire({...msg('observe',1,t),script:'arbitrary'});assert.equal(count,0);assert.equal(calls.length,0);assert.equal(p.closed,true);report('malformed native instruction cannot run code')}
{const [p,t]=await start();await p.onMessage.fire(msg('observe',1,t));await p.onMessage.fire(msg('click',2,t));await p.onMessage.fire(msg('observe',3,t));await p.onMessage.fire(msg('stop',4,t));p.disconnect();assert.notEqual(badge,'PASS');report('native disconnect without done is not success')}
console.log(pass+' worker checks');
