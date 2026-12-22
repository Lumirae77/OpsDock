import {dbFromEnv} from './server.mjs';import assert from 'node:assert/strict';
const sent=[];const conn=()=>({json:v=>({type:3802,value:v}),unsafe:async(q,args)=>{sent.push({q,args});return [{value:'queued'}]}});
const db=dbFromEnv({OPSDOCK_DB_URL:'postgres://opsdock_worker.abcdefghijklmnopqrst:dummy@aws-0-eu-central-1.pooler.supabase.com:6543/postgres'},conn);
const req={op:'status'},resp={ok:true,status:'stopped'};
await db('submit',['owner','session','client','lease','id',req]);await db('complete',['lease',Buffer.alloc(32),'id',resp]);
assert.deepEqual(sent[0].args[5],{type:3802,value:req});assert.deepEqual(sent[1].args[3],{type:3802,value:resp});assert.match(sent[0].q,/\$6::jsonb/);console.log('PASS typed JSONB binding in submit/complete');
