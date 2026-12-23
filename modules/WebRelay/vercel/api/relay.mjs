import {configFromEnv,dbFromEnv,makeHandler} from '../server.mjs';
let handler;
export default async function relay(req,res){
 const send=(status,body,headers={})=>{
   for(const [k,v] of Object.entries(headers))res.setHeader(k,v);
   res.setHeader('Cache-Control','no-store');res.status(status);
   return body===null?res.end():res.json(body);
 };
 try{
   const lockedOrigin='https://opsdock-example.invalid';
   if(req.headers.host!==new URL(lockedOrigin).host)return send(404,{error:'origin'});
   // Reserve and verify the HTTPS QA origin without configuring credentials or
   // enabling any operation. Metadata is public; every other route is locked.
   if(process.env.OPSDOCK_WEB_ENABLED!=='true'){
     const route=req.query?.route;
     if(req.method==='GET' && Object.keys(req.query||{}).length===1 &&
       ['/.well-known/oauth-protected-resource','/.well-known/oauth-protected-resource/mcp'].includes(route))
       return send(200,{resource:lockedOrigin+'/mcp',authorization_servers:['https://abcdefghijklmnopqrst.supabase.co/auth/v1'],scopes_supported:['openid']});
     if(route==='/mcp' && Object.keys(req.query||{}).length===1) return send(401,{error:'oauth_setup_required'},{'WWW-Authenticate':'Bearer resource_metadata="'+lockedOrigin+'/.well-known/oauth-protected-resource/mcp"'});
     return send(503,{error:'not_provisioned'});
   }
   const config=configFromEnv(process.env);
   const route=req.query?.route;
   if(typeof route!=='string'||!['/mcp','/agent','/device/start','/device/claim','/device/poll','/device/cancel','/device/arm','/device/arm-launch','/device/arm-app','/device/arm-visual','/device/revoke','/.well-known/oauth-protected-resource','/.well-known/oauth-protected-resource/mcp'].includes(route))
      return send(404,{error:'unsupported'});
   if(Object.keys(req.query).some(k=>k!=='route'))return send(400,{error:'query_not_allowed'});
   if(req.method==='GET'&&route.startsWith('/.well-known/'))return send(200,{resource:config.mcp,authorization_servers:[config.issuer],scopes_supported:['openid']});
   if(!config.enabled)return send(503,{error:'not_provisioned'});
   if(!handler)handler=makeHandler(config,dbFromEnv(process.env));
   const authorization=req.headers.authorization;
   const token=typeof authorization==='string'&&authorization.startsWith('Bearer ')&&authorization.length<=16400?authorization.slice(7):null;
   const source=req.headers['x-vercel-forwarded-for'];
   const body=typeof req.body==='string'?JSON.parse(req.body):req.body;
   const out=await handler({method:req.method,path:route,token,body,source,query:false});
   return send(out.status,out.body,out.headers);
 }catch{return send(503,{error:'not_provisioned_or_unavailable'});}
}
