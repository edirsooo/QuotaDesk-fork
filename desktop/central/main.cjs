'use strict'
const {app,BrowserWindow,WebContentsView,ipcMain,session,shell,dialog,Menu}=require('electron')
const fs=require('node:fs'),path=require('node:path'),os=require('node:os'),readline=require('node:readline')
const {valid,clean,feed}=require('./policy.cjs')
const file=name=>path.join(__dirname,name)
const read=name=>fs.readFileSync(file(name),'utf8')
const defaults=[
 ['t3','T3 Code','http://127.0.0.1:3773/'],['habblaud','Habblaud','http://127.0.0.1:4747/'],
 ['openbot','OpenBot','https://openbot.run/app'],['chatgpt','ChatGPT','https://chatgpt.com/'],
 ['claude','Claude','https://claude.ai/'],['gemini','Gemini','https://gemini.google.com/'],
 ['higgsfield','Higgsfield','https://higgsfield.ai/'],['flow','Flow','https://labs.google/fx/tools/flow']
].map(([id,name,url],i)=>({id,name,url,group:i<6?'ia':'other'}))
app.setPath('userData',path.join(app.getPath('appData'),'QuotaDesk-Central'))
app.enableSandbox()
const settings=path.join(app.getPath('userData'),'atalhos.json')
let apps=defaults
try{apps=clean(JSON.parse(fs.readFileSync(settings,'utf8')))||defaults}catch{}
let win,active='',tabs=[],cards=[],rect=null,attached,closing=false
const views=new Map(),popups=new Map(),prefs={sandbox:true,contextIsolation:true,nodeIntegration:false,webSecurity:true,webviewTag:false}
const cur=()=>views.get(active)?.webContents
function sync(){
 if(!win||closing||win.isDestroyed())return
 const c=cur(),h=c?.navigationHistory
 const pages=tabs.map(id=>{
  const wc=views.get(id).webContents
  const u=wc.getURL()
  return {id,name:apps.find(a=>a.id===id)?.name||wc.getTitle().slice(0,48)||'Página',url:valid(u)?u.split(/[?#]/)[0]:''}
 })
 win.webContents.send('state',{apps,active,tabs,pages,cards,canBack:!!h?.canGoBack(),canForward:!!h?.canGoForward(),loading:!!c?.isLoading(),error:views.get(active)?.error||''})
}
function place(){
 if(!win||closing||win.isDestroyed())return
 const v=rect&&views.get(active)
 if(attached&&attached!==v){win.contentView.removeChildView(attached);attached=null}
 if(!v)return
 const [w,h]=win.getContentSize(),{x,y,width,height}=rect
 if(!attached){win.contentView.addChildView(v);attached=v}
 v.setBounds({x,y,width:Math.max(0,Math.min(w-x,width)),height:Math.max(0,Math.min(h-y,height))})
}
const isT3=id=>/^t3($|[-_])/.test(id)
function trusted(v){
 const url=v.webContents.getURL()
 return valid(url)&&new URL(url).origin===v.origin
}
function install(v){
 if(!trusted(v))return
 const c=v.webContents
 if(isT3(v.id))c.executeJavaScript(read('workspace.js')).catch(()=>{})
 if(v.id==='habblaud'&&v.origin==='http://127.0.0.1:4747'){
  c.executeJavaScript(read('office.js')+'('+JSON.stringify(v.origin)+',"Computador","Mac");').then(updateOffice).catch(()=>{})
 }
}
async function updateOffice(){
 const v=views.get('habblaud')
 if(!v||v.origin!=='http://127.0.0.1:4747'||!trusted(v))return
 let data=null
 try{
  const p=path.join(os.homedir(),'.quotadesk','openbot.json'),s=fs.lstatSync(p)
  if(s.isFile()&&s.size<=32768)data=feed(JSON.parse(fs.readFileSync(p,'utf8')))
 }catch{}
 await v.webContents.executeJavaScript('if(location.origin==="http://127.0.0.1:4747")window[Symbol.for("quotadesk.office")]?.([],null,'+JSON.stringify(data)+')').catch(()=>{})
}
function open(id,url,partition){
 if(closing||!win||win.isDestroyed())return
 if(!views.has(id)){
  url=url||apps.find(a=>a.id===id)?.url
  if(!valid(url)||views.size>=64)return
  const v=new WebContentsView({webPreferences:{...prefs,partition:partition||'persist:qd-'+(id.startsWith('page-')?'browser':id)}})
  v.id=id;v.origin=new URL(url).origin
  const c=v.webContents
  views.set(id,v);tabs.push(id)
  c.session.setPermissionRequestHandler(async (wc,permission,cb,details)=>{
   if(permission!=='media'||!details.isMainFrame||!details.mediaTypes?.length||details.mediaTypes.some(x=>x!=='audio'))return cb(false)
   const origin=new URL(wc.getURL()).origin
   if(!origin.startsWith('https://')||origin!==new URL(details.requestingUrl).origin)return cb(false)
   const r=await dialog.showMessageBox(win,{type:'question',message:'Permitir que '+origin+' use o microfone agora?',buttons:['Cancelar','Permitir'],defaultId:0,cancelId:0})
   cb(r.response===1&&!wc.isDestroyed()&&wc.getURL().startsWith(origin+'/'))
  })
  c.session.setPermissionCheckHandler(()=>false)
  c.setWindowOpenHandler(({url})=>{if(valid(url))setImmediate(()=>open('page-'+require('node:crypto').randomUUID(),url,partition||'persist:qd-'+(id.startsWith('page-')?'browser':id)));return {action:'deny'}})
  c.on('will-navigate',(e,u)=>{if(!valid(u))e.preventDefault()})
  c.on('will-redirect',(e,u,_,main)=>{if(main&&!valid(u))e.preventDefault()})
  c.on('did-start-loading',()=>{v.error='';sync()})
  c.on('did-fail-load',(_,code,desc,url,main)=>{
   if(main&&code!==-3){v.error='Conexão indisponível. Confira o endereço e se o serviço está aberto.';sync()}
  })
  c.on('did-finish-load',()=>{install(v);sync()})
  for(const ev of ['did-stop-loading','did-navigate-in-page','page-title-updated'])c.on(ev,sync)
  c.on('before-input-event',(e,k)=>{
   if(k.type!=='keyDown'||!(k.control||k.meta))return
   if(k.key.toLowerCase()==='w'){e.preventDefault();setImmediate(()=>close(id))}
   if(k.key.toLowerCase()==='r'){e.preventDefault();c.reload()}
  })
  c.loadURL(url).catch(()=>{})
 }
 active=id;place();sync()
}
function newPage(url){open('page-'+require('node:crypto').randomUUID(),url)}
function close(id){
 const v=views.get(id)
 if(!v)return
 const i=tabs.indexOf(id)
 tabs.splice(i,1);views.delete(id)
 if(active===id)active=tabs[Math.min(i,tabs.length-1)]||''
 popups.get(id)?.close();place();v.webContents.close();sync()
}
function live(){
 const id=active,v=views.get(id)
 if(!v||!isT3(id)||!trusted(v))return
 if(popups.has(id))return popups.get(id).show()
 const p=new BrowserWindow({width:740,height:490,minWidth:320,minHeight:220,alwaysOnTop:true,backgroundColor:'#0c111d',webPreferences:prefs})
 popups.set(id,p)
 let key=null,busy=false
 const script=read('live-view.js')
 p.loadFile(file('live.html'))
 const timer=setInterval(async()=>{
  if(busy||p.isDestroyed()||p.isMinimized())return
  busy=true
  try{
   const r=trusted(v)?await v.webContents.executeJavaScript('('+script+')('+[v.origin,key,'Agente',1200].map(x=>JSON.stringify(x)).join(',')+')').catch(()=>null):null
   const ok=typeof r?.frame==='string'&&r.frame.startsWith('data:image/jpeg;base64,')&&r.frame.length<5000000&&typeof r.key==='string'&&(!key||key===r.key)
   if(ok)key=r.key
   if(!p.isDestroyed())await p.webContents.executeJavaScript('(()=>{const i=document.querySelector("img");i.hidden='+(!ok)+';i.src='+JSON.stringify(ok?r.frame:'')+'})()')
  }catch{}finally{busy=false}
 },200)
 p.on('closed',()=>{clearInterval(timer);popups.delete(id)})
}
ipcMain.on('command',(e,action,d)=>{
 if(!win||closing||e.sender!==win.webContents||e.senderFrame!==win.webContents.mainFrame)return
 const c=cur()
 switch(action){
  case 'bounds':
   rect=d&&['x','y','width','height'].every(k=>Number.isFinite(d[k])&&d[k]>=0&&d[k]<65536)?Object.fromEntries(['x','y','width','height'].map(k=>[k,Math.round(d[k])])):null
   place();return
  case 'toggle':if(active===d)active='';else return open(d);break
  case 'select':return open(d)
  case 'close':return close(d)
  case 'tabs':if(Array.isArray(d)&&d.length===tabs.length&&new Set(d).size===tabs.length&&d.every(x=>views.has(x)))tabs=d;break
  case 'apps':{
   const a=clean(d);if(!a)return sync()
   try{fs.writeFileSync(settings+'.tmp',JSON.stringify(a),{mode:0o600});fs.renameSync(settings+'.tmp',settings)}
   catch{return dialog.showErrorBox('QuotaDesk','Não foi possível salvar os atalhos.')}
   for(const old of apps)if(!a.some(x=>x.id===old.id&&old.url===x.url))close(old.id)
   apps=a;break
  }
  case 'new':return newPage(d)
  case 'navigate':if(valid(d)){if(!c)return newPage(d);c.loadURL(d).catch(()=>{})}break
  case 'back':if(c?.navigationHistory.canGoBack())c.navigationHistory.goBack();break
  case 'forward':if(c?.navigationHistory.canGoForward())c.navigationHistory.goForward();break
  case 'reload':c?.reload();break
  case 'external':if(c&&valid(c.getURL()))shell.openExternal(c.getURL()).catch(()=>{});break
  case 'live':return live()
  case 'panel':case 'refresh':process.stdout.write('qd:'+action+'\n');break
 }
 place();sync()
})
app.whenReady().then(()=>{
 Menu.setApplicationMenu(Menu.buildFromTemplate([...(process.platform==='darwin'?[{role:'appMenu'}]:[]),{role:'editMenu'},{role:'viewMenu',submenu:[{role:'togglefullscreen'}]},{role:'windowMenu'}]))
 win=new BrowserWindow({width:1120,height:900,minWidth:480,minHeight:560,backgroundColor:'#101827',title:'QuotaDesk · Central',webPreferences:{...prefs,preload:file('preload.cjs')}})
 win.webContents.on('will-navigate',e=>e.preventDefault())
 win.webContents.setWindowOpenHandler(()=>({action:'deny'}))
 win.on('close',()=>{closing=true;for(const v of views.values())v.webContents.close();for(const p of popups.values())p.close()})
 win.on('closed',()=>app.quit())
 win.on('resize',place)
 win.loadFile(file('index.html'))
 setInterval(updateOffice,5000)
 const input=readline.createInterface({input:process.stdin})
 input.on('line',line=>{
  if(line==='quit')return app.quit()
  if(line==='show'){win.restore();win.show();win.focus();return}
  try{const data=JSON.parse(line);if(Array.isArray(data)){cards=data;sync()}}catch{}
 })
 input.on('close',()=>app.quit())
})
