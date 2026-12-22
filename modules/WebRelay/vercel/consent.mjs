// Official Supabase JS OAuth consent methods. Supply an initialized SDK
// client from the application's trusted login/session workflow. No secrets here.
export function makeConsent(supabase, allowedRedirects) {
  function callback(value) {
    const u=new URL(value);
    const exact=u.origin+u.pathname;
    if(u.protocol!=='https:'||u.username||u.password||u.hash||!allowedRedirects.includes(exact))
      throw Error('Consent callback denied');
    // Only normal OAuth callback parameters, no access tokens.
    for(const key of u.searchParams.keys())if(!['code','state','iss','error','error_description','error_uri'].includes(key))
      throw Error('Unexpected callback parameter');
    return u.href;
  }
  async function load(authorizationId) {
    if(typeof authorizationId!=='string'||authorizationId.length<1||authorizationId.length>256)throw Error('Invalid authorization');
    const {data:session,error:userError}=await supabase.auth.getUser();
    if(userError||!session?.user)return {loginRequired:true}; // caller preserves ID in trusted same-origin login only
    const {data,error}=await supabase.auth.oauth.getAuthorizationDetails(authorizationId);
    if(error||!data)throw Error('Authorization unavailable');
    if(!('authorization_id' in data))return {redirect:callback(data.redirect_url)};
    if(data.authorization_id!==authorizationId||!allowedRedirects.includes(data.redirect_uri))throw Error('Authorization denied');
    return {authorizationId,clientName:String(data.client?.name||'OAuth client').slice(0,160),
      redirectUri:data.redirect_uri,scopes:String(data.scope||'').split(' ').filter(Boolean).slice(0,32),
      explanation:'Account linking only. OpsDock control requires a separate explicit local arm and expires on Stop.'};
  }
  async function decide(authorizationId,decision) {
    if(!['approve','deny'].includes(decision))throw Error('Decision required');
    const details=await load(authorizationId);
    if(details.loginRequired)throw Error('Sign-in required');
    if(details.redirect)return details.redirect;
    const method=decision==='approve'?'approveAuthorization':'denyAuthorization';
    const {data,error}=await supabase.auth.oauth[method](authorizationId);
    if(error||!data)throw Error('Authorization unavailable');
    return callback(data.redirect_url);
  }
  return {load,decide};
}
// Render strings with textContent, not innerHTML. The actual host must
// provide same-origin login, CSRF protected approve/deny POST and no logs of
// authorization_id or OAuth callback. Never auto-approve a fresh request.
