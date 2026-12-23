import {PGlite} from '../pgqa/node_modules/@electric-sql/pglite/dist/index.js';
import {generateKeyPair,SignJWT} from 'jose';
import {makeHandler,configFromEnv} from './server.mjs';
import fs from 'node:fs/promises';import assert from 'node:assert/strict';
const A='11111111-1111-4111-8111-111111111111',B='22222222-2222-4222-8222-222222222222',M='33333333-3333-4333-8333-333333333333',N='44444444-4444-4444-8444-444444444444',MS='55555555-5555-4555-8555-555555555555',NS='66666666-6666-4666-8666-666666666666',BS='77777777-7777-4777-8777-777777777777';
const db=new PGlite();await db.exec(`create role anon nologin;create role authenticated nologin;create role service_role nologin;
 create schema auth;create table auth.oauth_clients(id uuid primary key,deleted_at timestamptz);
 create table auth.sessions(id uuid primary key,user_id uuid not null,oauth_client_id uuid,not_after timestamptz);
 insert into auth.oauth_clients values('${M}',null),('${N}',null);
 insert into auth.sessions values('${MS}','${A}','${M}',null),('${NS}','${A}','${N}',null),('${BS}','${B}','${M}',null);`);
await db.exec(await fs.readFile(new URL('../proposed_queue.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../../WindowActions/LaunchOnlyPrototype/DatabaseFixture/prototype_migration.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../VisualFixture/visual_migration.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../VisualFixture/coordinate_diagnostic_migration.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../VisualFixture/frame_diagnostic_migration.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../VisualFixture/coordinate_receipt_deadline_migration.sql',import.meta.url),'utf8'));
await db.exec(await fs.readFile(new URL('../VisualFixture/app_launch_migration.sql',import.meta.url),'utf8'));
await db.query('insert into opsdock_private.config(mcp_client,native_client) values($1,$2)',[M,N]);
const f=async(name,args)=>(await db.query('select opsdock_private.'+name+'('+args.map((_,i)=>'$'+(i+1)).join(',')+') as value',args)).rows[0].value;
const conf=configFromEnv({OPSDOCK_ORIGIN:'https://opsdock-example.invalid',SUPABASE_URL:'https://abcdefghijklmnopqrst.supabase.co',OPSDOCK_MCP_CLIENT:M,OPSDOCK_ENROLL_CLIENT:N,OPSDOCK_CODE_PEPPER:'9'.repeat(64),OPSDOCK_JWT_ALG:'ES256',OPSDOCK_WEB_ENABLED:'true',OPSDOCK_VISUAL_COORDINATE_ENABLED:'true',OPSDOCK_LAUNCH_ONLY_ENABLED:'true',OPSDOCK_INVOKE_SEQUENCE_ENABLED:'true',OPSDOCK_INVOKE_SEQUENCE_VERIFY_ENABLED:'true',OPSDOCK_MULTILINE_EDITOR_ENABLED:'true'});
const kp=await generateKeyPair('ES256');
const mint=(role,sub=A,sid=role==='mcp'?MS:NS,aud=role==='mcp'?conf.mcp:conf.enroll)=>new SignJWT({client_id:role==='mcp'?M:N,role:'authenticated',session_id:sid}).setProtectedHeader({alg:'ES256',kid:'test'}).setIssuer(conf.issuer).setAudience(aud).setSubject(sub).setIssuedAt().setExpirationTime('5m').sign(kp.privateKey);
const mcp=await mint('mcp'),native=await mint('native'),other=await mint('mcp',B,BS),wrong=await mint('mcp',A,MS,'authenticated');
const handler=makeHandler(conf,f,kp.publicKey);
const call=(path,body={},token=null,source='127.0.0.1')=>handler({method:'POST',path,body,token,source,query:false});
let n=0;const yes=(v,name)=>{assert(v,name);n++;console.log('PASS '+name)};
const rpc=(op,args={})=>({jsonrpc:'2.0',id:1,method:'tools/call',params:{name:'semantic_'+op,arguments:args}});

