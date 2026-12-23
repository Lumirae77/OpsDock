// Serialized by the consumer extension into its ISOLATED top-frame world.
// The native session must bind tab and document before this function is invoked.
export function browserDom(op, request={}){
  const key='__opsdockConsumerDomV1';
  const deny=reason=>({ok:false,status:'not_dispatched',reason});
  const restricted=/(pass(word)?|otp|one.time|pin.code|credit|card.number|cvv|cvc|secret|token|username|login|account.number|auth|код подтверждения|парол)/i;
  const attr=(el,n)=>el.getAttribute(n)||'';
  const label=el=>{
    const labelled=attr(el,'aria-labelledby').split(/\s+/).filter(Boolean).map(id=>document.getElementById(id)?.innerText||'').join(' ');
    const labels=Array.from(el.labels||[]).map(x=>x.innerText).join(' ');
    const buttonValue=el instanceof HTMLInputElement&&['button','submit','reset'].includes(el.type)?attr(el,'value'):'';
    return (attr(el,'aria-label')||labelled||labels||attr(el,'title')||attr(el,'placeholder')||el.innerText||buttonValue||'').replace(/\s+/g,' ').trim().slice(0,160);
  };
  function visible(el){
    if(!(el instanceof HTMLElement)||!el.isConnected||el.closest('[hidden],[inert],[aria-hidden="true"],[aria-disabled="true"]')||el.matches(':disabled'))return false;
    const r=el.getBoundingClientRect(),s=getComputedStyle(el);
    if(r.width<2||r.height<2||s.visibility!=='visible'||s.display==='none'||s.pointerEvents==='none'||Number(s.opacity)===0)return false;
    const x=(Math.max(0,r.left)+Math.min(innerWidth,r.right))/2,y=(Math.max(0,r.top)+Math.min(innerHeight,r.bottom))/2;
    if(r.bottom<=0||r.right<=0||r.left>=innerWidth||r.top>=innerHeight)return false;
    const hit=document.elementFromPoint(x,y);return !!hit&&(hit===el||el.contains(hit));
  }
  function kinds(el){
    if(!visible(el))return [];
    if(el instanceof HTMLInputElement||el instanceof HTMLTextAreaElement){
      if(el.readOnly)return [];
      if(el instanceof HTMLInputElement&&['button','submit','reset','checkbox','radio'].includes(el.type))return ['invoke'];
      if(el instanceof HTMLInputElement&&!['text','search','url'].includes(el.type))return [];
      const hint=[el.type,el.name,el.id,attr(el,'autocomplete'),attr(el,'aria-label'),attr(el,'placeholder'),label(el)].join(' ');
      if(restricted.test(hint)||el.form?.querySelector('input[type="password"]'))return [];
      return ['set_text'];
    }
    if(el instanceof HTMLAnchorElement){
      try{const u=new URL(el.href,document.baseURI);return ['http:','https:'].includes(u.protocol)&&!u.username&&!u.password?['invoke']:[]}catch{return [];}
    }
    if(el instanceof HTMLButtonElement||['button','checkbox','radio','switch','tab','menuitem'].includes(attr(el,'role')))return ['invoke'];
    return [];
  }
  const opaque=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
  if(op==='stop'){delete globalThis[key];return {ok:true,status:'stopped'};}
  if(op==='observe'){
    const items=new Map(),controls=[];
    for(const el of document.querySelectorAll('button,a[href],input,textarea,[role="button"],[role="checkbox"],[role="radio"],[role="switch"],[role="tab"],[role="menuitem"]')){
      const actions=kinds(el);if(!actions.length)continue;
      const name=label(el);if(!name)continue;
      const ref=opaque();items.set(ref,{el,name,actions});
      controls.push({ref,name,actions});if(controls.length===200)break;
    }
    globalThis[key]={items,expiry:Date.now()+30_000};
    return {ok:true,status:'observed',controls};
  }
  if(op!=='action')return deny('unknown_operation');
  const current=globalThis[key];delete globalThis[key]; // one observation, at most one action
  if(!current||Date.now()>=current.expiry)return deny('observation_expired');
  const hit=current.items.get(request.ref);
  if(!hit||!hit.actions.includes(request.kind)||!kinds(hit.el).includes(request.kind)||label(hit.el)!==hit.name)return deny('element_changed');
  const el=hit.el;
  if(request.kind==='invoke'){
    el.click();return {ok:true,status:'dispatched_unverified',mustObserveAgain:true};
  }
  if(request.kind==='set_text'){
    const t=request.text;if(typeof t!=='string'||t.length>4000||/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/.test(t))return deny('invalid_text');
    const proto=el instanceof HTMLTextAreaElement?HTMLTextAreaElement.prototype:HTMLInputElement.prototype;
    const setter=Object.getOwnPropertyDescriptor(proto,'value')?.set;
    if(!setter)return deny('unsupported_field');
    setter.call(el,t);el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));
    return {ok:true,status:'dispatched_unverified',mustObserveAgain:true};
  }
  return deny('unsupported_action');
}
