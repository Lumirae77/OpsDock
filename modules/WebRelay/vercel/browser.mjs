import {createClient} from '@supabase/supabase-js';
import {makeConsent} from './consent.mjs';
const config=__PUBLIC_CONFIG__;
const root=document.getElementById('app');
const text=(tag,value,parent=root)=>{const e=document.createElement(tag);e.textContent=value;parent.append(e);return e};
function button(label,fn,parent=root){const b=text('button',label,parent);b.onclick=async()=>{b.disabled=true;try{await fn()}catch{message('Не удалось продолжить. Проверьте подключение и разрешения.')}finally{b.disabled=false}};return b;}
function message(value){text('p',value);}
const input=(type,placeholder,parent=root)=>{const e=document.createElement('input');e.type=type;e.placeholder=placeholder;e.required=true;parent.append(e);return e};
const origin=config.origin,issuer=config.supabase+'/auth/v1',callback=origin+'/pair/callback';
const sdk=config.publishableKey?createClient(config.supabase,config.publishableKey,{auth:{flowType:'pkce',detectSessionInUrl:false,autoRefreshToken:true,persistSession:true}}):null;
const consent=makeConsent(sdk,[config.chatgptCallback,callback]);
const bytes=n=>crypto.getRandomValues(new Uint8Array(n));
const b64=a=>btoa(String.fromCharCode(...a)).replace(/=/g,'').replace(/\+/g,'-').replace(/\//g,'_');
const codePattern=/^[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{5}-?[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{5}$/;
async function consentPage(){
 const params=new URLSearchParams(location.search);
 const id=params.get('authorization_id');
 if(!id||params.getAll('authorization_id').length!==1){message('Нет запроса авторизации.');return}
 const data=await consent.load(id);
 if(data.redirect){location.replace(data.redirect);return}
 if(data.loginRequired){
   text('h2','Вход в учётную запись OpsDock');
   const email=input('email','Email'),password=input('password','Пароль');
   button('Войти',async()=>{
     const r=await sdk.auth.signInWithPassword({email:email.value,password:password.value});
     password.value='';if(r.error)throw Error('sign-in');location.reload();
   });
   message('Используйте свою учётную запись. Если её ещё нет, администратор QA должен её создать или включить подтверждённую регистрацию.');
   return;
 }
 text('h2','Связать учётную запись');
 text('p','Приложение: '+data.clientName);text('p','Разрешения: '+data.scopes.join(', '));
 text('p','Это только связь аккаунта. Управление включается отдельно на компьютере для выбранной области.');
 button('Разрешить',async()=>location.replace(await consent.decide(id,'approve')));
 button('Отказаться',async()=>location.replace(await consent.decide(id,'deny')));
}
async function pairPage(){
 text('h2','Подключить OpsDock');
 text('p','Введите код, который видите в своём приложении OpsDock. Не вводите чужой код. После связывания новые сеансы запускаются на компьютере без повторной авторизации.');
 const code=input('text','ABCDE-FGHJK');code.maxLength=11;
 button('Связать с моей учётной записью',async()=>{
   const value=code.value.toUpperCase();if(!codePattern.test(value))throw Error('code');
   const verifier=b64(bytes(32)),state=b64(bytes(24));
   const challenge=b64(new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(verifier))));
   sessionStorage.setItem('opsdock-pair-pkce',JSON.stringify({verifier,state,code:value,expires:Date.now()+180000}));
   const authorize=new URL(issuer+'/oauth/authorize');
   authorize.search=new URLSearchParams({response_type:'code',client_id:config.enrollmentClient,redirect_uri:callback,scope:'openid',resource:origin+'/enroll',state,code_challenge:challenge,code_challenge_method:'S256'}).toString();
   location.assign(authorize.href);
 });
}
async function pairCallback(){
 const params=new URLSearchParams(location.search),saved=sessionStorage.getItem('opsdock-pair-pkce');
 sessionStorage.removeItem('opsdock-pair-pkce');history.replaceState(null,'','/pair/callback');
 const p=saved?JSON.parse(saved):null;
 const code=params.get('code');
 // This preview provider does not advertise RFC 9207. This callback is exclusive to the one pinned issuer; state and PKCE bind the flow, and the server validates the signed issuer on every API request. A supplied issuer must still match exactly.
 const cbIssuer=params.get('iss');
 if(!p||p.expires<Date.now()||params.get('state')!==p.state||params.getAll('state').length!==1||params.getAll('iss').length>1||(cbIssuer!==null&&cbIssuer!==issuer)||!code||params.getAll('code').length!==1)
    throw Error('callback_state');
 const token=await fetch(issuer+'/oauth/token',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},cache:'no-store',redirect:'error',
   body:new URLSearchParams({grant_type:'authorization_code',client_id:config.enrollmentClient,redirect_uri:callback,resource:origin+'/enroll',code,code_verifier:p.verifier})});
 if(!token.ok)throw Error('oauth_token_'+token.status);
 const value=await token.json();if(typeof value.access_token!=='string')throw Error('token_shape');
 const claim=await fetch('/device/claim',{method:'POST',headers:{Authorization:'Bearer '+value.access_token,'Content-Type':'application/json'},cache:'no-store',redirect:'error',body:JSON.stringify({user_code:p.code})});
 if(!claim.ok||(await claim.json()).status!=='claimed')throw Error('device_claim_'+claim.status);
 text('h2','Учётная запись связана');
 message('Вернитесь в OpsDock. Компьютер сам завершит подключение. Управление ещё не включено.');
}
if(!sdk||!config.enrollmentClient||!config.chatgptCallback)message('Подключение ещё не настроено.');
else if(location.origin!==origin)message('Неверный адрес подключения.');
else if(location.pathname==='/oauth/consent')consentPage().catch(()=>message('Авторизация недоступна.'));
else if(location.pathname==='/pair/callback')pairCallback().catch(e=>{const code=/^(callback_state|token_shape|oauth_token_[0-9]{3}|device_claim_[0-9]{3})$/.test(e?.message)?e.message:'network';message('Связь не подтверждена. Код: '+code+'. Начните заново из OpsDock.');});
else pairPage().catch(()=>message('Подключение недоступно.'));
