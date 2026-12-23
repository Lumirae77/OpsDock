// Isolated web relay adapter contract; not mounted in the real hosted relay.
const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&Object.getPrototypeOf(x)===Object.prototype&&Object.keys(x).sort().join(',')===keys.split(',').sort().join(',');
export const validId=x=>typeof x==='string'&&/^[a-f0-9]{64}$/.test(x);
export const appTool={name:'semantic_open_app',title:'Open locally selected app',description:'Open only the exact app in the locally armed single-use app launch grant. No file path, arguments, execution shell, new control scope or verified UI claim. No automatic retry.',inputSchema:{type:'object',properties:{app_id:{type:'string',minLength:64,maxLength:64,pattern:'^[a-f0-9]{64}$'}},required:['app_id'],additionalProperties:false},annotations:{readOnlyHint:false,destructiveHint:false,openWorldHint:true}};
export function appRequest(a){return exact(a,'app_id')&&validId(a.app_id)?{op:'open_app',app_id:a.app_id}:null;}
export function validDeviceArmApp(body){return exact(body,'device_id,arm_nonce,app_id')&&validId(body.device_id)&&validId(body.arm_nonce)&&validId(body.app_id);}
export function toolList(tools,enabled){return enabled===true?[...tools,appTool]:tools;}
