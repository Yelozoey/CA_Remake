'use strict';
const $ = id => document.getElementById(id);
const read = id => JSON.parse($(id).textContent);
const data=read('metricsData'), sources=read('sourceData');
const W=data.workshop, N=data.network, A=data.after, B=data.before, T=data.tour;
const v=$('video'), root=document.documentElement;
const colors=['var(--green)','var(--blue)','var(--gold)'];
const stages=[
 [[0,'客户端底层',0],[10.8,'实时联网',1],[22,'战斗系统',2]],
 [[0,'历史判定',2],[20,'远端插值',1],[36,'本地预测',1],[50,'位置校正',0],[64,'断流恢复',1],[73,'回看',2]]
];
const films=[['mainMovie',43],['longMovie',77]];
const esc=s=>String(s).replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;');
const fmt=x=>Number(x).toLocaleString('en-US',{maximumFractionDigits:2});
const pct=(before,after)=>((1-after/before)*100).toFixed(1)+'%';
const pad=n=>String(n).padStart(2,'0');
const time=t=>pad(Math.floor(t/60))+':'+pad(Math.floor(t%60));
const rows=pairs=>pairs.map(([k,x])=>`<div class="row"><span>${k}</span><b>${x}</b></div>`).join('');
function fact(title,desc,big,caption,details='',extra=''){
 return `<div><h2>${title}</h2><p>${desc}</p></div><div class="fact"><strong>${big}</strong><span class="caption">${caption}</span>${extra}${details}</div>`;
}
let film=0,chapter=-1,topic=0,displayKey='',sourceNo=0,focusKey='';
let raf=0,urls=[],savedRate=1;
function pressed(selector,index){
 document.querySelectorAll(selector).forEach((x,i)=>x.setAttribute('aria-pressed',i===index?'true':'false'));
}
function media(index){
 if(!urls[index]){
  const blob=atob($(films[index][0]).textContent.trim()), bytes=new Uint8Array(blob.length);
  for(let n=0;n<bytes.length;n++)bytes[n]=blob.charCodeAt(n);
  urls[index]=URL.createObjectURL(new Blob([bytes],{type:'video/mp4'}));
 }
 return urls[index];
}
function selectFilm(index,autoplay=false){
 if(film===index && v.currentSrc && !autoplay)return;
 v.pause();film=index;chapter=-1;displayKey='';focusKey='';
 v.src=media(index);v.playbackRate=savedRate;
 $('seek').max=films[index][1];$('duration').textContent=time(films[index][1]);
 $('env').textContent=index?'同局对照 · 可切换慢放':'弱网模拟 · 单程 40 ms · 丢包 2%';
 $('chapters').classList.toggle('long',!!index);
 $('chapters').innerHTML=stages[index].map(([at,name],i)=>
  `<button data-point="${i}" title="跳到 ${name}"><small>${time(at)}${at%1===0?'':'.8'}</small>${name}</button>`).join('');
 pressed('[data-film]',index);
 $('cover').hidden=false;$('cover').querySelector('b').textContent='播放实录';
 update(0);
 if(autoplay)run();
}
function seek(t,go=false){
 v.currentTime=Math.max(0,Math.min(films[film][1]-.015,t));
 $('cover').hidden=true;update(t);if(go)run();
}
async function run(){
 try{await v.play()}catch(err){if(err.name!=='AbortError') $('env').textContent='无法播放 · 请使用本机 Edge 或 Chrome 打开'}
}
function toggle(){if(v.paused||v.ended)run();else v.pause()}
function playback(){
 let paused=v.paused||v.ended;
 $('playIcon').setAttribute('d',paused?'M6 4L20 12 6 20Z':'M5 4H10V20H5ZM14 4H19V20H14Z');
 $('play').setAttribute('aria-label',paused?'播放':'暂停');
 if(!paused){$('cover').hidden=true}
 if(v.ended){$('cover').hidden=false;$('cover').querySelector('b').textContent='重新播放'}
 cancelAnimationFrame(raf);
 function tick(){update(v.currentTime);if(!v.paused&&!v.ended)raf=requestAnimationFrame(tick)}
 tick();
}
function selectEvent(t){
 let a=W.events,lo=0,hi=a.length;
 while(lo+1<hi){const mid=(lo+hi)>>>1;if(a[mid].ms<=t*1000)lo=mid;else hi=mid}
 return a[lo]
}
const graphData=W.events.filter(e=>e.event==='sample'&&e.ms>=10600&&e.ms<=16850);
function plot(ev){
 const x=ms=>Math.max(0,Math.min(280,(ms-10600)*280/6250));
 const y=pos=>38-18*pos;
 const line=(key,color)=>`<polyline vector-effect="non-scaling-stroke" fill="none" stroke="${color}" stroke-width="1.9" points="${graphData.filter(e=>e.ms<=ev.ms).map(e=>x(e.ms).toFixed(1)+','+y(e[key]).toFixed(1)).join(' ')}"/>`;
 return `<svg class="miniChart" aria-label="远端横向位置随时间变化" viewBox="0 0 280 76" preserveAspectRatio="none"><path stroke="#35414a" stroke-dasharray="3 5" d="M0 38H280M0 9H280M0 67H280"/>${line('latestX','#85c7ff')}${line('renderedX','#7ee5be')}</svg><div class="legend"><span class="blue">收到的快照</span><span class="mint">画面位置</span></div>`;
}
function workshop(t,e){
 if(t<10.8){
  const revisits=Math.max(0,e.switches+1-e.rigs);
  return fact(t<3.94?'切换时创建了什么？':'切回来还要重新创建吗？',
   '首次切到某个槽位时创建手部模型和动态网格。切走后停止动画、隐藏模型，切回时复用。',
   e.rigs+' 套','当前已创建的手部模型',rows([['已切换',e.switches+' 次'],['复用已有模型',revisits+' 次']]));
 }
 if(t<16.7)return fact('收到快照后怎样移动？','服务端每两次模拟下发一帧远端状态。客户端在相邻位置间插值，网络抖动增大时留出更多缓冲。',
   Math.abs(e.latestX-e.renderedX).toFixed(2)+' m','当前横向位置差 · 每约 100 ms 采样', '',plot(e));
 if(t<22&&(t<W.shots[0].at/1000-.65||t>W.shots[0].ack/1000+.65))return fact('移动和开火各传多少数据？','常用方向和按键合并到一个字节，保留原始朝向精度。只有带开火请求的输入才写入目标和历史帧。',
   (e.localFires?W.result.action:W.result.motion)+' B',e.localFires?'第一发的指令载荷':'本次移动的指令载荷',rows([['移动指令', W.result.motion+' B'],['开火指令',e.localFires? W.result.action+' B':'等待采样']]));
 if(t<28.4){
  const next=W.shots.find(s=>s.at>t*1000&&s.at-t*1000<=650);
  if(next)return fact('准备第 '+next.request+' 发','留意本地动作和弹药数字。开火动作先出现，服务端确认后弹药才会变化。',e.clip+' / '+e.reserve,'动作前的已确认弹药');
  const shot=W.shots.filter(s=>s.at<=t*1000).at(-1)||W.shots[0];
  const waiting=t*1000<shot.ack;
  return fact(waiting?'动作已播，弹药待确认':'第 '+shot.request+' 发 · '+(shot.decision==='Valid'?'历史有效':'回退到当前状态'),
   waiting?'本地先触发第一人称动作。弹匣仍显示上次确认的数值。':
   shot.decision==='Valid'?'服务端查找目标的历史姿态，再核对场景遮挡与伤害区域。HUD 收到权威结果后更新。':'画面年龄超过 200 ms。服务端改用当前位置，目标当时静止，这一发仍然命中。',
   waiting?'等待确认':shot.receipt.toFixed(1)+' ms','本地动作到收到确认',rows([['画面年龄',waiting?'待核对':shot.age.toFixed(1)+' ms'],['已确认弹药',e.clip+' / '+e.reserve],['回包重播',e.authorityFires+' 次']]));
 }
 if(t<33.7)return fact('中途切换，弹药会增加吗？','换弹开始时只进入等待状态。完成前切换槽位会取消本次换弹，切回后可核对弹匣与备弹。',
   e.clip+' / '+e.reserve,'当前槽位的权威弹药',rows([['服务端当前槽位',e.slot===11?'主武器':'副武器'],['主武器换弹',e.selection>=5?'已取消':'未完成']]));
 const finish=e.clip===30&&e.reserve===57;
 return fact(finish?'一次生效，没有重复扣减':'连续按四次换弹键','客户端拦截重复按键，服务端也检查请求序号和当前状态。完成时一次转移缺少的 3 发。',
    e.clip+' / '+e.reserve,finish?'主武器完成换弹':'主武器换弹中',rows([['重复按键',W.events.filter(x=>x.event==='reload_request'&&x.ms>=33700&&x.ms<=t*1000).length+' / 4'],['本次补弹',finish?'3 发':'0 发'],['重复开火动画',e.authorityFires+' 次']]));
}
function tour(t){
 const d=T.shot;
 if(t<20||t>=73)return fact(t<4?'准星对准目标':t<8?'对手移出了准星':t<12.5?'看裁决时的位置':'回到画面对应的时刻',
   t<8?'关注准星与角色的相对位置。镜头保持不动，角色继续横移。接下来会用同一发请求比较两种判定。':'实体表示裁决时的位置，青色轮廓是开火时看到的位置。慢放对照使用同一条请求，不会再次扣血。',
   (+d.age).toFixed(1)+' ms','第二发实测画面年龄',rows([['按当前状态',d.live?'命中':'未命中'],['按历史状态',d.historyHit?'命中':'未命中'],['实际剩余生命',d.hp]]));
 if(t<36)return fact(t<25?'直接显示最新快照':t<30?'固定缓冲插值':'自适应插值','观察横向移动的连续性。提高缓冲可以减少等待下一帧的停顿，也会让画面中的人物位置更旧。',t<25?'0 tick':t<30?'2 tick':T.compare.delayMax.toFixed(2)+' tick',t<30?'当前缓冲设置':'本段实测缓冲峰值',rows([['模拟频率','30 Hz'],['远端快照','15 Hz']]));
 if(t<50){
  const prediction=t>=43;
  const sample=T.motors.find(e=>e.prediction===prediction);
  return fact(prediction?'先预测，再核对':'等服务端确认后起步','同一台机器上模拟网络延迟。起步耗时从输入采样算到角色首次发生位移，和来回网络耗时含义不同。',sample.elapsedMs===0?'同一采样帧':sample.elapsedMs.toFixed(1)+' ms','本段观察到的起步耗时',rows([['本地预测',prediction?'已开启':'已关闭']]));
 }
 if(t<64)return fact(t<57?'立即纠正镜头':'只平滑镜头偏移','向本地角色注入同样的位置偏差。碰撞体按权威位置恢复，镜头可以在后续几帧逐渐消除视觉差。','0.55 m','测试主动注入的本地偏差',rows([['平滑结束时残差',T.compare.cameraResidual.toFixed(3)+' m']]));
 return fact('断流时预测，恢复后收敛','测试层双向丢弃流量 3 秒，保留原有连接。恢复后按权威位置纠正，随后回看第二发的历史判定。',T.stages.outageShift.toFixed(2)+' m','这段断流产生的位移',rows([['校正后残差',T.stages.residual.toFixed(3)+' m'],['同一连接','保留']]));
}
function update(t){
 const list=stages[film];
 let n=0;for(let i=1;i<list.length;i++)if(t>=list[i][0])n=i;
 if(chapter!==n){
  chapter=n;
  $('chapterNo').textContent=pad(n+1);
  $('chapterName').textContent=list[n][1];
  pressed('[data-point]',n);
  root.style.setProperty('--accent',colors[list[n][2]]);
 }
 const key=film+'-'+Math.floor(t*10);
 if(key!==displayKey){
  displayKey=key;$('stamp').textContent=time(t)+'.'+Math.floor(t*10)%10;
  $('elapsed').textContent=time(t)
 }
 $('seek').value=t;
 $('seek').style.setProperty('--progress',Math.min(100,t/films[film][1]*100)+'%');
 const e=film?null:selectEvent(t);
 const k=key+'-'+(e?e.ms:0);
 if(k!==focusKey){
  const html=film?tour(t):workshop(t,e);
  if($('focus').dataset.fragment!==html){$('focus').innerHTML=html;$('focus').dataset.fragment=html}
  focusKey=k;
 }
}
function pair(x,y,unit=''){
 const bar=(label,val,cls)=>`<div class="pair ${cls}"><span>${label}</span><div><i style="width:${100*val/Math.max(x,y,1)}%"></i></div><b>${fmt(val)}${unit}</b></div>`;
 return bar('改造前',x,'')+bar('当前版',y,'current');
}
function clientSheet(){
 return `<div class="sheet">
  <div class="metric-grid">
  <article><h3>切换代码耗时</h3><strong class="bigNumber">−${pct(B.usP50,A.usP50)}</strong>${pair(B.usP50,A.usP50,' μs')}<p>每轮预热后切换 120 次。先取轮内中位数，再对 ${A.n} 轮取中位数。测量的是表现层切换调用。</p></article>
  <article><h3>模型与动态网格</h3><strong class="bigNumber">${A.instances} 套</strong>${pair(B.instances,A.instances,' 套')}<p>同一视图只保留两个槽位。未选中的手部停止动画和绘制。每轮使用的动态网格也由 ${B.meshes} 个降到 ${A.meshes} 个。</p></article>
  <article><h3>托管分配事件</h3><strong class="bigNumber">${A.allocEvents} 次</strong>${pair(B.allocEvents,A.allocEvents)}<p>ProfilerRecorder 统计主线程切换调用内的 GC.Alloc 事件。范围仅限已预热的切换路径，首次创建和整帧不在统计内。</p></article>
  </div><hr>
  <div class="metric-top"><h4>逐轮查看</h4><span class="quiet">前后各运行 ${A.n} 个独立进程组</span></div>
  <div id="runs" class="details">${A.times.map((x,i)=>`<button data-run="${i}">第 ${i+1} 轮</button>`).join('')}<span id="roundDetail" aria-live="polite"></span></div>
  <p class="note">Windows 开发构建，1280 × 720。耗时会受机器负载影响。按轮次并列展示。此处只统计切换调用。</p>
  <details><summary>怎么录下这两段演示？</summary>
  <p>只有开发版带录制器。主线程将画面异步读回，五个固定缓冲区依次交给后台编码线程。时间戳与 Unity 帧号单独记录。导出时按最近时间戳映射到 30 fps，遇到没有采样的时刻会复用相邻画面。</p>
  <div class="table-wrap"><table><thead><tr><th>实录</th><th>原始画面</th><th>错过的采样时刻</th><th>无空闲缓冲</th><th>峰值占用</th><th>回读后内存复制均值</th></tr></thead>
  <tbody>${[W.capture,T.capture].map((s,i)=>`<tr><td>${films[i][1]} 秒</td><td>${fmt(s.frames)} 帧</td><td>${s.missed}</td><td>${s.backpressure}</td><td>${s.peak}</td><td>${s.copyMeanUs.toFixed(1)} μs</td></tr>`).join('')}</tbody></table></div>
  <button class="jump" data-snippet="异步读取画面">查看缓冲交接代码 ↓</button>
  </details>
 </div>`
}
function showBenchRun(index){
 pressed('[data-run]', index);
 $('roundDetail').textContent=fmt(B.times[index])+' μs  →  '+fmt(A.times[index])+' μs'
}
function networkSheet(){
 const C=data.clocks;
 return `<div class="sheet">
 <div class="metric-top"><h3>单程延迟与丢包</h3><span class="quiet">${N.rows.length} 组移动 + ${N.rows.length} 组回溯 · LiteNetLib 收包层模拟</span></div>
 <div class="table-wrap"><table>
 <thead><tr><th>模拟条件</th><th>实测 RTT</th><th>校正残差<small> 最大</small></th><th>远端位置间隔<small> ¹</small></th><th>画面年龄<small> ²</small></th><th>历史命中<small> ³</small></th><th>明细</th></tr></thead>
 <tbody>${N.profiles.map((x,i)=>`<tr id="net${i}"><td>${x.delay} ms　${x.loss}%</td><td>${fmt(x.rtt)} ms</td><td>${x.residual.toFixed(3)} m</td><td>${x.gap.toFixed(1)} ms</td><td>${x.age.toFixed(1)} ms</td><td><strong>${x.historyHits} / ${x.n}</strong></td><td><button data-profile="${i}" aria-label="查看 ${x.delay} 毫秒各轮数据">展开</button></td></tr>`).join('')}</tbody>
 </table></div><div id="netDetail" hidden></div>
 <p class="note">¹ 每轮观察两秒横移，取位置变化最长间隔，再跨轮取中位数。² 服务端收到请求时，目标画面相对历史发布时刻的年龄。RTT 与画面年龄均取各轮中位数。³ 仅计入历史判定命中且当前位置未命中的样本。超过 200 ms 时回退，不延长窗口。</p>
 <hr><div class="metric-grid">
 <article><h3>普通移动指令</h3><strong class="bigNumber">${A.move} B</strong>${pair(B.move,A.move,' B')}<p>方向与按钮打包，角度保留浮点精度。模拟摇杆本次为 ${A.analog} B。指令载荷不包含 FishNet 和 IP/UDP 头。</p></article>
 <article><h3>180 步上行数据</h3><strong class="bigNumber">−${pct(B.txBytes,A.txBytes)}</strong>${pair(B.txBytes,A.txBytes,' B')}<p>反复前后移动约 6 秒，取 ${A.n} 轮中位数。在 Tugboat 数据包层计数，含框架流量，不含 IP/UDP 头。此项不含交火。</p></article>
 <article><h3>插值代价</h3><strong class="bigNumber">${C.Adaptive.repeatedFrames}</strong><p>同一条合成抖动轨迹中，自适应插值的重复帧数。固定缓冲为 ${C.Fixed.repeatedFrames}。平均画面年龄从 ${C.Fixed.meanAgeMs} 增至 ${C.Adaptive.meanAgeMs} ms。</p><p class="note">这是时钟回放测试。上表另列真实进程的远端位置间隔。</p></article>
 </div></div>`
}
let profile=-1;
function showProfile(i){
 const box=$('netDetail');
 profile=profile===i?-1:i;
 document.querySelectorAll('[data-profile]').forEach((b,j)=>{
  b.textContent=j===profile?'收起':'展开';b.setAttribute('aria-expanded',j===profile?'true':'false');
  $('net'+j).classList.toggle('picked',j===profile)
 });
 box.hidden=profile<0;if(profile<0)return;
 const p=N.profiles[i];
 box.innerHTML=`<div class="table-wrap"><table><thead><tr><th>${p.delay} ms / ${p.loss}%</th><th>校正后残差</th><th>最长间隔</th><th>≥ 66.7 ms 次数</th><th>画面年龄</th><th>判定</th></tr></thead>
 <tbody>${N.rows.filter(r=>r.delayMs===p.delay&&r.loss===p.loss).map(r=>`<tr><td>第 ${r.run} 轮</td><td>${r.residual.toFixed(3)} m</td><td>${r.longestGapMs.toFixed(1)} ms</td><td>${r.holdCount}</td><td>${r.viewAgeMs.toFixed(1)} ms</td><td>${r.rewound?(r.result==='Hit'?'回溯命中':'回溯未命中'):(r.decision==='Expired'?'超时回退':'当前状态')}</td></tr>`).join('')}</tbody></table></div>
 <p class="note">每轮主动注入 1.25 米本地预测偏差。纠正可使用途中已发出的权威状态，耗时与 RTT 不等价。</p>`;
}
const ledger=data.inventory;
let cursor=ledger.cancel;
function ledgerPanel(){
 return `<details id="ledger"><summary>逐步查看一次换弹中断与一次成功换弹</summary>
 <p>只看操作端的 ${ledger.steps.length} 次服务端状态变更。两次换弹开始时都剩 27 发。对照中途切换与换弹完成，观察两个槽位的弹药变化。</p>
 <div class="miniNav milestones">${[[ledger.begins[0],'首次换弹'],[ledger.cancel,'中途切换'],[ledger.begins[1],'再次换弹'],[ledger.complete,'换弹完成']].map(([step,label])=>`<button data-step="${step}">${label}</button>`).join('')}</div>
 <div id="ruleStep" role="status" aria-live="polite"></div>
 <div class="scrub miniNav"><button data-dir="-1" aria-label="上一条状态">← 上一步</button><input type="range" min="1" max="${ledger.steps.length}" value="${cursor}" id="ruleSeek" aria-label="选择服务端状态记录"><button data-dir="1" aria-label="下一条状态">下一步 →</button></div>
 <details id="rowRaw"><summary>查看对应日志原文</summary><p id="rawNumber"></p><pre id="rawValue" tabindex="0"></pre></details>
 </details>`
}
function showRule(n){
 cursor=Math.min(ledger.steps.length,Math.max(1,n));
 const s=ledger.steps[cursor-1], last=ledger.steps[cursor-2], both=x=>x.join(' / ');
 const phase={Inactive:'停止',Drawing:'切换中',Cycling:'冷却中',Reloading:'换弹中',Ready:'可操作'};
 const op={spawn:'出生',advance:'到达截止步',select:'切换槽位',reload:'开始换弹',offer:'收到开火请求',commit:'执行暂存请求',stop:'停止'};
 const label=s.slot===11?'主武器':'副武器';
 let caption=op[s.op], why='';
 if(cursor===ledger.cancel){
  caption='换弹中断，两个槽位的弹药都不变';
  why=`第一次换弹需要等到第 ${last.ready} 步。第 ${s.tick} 步切换到副武器，离完成还有 ${last.ready-s.tick} 步。主武器仍保留 ${both(s.a)}。`;
 }else if(cursor===ledger.complete){
  caption='换弹完成，备弹只转移一次';
  why=`第 ${last.tick} 步开始，第 ${last.ready} 步完成。主武器从 ${both(last.a)} 变为 ${both(s.a)}，总数保持 ${s.a[0]+s.a[1]} 发。`;
 }else if(s.op==='reload'){
  why=`请求 ${s.request} 已通过检查。到第 ${s.ready} 步才允许转移备弹，等待期间库存不变。`;
 }else if(s.op==='offer'||s.op==='commit'){
  why=`请求 ${s.request||s.resolved} · ${s.decision}。已确认 ${s.fires} 次开火。动作的下一次可用时刻由服务器确定。`;
 }else if(s.op==='select'){
  why=`已选中${label}。槽位版本从 ${last.selection} 增至 ${s.selection}，上一个版本的请求不能应用到新槽位。`;
 }else if(s.op==='advance'){
  why=`${phase[last.phase]} → ${phase[s.phase]}。服务端检查当前步是否达到记录的截止步。`;
 }else{
  why='开始新的生命，两个槽位的库存和动作序号重新初始化。';
 }
 const card=(name,k)=>`<div class="stock ${s.slot===k?'current':''}"><small>${name}${s.slot===k?' · 选中':''}</small><b>${both(k===11?s.a:s.b)}</b></div>`;
 $('ruleStep').innerHTML=`<div class="ledger-row"><article><small>记录 ${pad(cursor)} / ${ledger.steps.length}　·　服务端第 ${s.tick} 步　·　${phase[s.phase]}</small><h3>${caption}</h3><p>${why}</p></article>${card('主武器',11)}${card('副武器',12)}</div>
 ${s.ack?`<button class="jump" data-jump="ledger">慢放客户端确认前后 · ${(s.ack/1000).toFixed(3)} s ↗</button>`:'<p class="note">当前记录没有单独的客户端确认时间。</p>'}`;
 $('ruleSeek').value=String(cursor);
 $('rawNumber').textContent='workshop.log · 第 '+s.line+' 行　|　左侧为指令，右侧为执行后的服务端状态。';
 $('rawValue').textContent=s.raw;
 document.querySelectorAll('[data-step]').forEach(b=>b.setAttribute('aria-pressed',String(+b.dataset.step===cursor)));
 document.querySelector('[data-dir="-1"]').disabled=cursor===1;
 document.querySelector('[data-dir="1"]').disabled=cursor===ledger.steps.length;
}
function battleSheet(){
 const x=N.delivery;
 return `<div class="sheet">
 <div class="metric-top"><h3>43 秒实录 · 同一次开火，两个时间</h3>
 <div class="miniNav">${W.shots.map((s,i)=>`<button data-shot="${i}">第 ${s.request} 发</button>`).join('')}</div></div>
 <div id="shotInfo"></div>
 ${ledgerPanel()}
 <hr>
 <div class="metric-grid">
 <article><h3>乱序与去重</h3><strong class="bigNumber">${N.deliveryActor.accepted} / ${N.deliveryActor.localFire}</strong><p>专项测试中，服务端结算 ${N.deliveryActor.accepted} 次，本地播放 ${N.deliveryActor.localFire} 次。忽略 ${x.duplicates} 份相同版本和 ${x.stale} 份旧状态，回包重播开火 ${N.deliveryActor.ackFire} 次。</p><p class="note">接收层主动跳过、延后和重复投递指定状态。</p></article>
 <article><h3>历史碰撞判定</h3><strong class="bigNumber">${N.regions} 条射线</strong><p>两种角色各使用 9 个胶囊和 2 个盒体，取 3 组姿态与引擎碰撞结果对照。移动碰撞与分部位受击判定独立。</p><button class="jump" data-jump="history">看移动目标对照 ↗</button></article>
 <article><h3>完整对局</h3><strong class="bigNumber">${N.match.kills} 次击杀</strong><p>${N.match.respawns} 次复活和 ${N.match.protectedLives} 轮出生保护。双向断流 3 秒，解除后 ${N.outage.recoveredAfterMs} ms 恢复到服务端状态，位置残差 ${N.outage.residual.toFixed(3)} m。</p><p class="note">此处来自完整对局，和 77 秒演示独立采样。</p></article>
 </div><details><summary>展开连续操作与双通道到达记录</summary>
 <div class="table-wrap"><table><thead><tr><th>模拟条件</th><th>本地动作</th><th>权威结算</th><th>快速先到</th><th>可靠先到</th><th>补播</th><th>切换动作</th><th>换弹中断</th></tr></thead><tbody>
 ${N.stresses.map(s=>`<tr><td>${s.delayMs} ms　${s.loss}%</td><td>${s.localFire}</td><td>${s.accepted}</td><td>${s.early}</td><td>${s.reliable}</td><td>${s.ackFire+s.ackDraw}</td><td>${s.localDraw}</td><td>${s.cancelled}</td></tr>`).join('')}
 </tbody></table></div>
 <p>可靠同步保留完整状态。对时间敏感的变化同步发出一份不可靠 UDP 通知，两份数据共享版本号。只有更高版本能改变 HUD。额外通知会占用交火时的下行带宽。</p>
 </details>
 ${data.boundary&&data.slow?`<details><summary>查看两次早期测试暴露的问题</summary>
 <p>历史请求在 ${data.boundary.ageMs} ms 到达，超出上限 ${(data.boundary.ageMs-200).toFixed(1)} ms，按当前位置结算。另一轮中，画面年龄 ${data.slow.ageMs} ms 在窗口内，但确认到达客户端用了 ${data.slow.receipt} ms。两次分别来自旧构建的独立运行。</p>
 <p>后续为战斗状态增加了快速通知与版本去重。这个单次长延迟样本用于说明改动动机，无法据此推导整体延迟降幅。</p></details>`:''}
 <p class="note">独立 C# 规则回放核对 ${N.replayCases} 组测试、${fmt(N.replayRows)} 条记录，覆盖双槽弹药、动作阶段、请求序号和冷却截止步。地图碰撞另由 Unity 双端测试验证。</p>
 </div>`
}
function shotClocks(s){
 const pre=s.viewAgeMs-s.toAdmissionMs, max=pre+s.receipt, pct=t=>(100*t/max).toFixed(2)+'%';
 const track=(label,offset,ms,cls)=>`<div class="trace-line"><span>${label}</span><div><i class="${cls}" style="left:${pct(offset)};width:${pct(ms)}"></i><b style="left:${pct(pre)}"></b><b style="left:${pct(s.viewAgeMs)}"></b></div><strong>${ms.toFixed(1)} ms</strong></div>`;
 return `<details class="trace"><summary>两个时间为什么不能相加？</summary>
 <p>同一时间轴上的两条记录。两条白线之间是两者共有的 ${s.toAdmissionMs.toFixed(2)} ms，起点是本地动作，终点是${s.marker?'服务端收到输入标记':'服务端执行输入'}。</p>
 ${track('画面年龄',0,s.viewAgeMs,'view')}
 ${track('确认耗时',pre,s.receipt,'receipt')}
 <div class="table-wrap"><table><thead><tr><th>历史发布到接收</th><th>接收到画面</th><th>画面到本地动作</th><th>动作到准入</th><th>准入到执行</th><th>执行到收到状态 ¹</th></tr></thead>
 <tbody><tr>${[s.toClientMs,s.displayBufferMs,s.inputFrameMs,s.toAdmissionMs,s.postAdmissionMs,s.receipt-s.toAdmissionMs-s.postAdmissionMs].map(ms=>`<td>${ms.toFixed(2)} ms</td>`).join('')}</tr></tbody></table></div>
 <p class="note">前两段用两帧发布时间与接收时间加权估算。服务端在准入时检查 200 ms 上限，后续排队时间单列。¹ 最后一段为确认总耗时减去两段实测耗时的估值。仅对本机进程共用的高精度时钟做分解，数字经过四舍五入。</p></details>`;
}
let shotNo=1;
function showShot(i){
 shotNo=i;pressed('[data-shot]',i);
 const s=W.shots[i],ok=s.decision==='Valid';
 $('shotInfo').innerHTML=`<div class="verdict">
 <article><small>01　客户端本地动作</small><strong>${(s.at/1000).toFixed(3)} s</strong>
 <p>动作立即播放，弹匣仍显示 ${s.clip+1}。请求随输入提交。</p></article>
 <article><small>02　服务端收到时的画面年龄</small>
 <strong class="${ok?'mint':'gold'}">${s.age.toFixed(1)} ms</strong><div class="ruler ${ok?'mint':'gold'}"><i style="width:${Math.min(100,s.age/2.5)}%"></i></div>
 <p>白线为 200 ms 上限。${ok?'服务端重建所见姿态，再确认遮挡。':'超过时限，改用当前位置。此时目标静止，仍命中。'}</p></article>
 <article><small>03　本地动作至确认</small><strong>${s.receipt.toFixed(1)} ms</strong>
 <p>${s.path==='early'?'快速通知':'可靠状态'}先到，弹匣更新为 ${s.clip}，目标剩余生命 ${s.hp}。</p></article></div>
 <button class="jump" data-jump="shot">从第 ${s.request} 发前 0.6 秒开始慢放 ↗</button>
 <p class="note">画面年龄从目标历史时刻算到服务端准入时刻。确认耗时从本地动作算到客户端收到结果。两个时间段有重合。</p>${shotClocks(s)}`;
}
function sceneNote(c){
 const d=T.shot, off=T.offsets[0], on=T.offsets[1];
 const lines=[
 `第 2 发的画面年龄为 ${d.age.toFixed(1)} ms。按裁决时的位置会打空，回到所见位置后命中，生命从 100 降到 ${d.hp}。下方三发来自另一段静止目标测试。`,
 `固定缓冲是 2 步。自适应段观测到的峰值为 ${T.compare.delayMax.toFixed(2)} 步，渲染时得到 ${T.compare.adaptiveBlends} 次处于相邻快照之间的位置。下表用独立的四档网络测试观察停顿。`,
 `关闭本地预测后，首次位移等待了 ${T.motors[0].elapsedMs.toFixed(1)} ms。开启后本次为 ${T.motors[1].elapsedMs.toFixed(1)} ms。这里统计从采样到首次位移的时间。显示器延迟不在测量范围内。`,
 `两次均注入 ${off.logical.toFixed(2)} 米偏差。开启镜头平滑后，镜头瞬移量从 ${off.instantJump.toFixed(3)} 米降至 ${on.instantJump.toFixed(3)} 米。${T.decay[1].elapsedMs.toFixed(0)} ms 后采样的镜头偏差为 ${T.decay[1].finalOffset.toFixed(3)} 米。两次碰撞位置都立即恢复。`,
 `保留原连接并丢弃 3 秒流量。恢复后 ${T.end.recoveryMs} ms 收到新姿态，最终位置残差 ${T.stages.residual.toFixed(3)} 米。战斗系统页的完整对局采用另一次测试，恢复判定条件也不同。`];
 return `<aside class="sceneNote"><h3>77 秒网络对照　/　${stages[1][c][1]}</h3><p>${lines[c===5?0:c]}</p></aside>`;
}
function setTopic(t,fromScene=false){
 topic=t;
 root.style.setProperty('--topic',colors[t]);
 pressed('[data-topic]',t);
 $('evidence').innerHTML=(fromScene&&film?sceneNote(chapter):'')+[clientSheet,networkSheet,battleSheet][t]();
 profile=-1;
 if(t===0)showBenchRun(0);
 if(t===2){showShot(shotNo);showRule(cursor);$('ruleSeek').oninput=e=>showRule(+e.target.value)}
 openSource(sources.findIndex(s=>s.topic===t));
}
function showSnippet(name){
 const index=sources.findIndex(s=>s.name===name);
 if(index<0)throw new Error('Unknown source '+name);
 openSource(index);
}
function openSource(index){
 sourceNo=index;
 const s=sources[index];pressed('[data-code]',index);
 $('sourcePath').textContent=s.path+'　L'+s.line;
 $('why').textContent=s.why;
 $('code').innerHTML=s.code.split('\n').map((line,i)=>{
  const out=esc(line).replace(/\b(internal|private|public|override|static|bool|uint|int|double|float|var|ref|return|if|else|switch|case|for|foreach|using|new|void|true|false|null|out|default)\b/g,'<b>$1</b>').replace(/(\/\/.*)$/,'<i>$1</i>');
  return `<em>${i+s.line}</em>${out}   `
 }).join('\n');
 $('code').parentElement.scrollLeft=0;
}
function setRate(n){v.playbackRate=n;savedRate=n;$('speed').value=String(n)}
function jump(movie,at){
 selectFilm(movie);setRate(.5);seek(at,true);
 $('demo').scrollIntoView({block:'start'})
}
document.addEventListener('click',ev=>{
 const b=ev.target.closest('button');
 if(ev.target.closest('nav a[href="#metrics"],nav a[href="#source"]'))v.pause();
 if(!b)return;
 const ds=b.dataset;
 if('film' in ds&&film!==+ds.film){setRate(1);selectFilm(+ds.film);setTopic(stages[film][0][2],true)}
 if('point' in ds)seek(stages[film][+ds.point][0]+.01,true);
 if('topic' in ds){v.pause();setTopic(+ds.topic)}
 if('run' in ds)showBenchRun(+ds.run);
 if('profile' in ds)showProfile(+ds.profile);
 if('shot' in ds){v.pause();showShot(+ds.shot)}
 if('dir' in ds)showRule(cursor+(+ds.dir));
 if('step' in ds)showRule(+ds.step);
 if(ds.jump==='ledger')jump(0,ledger.steps[cursor-1].ack/1000-.85);
 if('code' in ds){v.pause();openSource(+ds.code)}
 if('snippet' in ds){v.pause();showSnippet(ds.snippet);$('source').scrollIntoView({block:'start'})}
 if(ds.jump==='history')jump(1,1);
 if(ds.jump==='shot')jump(0,W.shots[shotNo].at/1000-.6);
});
$('film').onclick=toggle;
$('play').onclick=toggle;
$('seek').oninput=e=>seek(+e.target.value);
$('speed').onchange=e=>setRate(+e.target.value);
$('slower').onclick=()=>{setRate(.5);seek(stages[film][chapter][0]+.01,true)};
$('inspect').onclick=()=>{
 const active=!film&&v.currentTime>18.46&&v.currentTime<20.02?2:stages[film][chapter][2];
 v.pause();
 if(active===2&&!film){shotNo=Math.max(0,W.shots.filter(s=>s.at<=v.currentTime*1000).length-1)}
 setTopic(active,true);
 let section=$('metrics');
 if(film)showSnippet(['历史时间校验','自适应插值','预测与权威校正','预测与权威校正','自适应插值','历史时间校验'][chapter]);
 if(!film&&v.currentTime>=28.4){
  $('ledger').open=true;
  const row=ledger.steps.filter(s=>s.ack&&s.ack<=v.currentTime*1000).at(-1);
  showRule(row?.ordinal||ledger.begins[0]);section=$('ledger');showSnippet('切换与换弹');
 }
 section.scrollIntoView({block:'start'})
};
$('full').onclick=async()=>{
 if(document.fullscreenElement)await document.exitFullscreen();
 else if(v.requestFullscreen){v.controls=true;try{await v.requestFullscreen()}catch{v.controls=false}}
 else if(v.webkitEnterFullscreen)v.webkitEnterFullscreen();
};
document.addEventListener('fullscreenchange',()=>{if(!document.fullscreenElement)v.controls=false});
document.addEventListener('keydown',e=>{
 if(e.altKey||e.ctrlKey||e.metaKey||e.target.closest('button,input,a,select,summary,pre'))return;
 if(e.code==='Space'){e.preventDefault();toggle()}
 if(e.code==='ArrowLeft'||e.code==='ArrowRight'){e.preventDefault();seek(v.currentTime+(e.code==='ArrowLeft'?-3:3))}
});
v.onplay=v.onpause=v.onended=playback;
v.onseeked=()=>update(v.currentTime);
v.onerror=()=>{$('env').textContent='本机解码失败，请用支持 H.264 的浏览器打开'};
document.addEventListener('visibilitychange',()=>{if(document.hidden)v.pause()});
$('sources').innerHTML=sources.map((s,i)=>`<button data-code="${i}"><span>${pad(i+1)}</span>${s.name}</button>`).join('');
$('stampHash').textContent='构建 '+data.binary.slice(0,10);
selectFilm(0);setTopic(0);
