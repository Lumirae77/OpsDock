import {QaSession} from './session.mjs';import {qaDomCommand} from './qa-dom.mjs';import {chooseQaTab,shouldConnect} from './auto.mjs';
let current=null,connecting=false;
const hex=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
function badge(text){void chrome.action.setBadgeText({text});}
function end(s,result='STOP'){if(current!==s)return;s.policy.revoke();clearTimeout(s.timer);current=null;try{s.port.disconnect()}catch{}badge(result);}
async function kick(){if(!shouldConnect(current!==null,connecting))return;connecting=true;try{const tab=chooseQaTab(await chrome.tabs.query({active:true}));if(tab&&current===null)connect(tab);}catch{badge('WAIT');}finally{connecting=false;}}
function connect(tab){
  let policy,port;try{policy=new QaSession(tab,hex(),Date.now());port=chrome.runtime.connectNative('com.lumirae.opsdock.bridgeqa');}catch{badge('WAIT');return;}
  const s={policy,port,awaitingDone:false,gotCommand:false,timer:setTimeout(()=>end(s,'TIME'),180000)};current=s;badge('WAIT');
  port.onDisconnect.addListener(()=>end(s,s.gotCommand?'FAIL':'WAIT'));
  port.onMessage.addListener(async m=>{
    if(current!==s)return;
    if(s.awaitingDone){if(m&&Object.keys(m).length===3&&m.op==='done'&&m.seq===4&&m.session===policy.token)end(s,'PASS');else end(s,'FAIL');return;}
    if(!policy.active)return;
    try{
      const target=await chrome.tabs.get(policy.tabId);
      if(current!==s||!policy.accept(m,target,Date.now())){end(s,'NO');return;}
      s.gotCommand=true;badge('QA');
      if(m.op==='stop'){s.awaitingDone=true;port.postMessage({op:'stopped',seq:m.seq,session:policy.token});return;}
      const t={tabId:policy.tabId};if(policy.documentId)t.documentIds=[policy.documentId];else t.frameIds=[0];
      const results=await chrome.scripting.executeScript({target:t,func:qaDomCommand,args:[m.op],world:'ISOLATED'});
      if(current!==s||!policy.active)return;
      if(results.length!==1||results[0].frameId!==0){end(s,'NO');return;}
      const r={...results[0].result,documentId:results[0].documentId};
      if(!policy.complete(m.seq,r)){port.postMessage({op:'failed',seq:m.seq,session:policy.token});end(s,'FAIL');return;}
      port.postMessage({op:'result',seq:m.seq,session:policy.token,count:r.count});
    }catch{end(s,'ERR');}
  });
  port.postMessage({op:'hello',session:policy.token,protocol:1});
}
function boot(){void chrome.alarms.create('opsdock-autoconnect',{periodInMinutes:0.5});void kick();}
chrome.runtime.onStartup.addListener(boot);chrome.runtime.onInstalled.addListener(boot);
chrome.alarms.onAlarm.addListener(a=>{if(a.name==='opsdock-autoconnect')void kick()});
chrome.action.onClicked.addListener(()=>{if(current)end(current);else void kick()});
chrome.tabs.onUpdated.addListener((id,change)=>{if(current?.policy.tabId===id&&(change.url!==undefined||change.status==='loading'))end(current);if(change.status==='complete')void kick();});
chrome.tabs.onRemoved.addListener(id=>{if(current?.policy.tabId===id)end(current);});
chrome.tabs.onActivated.addListener(info=>{if(current&&info.windowId===current.policy.windowId&&info.tabId!==current.policy.tabId)end(current);void kick();});
boot();