const list={jsonrpc:'2.0',id:1,method:'tools/list'},val=r=>JSON.parse(r.body.result.content[0].text);
const refs=['c-'+'a'.repeat(32),'c-'+'b'.repeat(32),'c-'+'a'.repeat(32)],op='invoke_sequence',tool='semantic_'+op;
const receipt=(status,dispatched,last_status)=>({ok:status==='dispatched_unverified',status,requested:refs.length,dispatched,last_status,mustObserveAgain:true,retry:false});
async function take(arm){for(let i=0;i<80;i++){const r=await call('/agent',{op:'poll',lease:arm.lease},arm.agent_token);if(r.body.job)return r.body.job;await new Promise(r=>setTimeout(r,20))}throw Error('fixture job unavailable')}
async function finish(arm,job,response){return call('/agent',{op:'complete',lease:arm.lease,id:job.id,response},arm.agent_token)}

import {randomBytes,randomUUID,createPublicKey,publicEncrypt,constants,createCipheriv} from 'node:crypto';
import {frameAAD,validateEncryptedFrame} from './frame-encryption.mjs';
import visualQA from './synthetic_fixture.cjs';
function encrypted(arm,job,mutateMeta={}){
 const data=visualQA.sample({authenticatedSubject:'qa',qaSubject:'qa',secret:randomBytes(32)},{intent:'synthetic_visual_qa'}).content[1].data;
 const raw=Buffer.from(data,'base64'),meta={frame_id:randomUUID(),width:428,height:168,sourceWidth:856,sourceHeight:336,expiresInSeconds:15,capturedAtUnixMs:Date.now(),mimeType:'image/png',...mutateMeta};
 const aes=randomBytes(32),iv=randomBytes(12),cipher=createCipheriv('aes-256-gcm',aes,iv);
 cipher.setAAD(frameAAD(arm.lease,job.id,meta));const sealed=Buffer.concat([cipher.update(raw),cipher.final()]);const key=publicEncrypt({key:createPublicKey({key:Buffer.from(job.request.frame_key,'base64'),format:'der',type:'spki'}),padding:constants.RSA_PKCS1_OAEP_PADDING,oaepHash:'sha256'},aes);
 aes.fill(0);raw.fill(0);
 return {data,response:{ok:true,status:'frame',frame:{...meta,encrypted:{alg:'RSA-OAEP-256+A256GCM',key:key.toString('base64'),iv:iv.toString('base64'),tag:cipher.getAuthTag().toString('base64'),data:sealed.toString('base64')}}}};
}
async function start(arm){const wait=call('/mcp',rpc('start'),mcp);const job=await take(arm);assert.equal(job.request.op,'start');assert((await finish(arm,job,{ok:true,status:'active'})).body.ok);assert(val(await wait).ok)}
async function beginAction(arm,verification,response=receipt('dispatched_unverified',3,'verified')){
 const wait=call('/mcp',rpc(op,{refs,verification}),mcp),job=await take(arm);
 yes(job.request.op==='action'&&job.request.kind===op&&JSON.stringify(job.request.refs)===JSON.stringify(refs)&&Object.keys(job.request).length===3,'existing strict action job; no verification field');
 yes((await finish(arm,job,response)).body.ok,'existing native receipt');
 return {wait,job};
}
try{
 const off=makeHandler({...conf,sequenceVerificationEnabled:false},f,kp.publicKey);
 const old=(await off({method:'POST',path:'/mcp',body:list,token:mcp})).body.result.tools.find(t=>t.name===tool);
 yes(!('verification'in old.inputSchema.properties),'flag off old exact schema');
 yes((await off({method:'POST',path:'/mcp',body:rpc(op,{refs,verification:'frame'}),token:mcp})).body.error.code===-32602,'flag off rejects verification');
 const enabled=(await call('/mcp',list,mcp)).body.result.tools.find(t=>t.name===tool);
 yes(enabled.inputSchema.properties.verification.enum.join(',')==='none,observe,frame','feature flag additive enum');
 for(const a of [{refs,verification:'desktop'},{refs,verification:true},{refs,verification:null},{refs,verification:'frame',scope:'desktop'},{refs,verification:'frame',window:'other'}])
   yes((await call('/mcp',rpc(op,a),mcp)).body.error.code===-32602,'reject invalid/privilege widening');
 const noVisual=makeHandler({...conf,visualEnabled:false},f,kp.publicKey);
 yes(val(await noVisual({method:'POST',path:'/mcp',body:rpc(op,{refs,verification:'frame'}),token:mcp})).status==='frame_disabled','runtime frame disabled before dispatch');
 const begin=(await call('/device/start')).body;
 yes((await call('/device/claim',{user_code:begin.user_code},native)).body.status==='claimed','native claim');
 const link=(await call('/device/poll',{request_id:begin.request_id,poll_secret:begin.poll_secret})).body;
 const q={device_id:link.device_id,arm_nonce:'a'.repeat(64)};
 const arm=(await call('/device/arm-visual',{...q,coordinate_enabled:true},link.device_token)).body;
 await start(arm);
 // Optional none preserves V22 receipt and no extra job.
 const no=await beginAction(arm,'none');yes((await no.wait).body.result.content[0].text.includes('dispatched_unverified')&&!('verification'in val(await no.wait)),'none old receipt unchanged');
 // A fresh existing Observe job is sequentially queued and attached as evidence.
 const obs=await beginAction(arm,'observe'),oj=await take(arm);yes(oj.request.op==='observe'&&Object.keys(oj.request).length===1,'existing separate observe job');
 const controls=[{ref:'c-'+'3'.repeat(32),name:'Fresh visible result 89',role:'Button',actions:['invoke']}];
 yes((await finish(arm,oj,{ok:true,status:'observed',controls,singleUse:true,truncated:false,expiresInSeconds:30})).body.ok,'observe completion');
 const ov=val(await obs.wait);yes(ov.ok&&ov.status==='dispatched_unverified'&&ov.verification.available&&ov.verification.observation.controls[0].name.includes('89'),'fresh observed evidence separate from dispatch');
 // Actual production-equivalent authenticated decrypt+delivery confirmation.
 const img=await beginAction(arm,'frame'),fj=await take(arm);yes(fj.request.op==='frame'&&Object.keys(fj.request).length===2,'current frame grant path, encrypted key only');
 const enc=encrypted(arm,fj);yes(validateEncryptedFrame(enc.response),'synthetic encrypted frame valid');
 yes((await finish(arm,fj,enc.response)).body.ok,'frame completion');
 const m=(await img.wait).body.result;yes(m.structuredContent.status==='dispatched_unverified'&&m.structuredContent.verification.available&&m.content.some(c=>c.type==='image'&&c.data===enc.data),'inline image and exact frame metadata; no verified status from image');
 const delivered=(await db.query('select frame_delivered from opsdock_private.lease where lease_id=$1',[arm.lease])).rows[0];yes(delivered.frame_delivered,'existing DB confirm_frame_delivery still required');
 // Partial/unknown dispatch never queues verification.
 for(const rec of [receipt('partial',1,'target_changed'),receipt('outcome_unknown',1,'outcome_unknown')]){
   const a=await beginAction(arm,'frame',rec),r=val(await a.wait);yes(!r.ok&&!r.verification.available&&r.verification.status==='sequence_not_fully_dispatched','no verification after failed dispatch');
 }
 // Native frame failure yields dispatch evidence only, not a second attempt.
 const ff=await beginAction(arm,'frame'),ffj=await take(arm);await finish(arm,ffj,{ok:false,status:'frame_unavailable'});
 const fr=val(await ff.wait);yes(fr.ok&&fr.status==='dispatched_unverified'&&!fr.verification.available&&fr.retry===false,'frame failure not retried; dispatch only');
 // Stop while verifier is pending: no image leaks, stale completion rejected.
 const ss=await beginAction(arm,'frame'),sj=await take(arm),late=encrypted(arm,sj);
 const stop=call('/mcp',rpc('stop'),mcp),stopJob=await take(arm);yes(stopJob.request.op==='stop','Stop preempts in-flight verification');
 yes((await finish(arm,sj,late.response)).status===409,'late frame completion rejected');
 await finish(arm,stopJob,{ok:true,status:'stopped'});yes(val(await stop).status==='stopped','Stop confirmed');
 const sr=(await ss.wait).body.result;yes(!sr.content.some(x=>x.type==='image')&&JSON.parse(sr.content[0].text).verification.available===false,'no frame delivered after Stop');
 const ordinary=(await call('/device/arm',{...q,arm_nonce:'b'.repeat(64)},link.device_token)).body;await start(ordinary);
 const denied=await beginAction(ordinary,'frame'),nr=val(await denied.wait);
 yes(nr.ok&&!nr.verification.available&&nr.verification.status==='verification_not_queued','frame grant not implied by sequence');
 console.log(n+' sequence verification prototype checks passed');
}finally{await db.close()}
