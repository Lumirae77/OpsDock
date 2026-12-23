const validRef=x=>typeof x==='string'&&/^c-[a-f0-9]{32}$/.test(x);
export const invokeSequenceTool={
 name:'semantic_invoke_sequence',
 title:'Press a short sequence of visible buttons',
 description:'For a planned series of 1–12 Invoke buttons in the same authorized single native window, prefer one sequence over repeated tool calls. First semantic_observe, then pass refs from that single fresh snapshot in order, repeating a ref only for an intentional repeated press. No guessed refs, text, coordinates, shell, browser or scope change. Native revalidates every button before dispatch and stops on failure. Dispatch is not verification; observe again to verify. Never retry an uncertain or partial sequence.',
 inputSchema:{type:'object',properties:{refs:{type:'array',minItems:1,maxItems:12,items:{type:'string',minLength:34,maxLength:34,pattern:'^c-[a-f0-9]{32}$'}}},required:['refs'],additionalProperties:false},
 annotations:{readOnlyHint:false,destructiveHint:true,openWorldHint:true}
};
export const invokeSequenceWithVerificationTool={...invokeSequenceTool,description:invokeSequenceTool.description+' Optional verification frame or observe returns one fresh scoped read after full dispatch; inspect it directly for reporting without another observation when readable. Dispatch is not proof of effect. Before the next action obey existing fresh single-use refs/frame rules. It never grants access.',inputSchema:{...invokeSequenceTool.inputSchema,properties:{...invokeSequenceTool.inputSchema.properties,verification:{type:'string',enum:['none','observe','frame']}}}};
export function validSequenceArgs(a,allowVerification=false){
 return a!==null&&typeof a==='object'&&!Array.isArray(a)&&Object.getPrototypeOf(a)===Object.prototype&&(Object.keys(a).length===1||(allowVerification&&Object.keys(a).length===2&&Object.hasOwn(a,'verification')&&['none','observe','frame'].includes(a.verification)))&&Object.hasOwn(a,'refs')&&Array.isArray(a.refs)&&a.refs.length>=1&&a.refs.length<=12&&Array.from(a.refs).every(validRef);
}
const statuses=new Set(['dispatched_unverified','partial','rejected','outcome_unknown']);
const successStatuses=new Set(['verified','dispatched_unverified','dispatched_focus_changed']);
const lastStatuses=new Set([...successStatuses,'rejected','unsupported','target_changed','target_changed_after_dispatch','outcome_unknown','access_revoked','busy','unknown_or_expired_control','local_timeout','operation_failed']);
const unknown=(requested)=>({ok:false,status:'outcome_unknown',requested,dispatched:0,last_status:'outcome_unknown',mustObserveAgain:true,retry:false});
export function sequenceReceipt(r,requested){
 if(!r||typeof r!=='object'||Array.isArray(r)||!statuses.has(r.status)||r.requested!==requested||!Number.isInteger(r.dispatched)||r.dispatched<0||r.dispatched>requested||r.mustObserveAgain!==true||r.retry!==false||!lastStatuses.has(r.last_status))return unknown(requested);
 const full=r.status==='dispatched_unverified'&&r.ok===true&&r.dispatched===requested&&successStatuses.has(r.last_status);
 const partial=r.status==='partial'&&r.ok===false&&r.dispatched>0&&r.dispatched<requested&&!successStatuses.has(r.last_status);
 const rejected=r.status==='rejected'&&r.ok===false&&r.dispatched===0&&!successStatuses.has(r.last_status);
 const uncertain=r.status==='outcome_unknown'&&r.ok===false;
 if(!(full||partial||rejected||uncertain))return unknown(requested);
 return {ok:full,status:r.status,requested,dispatched:r.dispatched,last_status:r.last_status,mustObserveAgain:true,retry:false};
}
