export function permissionPattern(url){
 try{const u=new URL(url);return (u.protocol==='http:'||u.protocol==='https:')&&!u.username&&!u.password?u.protocol+'//'+u.hostname+'/*':null;}catch{return null;}
}
export function scriptTarget(tabId,documentId){
 if(!Number.isSafeInteger(tabId)||tabId<0)throw Error('invalid_tab');
 if(documentId===null)return {tabId,frameIds:[0]};
 if(typeof documentId!=='string'||!documentId||documentId.length>128)throw Error('invalid_document');
 return {tabId,documentIds:[documentId]};
}