import {permissionPattern} from './browser-api.mjs';
const status=document.getElementById('status');
let pattern=null;
const tab=(await chrome.tabs.query({active:true,currentWindow:true}))[0];pattern=permissionPattern(tab?.url);
document.getElementById('site').disabled=!pattern;
async function request(origins){try{const ok=await chrome.permissions.request({origins});status.textContent=ok?'Подключение разрешено. Теперь выберите вкладку в OpsDock.':'Разрешение не предоставлено.'}catch{status.textContent='Не удалось предоставить доступ.'}}
document.getElementById('site').onclick=()=>request([pattern]);
document.getElementById('web').onclick=()=>request(['http://*/*','https://*/*']);
document.getElementById('remove').onclick=async()=>{const p=await chrome.permissions.getAll();if(p.origins?.length)await chrome.permissions.remove({origins:p.origins});status.textContent='Доступ к сайтам отозван.'};
