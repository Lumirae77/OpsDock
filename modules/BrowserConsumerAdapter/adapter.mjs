import {BrowserSession,eligibleTab} from './session.mjs';
const no=(status='denied')=>({ok:false,status,retry:false});
const exact=(m,keys)=>m&&Object.getPrototypeOf(m)===Object.prototype&&Object.keys(m).length===keys.length&&keys.every(k=>Object.hasOwn(m,k));
// Only the authenticated LOCAL host may call this interface. The local app must not expose list/bind to MCP.
export class BrowserAdapter{
  constructor(io){this.io=io;this.session=null;this.busy=false;this.epoch=0;}
  revoke(){this.epoch++;this.session?.stop();this.session=null;}
  async handle(m){
    if(m?.op==='stop'){
      if(!exact(m,['op','session'])||!this.session||m.session!==this.session.token)return no();
      // Revoke immediately. An in-flight action is never claimed to have been undone.
      this.revoke();return {ok:true,status:'stopped'};
    }
    if(this.busy)return no('busy');
    this.busy=true;const epoch=this.epoch;
    try{
      if(exact(m,['op'])&&m.op==='list'){
        const tabs=[];
        for(const t of await this.io.list()){
          if(eligibleTab(t,await this.io.granted(t)))tabs.push({id:t.id,windowId:t.windowId,url:t.url,title:typeof t.title==='string'?t.title.slice(0,200):''});
          if(tabs.length===100)break;
        }
        return epoch===this.epoch?{ok:true,tabs}:no('revoked');
      }
      if(exact(m,['op','tabId','windowId','url'])&&m.op==='bind'){
        if(this.session?.active)return no('in_use');
        const t=await this.io.get(m.tabId);const granted=await this.io.granted(t);
        if(epoch!==this.epoch||!eligibleTab(t,granted)||t.id!==m.tabId||t.windowId!==m.windowId||t.url!==m.url)return no();
        this.session=new BrowserSession(t,granted,this.io.random(),this.io.now());
        return {ok:true,status:'bound',session:this.session.token};
      }
      const s=this.session;
      if(!s||m?.session!==s.token)return no('idle');
      const target=await this.io.get(s.tabId);const granted=await this.io.granted(target);
      if(epoch!==this.epoch||this.session!==s)return no('revoked');
      if(!s.matches(target,granted,this.io.now())){this.revoke();return no('target_changed');}
      if(exact(m,['op','session'])&&m.op==='start')return s.start(this.io.now())?{ok:true,status:'active'}:no();
      if(!s.begin(m,target,granted,this.io.now()))return no();
      const action=m.op==='action';
      const out=await this.io.dom(target,s.documentId,m.op,action?{ref:m.ref,kind:m.kind,text:m.text}:undefined);
      if(epoch!==this.epoch||this.session!==s||!s.active)return no(action?'outcome_unknown':'revoked');
      if(action&&(m.kind==='scroll_up'||m.kind==='scroll_down')){
        // Reconfirm the same locally selected tab and permission before
        // releasing a measured result; navigation/Stop may race the call.
        const after=await this.io.get(s.tabId),allowed=await this.io.granted(after);
        if(epoch!==this.epoch||this.session!==s||!s.active||!s.matches(after,allowed,this.io.now())){this.revoke();return no('outcome_unknown');}
        // Same URL can reload with a different documentId before onUpdated is
        // delivered. Ask top frame for identity only, never inspect page content.
        if(out?.result?.status==='verified_scroll'){
          const witness=await this.io.dom(after,null,'document_probe');
          if(epoch!==this.epoch||this.session!==s||!s.active||witness?.documentId!==s.documentId||witness.documentId!==out.documentId||
             !exact(witness.result,['ok','status'])||witness.result.ok!==true||witness.result.status!=='document_current'){
            this.revoke();return no('outcome_unknown');
          }
        }
      }
      const controls=action?[]:out?.result?.controls;
      if(!out?.result?.ok||!s.complete(m.seq,out.documentId,controls,this.io.now())){this.revoke();return no(action?'outcome_unknown':'observation_failed');}
      // Never pass browser-side arbitrary result fields into the MCP transport.
      if(action){
        const scroll=m.kind==='scroll_up'||m.kind==='scroll_down';
        // Only the typed scroll operation reports a synchronous measured viewport
        // result; never promote an arbitrary website/invoke/text response.
        const verified=scroll&&exact(out.result,['ok','status','mustObserveAgain'])&&out.result.status==='verified_scroll'&&out.result.mustObserveAgain===true;
        return {ok:true,status:verified?'verified_scroll':'dispatched_unverified',mustObserveAgain:true};
      }
      return {ok:true,status:'observed',controls:controls.map(c=>({ref:c.ref,name:typeof c.name==='string'?c.name.slice(0,160):'',actions:[...c.actions]}))};
    }catch{const action=m?.op==='action';this.revoke();return no(action?'outcome_unknown':'unavailable');}
    finally{this.busy=false;}
  }
}
