import test from 'node:test';import assert from 'node:assert/strict';import {createRequire} from 'node:module';import {randomBytes,randomUUID} from 'node:crypto';import {wrapFrameResult,MAX_PNG_BYTES} from './frame-result.mjs';
const require=createRequire(import.meta.url);const {sample}=require('./synthetic_fixture.cjs');
const time=1700000000000;function frame(){return {ok:true,status:'frame',frame:{frame_id:randomUUID(),width:428,height:168,sourceWidth:856,sourceHeight:336,expiresInSeconds:15,capturedAtUnixMs:time,mimeType:'image/png',data:sample({authenticatedSubject:'qa',qaSubject:'qa',secret:randomBytes(32)},{intent:'synthetic_visual_qa'}).content[1].data}}}function wrap(response,now=time+1000){return wrapFrameResult(response,{now})};
function rejected(r){assert.equal(r.isError,true);assert.equal(r.content.length,1);assert(!('data'in r.structuredContent));}
test('three real generated synthetic PNGs pass, no PNG duplication in text/structured content',()=>{for(let i=0;i<3;i++){let f=frame(),r=wrap(f);assert(!r.isError);assert.equal(r.content[1].type,'image');assert.equal(r.content[1].data,f.frame.data);assert.equal(r.content[1].mimeType,'image/png');assert.equal(r.structuredContent.expiresInSeconds,14);assert.equal(r.structuredContent.coordinateOrigin,'top_left_display_pixel');assert(!r.content[0].text.includes(f.frame.data));assert(!('data'in r.structuredContent));}});
test('expired/future/tampered timestamp and unknown epoch fields reject',()=>{let f=frame();rejected(wrap(f,time+15000));rejected(wrap(f,time-2001));f.frame.epoch=42;rejected(wrap(f));});
test('inconsistent dimensions, upsampling, over-scope, malformed GUID rejected',()=>{for(let patch of [{width:429},{height:170},{sourceWidth:429},{sourceWidth:1},{sourceWidth:4194304},{width:1281},{frame_id:'00000000-0000-0000-0000-000000000000'},{mimeType:'image/jpeg'}]){let f=frame();Object.assign(f.frame,patch);rejected(wrap(f));}});
test('PNG canonical base64, byte budget, chunk CRC and trailing bytes required',()=>{for(let transform of [s=>s+' ',s=>s.slice(0,-2),()=>Buffer.alloc(MAX_PNG_BYTES+1).toString('base64'),s=>Buffer.concat([Buffer.from(s,'base64'),Buffer.from('x')]).toString('base64'),s=>{let b=Buffer.from(s,'base64');b[32]^=1;return b.toString('base64')}]){let f=frame();f.frame.data=transform(f.frame.data);rejected(wrap(f));}});
test('errors cannot leak frame/unknown text; plural/extra fields fail closed',()=>{let f=frame();for(let val of [{ok:false,status:'frame_disabled',frame:f.frame},{ok:false,status:'secret value',frame:f.frame},{...f,frames:[f.frame]},{ok:true,status:'frame',frames:[f.frame]}]){let r=wrap(val);rejected(r);assert(!JSON.stringify(r).includes('secret value'));assert(!JSON.stringify(r).includes(f.frame.data));}});
test('native coordinate frame errors survive sanitization; untrusted detail never does',()=>{
 for(const status of ['coordinate_scope_required','coordinate_unavailable','frame_expired','target_changed']){const r=wrap({ok:false,status,detail:'PRIVATE TITLE',retry:true});assert.deepEqual(r.structuredContent,{ok:false,status,retry:false});assert.equal(r.content.length,1);}
});
test('bounded rejection reasons survive; arbitrary reason and private data do not',()=>{
 for(const reason of ['envelope_invalid','database_rejected','frame_timestamp_invalid','decrypt_failed','png_invalid','frame_metadata_invalid']){const r=wrap({ok:false,status:'frame_rejected',reason,detail:'PRIVATE TITLE',retry:true});assert.deepEqual(r.structuredContent,{ok:false,status:'frame_rejected',retry:false,reason});}
 const r=wrap({ok:false,status:'frame_rejected',reason:'PRIVATE TITLE',retry:true});assert(!JSON.stringify(r).includes('PRIVATE TITLE'));
});
test('distinguish invalid PNG from metadata and expired timestamp without data disclosure',()=>{
 let f=frame();f.frame.data=Buffer.from('bad PNG').toString('base64');assert.equal(wrap(f).structuredContent.reason,'png_invalid');
 f=frame();f.frame.width=450;assert.equal(wrap(f).structuredContent.reason,'frame_metadata_invalid');
 f=frame();assert.equal(wrap(f,time-2001).structuredContent.reason,'frame_timestamp_invalid');assert.equal(wrap(f,time+15000).structuredContent.status,'expired');
});
