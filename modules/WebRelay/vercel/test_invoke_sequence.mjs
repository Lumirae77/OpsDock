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
const conf=configFromEnv({OPSDOCK_ORIGIN:'https://opsdock-example.invalid',SUPABASE_URL:'https://abcdefghijklmnopqrst.supabase.co',OPSDOCK_MCP_CLIENT:M,OPSDOCK_ENROLL_CLIENT:N,OPSDOCK_CODE_PEPPER:'9'.repeat(64),OPSDOCK_JWT_ALG:'ES256',OPSDOCK_WEB_ENABLED:'true',OPSDOCK_VISUAL_COORDINATE_ENABLED:'true',OPSDOCK_LAUNCH_ONLY_ENABLED:'true',OPSDOCK_INVOKE_SEQUENCE_ENABLED:'true',OPSDOCK_MULTILINE_EDITOR_ENABLED:'true'});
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
try {
 const listed=(await call('/mcp',list,mcp)).body.result.tools;
 yes(listed.length===15&&listed.find(x=>x.name===tool)?.inputSchema.properties.refs.maxItems===12,'one additive bounded MCP tool');
 const disabled=makeHandler({...conf,invokeSequenceEnabled:false},f,kp.publicKey);
 yes(!(await disabled({method:'POST',path:'/mcp',body:list,token:mcp})).body.result.tools.some(x=>x.name===tool),'feature flag off hides tool');
 yes((await disabled({method:'POST',path:'/mcp',body:rpc(op,{refs}),token:mcp})).body.error.code===-32602,'feature flag off rejects calls');
 yes((await call('/mcp',rpc(op,{refs}),wrong)).status===401,'wrong OAuth audience');
 yes(val(await call('/mcp',rpc(op,{refs}),mcp)).status==='idle','cannot arm a lease remotely');
 for(const a of [{},{refs:[]},{refs:Array(13).fill(refs[0])},{refs:['a'.repeat(32)]},{refs:['c-'+'A'.repeat(32)]},{refs:[null]},{refs:[{ref:refs[0]}]},{refs:'x'},{refs,scope:'desktop'},{refs,text:'abc'},{refs,x:5},{refs,kind:'invoke'},{refs,window:'other'}])
   yes((await call('/mcp',rpc(op,a),mcp)).body.error.code===-32602,'reject malformed '+JSON.stringify(a).slice(0,60));
 yes((await call('/mcp',rpc('action',{ref:refs[0],kind:'invoke_sequence',refs}),mcp)).body.error.code===-32602,'legacy action tool cannot smuggle a batch');
 const begin=(await call('/device/start')).body;
 yes((await call('/device/claim',{user_code:begin.user_code},native)).body.status==='claimed','native claim');
 const link=(await call('/device/poll',{request_id:begin.request_id,poll_secret:begin.poll_secret})).body;
 const q={device_id:link.device_id,arm_nonce:'a'.repeat(64)};
 const launch=(await call('/device/arm-launch',{...q,url:'https://www.youtube.com/'},link.device_token)).body;
 yes(val(await call('/mcp',rpc(op,{refs}),mcp)).status==='denied','actual DB denies launch-only sequence');
 const arm=(await call('/device/arm-visual',{...q,arm_nonce:'c'.repeat(64),coordinate_enabled:true},link.device_token)).body;
 yes(arm.lease&&arm.agent_token,'locally scoped visual lease');
 yes(val(await call('/mcp',rpc(op,{refs}),other)).status==='idle','cross-account denial');
 const start=call('/mcp',rpc('start'),mcp),startJob=await take(arm);yes(startJob.request.op==='start','start job');yes((await finish(arm,startJob,{ok:true,status:'active'})).body.ok,'start completion');yes(val(await start).ok,'started');
 async function batch(response,a=refs){
   const wait=call('/mcp',rpc(op,{refs:a}),mcp),job=await take(arm);
   yes(job.request.op==='action'&&job.request.kind===op&&JSON.stringify(job.request.refs)===JSON.stringify(a)&&Object.keys(job.request).length===3,'one strict action job preserves order/repeats');
   yes((await finish(arm,job,response)).body.ok,'native completion through existing DB');
   return val(await wait);
 }
 const success=await batch({...receipt('dispatched_unverified',3,'verified'),secret:'never shown',opened_verified:true,refs});
 yes(success.ok&&success.dispatched===3&&success.mustObserveAgain&&!success.retry&&!('secret'in success)&&!('refs'in success)&&!('opened_verified'in success),'full dispatch only and sanitize extra fields');
 const part=await batch(receipt('partial',1,'target_changed'));yes(!part.ok&&part.dispatched===1&&part.status==='partial'&&!part.retry,'partial prefix count');
 const rejected=await batch(receipt('rejected',0,'unknown_or_expired_control'));yes(!rejected.ok&&rejected.status==='rejected'&&rejected.dispatched===0,'native expired snapshot denial');
 const uncertain=await batch(receipt('outcome_unknown',1,'outcome_unknown'));yes(!uncertain.ok&&uncertain.status==='outcome_unknown'&&uncertain.dispatched===1&&!uncertain.retry,'uncertain dispatch never retry');
 const fake=await batch({...receipt('dispatched_unverified',3,'secret text'),retry:true});yes(!fake.ok&&fake.status==='outcome_unknown'&&!fake.retry,'forged status and retry omitted');
 const badCount=await batch({...receipt('dispatched_unverified',2,'verified')});yes(!badCount.ok&&badCount.status==='outcome_unknown','impossible success count rejected');
 const pending=call('/mcp',rpc(op,{refs}),mcp),job=await take(arm);
 yes(val(await call('/mcp',rpc(op,{refs}),mcp)).status==='busy','concurrent ordinary action refused');
 const stop=call('/mcp',rpc('stop'),mcp),sj=await take(arm);
 yes(sj.request.op==='stop','Stop preempts the batch in existing DB queue');
 yes((await finish(arm,job,receipt('dispatched_unverified',3,'verified'))).status===409,'late completion rejected');
 await finish(arm,sj,{ok:true,status:'stopped'});
 yes(val(await stop).status==='stopped'&&!val(await pending).ok,'Stop wins; uncertain batch not replayed');
 yes(val(await call('/mcp',rpc(op,{refs}),mcp)).status==='idle','lease revoked');
 console.log(n+' invoke sequence hosted relay checks passed');
}finally{await db.close()}
