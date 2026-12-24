const tokenOk = s => typeof s === 'string' && /^[a-f0-9]{32}$/.test(s);
const int = n => Number.isSafeInteger(n) && n >= 0;
const plain = o => o !== null && typeof o === 'object' && Object.getPrototypeOf(o) === Object.prototype;
const exact = (o, keys) => plain(o) && Object.keys(o).length === keys.length && keys.every(k=>Object.hasOwn(o,k));
function webUrl(url){
  if(typeof url!=='string')return null;
  try{const u=new URL(url);return (u.protocol==='https:'||u.protocol==='http:')&&!u.username&&!u.password?u:null;}catch{return null;}
}
export function eligibleTab(tab,granted){
  return granted===true && !!tab && int(tab.id) && int(tab.windowId) && tab.incognito===false && !!webUrl(tab.url);
}
const textOk = t => typeof t==='string' && t.length<=4000 && !/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/.test(t);
const actionOk = a => a==='invoke'||a==='set_text'||a==='scroll_up'||a==='scroll_down';
const documentOk = d => typeof d==='string' && d.length>0 && d.length<=128;
function refMap(controls){
  if(!Array.isArray(controls)||controls.length>200)return null;
  const refs=new Map();
  for(const item of controls){
    if(!plain(item)||!tokenOk(item.ref)||refs.has(item.ref)||!Array.isArray(item.actions)||item.actions.length===0||item.actions.length>2||!item.actions.every(actionOk)||new Set(item.actions).size!==item.actions.length)return null;
    const scroll=item.actions.some(a=>a==='scroll_up'||a==='scroll_down');
    if(scroll&&!item.actions.every(a=>a==='scroll_up'||a==='scroll_down'))return null;
    refs.set(item.ref,new Set(item.actions));
  }
  return refs;
}
// The tab is selected locally; callers must supply current browser permission and tab metadata.
export class BrowserSession{
  constructor(tab,granted,token,now){
    if(!eligibleTab(tab,granted)||!tokenOk(token)||!Number.isFinite(now))throw new Error('invalid_local_binding');
    this.tabId=tab.id;this.windowId=tab.windowId;this.url=tab.url;this.token=token;
    this.deadline=now+15*60*1000;this.closed=false;this.active=false;this.seq=0;
    this.pending=null;this.documentId=null;this.refs=new Map();this.refsUntil=0;
  }
  start(now){
    if(this.closed||this.active||!Number.isFinite(now)||now>=this.deadline)return false;
    this.active=true;return true;
  }
  stop(){this.closed=true;this.active=false;this.pending=null;this.refs.clear();this.refsUntil=0;}
  matches(tab,granted,now){
    return eligibleTab(tab,granted)&&tab.id===this.tabId&&tab.windowId===this.windowId&&tab.url===this.url&&Number.isFinite(now)&&now<this.deadline;
  }
  begin(m,tab,granted,now){
    if(!this.active)return false;
    if(!this.matches(tab,granted,now)){this.stop();return false;}
    if(this.pending!==null||!plain(m)||m.session!==this.token||m.seq!==this.seq+1)return false;
    if(m.op==='observe'){
      if(!exact(m,['session','seq','op']))return false;
      this.refs.clear();this.refsUntil=0;
    }else if(m.op==='action'){
      const keys=['session','seq','op','ref','kind'];
      if(m.kind==='set_text')keys.push('text');
      if(!exact(m,keys)||!tokenOk(m.ref)||!actionOk(m.kind)||!this.documentId||now>=this.refsUntil||!this.refs.get(m.ref)?.has(m.kind)||(m.kind==='set_text'&&!textOk(m.text)))return false;
      // Consume the entire observation before dispatch to avoid stale second actions.
      this.refs.clear();this.refsUntil=0;
    }else return false;
    this.pending={seq:m.seq,op:m.op};return true;
  }
  complete(seq,documentId,controls,now){
    if(!this.active||!this.pending||this.pending.seq!==seq||!documentOk(documentId)||!Number.isFinite(now)||now>=this.deadline||(this.documentId&&this.documentId!==documentId)){this.stop();return false;}
    if(this.pending.op==='observe'){
      const refs=refMap(controls);if(!refs){this.stop();return false;}
      this.refs=refs;this.refsUntil=now+30_000;
    }else if(!Array.isArray(controls)||controls.length!==0){this.stop();return false;}
    this.documentId=documentId;this.seq=seq;this.pending=null;return true;
  }
}
