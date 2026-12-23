import assert from 'node:assert/strict';import {appTool,appRequest,validDeviceArmApp,toolList} from './app-contract.mjs';
let n=0;const yes=(v,label)=>{assert(v,label);n++;console.log('PASS '+label)};
let id='a'.repeat(64),nonce='b'.repeat(64),device='c'.repeat(64);
yes(JSON.stringify(appRequest({app_id:id}))===JSON.stringify({op:'open_app',app_id:id}),'exact model-to-wire');
for(const a of [null,[],{}, {app_id:1},{app_id:'A'.repeat(64)},{app_id:'shell:AppsFolder'}, {app_id:id,path:'cmd.exe'},{app_id:id,arguments:'/c'},{app_id:id,url:'https://example.com'}, {app_id:id,epoch:1},{app_id:id,scope:'desktop'}])
 yes(appRequest(a)===null,'reject extra/invalid model args');
yes(toolList([],false).length===0,'default off');
yes(toolList([],true)[0].name===appTool.name,'explicit opt-in only');
yes(validDeviceArmApp({device_id:device,arm_nonce:nonce,app_id:id}),'native arm exact opaque metadata');
yes(!validDeviceArmApp({device_id:device,arm_nonce:nonce,app_id:id,name:'Calculator'}),'native arm no app name');
yes(!validDeviceArmApp({device_id:device,arm_nonce:nonce,app_id:id,path:'C:/Windows/cmd.exe'}),'native arm no path');
console.log(n+' relay contract checks passed');
