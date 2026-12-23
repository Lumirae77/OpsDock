export const QA_URL = 'http://127.0.0.1:8766/BrowserQA.html';
const ops=['observe','click','observe','stop'];
const tokenOk=t=>typeof t==='string'&&/^[a-f0-9]{32}$/.test(t);
const tabOk=t=>t&&Number.isSafeInteger(t.id)&&t.id>=0&&Number.isSafeInteger(t.windowId)&&t.windowId>=0&&t.url===QA_URL&&t.active===true;
export class QaSession {
  constructor(tab,token,now){if(!tabOk(tab)||!tokenOk(token)||!Number.isFinite(now))throw new Error('not_qa_tab');this.tabId=tab.id;this.windowId=tab.windowId;this.token=token;this.deadline=now+180000;this.active=true;this.step=0;this.pending=0;this.documentId=null;}
  revoke(){this.active=false;this.pending=0;}
  accept(m,tab,now){if(!this.active)return false;const good=tabOk(tab)&&tab.id===this.tabId&&tab.windowId===this.windowId&&now<this.deadline&&!this.pending&&m&&Object.getPrototypeOf(m)===Object.prototype&&Object.keys(m).length===3&&m.session===this.token&&m.seq===this.step+1&&m.op===ops[this.step];if(!good){this.revoke();return false;}if(m.op==='stop'){this.revoke();return true;}this.pending=m.seq;return true;}
  complete(seq,result){if(!this.active||this.pending!==seq||seq!==this.step+1){this.revoke();return false;}const expected=seq===1?0:1;const good=result&&result.ok===true&&typeof result.documentId==='string'&&result.documentId.length>0&&result.documentId.length<=128&&result.count===expected&&(seq===1||result.documentId===this.documentId);if(!good){this.revoke();return false;}if(seq===1)this.documentId=result.documentId;this.pending=0;this.step++;return true;}
}
