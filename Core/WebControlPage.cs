namespace DatvTx.Core
{
    /// <summary>The page served at / by <see cref="WebControl"/> (layout after DG7NDV's first version). No outside files: it
    /// works with no internet. Only double quotes inside the C# verbatim string are doubled.</summary>
    public static class WebControlPage
    {
        public const string Html = @"<!doctype html>
<html lang=""en""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1"">
<title>DATV-TX</title>
<style>
:root{--bg:#0e1420;--card:#161f2e;--line:#26344a;--txt:#e6edf7;--mut:#8696ad;--acc:#3d8bfd;--grn:#22a55a;--red:#d9443f;--amb:#e3a52b}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--txt);font:15px system-ui,-apple-system,Segoe UI,sans-serif}
main{max-width:720px;margin:0 auto;padding:14px}
header{display:flex;align-items:center;gap:10px;margin-bottom:12px}
h1{font-size:18px;margin:0;letter-spacing:.5px}.sub{color:var(--mut);font-size:12.5px}
.card{background:var(--card);border:1px solid var(--line);border-radius:10px;padding:12px;margin-bottom:10px}
.title{font-size:11px;font-weight:700;letter-spacing:1px;color:var(--mut);margin-bottom:8px}
.row{display:flex;gap:8px;flex-wrap:wrap;align-items:center}
button{border:1px solid var(--line);border-radius:8px;padding:11px 14px;font-size:15px;font-weight:700;color:var(--txt);background:#22304a;cursor:pointer;min-width:96px}
button:disabled{opacity:.4;cursor:not-allowed}
button.go{background:var(--grn);border-color:var(--grn)}button.stop{background:var(--red);border-color:var(--red)}
button.on{background:var(--acc);border-color:var(--acc)}
#ptt{flex:1;min-height:70px;font-size:21px}#ptt.air{background:var(--red);border-color:var(--red)}
.light{width:16px;height:16px;border-radius:50%;background:#3a465a;flex:none}
.light.Ready{background:#3a6a4a}.light.Standby{background:var(--amb)}.light.OnAir{background:var(--red);box-shadow:0 0 10px var(--red)}
#state{font-size:17px;font-weight:700}
.kv{display:grid;grid-template-columns:auto 1fr;gap:3px 14px;font-size:14px}.kv b{color:var(--mut);font-weight:500}
input[type=range]{width:100%;accent-color:var(--acc)}
input[type=text],select,textarea{background:var(--bg);color:var(--txt);border:1px solid var(--line);border-radius:7px;padding:8px;font:inherit;width:100%}
textarea{min-height:60px;resize:vertical}
pre{margin:0;max-height:220px;overflow:auto;font:12px ui-monospace,Consolas,monospace;white-space:pre-wrap;color:var(--mut)}
.warn{color:var(--amb);font-size:13.5px;margin-top:6px}.bad{color:var(--red)}
#msg{min-height:1.3em;font-size:13.5px;margin-top:8px;color:var(--mut)}
.mem{display:flex;flex-wrap:wrap;gap:6px}.mem button{min-width:0;padding:7px 10px;font-size:13px;font-weight:600}
small{color:var(--mut)}
details>summary{cursor:pointer;list-style:none}details>summary::-webkit-details-marker{display:none}
details>summary .title:after{content:' ▸'}details[open]>summary .title:after{content:' ▾'}
#tokbox{display:none}#tokbox input{margin:6px 0}
/* narrow: an OBS browser dock */
@media (max-width:480px){
 main{padding:6px}body{font-size:13.5px}header{margin-bottom:6px}h1{font-size:15px}
 .card{padding:8px;margin-bottom:6px;border-radius:8px}
 button{padding:8px 10px;font-size:13.5px;min-width:70px}
 #ptt{min-height:56px;font-size:18px}#state{font-size:15px}
 .kv{font-size:12.5px;gap:2px 8px}pre{font-size:11px}
}
</style></head><body><main>
<header><div class=""light"" id=""lt""></div><div><h1 id=""call"">DATV-TX</h1><div class=""sub"" id=""hw"">connecting…</div></div></header>

<div class=""card"" id=""tokbox""><div class=""title"">TOKEN</div>
 <small>DATV-TX asks for the web control token (Settings → Web control).</small>
 <input type=""text"" id=""tok"" autocomplete=""off""><button id=""tokok"">OK</button>
</div>

<div class=""card"">
 <div class=""row"" style=""justify-content:space-between;margin-bottom:10px""><span id=""state"">…</span><small id=""tsk""></small></div>
 <div class=""row""><button id=""start"" class=""go"">START</button><button id=""ptt"" disabled>PTT</button></div>
 <div id=""wait"" class=""warn""></div><div id=""warn"" class=""warn bad""></div>
 <div id=""msg""></div>
</div>

<div class=""card"">
 <div class=""row"" style=""justify-content:space-between""><span class=""title"" style=""margin:0"">POWER</span><span><b id=""gv"">–</b> <small id=""dbb""></small></span></div>
 <input type=""range"" id=""gain"" min=""-30"" max=""0"" step=""0.25"">
 <div class=""row"" style=""margin-top:8px""><button id=""level"">LEVEL</button><button id=""pa"" style=""display:none"">PA</button><small id=""patext""></small></div>
</div>

<div class=""card"">
 <div class=""row"" style=""justify-content:space-between""><span class=""title"" style=""margin:0"">LIP SYNC</span><span><b id=""lv"">0 ms</b> <button id=""l0"" style=""min-width:0;padding:4px 10px;font-size:12px"">0</button></span></div>
 <input type=""range"" id=""lip"" min=""-500"" max=""500"" step=""1"">
 <small>Positive = sound later. Changes on air at once.</small>
</div>

<details class=""card"" id=""dtx"" open><summary><div class=""title"">TRANSMISSION</div></summary><div class=""kv"" id=""kv""></div><pre id=""live"" style=""margin-top:8px""></pre></details>

<details class=""card"" id=""dmem"" open><summary><div class=""title"">MEMORIES</div></summary><div class=""mem"" id=""mem""></div></details>

<details class=""card"" id=""dguide"" open><summary><div class=""title"">PROGRAMME GUIDE</div></summary>
 <input type=""text"" id=""gt"" placeholder=""Title (blank = callsign)"" maxlength=""80"" style=""margin-bottom:6px"">
 <textarea id=""gx"" placeholder=""Text, e.g. %CALL% %LOC% %TIME%"" maxlength=""1500""></textarea>
 <div class=""row"" style=""margin-top:6px""><button id=""gset"">SET GUIDE</button><small id=""gnow""></small></div>
</details>

<details class=""card"" id=""dlog"" open><summary><div class=""title"">LOG</div></summary><pre id=""log""></pre></details>
<div class=""sub"" style=""text-align:center"">DATV-TX web control · idea DG7NDV</div>

<script>
const $=id=>document.getElementById(id);
function store(k,v){try{if(v===undefined)return localStorage.getItem(k);localStorage.setItem(k,v);}catch(e){return null;}}
let token=store('datvtx_token')||'',st=null,busy=false,drag=false,guideTouched=false;
$('tokok').onclick=()=>{token=$('tok').value.trim();store('datvtx_token',token);$('tokbox').style.display='none';};
// narrow (an OBS dock): start with the details folded, and remember what was opened
const narrow=window.innerWidth<=480;
['dtx','dmem','dguide','dlog'].forEach(id=>{const d=$(id),k='datvtx_open_'+id,v=store(k);
  if(v!==null)d.open=v==='1';else if(narrow)d.open=false;d.addEventListener('toggle',()=>store(k,d.open?'1':'0'));});
async function api(path,body){
  const o={headers:{}};if(token)o.headers['X-Token']=token;
  if(body!==undefined){o.method='POST';o.headers['Content-Type']='application/json';o.body=JSON.stringify(body);}
  const r=await fetch(path,o);
  if(r.status===401){$('tokbox').style.display='block';throw new Error('token needed');}
  $('tokbox').style.display='none';
  const ct=r.headers.get('content-type')||'';return ct.includes('json')?r.json():r.text();
}
function say(t,bad){const m=$('msg');m.textContent=t;m.className=bad?'bad':'';}
async function cmd(name,body,label){
  if(busy)return;busy=true;render();say((label||name)+' …');
  try{const r=await api('/api/'+name,body||{});if(r.ok){say(r.message||'done');if(r.status)st=r.status;}else say('Error: '+r.error,true);}
  catch(e){say('No connection: '+e.message,true);}
  busy=false;render();
}
$('start').onclick=()=>cmd(st&&st.running?'stop':'start',{},st&&st.running?'STOP':'START');
$('ptt').onclick=()=>cmd('ptt',st&&st.ptt_refused&&!st.ptt?{force:true}:{on:!(st&&st.ptt)},'PTT');
$('level').onclick=()=>cmd('level',{on:!(st&&st.level_on)},'LEVEL');
$('pa').onclick=()=>cmd('pa',{on:!(st&&st.pa_on)},'PA');
const g=$('gain');
g.oninput=()=>{drag=true;$('gv').textContent=(+g.value).toFixed(2)+' dB';};
g.onchange=()=>{drag=false;cmd('power',{db:+g.value},'Power');};
const lip=$('lip');let lipDrag=false;
function lipText(v){v=+v;return v===0?'0 ms':(v>0?'+':'')+v+' ms (sound '+(v>0?'later':'earlier')+')';}
lip.oninput=()=>{lipDrag=true;$('lv').textContent=lipText(lip.value);};
lip.onchange=()=>{lipDrag=false;cmd('lipsync',{value:+lip.value},'Lip sync');};
$('l0').onclick=()=>cmd('lipsync',{value:0},'Lip sync');
$('gt').oninput=$('gx').oninput=()=>{guideTouched=true;};
$('gset').onclick=()=>{guideTouched=false;cmd('guide',{title:$('gt').value,text:$('gx').value},'Guide');};
function row(k,v){const b=document.createElement('b');b.textContent=k;const s=document.createElement('span');s.textContent=v==null||v===''?'–':v;return [b,s];}
function render(){
  if(!st)return;
  $('call').textContent=(st.callsign||'DATV-TX')+'  ·  DATV-TX';
  $('hw').textContent=(st.hardware||'')+(st.connected?'':' – not connected')+'  ·  '+(st.version||'');
  $('lt').className='light '+(st.state||'');
  $('state').textContent=st.running?(st.ptt?'ON AIR':'Started – standby'):'Stopped';
  $('tsk').textContent=st.ts_kbps?st.ts_kbps+' kbit/s TS':'';
  const s=$('start');s.textContent=st.running?'STOP':'START';s.className=st.running?'stop':'go';
  s.disabled=busy||st.busy||(!st.running&&!st.allow_tx);
  const p=$('ptt');p.textContent=st.ptt?'PTT OFF':st.ptt_refused?'IN USE - PRESS AGAIN':'PTT ON';p.className=st.ptt?'air':'';
  p.disabled=busy||!st.running||!st.supports_ptt||(!st.ptt&&!st.allow_tx);
  $('wait').textContent=st.ptt_wait||'';$('warn').textContent=st.warning||'';
  if(st.power_min!=null){g.min=st.power_min;g.max=st.power_max;}
  if(!drag&&st.power_db!=null){g.value=st.power_db;$('gv').textContent=(+st.power_db).toFixed(2)+' dB';}
  g.disabled=busy||!st.allow_tx;
  $('dbb').textContent=st.dbb!=null?((st.dbb>=0?'+':'')+st.dbb.toFixed(1)+' dBb'):'';
  const l=$('level');l.className=st.level_on?'on':'';l.textContent=st.level_on?'LEVEL '+st.level_target.toFixed(1)+' dBb':'LEVEL';l.disabled=busy||(!st.level_on&&!st.allow_tx);
  const pa=$('pa');pa.style.display=st.pa_shown?'':'none';pa.className=st.pa_on?'on':'';pa.textContent=st.pa_on==null?'PA ?':st.pa_on?'PA ON':'PA OFF';
  pa.disabled=busy||(!st.pa_on&&!st.allow_tx);$('patext').textContent=st.pa_shown?(st.pa_text||''):'';
  if(!lipDrag&&st.lipsync_ms!=null){lip.value=st.lipsync_ms;$('lv').textContent=lipText(st.lipsync_ms);}
  const kv=$('kv');kv.innerHTML='';
  [['Frequency',st.freq_mhz.toFixed(2)+' MHz  (↓ '+st.downlink_mhz.toFixed(2)+')'],['Mode',st.mode+' '+st.constellation+'  '+st.symbol_rate_ks+' KS  FEC '+st.fec],
   ['Video',st.codec+'  '+st.size+' @ '+st.fps+' fps'],['Radio',st.radio],['Memory',st.memory]].forEach(x=>row(x[0],x[1]).forEach(e=>kv.appendChild(e)));
  $('live').textContent=[st.stats,st.health,st.pcr].filter(x=>x).join('\n');
  const m=$('mem');m.innerHTML='';
  (st.memories||[]).forEach(n=>{const b=document.createElement('button');b.textContent=n;b.disabled=busy||st.running;b.onclick=()=>cmd('memory',{name:n},'Memory '+n);m.appendChild(b);});
  if(!(st.memories||[]).length)m.textContent='No memories saved.';
  if(!guideTouched&&document.activeElement!==$('gt')&&document.activeElement!==$('gx')){$('gt').value=st.guide_title||'';$('gx').value=st.guide_raw||'';}
  $('gnow').textContent=st.guide_text?'Now: '+st.guide_text:'';
}
async function poll(){
  try{const s=await api('/api/status');if(s&&s.version!==undefined&&!busy){st=s;render();}
    const t=await api('/api/log?n=40');const lg=$('log');const end=lg.scrollTop+lg.clientHeight>=lg.scrollHeight-8;lg.textContent=t;if(end)lg.scrollTop=lg.scrollHeight;}
  catch(e){$('state').textContent='No connection to DATV-TX';$('lt').className='light';}
  setTimeout(poll,1000);
}
poll();
</script></main></body></html>";
    }
}
