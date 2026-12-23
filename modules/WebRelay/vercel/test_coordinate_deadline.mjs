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
await db.query('insert into opsdock_private.config(mcp_client,native_client) values($1,$2)',[M,N]);
const f=async(name,args)=>(await db.query('select opsdock_private.'+name+'('+args.map((_,i)=>'$'+(i+1)).join(',')+') as value',args)).rows[0].value;
const conf=configFromEnv({OPSDOCK_ORIGIN:'https://opsdock-example.invalid',SUPABASE_URL:'https://abcdefghijklmnopqrst.supabase.co',OPSDOCK_MCP_CLIENT:M,OPSDOCK_ENROLL_CLIENT:N,OPSDOCK_CODE_PEPPER:'9'.repeat(64),OPSDOCK_JWT_ALG:'ES256',OPSDOCK_WEB_ENABLED:'true',OPSDOCK_VISUAL_COORDINATE_ENABLED:'true',OPSDOCK_LAUNCH_ONLY_ENABLED:'true'});
const kp=await generateKeyPair('ES256');
const mint=(role,sub=A,sid=role==='mcp'?MS:NS,aud=role==='mcp'?conf.mcp:conf.enroll)=>new SignJWT({client_id:role==='mcp'?M:N,role:'authenticated',session_id:sid}).setProtectedHeader({alg:'ES256',kid:'test'}).setIssuer(conf.issuer).setAudience(aud).setSubject(sub).setIssuedAt().setExpirationTime('5m').sign(kp.privateKey);
const mcp=await mint('mcp'),native=await mint('native'),other=await mint('mcp',B,BS),wrong=await mint('mcp',A,MS,'authenticated');
const handler=makeHandler(conf,f,kp.publicKey);
const call=(path,body={},token=null,source='127.0.0.1')=>handler({method:'POST',path,body,token,source,query:false});
let n=0;const yes=(v,name)=>{assert(v,name);n++;console.log('PASS '+name)};
const rpc=(op,args={})=>({jsonrpc:'2.0',id:1,method:'tools/call',params:{name:'semantic_'+op,arguments:args}});
import {randomBytes,randomUUID,createPublicKey,publicEncrypt,constants,createCipheriv} from 'node:crypto';
import {createRequire} from 'node:module';
import {frameAAD,validateFrameKey,validateEncryptedFrame,generateFrameKey,decryptFrameResult} from './frame-encryption.mjs';
const require=createRequire(import.meta.url),{sample}=require('./synthetic_fixture.cjs');
const list={jsonrpc:'2.0',id:1,method:'tools/list'},val=r=>JSON.parse(r.body.result.content[0].text);
const off=makeHandler({...conf,visualEnabled:false,launchEnabled:false},f,kp.publicKey);
async function take(arm){for(let i=0;i<80;i++){const r=await call('/agent',{op:'poll',lease:arm.lease},arm.agent_token);if(r.body.job)return r.body.job;await new Promise(r=>setTimeout(r,20))}throw Error('fixture job unavailable')}
async function finish(arm,job,response){return call('/agent',{op:'complete',lease:arm.lease,id:job.id,response},arm.agent_token)}
async function trip(arm,op,args,response){const wait=call('/mcp',rpc(op,args),mcp),job=await take(arm);assert.equal(job.request.op,op);assert((await finish(arm,job,response)).body.ok);return val(await wait)}
function encrypted(arm,job,mutateMeta={}){
 const data=sample({authenticatedSubject:'qa',qaSubject:'qa',secret:randomBytes(32)},{intent:'synthetic_visual_qa'}).content[1].data;
 const raw=Buffer.from(data,'base64'),meta={frame_id:randomUUID(),width:428,height:168,sourceWidth:856,sourceHeight:336,expiresInSeconds:15,capturedAtUnixMs:Date.now(),mimeType:'image/png',...mutateMeta};
 const aes=randomBytes(32),iv=randomBytes(12),cipher=createCipheriv('aes-256-gcm',aes,iv);
 cipher.setAAD(frameAAD(arm.lease,job.id,meta));const sealed=Buffer.concat([cipher.update(raw),cipher.final()]);const key=publicEncrypt({key:createPublicKey({key:Buffer.from(job.request.frame_key,'base64'),format:'der',type:'spki'}),padding:constants.RSA_PKCS1_OAEP_PADDING,oaepHash:'sha256'},aes);
 aes.fill(0);raw.fill(0);
 return {data,response:{ok:true,status:'frame',frame:{...meta,encrypted:{alg:'RSA-OAEP-256+A256GCM',key:key.toString('base64'),iv:iv.toString('base64'),tag:cipher.getAuthTag().toString('base64'),data:sealed.toString('base64')}}}};
}
async function frame(arm){const wait=call('/mcp',rpc('frame'),mcp),job=await take(arm);yes(job.request.op==='frame'&&validateFrameKey(job.request.frame_key)&&Object.keys(job.request).length===2,'native frame job only public SPKI');const q=encrypted(arm,job);yes(validateEncryptedFrame(q.response)&&!JSON.stringify(q.response).includes(q.data),'encrypted frame only');yes((await finish(arm,job,q.response)).body.ok,'ciphertext completion');const r=(await wait).body.result;
 yes(!r.isError&&r.content.some(c=>c.type==='image'&&c.mimeType==='image/png'&&c.data===q.data)&&r.structuredContent.frame_id===q.response.frame.frame_id,'canonical inline PNG exact bytes + geometry');yes((await db.query('select response is null as cleared,state from opsdock_private.job where id=$1',[job.id])).rows[0].cleared,'ciphertext cleared on consume');return r.structuredContent;}

