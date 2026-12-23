import {dbFromEnv} from './server.mjs';
import assert from 'node:assert/strict';
const sent=[];const conn=()=>({json:v=>({type:3802,value:v}),unsafe:async(q,args)=>{sent.push({q,args});return [{value:true}]}});
const db=dbFromEnv({OPSDOCK_DB_URL:'postgres://opsdock_worker.abcdefghijklmnopqrst:dummy@aws-0-eu-central-1.pooler.supabase.com:6543/postgres'},conn);
await db('device_arm_app',['device',Buffer.alloc(32),'lease',Buffer.alloc(32),Buffer.alloc(32),'a'.repeat(64)]);
assert.match(sent[0].q,/\$1::text,\$2::bytea,\$3::text,\$4::bytea,\$5::bytea,\$6::text/);assert.equal(sent[0].args[5],'a'.repeat(64));
console.log('PASS typed app arm binding, no shell or path');
