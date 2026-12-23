import {QA_URL} from './session.mjs';
// Metadata-only selection of one active explicit QA tab. A loopback host permission
// is not authority to execute an action: the locally armed OpsDock peer is required.
export function chooseQaTab(tabs){if(!Array.isArray(tabs))return null;const allowed=tabs.filter(t=>t&&t.url===QA_URL&&t.active===true&&Number.isSafeInteger(t.id)&&t.id>=0&&Number.isSafeInteger(t.windowId)&&t.windowId>=0);return allowed.length===1?allowed[0]:null;}
export function shouldConnect(active,connecting){return active===false&&connecting===false;}
