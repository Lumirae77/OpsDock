import {inflateSync} from 'node:zlib';
export const MAX_PNG_BYTES=180*1024,MAX_FRAME_JSON_BYTES=262144,MAX_DISPLAY_EDGE=1280,MAX_SOURCE_PIXELS=16777216,FRAME_TTL_SECONDS=15;
const PNG_SIG=Buffer.from([137,80,78,71,13,10,26,10]);
const knownErrors=new Set(['frame_disabled','frame_scope_too_large','frame_unavailable','frame_too_large','access_revoked','frame_interrupted','frame_failed','invalid_scope','remote_start_required','local_voice_only','busy','idle','revoked','expired','outcome_unknown','not_authorized','coordinate_scope_required','coordinate_unavailable','frame_expired','target_changed']);
const rejectionReasons=new Set(['envelope_invalid','database_rejected','frame_timestamp_invalid','decrypt_failed','png_invalid','frame_metadata_invalid']);
const guid=s=>typeof s==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(s)&&s!=='00000000-0000-0000-0000-000000000000';
const exact=(obj,fields)=>!!obj&&typeof obj==='object'&&!Array.isArray(obj)&&Object.keys(obj).sort().join(',')===fields.split(',').sort().join(',');
const positive=v=>Number.isSafeInteger(v)&&v>0;
function crc32(buf){let c=0xffffffff;for(const b of buf){c^=b;for(let i=0;i<8;i++)c=(c>>>1)^((c&1)?0xedb88320:0);}return(c^0xffffffff)>>>0;}
function validPNG(b,w,h){
 // WPF native bgr32 encoder: allow standard 8-bit RGB/RGBA, non-interlaced only.
 // Reject entire invalid container, appended data, foreign/unknown metadata chunks,
 // and oversized decompressed pixels. Known safe PNG ancillary fields are bounded.
 if(b.length<57||!b.subarray(0,8).equals(PNG_SIG))return false;
 let at=8,ihdr=false,idat=false,idatEnded=false,end=false,bpp=0;const chunks=[];
 while(at<b.length){
  if(b.length-at<12)return false;const len=b.readUInt32BE(at);if(len>b.length-at-12)return false;
  const tag=b.toString('ascii',at+4,at+8),data=b.subarray(at+8,at+8+len);
  if(crc32(b.subarray(at+4,at+8+len))!==b.readUInt32BE(at+8+len))return false;
  if(!ihdr){if(tag!=='IHDR'||len!==13||data.readUInt32BE(0)!==w||data.readUInt32BE(4)!==h||data[8]!==8||![2,6].includes(data[9])||data[10]||data[11]||data[12])return false; ihdr=true;bpp=data[9]===2?3:4;}
  else if(tag==='IDAT'){if(idatEnded||!len)return false;idat=true;chunks.push(data);}
  else if(tag==='IEND'){if(!idat||len||at+12!==b.length)return false;end=true;}
  else if (['pHYs','sRGB','gAMA','cHRM'].includes(tag)){if(idat)idatEnded=true;const sizes={pHYs:9,sRGB:1,gAMA:4,cHRM:32};if(len!==sizes[tag])return false;}
  else return false;
  at+=12+len;
 }
 if(!end||!idat)return false;
 try { const stride=w*bpp+1,expected=stride*h;const raw=inflateSync(Buffer.concat(chunks),{maxOutputLength:expected});if(raw.length!==expected)return false;for(let p=0;p<raw.length;p+=stride)if(raw[p]>4)return false;return true;}catch{return false;}
}
function result(data,image){return {isError:!data.ok,structuredContent:data,content:[{type:'text',text:JSON.stringify(data)},...(image?[{type:'image',mimeType:'image/png',data:image}]:[])]};}
const reject=(status='frame_rejected',reason)=>result({ok:false,status,retry:false,...(status==='frame_rejected'&&rejectionReasons.has(reason)?{reason}:{})});
export function wrapFrameResult(response,{now=Date.now()}={}){
 if(!Number.isSafeInteger(now))return reject('frame_rejected','frame_metadata_invalid');
 if(response?.ok===false)return reject(knownErrors.has(response.status)?response.status:'frame_rejected',response.status==='frame_rejected'?response.reason:undefined);
 if(!exact(response,'ok,status,frame')||response.ok!==true||response.status!=='frame')return reject('frame_rejected','frame_metadata_invalid');
 const f=response.frame;
 if(!exact(f,'frame_id,width,height,sourceWidth,sourceHeight,expiresInSeconds,capturedAtUnixMs,mimeType,data')||!guid(f.frame_id)||f.mimeType!=='image/png'||f.expiresInSeconds!==FRAME_TTL_SECONDS)return reject('frame_rejected','frame_metadata_invalid');
 const {width:w,height:h,sourceWidth:sw,sourceHeight:sh,capturedAtUnixMs:captured}=f;
 if(![w,h,sw,sh,captured].every(positive)||w>MAX_DISPLAY_EDGE||h>MAX_DISPLAY_EDGE||sw>MAX_SOURCE_PIXELS||sh>MAX_SOURCE_PIXELS||sw*sh>MAX_SOURCE_PIXELS||w>sw||h>sh)return reject('frame_rejected','frame_metadata_invalid');
 // Native WPF TransformedBitmap independently rounds output edge. Aspect may differ by at most one source-scaled output pixel.
 if(Math.abs(w*sh-h*sw)>Math.max(sw,sh))return reject('frame_rejected','frame_metadata_invalid');
 // Linux/Windows clocks should sync; a small future skew is still conservative, and native monotonic expiry remains authoritative.
 if(captured>now+2000)return reject('frame_rejected','frame_timestamp_invalid');
 if(now+1000>captured+FRAME_TTL_SECONDS*1000)return reject('expired');
 const encoded=f.data;
 if(typeof encoded!=='string'||!encoded.length||encoded.length>4*Math.ceil(MAX_PNG_BYTES/3)||encoded.length%4||!/^[A-Za-z0-9+/]+={0,2}$/.test(encoded)||Buffer.byteLength(JSON.stringify(response))>MAX_FRAME_JSON_BYTES)return reject('frame_rejected','frame_metadata_invalid');
 let b;try{b=Buffer.from(encoded,'base64');if(b.length>MAX_PNG_BYTES||b.toString('base64')!==encoded||!validPNG(b,w,h))return reject('frame_rejected','png_invalid');}catch{return reject('frame_rejected','png_invalid');}
 return result({ok:true,status:'frame',frame_id:f.frame_id,width:w,height:h,sourceWidth:sw,sourceHeight:sh,capturedAtUnixMs:captured,expiresInSeconds:Math.min(FRAME_TTL_SECONDS,Math.floor((captured+FRAME_TTL_SECONDS*1000-now)/1000)),coordinateOrigin:'top_left_display_pixel',oneAction:true},encoded);
}