try{
 const begin=(await call('/device/start')).body;
 yes((await call('/device/claim',{user_code:begin.user_code},native)).body.status==='claimed','linked native');
 const link=(await call('/device/poll',{request_id:begin.request_id,poll_secret:begin.poll_secret})).body;
 const args={device_id:link.device_id,arm_nonce:'a'.repeat(64),coordinate_enabled:true};
 const arm=(await call('/device/arm-visual',args,link.device_token)).body;
 await trip(arm,'start',{}, {ok:true,status:'active'});
 async function shorten(){const f=await frame(arm); const date=(await db.query("update opsdock_private.lease set frame_expires=clock_timestamp()+interval '2 seconds' where lease_id=$1 returning frame_expires",[arm.lease])).rows[0].frame_expires;return {f,date};}
 const {f,date}=await shorten();
 const pending=call('/mcp',rpc('click',{frame_id:f.frame_id,x:1,y:1}),mcp),job=await take(arm);
 const state=(await db.query('select expires_at,state from opsdock_private.job where id=$1',[job.id])).rows[0];
 yes(new Date(state.expires_at).getTime()-new Date(date).getTime()>25000,'receipt deadline independent of consumed frame admission deadline');
 await new Promise(r=>setTimeout(r,2400));
 await db.query('select opsdock_private.sweep()');yes((await db.query('select not revoked as valid from opsdock_private.lease where lease_id=$1',[arm.lease])).rows[0].valid,'sweep preserves live receipt wait after frame TTL');
 // Fake agent represents local Stopwatch witness already expired, so no input attempted.
 yes((await finish(arm,job,{ok:false,status:'not_dispatched',reason:'frame_expired',detail:'PRIVATE',retry:true})).body.ok,'explicit predispatch refusal can arrive past previous frame TTL');
 assert.deepEqual(val(await pending),{ok:false,status:'not_dispatched',reason:'frame_expired',retry:false,mustObserveAgain:true});yes(true,'exact safe late receipt delivered');
 yes(val(await call('/mcp',rpc('click',{frame_id:f.frame_id,x:1,y:1}),mcp)).status==='denied','old witness still consumed');
 const old=await shorten();await new Promise(r=>setTimeout(r,2400));
 yes(val(await call('/mcp',rpc('click',{frame_id:old.f.frame_id,x:1,y:1}),mcp)).status==='denied','new submission after frame expiry refused');
 // Late poll is allowed only as transport; exact native local witness rejects stale input.
 const late=await shorten();const lateWait=call('/mcp',rpc('click',{frame_id:late.f.frame_id,x:1,y:1}),mcp);
 await new Promise(r=>setTimeout(r,2400));const lateJob=await take(arm);
 yes(lateJob.request.frame_id===late.f.frame_id,'late take preserves exact consumed witness id');
 await finish(arm,lateJob,{ok:false,status:'not_dispatched',reason:'frame_expired'});
 yes(val(await lateWait).reason==='frame_expired','late native rejection remains reportable');
 const sf=await shorten();const stopWait=call('/mcp',rpc('click',{frame_id:sf.f.frame_id,x:1,y:1}),mcp),sj=await take(arm);
 await new Promise(r=>setTimeout(r,2400));
 const stop=call('/mcp',rpc('stop'),mcp),stopJob=await take(arm);yes(stopJob.request.op==='stop','Stop still preempts after old TTL');
 yes((await finish(arm,sj,{ok:false,status:'not_dispatched',reason:'frame_expired'})).status===409,'Stop wins late coordinate completion');
 await finish(arm,stopJob,{ok:true,status:'stopped'});yes(val(await stop).status==='stopped'&&!val(await stopWait).ok,'revoked result withheld');
 // Restore legacy policy and verify exact old frame-clamped job deadline in another grant.
 await db.exec(await fs.readFile(new URL('../VisualFixture/coordinate_receipt_deadline_rollback.sql',import.meta.url),'utf8'));
 const rb=(await call('/device/arm-visual',{...args,arm_nonce:'e'.repeat(64)},link.device_token)).body;await trip(rb,'start',{}, {ok:true,status:'active'});
 const rbf=await frame(rb),legacy=(await db.query("update opsdock_private.lease set frame_expires=clock_timestamp()+interval '3 seconds' where lease_id=$1 returning frame_expires",[rb.lease])).rows[0].frame_expires;
 const rbWait=call('/mcp',rpc('click',{frame_id:rbf.frame_id,x:1,y:1}),mcp),rbJob=await take(rb);
 const rbEnd=(await db.query('select expires_at from opsdock_private.job where id=$1',[rbJob.id])).rows[0].expires_at;
 yes(new Date(rbEnd).getTime()===new Date(legacy).getTime(),'rollback restores exact legacy deadline');
 await finish(rb,rbJob,{ok:false,status:'not_dispatched',reason:'frame_expired'});await rbWait;await trip(rb,'stop',{}, {ok:true,status:'stopped'});
 console.log(n+' coordinate deadline isolated checks passed');
}finally{await db.close()}
