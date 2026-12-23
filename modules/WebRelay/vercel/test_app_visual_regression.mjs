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
 yes((await off({method:'POST',path:'/mcp',body:list,token:mcp})).body.result.tools.length===8,'default eight tools');
 yes((await off({method:'POST',path:'/device/arm-visual',body:{},token:null})).status===503,'default visual route disabled');
 const tools=(await call('/mcp',list,mcp)).body.result.tools;yes(tools.length===13&&new Set(tools.map(x=>x.name)).size===13,'eight + launch + four unique coordinate tools');
 yes(tools.find(t=>t.name==='semantic_scroll').inputSchema.properties.wheel.enum.join(',')==='-360,-240,-120,120,240,360','typed bounded scroll');
 const init=(await call('/mcp',{jsonrpc:'2.0',id:1,method:'initialize'},mcp)).body.result;yes(init.instructions.length<=512&&init.instructions.includes('A dispatch is not verified'),'bounded truthful guidance');
 yes((await call('/mcp',list,wrong)).status===401,'wrong OAuth audience');
 yes(val(await call('/mcp',rpc('frame'),mcp)).status==='idle','idle no frame');
 const begin=(await call('/device/start')).body;yes((await call('/device/claim',{user_code:begin.user_code},native)).body.status==='claimed','synthetic native claim');
 const link=(await call('/device/poll',{request_id:begin.request_id,poll_secret:begin.poll_secret})).body;
 const args={device_id:link.device_id,arm_nonce:'a'.repeat(64),coordinate_enabled:true};
 yes((await call('/device/arm-visual',args,mcp)).status===401,'MCP cannot arm visual');
 yes((await call('/device/arm-visual',args,'0'.repeat(64))).status===401,'wrong device token');
 yes((await call('/device/arm-visual',{...args,coordinate_enabled:'true'},link.device_token)).status===400,'typed local coordinate consent');
 yes((await call('/device/arm-visual',{...args,scope:'desktop'},link.device_token)).status===401,'scope widening rejected');
 const ordinary=(await call('/device/arm',{device_id:link.device_id,arm_nonce:'b'.repeat(64)},link.device_token)).body;
 yes(val(await call('/mcp',rpc('frame'),mcp)).status==='denied','ordinary scope cannot frame');
 yes((await trip(ordinary,'start',{}, {ok:true,status:'active'})).ok,'ordinary start intact');
 yes((await trip(ordinary,'observe',{}, {ok:true,status:'observed'})).ok,'ordinary observe intact');
 const arm=(await call('/device/arm-visual',args,link.device_token)).body;yes(arm.lease&&arm.agent_token,'visual grant separate');
 yes((await call('/device/arm-visual',args,link.device_token)).status===401,'arm nonce replay denied');
 yes(val(await call('/mcp',rpc('frame'),other)).status==='idle','cross-account denied');
 yes(val(await call('/mcp',rpc('frame'),mcp)).status==='denied','start required');
 yes((await trip(arm,'start',{}, {ok:true,status:'active'})).ok,'visual active receipt');
 for(const status of ['coordinate_scope_required','coordinate_unavailable','frame_expired','target_changed']){const result=await trip(arm,'frame',{}, {ok:false,status,detail:'PRIVATE TITLE',retry:true});assert.deepEqual(result,{ok:false,status,retry:false});yes(true,'native frame error preserved '+status);}
 const badReason=await trip(arm,'frame',{}, {ok:false,status:'frame_rejected',reason:'PRIVATE TITLE',retry:true});yes(badReason.reason==='database_rejected'&&!JSON.stringify(badReason).includes('PRIVATE TITLE'),'unknown error sanitized');
 const staleWait=call('/mcp',rpc('frame'),mcp),staleJob=await take(arm),stale=encrypted(arm,staleJob,{capturedAtUnixMs:Date.now()-20000});await finish(arm,staleJob,stale.response);const staleResult=val(await staleWait);yes(staleResult.reason==='frame_timestamp_invalid'&&!staleResult.retry,'SQL rejects expired frame with bounded reason');

 yes((await call('/mcp',rpc('frame',{frame_key:'attacker'}),mcp)).body.error.code===-32602,'model cannot set public key');
 yes(val(await call('/mcp',rpc('open_url',{url:'https://www.youtube.com/'}),mcp)).status==='denied','visual scope cannot launch');
 const fakeID=randomUUID();yes(val(await call('/mcp',rpc('click',{frame_id:fakeID,x:0,y:0}),mcp)).status==='denied','unknown witness denied');
 const f1=await frame(arm);yes(f1.width===428&&f1.height===168&&f1.sourceWidth===856&&f1.coordinateOrigin==='top_left_display_pixel'&&f1.oneAction,'geometry and one-action metadata');
 yes((await call('/mcp',rpc('click',{frame_id:f1.frame_id,x:0.5,y:1}),mcp)).body.error.code===-32602,'fractional pixel rejected');
 yes(val(await call('/mcp',rpc('click',{frame_id:f1.frame_id,x:428,y:0}),mcp)).status==='denied','pixel outside exact frame denied');
 yes((await call('/mcp',rpc('scroll',{frame_id:f1.frame_id,x:1,y:1,wheel:1200}),mcp)).body.error.code===-32602,'oversized scroll denied');
 yes((await call('/mcp',rpc('click',{frame_id:f1.frame_id,x:1,y:1,kind:'drag'}),mcp)).body.error.code===-32602,'no arbitrary operation kind');
 const paw=call('/mcp',rpc('click',{frame_id:f1.frame_id,x:10,y:11}),mcp),job=await take(arm);
 yes(job.request.op==='coordinate'&&job.request.kind==='click'&&job.request.frame_id===f1.frame_id&&job.request.x===10,'typed click maps exact native wire');
 yes((await finish(arm,job,{ok:true,status:'dispatched_unverified',mustObserveAgain:true,loaded_verified:true})).body.ok,'coordinate completion accepted');
 const click=val(await paw);yes(click.ok&&click.status==='dispatched_unverified'&&click.mustObserveAgain&&!click.retry&&!('loaded_verified'in click),'dispatch explicitly unverified');
 yes(val(await call('/mcp',rpc('click',{frame_id:f1.frame_id,x:10,y:11}),mcp)).status==='denied','same frame replay denied');
 const f2=await frame(arm);const drag=call('/mcp',rpc('drag',{frame_id:f2.frame_id,x:1,y:2,to_x:427,to_y:167}),mcp),j2=await take(arm);
 yes(j2.request.kind==='drag'&&j2.request.to_x===427&&j2.request.to_y===167,'typed drag exact endpoint');
 await finish(arm,j2,{ok:true,status:'dispatched_unverified',mustObserveAgain:true});yes(val(await drag).ok,'drag dispatch receipt');
 const f3=await frame(arm);const scroll=call('/mcp',rpc('scroll',{frame_id:f3.frame_id,x:1,y:2,wheel:-360}),mcp),j3=await take(arm);
 yes(j3.request.kind==='scroll'&&j3.request.wheel===-360,'typed scroll exact delta');await finish(arm,j3,{ok:true,status:'dispatched_unverified',mustObserveAgain:true});await scroll;
 const f4=await frame(arm);const dbl=call('/mcp',rpc('double_click',{frame_id:f4.frame_id,x:3,y:4}),mcp),j4=await take(arm);
 yes(j4.request.kind==='double_click','typed double-click exact');await finish(arm,j4,{ok:true,status:'dispatched_unverified',mustObserveAgain:true});await dbl;
 // Receipt diagnostics must be bounded and never permit blind replay.
 for(const reason of ['frame_expired','frame_changed','scope_changed','target_unavailable','input_blocked','access_revoked','busy','invalid_request','unsupported_gesture']){
   const diagFrame=await frame(arm),wait=call('/mcp',rpc('click',{frame_id:diagFrame.frame_id,x:1,y:1}),mcp),diagJob=await take(arm);
   yes((await finish(arm,diagJob,{ok:false,status:'not_dispatched',reason,detail:'PRIVATE TITLE',retry:true})).body.ok,'native refusal completes');
   assert.deepEqual(val(await wait),{ok:false,retry:false,reason,status:'not_dispatched',mustObserveAgain:true});yes(true,'bounded pre-dispatch '+reason);
   yes(val(await call('/mcp',rpc('click',{frame_id:diagFrame.frame_id,x:1,y:1}),mcp)).status==='denied','refusal consumes witness');
 }
 for(const receipt of [{ok:false,status:'not_dispatched',reason:'PRIVATE TITLE'},{ok:false,status:'outcome_unknown',reason:'input_blocked'},{ok:true,status:'not_dispatched',reason:'input_blocked'},{ok:'false',status:'not_dispatched',reason:'input_blocked'}]){
   const diagFrame=await frame(arm),wait=call('/mcp',rpc('click',{frame_id:diagFrame.frame_id,x:1,y:1}),mcp),diagJob=await take(arm);
   await finish(arm,diagJob,receipt);const out=val(await wait);
   yes(out.status==='outcome_unknown'&&!out.ok&&!out.retry&&!('reason'in out),'malformed/uncertain receipt remains unknown');
 }
 // A plaintext frame sent by a malicious/buggy native agent is never persisted.
 const plainWait=call('/mcp',rpc('frame'),mcp),plainJob=await take(arm),plain=encrypted(arm,plainJob);
 const {encrypted:ignored,...meta}=plain.response.frame;yes((await finish(arm,plainJob,{ok:true,status:'frame',frame:{...meta,data:plain.data}})).body.ok,'plaintext rejected and sanitized completion');
 const plainResult=(await plainWait).body.result;yes(plainResult.isError&&plainResult.structuredContent.reason==='envelope_invalid'&&(await db.query('select response is null as cleared from opsdock_private.job where id=$1',[plainJob.id])).rows[0].cleared,'no plaintext frame returned or stored');
 const brokenWait=call('/mcp',rpc('frame'),mcp),brokenJob=await take(arm),broken=encrypted(arm,brokenJob);broken.response.frame.encrypted.tag=Buffer.alloc(16).toString('base64');
 await finish(arm,brokenJob,broken.response);const brokenResult=(await brokenWait).body.result;yes(brokenResult.isError&&brokenResult.structuredContent.reason==='decrypt_failed','tampered tag rejected with bounded reason');
 yes(val(await call('/mcp',rpc('click',{frame_id:broken.response.frame.frame_id,x:1,y:1}),mcp)).status==='denied','unverified ciphertext cannot authorize coordinate');
 const exp=await frame(arm);await db.query("update opsdock_private.lease set frame_expires=now()-interval '1 second' where lease_id=$1",[arm.lease]);
 yes(val(await call('/mcp',rpc('click',{frame_id:exp.frame_id,x:1,y:1}),mcp)).status==='denied','expired witness denied');
 const last=await frame(arm);const pending=call('/mcp',rpc('click',{frame_id:last.frame_id,x:1,y:1}),mcp),pendingJob=await take(arm);
 const stop=call('/mcp',rpc('stop'),mcp),stopJob=await take(arm);yes(stopJob.request.op==='stop','Stop preempts coordinate');
 yes((await finish(arm,pendingJob,{ok:true,status:'dispatched_unverified',mustObserveAgain:true})).status===409,'late coordinate completion rejected');
 await finish(arm,stopJob,{ok:true,status:'stopped'});yes(val(await stop).status==='stopped'&&!val(await pending).ok,'Stop wins, no late result');
 yes(val(await call('/mcp',rpc('frame'),mcp)).status==='idle','no frame after Stop');
 const readOnly=(await call('/device/arm-visual',{...args,arm_nonce:'c'.repeat(64),coordinate_enabled:false},link.device_token)).body;await trip(readOnly,'start',{}, {ok:true,status:'active'});
 const rf=await frame(readOnly);yes(val(await call('/mcp',rpc('click',{frame_id:rf.frame_id,x:1,y:1}),mcp)).status==='denied','frame-only grant cannot coordinate');
 await trip(readOnly,'stop',{}, {ok:true,status:'stopped'});
 const launch=(await call('/device/arm-launch',{device_id:link.device_id,arm_nonce:'d'.repeat(64),url:'https://www.youtube.com/'},link.device_token)).body;
 yes(val(await call('/mcp',rpc('frame'),mcp)).status==='denied','launch-only cannot frame');await trip(launch,'start',{}, {ok:true,status:'active'});
 yes((await trip(launch,'open_url',{url:'https://www.youtube.com/'},{ok:true,status:'launch_accepted'})).status==='launch_accepted','existing launch preserved');
 await trip(launch,'stop',{}, {ok:true,status:'stopped'});
 // Direct trusted synthetic DB fixture: prove persistence before consume contains ciphertext only.
 const qarm=(await call('/device/arm-visual',{...args,arm_nonce:'e'.repeat(64)},link.device_token)).body;await trip(qarm,'start',{}, {ok:true,status:'active'});
 const k=generateFrameKey(),jid=randomBytes(32).toString('hex');
 yes(await f('submit',[A,MS,M,qarm.lease,jid,{op:'frame',frame_key:k.frame_key}])==='queued','direct frame fixture queued');
 const qjob=await take(qarm),q=encrypted(qarm,qjob);
 yes((await finish(qarm,qjob,q.response)).body.ok,'direct encrypted response completed');
 const stored=(await db.query('select response,state from opsdock_private.job where id=$1',[jid])).rows[0];
 yes(stored.state==='done'&&stored.response.frame.encrypted.data&&!('data' in stored.response.frame)&&!JSON.stringify(stored.response).includes(q.data),'actual persisted response is ciphertext, no PNG base64');
 yes(!(await f('confirm_frame_delivery',[A,MS,M,qarm.lease,jid,q.response.frame.frame_id])),'witness unavailable before consume/decrypt');
 const delivered=await f('result',[A,MS,M,qarm.lease,jid]);const decoded=decryptFrameResult(delivered.response,k.privateKey,qarm.lease,jid);
 yes(!decoded.isError&&(await f('confirm_frame_delivery',[A,MS,M,qarm.lease,jid,q.response.frame.frame_id])),'delivery confirmation requires consumed job and exact witness');
 yes((await db.query('select response is null as cleared from opsdock_private.job where id=$1',[jid])).rows[0].cleared,'stored ciphertext cleared after consume');
 // Stop wipes metadata as well as preventing new access.
 await trip(qarm,'stop',{}, {ok:true,status:'stopped'});
 yes((await db.query('select frame_id is null and not frame_delivered as cleared from opsdock_private.lease where lease_id=$1',[qarm.lease])).rows[0].cleared,'Stop clears witness metadata');
 const revokeArm=(await call('/device/arm-visual',{...args,arm_nonce:'7'.repeat(64)},link.device_token)).body;await trip(revokeArm,'start',{}, {ok:true,status:'active'});await frame(revokeArm);
 yes((await call('/agent',{op:'revoke',lease:revokeArm.lease},revokeArm.agent_token)).body.ok,'native revoke confirmed');
 yes((await db.query('select frame_id is null and not frame_delivered as cleared from opsdock_private.lease where lease_id=$1',[revokeArm.lease])).rows[0].cleared,'native revoke clears witness metadata');
 // Diagnostic rollback restores exact legacy complete, preserving grant and witness enforcement.
 await db.exec(await fs.readFile(new URL('../VisualFixture/app_launch_rollback.sql',import.meta.url),'utf8'));
 await db.exec(await fs.readFile(new URL('../VisualFixture/coordinate_receipt_deadline_rollback.sql',import.meta.url),'utf8'));
 await db.exec(await fs.readFile(new URL('../VisualFixture/frame_diagnostic_rollback.sql',import.meta.url),'utf8'));
 await db.exec(await fs.readFile(new URL('../VisualFixture/coordinate_diagnostic_rollback.sql',import.meta.url),'utf8'));
 const rbArm=(await call('/device/arm-visual',{...args,arm_nonce:'8'.repeat(64)},link.device_token)).body;await trip(rbArm,'start',{}, {ok:true,status:'active'});
 const rbFrame=await frame(rbArm),rbWait=call('/mcp',rpc('click',{frame_id:rbFrame.frame_id,x:1,y:1}),mcp),rbJob=await take(rbArm);
 await finish(rbArm,rbJob,{ok:false,status:'not_dispatched',reason:'frame_changed'});yes(val(await rbWait).status==='outcome_unknown','diagnostic rollback restores conservative legacy outcome');
 await trip(rbArm,'stop',{}, {ok:true,status:'stopped'});
 // Rollback in isolated DB only: no loss of native device or ordinary/launch capability.
 await db.exec(await fs.readFile(new URL('../VisualFixture/visual_rollback.sql',import.meta.url),'utf8'));
 yes((await db.query('select count(*)::int as n from opsdock_private.device')).rows[0].n===1,'rollback preserves device');
 const old=(await call('/device/arm',{device_id:link.device_id,arm_nonce:'f'.repeat(64)},link.device_token)).body;yes((await trip(old,'start',{}, {ok:true,status:'active'})).ok,'ordinary arm works after rollback');
 console.log(n+' isolated encrypted visual relay checks passed; no actual screen, coordinates or network used');
}finally{await db.close()}
