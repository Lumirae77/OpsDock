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
  // One standard-mode top-level document viewport, never an iframe, arbitrary
  // nested scroller, global mouse or keyboard. No page text or coordinates in
  // the synthetic scroll control. Explicitly refuse hidden/modal/snap contexts.
  const scrollKind=k=>k==='scroll_up'||k==='scroll_down';
  function scrollState(el){
    if(window!==window.top||document.visibilityState!=='visible'||document.compatMode!=='CSS1Compat'||
      !el||el!==document.documentElement||el!==document.scrollingElement||!el.isConnected||el.ownerDocument!==document||
      document.querySelector(':modal')||document.querySelector('[aria-modal="true"]'))return null;
    const style=getComputedStyle(el),body=document.body?getComputedStyle(document.body):null;
    const hidden=s=>s.visibility!=='visible'||s.display==='none'||!Number.isFinite(Number(s.opacity))||Number(s.opacity)<=0;
    if(hidden(style)||['hidden','clip'].includes(style.overflowY)||style.scrollSnapType!=='none'||
      (body&&(hidden(body)||['hidden','clip'].includes(body.overflowY)||body.scrollSnapType!=='none')))return null;
    const top=el.scrollTop,left=el.scrollLeft,view=el.clientHeight,height=el.scrollHeight;
    if(![top,left,view,height].every(Number.isFinite)||view<2||view>32768||height<view||height>100000000)return null;
    const max=height-view;if(top<0||top>max+1)return null;
    return {top,left,view,height,max};
  }
  function scrollActions(state){const a=[];if(state&&state.top>1)a.push('scroll_up');if(state&&state.top<state.max-1)a.push('scroll_down');return a;}
  const opaque=()=>Array.from(crypto.getRandomValues(new Uint8Array(16)),b=>b.toString(16).padStart(2,'0')).join('');
  // Internal content-free top-frame identity witness. Never exported as a wire action.
  if(op==='document_probe')return {ok:true,status:'document_current'};
  if(op==='stop'){delete globalThis[key];return {ok:true,status:'stopped'};}
  if(op==='observe'){
    const items=new Map(),controls=[];
    const root=document.scrollingElement,scroll=scrollState(root),directions=scrollActions(scroll);
    if(directions.length){const ref=opaque(),name='Page scroll';items.set(ref,{el:root,name,actions:directions,scroll:true});controls.push({ref,name,actions:directions});}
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
  if(hit?.scroll===true){
    if(!scrollKind(request.kind)||request.text!==undefined||!hit.actions.includes(request.kind))return deny('element_changed');
    const el=hit.el,before=scrollState(el);
    if(!scrollActions(before).includes(request.kind))return deny('scroll_boundary_or_changed');
    // One bounded 80% viewport step, capped at 800 CSS pixels. Instant avoids
    // smooth-animation uncertainty; snap contexts refused above. No second call.
    const delta=Math.min(800,Math.max(1,Math.floor(before.view*.8)))*(request.kind==='scroll_down'?1:-1);
    const target=Math.min(before.max,Math.max(0,before.top+delta));
    el.scrollTo({top:target,left:before.left,behavior:'instant'});
    const after=scrollState(el);
    const moved=after&&after.view===before.view&&after.height===before.height&&Math.abs(after.left-before.left)<=1&&
      Math.sign(delta)*(after.top-before.top)>0.5&&Math.abs(after.top-target)<=1;
    return {ok:true,status:moved?'verified_scroll':'dispatched_unverified',mustObserveAgain:true};
  }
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
