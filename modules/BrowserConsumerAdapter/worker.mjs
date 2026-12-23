import {BrowserAdapter} from './adapter.mjs';
import {browserDom} from './dom.mjs';
import {permissionPattern,scriptTarget} from './browser-api.mjs';
const random=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
let port=null,adapter=null;
const ui=text=>{void chrome.action.setBadgeText({text});};
const make=()=>new BrowserAdapter({
  list:()=>chrome.tabs.query({}),get:id=>chrome.tabs.get(id),
  granted:async tab=>{const origin=permissionPattern(tab?.url);return !!origin&&await chrome.permissions.contains({origins:[origin]});},
  now:()=>Date.now(),random,
  dom:async(tab,doc,op,request)=>{
    const rows=await chrome.scripting.executeScript({target:scriptTarget(tab.id,doc),func:browserDom,args:[op,request??{}],world:'ISOLATED'});
    if(rows.length!==1||rows[0].frameId!==0||typeof rows[0].documentId!=='string')throw Error('unexpected_document');
    return {documentId:rows[0].documentId,result:rows[0].result};
  }
});
function disconnect(p){if(port!==p)return;adapter?.revoke();adapter=null;port=null;ui('');}
function kick(){
 if(port)return;
 try{
   const p=chrome.runtime.connectNative('com.lumirae.opsdock.browser');port=p;const local=make();adapter=local;ui('...');
   p.onDisconnect.addListener(()=>{void chrome.runtime.lastError;disconnect(p)});
   p.onMessage.addListener(async m=>{
     if(port!==p||!m||typeof m.id!=='string'||!/^[a-f0-9]{32}$/.test(m.id)||!m.command)return;
     // Native host authenticates IPC and exposes list/bind only to the local UI.
     const r=await local.handle(m.command);
     if(port===p){try{p.postMessage({id:m.id,result:r});ui(r.status==='stopped'?'':local.session?.active?'ON':'OK');}catch{disconnect(p)}}
   });
   p.postMessage({op:'hello',protocol:2});
 }catch{ui('');port=null;adapter=null;}
}
function boot(){void chrome.alarms.create('opsdock-auto',{periodInMinutes:0.5});kick();}
chrome.runtime.onStartup.addListener(boot);chrome.runtime.onInstalled.addListener(boot);
chrome.alarms.onAlarm.addListener(a=>{if(a.name==='opsdock-auto')kick()});
chrome.permissions.onRemoved.addListener(()=>adapter?.revoke());
chrome.permissions.onAdded.addListener(kick);
chrome.tabs.onUpdated.addListener((id,change)=>{if(adapter?.session?.tabId===id&&(change.url!==undefined||change.status==='loading'))adapter.revoke()});
chrome.tabs.onRemoved.addListener(id=>{if(adapter?.session?.tabId===id)adapter.revoke()});
chrome.tabs.onReplaced.addListener((added,removed)=>{if(adapter?.session?.tabId===removed)adapter.revoke()});
boot();
