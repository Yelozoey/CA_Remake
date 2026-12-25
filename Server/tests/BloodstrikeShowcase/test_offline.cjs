const {chromium}=require('playwright');
const path=require('node:path'),fs=require('node:fs'),{pathToFileURL}=require('node:url');
const file=process.argv[2]||path.resolve(__dirname,'../../../Reports/FishNet/Engineering/index.html');
const dir=process.argv[3]||fs.mkdtempSync(path.join(require('node:os').tmpdir(),'Bloodstrike-Web-'));
const full=!process.argv.includes('--quick');
fs.mkdirSync(dir,{recursive:true});
(async()=>{
const executablePath=[process.env.CHROME_PATH,'C:/Program Files/Google/Chrome/Application/chrome.exe','C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'].find(p=>p&&fs.existsSync(p));
const b=await chromium.launch({executablePath,headless:true,args:['--disable-background-networking','--disable-default-apps','--disable-sync','--disable-gpu','--no-first-run','--no-default-browser-check','--disable-extensions','--disable-component-update']});
try{
const page=await b.newPage({viewport:{width:1366,height:768},reducedMotion:'reduce',locale:'zh-CN'});
const errors=[],net=[];
const check=(ok,what)=>{if(!ok)throw new Error(what)};
page.on('pageerror',x=>errors.push(x.message));
page.on('console',x=>{if(x.type()==='error')errors.push(x.text().slice(0,180))});
await page.route('**/*',r=>{const url=r.request().url();if(/^https?:/.test(url)){net.push(url);return r.abort()}return r.continue()});
page.setDefaultTimeout(6000);
await page.goto(pathToFileURL(file).href,{waitUntil:'load',timeout:25000});
const inspect=()=>page.evaluate(()=>({video:[video.duration,video.videoWidth,video.readyState,video.currentTime],h:[document.body.scrollWidth,window.innerWidth,document.querySelector('.viewer').offsetHeight],chap:document.getElementById('chapterName').textContent,head:document.querySelector('#focus h2')?.textContent,overflows:Array.from(document.querySelectorAll('button,h2,h3,header,.inspector,.controls,.source-panel')).filter(x=>x.clientWidth+3<x.scrollWidth).map(x=>x.id||x.textContent.slice(0,25))}));
async function snap(n){const report=await inspect();console.log(n,JSON.stringify(report));if(report.h[0]>report.h[1]+1||report.overflows.length)errors.push('layout overflow '+n);
// The C# viewer intentionally contains double.NaN in SnapshotWindow. Check the UI and calculations only.
const visible=await page.locator('#demo,#metrics,#why,footer').allInnerTexts();
if(/undefined|NaN|Infinity/.test(visible.join(' ')))errors.push('invalid number '+n); await page.screenshot({path:path.join(dir,n+'.jpg'),quality:85})}
await page.waitForFunction(()=>document.getElementById('video').readyState>=2,null,{timeout:16000});
await snap('desktop');
check((await inspect()).video[0]===43,'Short film length');
const paths=await page.evaluate(()=>Array.from(document.querySelectorAll('script[type="application/octet-stream"]'),x=>x.textContent.length));
check(paths.length===2&&Math.min(...paths)>100000,'Missing films');
async function jump(n){await page.locator('[data-point="'+n+'"]').click();await page.waitForFunction(()=>!video.seeking&&video.readyState>=2);await page.locator('#play').click()}
await jump(1);await page.locator('#seek').evaluate(el=>{el.value='11.82';el.dispatchEvent(new Event('input'))});await page.waitForFunction(()=>!video.seeking);await snap('stream');
await page.locator('#inspect').click();await page.locator('[data-profile="2"]').click();await snap('net');
await page.locator('[data-topic="2"]').click();await page.locator('[data-shot="1"]').click();await snap('battle');
if(full){
 await page.locator('.trace>summary').click();
 await page.locator('#evidence').evaluate(x=>x.scrollIntoView({block:'start'}));await snap('trace');
 await page.locator('.trace>summary').click();await page.locator('#ledger>summary').click();
 await page.locator('#ledger').evaluate(x=>x.scrollIntoView({block:'center'}));await snap('ledger');
 check((await page.locator('#ruleStep').innerText()).includes('换弹中断'),'Cancellation');
 const count=+(await page.locator('#ruleSeek').getAttribute('max'));
 for(let n=1;n<=count;n++){
   const state=await page.locator('#ruleSeek').evaluate((el,i)=>{
     el.value=''+i;el.dispatchEvent(new Event('input'));return [document.getElementById('rawValue').textContent,document.getElementById('ruleStep').innerText];
   },n);
   check(+state[0].split(',')[1]===n&&!/undefined|NaN/.test(state[1]),'Row '+n);
 }
 check((await page.locator('#ruleStep').innerText()).includes('30 / 57'),'Reserve transfer');
 await page.locator('[data-dir="-1"]').click();check((await page.locator('#ruleStep').innerText()).includes('换弹中'),'Reload start');
 await page.locator('[data-dir="1"]').click();
 await page.locator('[data-jump="ledger"]').click();await page.waitForFunction(()=>!video.paused&&video.currentTime>35.9&&video.playbackRate===.5);
 await page.locator('#play').click();check(await page.locator('#speed').inputValue()==='0.5','Speed label');
 await page.locator('#inspect').click();check(await page.locator('#ledger').getAttribute('open')!==null,'Inspection did not target rules');
 await page.locator('[data-shot="1"]').click();
}
await page.locator('[data-jump="shot"]').click();await page.waitForFunction(()=>!video.paused&&video.currentTime>23);await page.locator('#play').click();await snap('shot');
await page.locator('[data-film="1"]').click();await page.waitForFunction(()=>video.readyState>=2&&video.duration>75);await jump(2);await snap('long');
check((await inspect()).video[0]===77,'Long film length');
if(full){
 for(let n=0;n<6;n++){
  await jump(n);await page.locator('#inspect').click();
  check(await page.locator('.sceneNote').count()===1,'Long chapter '+n);
  check(!/NaN|undefined|Infinity/.test(await page.locator('.sceneNote').innerText()),'Long metric '+n);
  await page.locator('nav a[href="#demo"]').click();
 }
 await page.locator('#seek').evaluate(el=>{el.value='15.6';el.dispatchEvent(new Event('input'))});await page.waitForFunction(()=>!video.seeking&&video.readyState>=2);
 await page.evaluate(()=>window.scrollTo(0,0));
 await snap('history');
}
await page.locator('nav a[href="#source"]').click();await page.locator('[data-code="4"]').click();await snap('code');
if(full){
 await page.locator('nav a[href="#demo"]').click();
 for(const size of [[1920,1080],[1280,720],[1024,768],[820,1100],[390,844],[320,700]]){
  await page.setViewportSize({width:size[0],height:size[1]});await page.evaluate(()=>window.scrollTo(0,0));await snap('w'+size[0]);
 }
 await page.locator('[data-film="0"]').click();await page.waitForFunction(()=>video.readyState>=2&&video.duration<45);
 await page.setViewportSize({width:390,height:844});await snap('compact');
 await page.locator('[data-topic="2"]').click();await page.locator('#ledger>summary').click();
 await page.locator('#ledger').evaluate(x=>x.scrollIntoView({block:'center'}));await snap('compact-ledger');
 await page.setViewportSize({width:1366,height:768});await page.locator('[data-topic="0"]').click();await page.locator('[data-run="4"]').click();await page.locator('nav a[href="#metrics"]').click();await snap('client');
 await page.locator('#evidence details>summary').first().click();
 await page.locator('[data-snippet="异步读取画面"]').click();check((await page.locator('#sourcePath').innerText()).includes('BloodstrikeFrameRecorder.cs'),'Recorder source');
 await snap('async');
 const pending=page.waitForEvent('download');
 await page.locator('#labFile').click();
 const downloaded=await pending;
 check(downloaded.suggestedFilename()==='RulesLab.zip','Unexpected download');
 const fileBytes=fs.readFileSync(await downloaded.path());
 const sum=x=>require('node:crypto').createHash('sha256').update(x).digest('hex');
 const expected=process.env.RULES_LAB_SHA256||sum(fs.readFileSync(path.join(path.dirname(file),'RulesLab.zip')));
 check(sum(fileBytes)===expected.toLowerCase(),'Offline source package changed');
 console.log('rules lab verified bytes',fileBytes.length);
 const sourceCount=await page.locator('[data-code]').count();check(sourceCount>=11,'Missing snippets');
 for(let i=0;i<sourceCount;i++){await page.locator('[data-code="'+i+'"]').click();if((await page.locator('#code').innerText()).length<50)errors.push('missing code '+i)}
 await page.locator('nav a[href="#demo"]').click();await page.locator('#cover').click();await page.waitForFunction(()=>video.currentTime>0.08);await page.locator('#play').click();await page.locator('#slower').click();await page.waitForFunction(()=>video.playbackRate===0.5&&!video.paused);
 await page.locator('#play').click();
}
console.log('errors',JSON.stringify(errors),'external requests',net.length);
if(errors.length||net.length)process.exitCode=1;
}finally{await b.close()}
})().catch(e=>{console.error(String(e).slice(0,450));process.exitCode=1});
