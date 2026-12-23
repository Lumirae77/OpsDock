import assert from 'node:assert/strict';import {qaDomCommand} from '../extension/qa-dom.mjs';
let pass=0;const ck=(name,fn)=>{fn();console.log('PASS',name);pass++};
function fixture(){const count={textContent:'0'};const button={tagName:'BUTTON',type:'button',disabled:false,textContent:'КЛИК',getBoundingClientRect:()=>({left:10,top:10,width:100,height:40}),contains:()=>false,click:()=>{count.textContent=String(Number(count.textContent)+1)}};globalThis.location={href:'http://127.0.0.1:8765/BrowserQA.html'};globalThis.window={};window.top=window;globalThis.innerWidth=500;globalThis.innerHeight=500;globalThis.getComputedStyle=()=>({visibility:'visible',display:'block',pointerEvents:'auto'});globalThis.document={getElementById:id=>id==='count'?count:button,querySelectorAll:()=>[1],elementFromPoint:()=>button};return {count,button};}
ck('read then one DOM click then read',()=>{fixture();assert.deepEqual(qaDomCommand('observe'),{ok:true,count:0});assert.deepEqual(qaDomCommand('click'),{ok:true,count:1});assert.deepEqual(qaDomCommand('observe'),{ok:true,count:1});assert.equal(qaDomCommand('click').status,'already_clicked')});
ck('foreign page denied',()=>{fixture();location.href='https://example.com';assert.equal(qaDomCommand('click').status,'not_qa_document')});
ck('iframe denied',()=>{fixture();window.top={};assert.equal(qaDomCommand('click').status,'not_qa_document')});
ck('unknown command denied',()=>{fixture();assert.equal(qaDomCommand('eval').status,'not_qa_document')});
ck('disabled button denied',()=>{const {button}=fixture();button.disabled=true;assert.equal(qaDomCommand('click').status,'fixture_mismatch')});
ck('wrong element denied',()=>{const {button}=fixture();button.tagName='INPUT';assert.equal(qaDomCommand('click').status,'fixture_mismatch')});
ck('duplicate ID denied',()=>{fixture();document.querySelectorAll=()=>[1,2];assert.equal(qaDomCommand('click').status,'fixture_mismatch')});
ck('occluded button denied',()=>{fixture();document.elementFromPoint=()=>({});assert.equal(qaDomCommand('click').status,'button_occluded')});
ck('outside viewport denied',()=>{const {button}=fixture();button.getBoundingClientRect=()=>({left:9999,top:1,width:10,height:10});assert.equal(qaDomCommand('click').status,'button_outside_viewport')});
ck('hidden denied',()=>{fixture();globalThis.getComputedStyle=()=>({visibility:'hidden',display:'block',pointerEvents:'auto'});assert.equal(qaDomCommand('click').status,'button_not_visible')});
console.log(pass+' DOM checks');
