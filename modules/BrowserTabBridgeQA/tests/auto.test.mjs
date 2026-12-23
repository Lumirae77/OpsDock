import assert from 'node:assert/strict';import {chooseQaTab, shouldConnect} from '../extension/auto.mjs';import {QA_URL} from '../extension/session.mjs';
const t={id:1,windowId:2,url:QA_URL,active:true};let n=0;function ck(name,fn){fn();n++;console.log('PASS',name)}
ck('select exactly one eligible active QA tab',()=>assert.equal(chooseQaTab([t,{id:5,windowId:6,url:'https://example.com',active:true}]),t));
ck('ambiguous two QA tabs refuse',()=>assert.equal(chooseQaTab([t,{...t,id:3,windowId:4}]),null));
ck('inactive, wrong URL and missing ID denied',()=>{for(const x of [{...t,active:false},{...t,url:'https://example.com'},{...t,id:undefined}])assert.equal(chooseQaTab([x]),null)});
ck('not already connected or connecting',()=>{assert.equal(shouldConnect(false,false),true);assert.equal(shouldConnect(true,false),false);assert.equal(shouldConnect(false,true),false)});
console.log(n+' automatic-selection checks');
