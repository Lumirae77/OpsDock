import http from 'node:http';import {readFile} from 'node:fs/promises';import {spawn} from 'node:child_process';import path from 'node:path';import {fileURLToPath} from 'node:url';
const here=path.dirname(fileURLToPath(import.meta.url));const files={'/':'scroll-fixture.html','/dom.mjs':'dom.mjs'};
const server=http.createServer(async(req,res)=>{if(!Object.hasOwn(files,req.url)){res.writeHead(404).end();return}try{res.setHeader('content-type',req.url==='/'?'text/html; charset=utf-8':'application/javascript');res.end(await readFile(path.join(here,files[req.url])))}catch{res.writeHead(404).end('not found')}});
await new Promise(r=>server.listen(0,'127.0.0.1',r));
let proc;try{
 const exe=process.argv[2];if(!exe)throw Error('browser path required');
 const url='http://127.0.0.1:'+server.address().port+'/';
 const profile=path.join(here,'test-profile-'+Date.now());
 proc=spawn(exe,['--headless=new','--disable-background-networking','--no-first-run','--disable-extensions','--user-data-dir='+profile,'--dump-dom','--virtual-time-budget=3000',url],{windowsHide:true});
 let out='';proc.stdout.on('data',d=>out+=String(d));proc.stderr.resume();
 const exit=await new Promise((resolve,reject)=>{const timer=setTimeout(()=>{proc.kill();reject(Error('timeout'))},30000);proc.on('error',e=>{clearTimeout(timer);reject(e)});proc.on('close',code=>{clearTimeout(timer);resolve(code)})});
 const found=out.match(/<pre id="result">([^<]+)<\/pre>/);
 console.log(found?.[1]||'FAIL fixture returned no result');
 if(exit!==0||!found?.[1]?.startsWith('PASS'))process.exitCode=1;
}finally{server.close();if(proc&&proc.exitCode===null)proc.kill()}
