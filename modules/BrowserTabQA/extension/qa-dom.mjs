// Self-contained function for chrome.scripting.executeScript. Only the exact local QA page.
export function qaDomCommand(op) {
  if(location.href!=='http://127.0.0.1:8765/BrowserQA.html'||window.top!==window||!['observe','click'].includes(op))return {ok:false,status:'not_qa_document'};
  const count=document.getElementById('count'),button=document.getElementById('click');
  if(!count||!button||button.tagName!=='BUTTON'||button.type!=='button'||button.disabled||document.querySelectorAll('#click').length!==1||document.querySelectorAll('#count').length!==1||button.textContent.trim()!=='КЛИК')return {ok:false,status:'fixture_mismatch'};
  const n=Number(count.textContent);if(!Number.isSafeInteger(n)||n<0)return {ok:false,status:'fixture_mismatch'};
  if(op==='observe')return {ok:true,count:n};
  if(n!==0)return {ok:false,status:'already_clicked'};
  const r=button.getBoundingClientRect();const style=getComputedStyle(button);if(r.width<=0||r.height<=0||style.visibility!=='visible'||style.display==='none'||style.pointerEvents==='none')return {ok:false,status:'button_not_visible'};
  const x=r.left+r.width/2,y=r.top+r.height/2;if(x<0||y<0||x>=innerWidth||y>=innerHeight)return {ok:false,status:'button_outside_viewport'};
  const hit=document.elementFromPoint(x,y);if(hit!==button&&!button.contains(hit))return {ok:false,status:'button_occluded'};
  // Fixed fixture operation only, never arbitrary JS/selector/URL. No OS pointer input.
  button.click();return {ok:true,count:Number(count.textContent)};
}
