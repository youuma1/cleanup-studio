<script lang="ts">
 import StartupDrift from './StartupDrift.svelte'
 let startupFromDashboard=$state<'history'|'compare'|''>('')
 import {formatSize} from './format'
 import {searchCommands,searchMatcher} from './command-search'
 import {diskProgress,quantity} from './progress'
 import {renderCard} from './card'
 import {onMount,tick,untrack} from 'svelte'
 import Undo from './Undo.svelte'
 import Share from './Share.svelte'
 import AiRadar from './AiRadar.svelte'
 import Sweeper from './Sweeper.svelte'
 import StorageSpectrum from './StorageSpectrum.svelte'
 let revealed=$state(false)
 import StorageChangesCard from './StorageChangesCard.svelte'
 let focus=$state('')
 async function safeActions(route:string,trail?:{id:string,name:string,bytes:number}[]|null){
  if(busy||prefs?.probe)return
  if(route==='new-disk'){space='disk';await tick();explorer?.scan();return}
  focus=['shader','engine','developer','virtual'].includes(route)?route:''
  space=focus?'dev':route
  if(route==='disk'&&trail?.length){await tick();explorer?.resume(trail)}
 }
 import SpacePlan from './SpacePlan.svelte'
 let actions=$state<SpacePlan>()
 import RuleEditor from './RuleEditor.svelte'
 import Workflows from './Workflows.svelte'
 import ForecastCard from './ForecastCard.svelte'
 import ImpactCard from './ImpactCard.svelte'
 import Illustration from './Illustration.svelte'
 let initCompact=false
 try{initCompact=localStorage.getItem('cleanup-studio-compact')==='1';document.documentElement.classList.toggle('compact-lists',initCompact)}catch{}
 let welcomed=$state(false),compactLists=$state(initCompact)
 try{welcomed=localStorage.getItem('cleanup-studio-welcomed')==='1'}catch{}
 function dismissWelcome(){welcomed=true;try{localStorage.setItem('cleanup-studio-welcomed','1')}catch{}}
 function replayWelcome(){welcomed=false;try{localStorage.removeItem('cleanup-studio-welcomed')}catch{};space='';home=true}
 function setCompact(next:boolean){compactLists=next;document.documentElement.classList.toggle('compact-lists',next);try{localStorage.setItem('cleanup-studio-compact',next?'1':'0')}catch{}}
 let inspectedRow=$state<Row>()
 function safetyBadge(r:Row){
  if(r.id==='bin'||r.id==='app-crash-dumps')return {label:t('Review'),tone:'var(--c-amber)'}
  if(direct||r.status==='partial'||r.status==='busy')return {label:t('Caution'),tone:'var(--c-coral)'}
  return {label:t('Quarantine'),tone:'var(--c-emerald)'}
 }
 let viewport=$state(window.innerWidth),manual=$state<boolean>(),settingsTab=$state<'general'|'trust'>('general')
 let compact=$derived(manual??viewport<970)
 import {History,PanelLeft,Search,LayoutDashboard,Brush,Copy,CodeXml,LockOpen,PanelsTopLeft,Rocket,SlidersHorizontal,Gamepad2,Settings2,EyeOff,Moon,Cpu,MemoryStick,ScanLine,HardDrive,CheckCircle2,ShieldCheck,ArrowRight,RefreshCw,BrainCircuit,X} from '@lucide/svelte'
 import {confirmationKeys} from './confirmation'
 import Library,{type LibraryData} from './Library.svelte'
 let library=$state<LibraryData>(),gameQuery=$state(''),gameSort=$state('size')
 import Settings from './Settings.svelte'
 import {labelsFor} from './labels'
 const themes=['System','Light','Dark','Midnight','Graphite','AMOLED']
 let settings:ReturnType<typeof Settings>|undefined=$state(), explorer:ReturnType<typeof Space>|undefined=$state(),hub:ReturnType<typeof Hub>|undefined=$state(),workflows:ReturnType<typeof Workflows>|undefined=$state()
 let dialog=$state<HTMLDialogElement>(null!), search=$state<HTMLInputElement>(null!)
 let query=$state(''), cursor=$state(0), revision=$state(0),toasts=$state<{id:number,text:string,undo?:boolean}[]>([]),finding=$state(false)
 let toastSeq=0
 const toastTimers=new Set<number>()
 function toast(text:string,undo=false){
  const id=++toastSeq
  toasts=[...toasts.slice(-2),{id,text,undo}]
  const tid=window.setTimeout(()=>{toastTimers.delete(tid);toasts=toasts.filter(x=>x.id!==id)},3600)
  toastTimers.add(tid)
 }
 async function report(json=false,privacy=true){
  if(busy)return
  busy='report'
  try{if(await call<boolean>('report',{json,privacy}))toast(t('Report saved'))}catch{toast(t('Cannot save report. Choose a new file.'))}
  finally{busy=''}
 }
 function summary(r:Result){return (r.quarantined?t('Quarantined · space not freed '):t('Deleted '))+size(r.bytes)+t(' in ')+r.seconds.toFixed(1)+t(' s')}
 function share(r:Result){call('share',{text:summary(r)+' · '+r.outcome+' · '+t('Errors')+' '+r.failed}).then(()=>toast(t('Copied')),()=>toast(t('Copy failed')))}
 const symbols:Record<string,typeof Search>={home:LayoutDashboard,scan:ScanLine,xray:ScanLine,folder:HardDrive,updates:RefreshCw,winget:PanelsTopLeft,sidebar:PanelLeft,cleanup:Brush,cleanprofile:Brush,sweeper:Brush,disk:HardDrive,ai:BrainCircuit,dup:Copy,dev:CodeXml,devInspector:CodeXml,unlock:LockOpen,undo:History,games:Gamepad2,apps:PanelsTopLeft,startup:Rocket,tweaks:SlidersHorizontal,preset:SlidersHorizontal,storage:HardDrive,vault:ShieldCheck,settings:Settings2,trust:ShieldCheck,privacy:EyeOff,theme:Moon,item:SlidersHorizontal,tab:PanelsTopLeft,rule:Brush,snapshot:Rocket,model:BrainCircuit,backup:History,workflow:Brush}
 type PaletteData={rules:string[],snapshots:string[],models:string[],backups:string[]}
 let paletteData=$state<PaletteData>({rules:[],snapshots:[],models:[],backups:[]})
 const commands=$derived.by(()=>{
  const names:Record<string,string>={home:t('Dashboard'),scan:t('Smart Scan'),xray:t('X-Ray'),folder:t('Analyze folder'),cleanup:t('Cleanup'),sweeper:t('Smart Downloads'),disk:t('Disk Space'),ai:t('AI Radar'),dup:t('Duplicates'),dev:t('Dev Space'),devInspector:t('Dev Space')+' · Docker / WSL2',unlock:t('Unlocker'),undo:t('Undo Center'),games:t('Games'),apps:t('Apps'),startup:t('Startup'),tweaks:t('Tweaks'),storage:t('System reserves'),vault:t('Quarantine'),settings:t('Settings'),trust:t('Security & Transparency'),updates:t('Check for updates'),winget:t('Updates'),sidebar:t('Sidebar'),shortcuts:t('Shortcuts'),report:t('Export report')+' · HTML',json:t('Export report')+' · JSON',diagnostics:t('Copy diagnostics'),privacy:t('Privacy Mode'),taskmgr:t('Task Manager'),msinfo32:t('System Information'),resmon:t('Resource Monitor')}
  names['language/auto']=t('Language')+' · '+t('Same as Windows')
  for(const [code,name] of Object.entries(prefs?.languages??{}))names['language/'+code]=t('Language')+' · '+name
  for(const key of themes)names['theme/'+key]=t('Theme')+' · '+t(key)
  const labels=labelsFor(t)
  for(const [k,lbl] of [['clean','Clean & Safe'],['dev','Developer'],['gaming','Gaming & Speed'],['privacy','Fewer recommendations'],['minimal','Minimalism'],['battery','Laptop & Battery']])
   names['preset/'+k]=labels.tweaks+' · '+t(lbl)
  for(const [idx,lbl] of [[0,'Basic'],[1,'Gaming and media'],[2,'Developer'],[3,'All safe']] as const)
   names['cleanprofile/'+idx]=t('Cleanup')+' · '+t(lbl)
  for(const [wfId,wfLbl] of [['hygiene','Weekly safe hygiene'],['project','Project space prep'],['audit','Startup and updates audit']] as const)
   names['workflow/'+wfId]=t('Maintenance workflows')+' · '+t(wfLbl)
  for(const key of prefs?.tweaks??[])names['item/'+key]=labels.tweaks+' · '+labels[key]
  for(const key of ['appx','winget','pins','history','left'])names['tab/'+key]=(key==='appx'?'AppX':key==='left'?names.apps:'WinGet')+' · '+labels[key]
  if(!prefs?.privacy){
   for(const r of paletteData.rules)names['rule/'+r]=t('Custom cleanup rules')+' · '+r
   for(const s of paletteData.snapshots)names['snapshot/'+s]=t('Startup snapshots')+' · '+s.replace('!','')
   for(const m of paletteData.models)names['model/'+m]=t('AI Radar')+' · '+m
   for(const b of paletteData.backups)names['backup/'+b]=t('Undo Center')+' · '+b
  }
  names.actions=t('Space action plan')
  names.health=t('System health')+' · '+t('Browser profiles')
  names.sweeper=t('Smart Downloads')+' · '+t('Old installers')
  return searchCommands(names,query)
 })
 async function choose(id:string){
  dialog.close()
  if(!prefs||busy||!id)return
  const [key,value]=id.split('/')
  if(key==='actions'){space='';home=true;await tick();actions?.show();return}
  if(key==='health'){space='storage';return}
  if(key==='theme')return save({theme:value})
  if(key==='language')return save({lang:value??'auto'})
  if(key==='privacy')return save({privacy:!prefs.privacy})
  if(key==='report'||key==='json')return report(key==='json')
  if(key==='diagnostics')return call('trust.diagnostics',{save:false}).then(()=>toast(t('Copied')),()=>toast(t('Copy failed')))
  if(['taskmgr','msinfo32','resmon'].includes(key))return call('utility',{name:key}).catch(()=>toast(t('Unavailable')))
  if(key==='scan'){space='';home=true;return run()}
  if(key==='rule'){space='';home=false;return}
  if(key==='snapshot'){startupFromDashboard='';space='startup';return}
  if(key==='model'){space='ai';return}
  if(key==='backup'){space='undo';return}
  if(key==='cleanprofile'){const i=Number(value);if(Number.isFinite(i))await save({profile:i});space='';home=false;return run()}
  if(key==='workflow'){space='';home=true;await tick();workflows?.start(value as 'hygiene'|'project'|'audit');return}
  if(key==='xray')return startDisk(true)
  if(key==='folder')return startDisk(false)
  if(key==='devInspector'){focus='developer';space='dev';return}
  if(key==='sidebar'){manual=!compact;return}
  if(key==='shortcuts'){help.show();return}
  if(key==='trust'||key==='updates'){settingsTab='trust';space='settings';await tick();settings?.openTrust();return}
  if(key==='settings'){settingsTab='general';space='settings';return}
  if(key==='winget'){space='apps';await tick();hub?.jump('tab','winget');return}
  if(key==='home'||key==='cleanup'){space='';home=key==='home';return}
  if(key==='item'||key==='tab'||key==='preset'){
    space=key==='item'||key==='preset'||value==='appx'?'tweaks':'apps'
    await tick();hub?.jump(key,value);return
  }
  space=key
 }
 async function palette(find=false){
  if(!prefs||prefs.probe||busy)return
  query='';cursor=0;finding=find
  if(!find&&!prefs.privacy){
   call<PaletteData>('palette.index').then(res=>{if(res)paletteData=res},()=>{})
  }else if(prefs.privacy){
   paletteData={rules:[],snapshots:[],models:[],backups:[]}
  }
  if(!dialog.open)dialog.showModal()
  await tick()
  dialog.querySelector('.active')?.scrollIntoView({block:'nearest'})
  search.focus()
 }
 import ShortcutsDialog from './ShortcutsDialog.svelte'
 import {shortcut} from './shortcuts'
 let help=$state<ShortcutsDialog>(null!)
 function hotkey(e:KeyboardEvent){
  const k=e.code
  if(dialog?.open){
   if(e.target!==search||e.defaultPrevented||e.isComposing||e.keyCode===229)return
   if(k==='Enter'){
    e.preventDefault()
    if(finding){dialog.close();if(query.trim())(window as any).find(query,false,false,true)}
    else if(commands[cursor])void choose(commands[cursor].id)
   }else if(!finding&&commands.length&&['ArrowUp','ArrowDown'].includes(k)){
    e.preventDefault();cursor=(cursor+(k==='ArrowUp'?-1:1)+commands.length)%commands.length
    void tick().then(()=>dialog.querySelector('.active')?.scrollIntoView({block:'nearest'}))
   }
   return
  }
  if(document.querySelector('dialog[open]'))return
  if(k==='Escape'&&!e.defaultPrevented&&e.target instanceof HTMLInputElement&&
    (e.target.type==='search'||e.target.hasAttribute('data-search'))&&e.target.value){
   e.preventDefault()
   e.target.value=''
   e.target.dispatchEvent(new Event('input',{bubbles:true}))
   return
  }
  const action=shortcut(e)
  if(action==='help'){e.preventDefault();help.show();return}
  if(action==='palette'){e.preventDefault();void palette();return}
  if(action==='sidebar'){e.preventDefault();manual=!compact;return}
  if(action==='find'){
   e.preventDefault()
   const field=document.querySelector<HTMLInputElement>('section input[type=search]:not(:disabled),section input[data-search]:not(:disabled)')
   if(field){field.focus();field.select()}else if(e.ctrlKey)void palette(true)
  }else if(action==='refresh'){
   e.preventDefault()
   if(!busy&&!prefs?.probe){if(explorer)explorer.scan();else if(space)revision++;else void run()}
  }else if(action==='back'&&explorer){e.preventDefault();if(!busy)explorer.back()}
  else if(action==='forward'&&explorer){e.preventDefault();if(!busy)explorer.forward()}
 }
 import Tools from './Tools.svelte'
 let count=$state<number|null>(null),profile=$state(0),group=$state(-1)
 type Meter={phase?:string,directories?:number,top?:{name:string,bytes:number}[],files:number,bytes:number,totalFiles?:number,totalBytes?:number,item?:string,action?:string}
 let meter=$state<Meter>({files:0,bytes:0})
 function theme(e:Event){if(prefs)apply({...prefs,dark:(e as CustomEvent).detail})}
 let badgeRevision=0
 async function badge(){
  if(prefs?.probe)return
  const revision=++badgeRevision
  try{const value=await call<number>('vault.count');if(revision===badgeRevision)count=value}catch{if(revision===badgeRevision)count=null}
 }
 function items(n:number){
  return quantity(n,'file',prefs?.lang??'en',t)
 }
 import Hub from './Hub.svelte'
 import Space from './Space.svelte'
 let space=$state('')
 $effect(()=>{void space;void home;window.scrollTo(0,0)})
 import {events,call,demo} from './rpc'
 type Prefs={selections:string[][],profile:number,dark:boolean,backdrop:boolean,brand:string,privacy:boolean,user:string|null,theme:string,lang:string,choice:string,languages:Record<string,string>,dict:Record<string,string>,probe:boolean,accent:string|null,tweaks:string[],version:string}
 type Disk={system:boolean,name:string,label?:string,free:number,total:number}
 type Metrics={cpu:number|null,ram:number,total:number,disks:Disk[]}
 let direct=$state(false)
 type Row={direct:boolean,profile:number,group:number,files:string[],id:string,bytes:number,count:number,enabled:boolean,selected:boolean,status:string}
 type Plan={preview:boolean,scanId:string,profile?:number,rows:Row[]}
 type Result={quarantined:boolean,groups:{group:number,bytes:number}[],declined?:boolean,seconds:number,bytes:number,delta:number|null,outcome:string,skipped:number,failed:number}
 let recoveryCopy=$state(false)
 let prefs=$state<Prefs>(), metrics=$state<Metrics>(), plan=$state<Plan>(), result=$state<Result>()
 type Preview={id:string,name:string,alias:string,kind:string,bytes:number,modified:string,linked:boolean}
 let tools=$state<ReturnType<typeof Tools>>(), previews=$state<Preview[]>([])
 let dropped:File[]=[]
 let dragDepth=$state(0)
 async function findDuplicatesFromDisk(nodeId:string){
   if(busy||prefs?.probe)return
   space='dup'
   await tick()
   tools?.pick('duplicates.fromDisk',undefined,undefined,nodeId)
 }
 let home=$state(true),saving=$state(false),busy=$state(''),stage=$state(''),error=$state('')
 let history=$state<number[][]>([[],[]])
 let disk=$derived(metrics?.disks.find(d=>d.system))
 let usagePct=$derived(disk&&disk.total>0?100*(1-disk.free/disk.total):0)
 let ringColor=$derived(usagePct>92?'#ef5b67':usagePct>80?'#e5a03a':'var(--mint)')
 let startingDisk=$state(false)
 $effect(()=>{
  if(!demo)return
  const detail={idle:revealed&&!busy&&!startingDisk,view:space||(!home?'scan':'home')}
  untrack(()=>events.dispatchEvent(new CustomEvent('demo-navigation',{detail})))
 })
 async function startDisk(system:boolean,dropId?:string){
  startingDisk=true;space='disk';await tick();explorer?.scan(system,dropId);startingDisk=false
 }
 let cleanupQuery=$state(''),reviewOnly=$state(false)
 const cleanupMatches=$derived(searchMatcher(cleanupQuery))
 let rows=$derived(plan?.rows.filter(r=>(r.bytes>0||r.count>0||r.status==='partial'||r.status==='busy')&&(profile===3||r.profile===0||profile===r.profile)&&(group<0||r.group===group||(group===5&&r.group<0))
   &&(!reviewOnly||r.selected)&&cleanupMatches(label(r.id)+' '+safetyBadge(r).label))??[])
 const detectedTotal=$derived(rows.reduce((n,r)=>n+r.bytes,0))
 let selected=$derived(rows.filter(r=>r.selected&&r.enabled&&(direct?r.direct:r.id!=='bin')))
 const savedIds=$derived(prefs?.selections?.[profile]??[])
 const restorable=$derived((plan?.rows??[]).filter(r=>r.enabled&&r.id!=='bin'&&r.status!=='partial'&&r.status!=='busy'&&
   (r.count>0||r.bytes>0)&&(profile===3||r.profile===0||r.profile===profile)&&savedIds.includes(r.id)))
 function restoreSelection(){
  if(!plan||plan.preview||direct||busy||saving||!restorable.length)return
  const allowed=new Set(restorable.map(r=>r.id))
  for(const row of plan.rows)row.selected=allowed.has(row.id)
  cleanupQuery='';group=-1;reviewOnly=true;inspectedRow=undefined
 }
 let sum=$derived(selected.reduce((n,r)=>n+r.bytes,0))
 import {t,install} from './locale.svelte'
 function label(id:string){
   const names:Record<string,string>={
    'bin':t('Recycle Bin'),
    'user-temp-files':t('Temporary files'),
    'user-temp-folders':t('Temporary folders'),
    'user-temp-logs':t('Temporary logs'),
    'windows-thumbnails':t('Thumbnail cache'),
    'windows-wer-reports':t('Error reports'),
    'windows-inet-cache':t('Windows web cache'),
    'app-crash-dumps':t('Crash dumps')
   }
   const match=/^(?:game|app|media|dev|gpu)-(.+)-(cache|shaders|logs|webcache)$/.exec(id)
   if(match)return match[1].replaceAll('-',' ').toUpperCase()+' · '+(match[2]==='shaders'?t('Shaders'):match[2]==='logs'?t('Logs'):t('Cache'))
   if(id==='scan')return t('Scanning')
   return names[id]??id.replace('browser-',t('Browser cache · ')).replace(/\b[a-z]/g,c=>c.toUpperCase())
 }
 function explainCleanup(r:Row){
   if(r.id==='bin')return t('Permanently empties items currently inside the Windows Recycle Bin.')
   if(r.id.startsWith('browser-'))return t('Keeps bookmarks, passwords, and logins. Cached media reloads once.')
   if(r.id.startsWith('gpu-')||r.id.endsWith('-shaders'))return t('Games recompile shaders on next launch (brief stutter once).')
   if(r.id.startsWith('dev-'))return t('Package managers re-download cached packages on next build or install.')
   if(r.id.startsWith('app-')||r.id.startsWith('media-')||r.id.startsWith('game-'))return t('Apps recreate cached previews and media thumbnails automatically.')
   return t('Safe temporary and diagnostic files. Apps recreate them automatically if needed.')
 }
 function size(bytes:number){return formatSize(bytes,prefs?.lang??'en',t)}
 function apply(p:Prefs){
   install(p.dict)
   if(prefs && p.privacy!==prefs.privacy){
     library=undefined;gameQuery="";gameSort="size";plan=undefined; result=undefined; meter={files:0,bytes:0}
     query=''; toasts=[]; revision++
   }
   prefs=p
   if(p.probe)Object.assign(window,{testSpace:(key:string)=>space=key,testTheme:()=>save({theme:themes[(themes.indexOf(prefs?.theme??"System")+1)%themes.length]}),testLanguage:(lang:string)=>save({lang}),testCard:()=>renderCard({mode:'disk',bytes:2e9,count:120,seconds:1.2,parts:[2e9,0,0,0,0,0,0,0]})})
   profile=p.profile
   document.documentElement.lang=p.lang
   document.documentElement.dataset.theme=p.theme==='System'?(p.dark?'Dark':'Light'):p.theme
   const root=document.documentElement
   root.style.removeProperty('--mint')
   if(p.accent){
     const rgb=p.accent.match(/[0-9a-f]{2}/gi)?.map(n=>parseInt(n,16))??[]
     if(rgb.length===3&&Math.max(...rgb)-Math.min(...rgb)>35)
       root.style.setProperty('--mint','color-mix(in srgb,'+p.accent+' 44%, '+(p.dark?'#8effe4':'#005447')+')')
   }
   document.documentElement.dataset.mica=String(p.backdrop&&['Dark','Light','System'].includes(p.theme))
 }
 let writes=Promise.resolve()
 function save(change:Partial<Prefs>|{selection:string[],slot:number}){
   if(!prefs)return
   return writes=writes.then(()=>persist(change))
 }
 async function persist(change:Partial<Prefs>|{selection:string[],slot:number}){
   saving=true
   try{apply(await call<Prefs>('preferences',change))}
   catch{error=t('Could not save settings')}
   finally{saving=false}
 }
 function sample(e:Event){
   const m:Metrics=(e as CustomEvent).detail
   metrics=m
   if(m)[m.cpu,100*m.ram/m.total].forEach((value,i)=>{
     if(value!==null)history[i]=[...history[i].slice(-59),value]
   })
 }
 function progress(e:Event){stage=(e as CustomEvent).detail}
 $effect(()=>{if(!busy)meter={files:0,bytes:0}})
 onMount(()=>{
   const onRecovery=()=>recoveryCopy=true
   const onUpdate=(e:Event)=>{
     const u=(e as CustomEvent).detail
     if(u?.updateAvailable)toast(t('Update available: v{0} → v{1}',u.currentVersion,u.latestVersion))
   }
   const onChanged=()=>toast(t('Item changed. Scan again.'))
   const onStreams=()=>toast(t('Alternate data streams (ADS) are not supported.'))
   const onShortcut=(e:Event)=>void choose((e as CustomEvent).detail)
   const onMeter=(e:Event)=>{
     const next:Meter=(e as CustomEvent).detail
     meter=busy==='space'&&space==='disk'?diskProgress(meter,next):next
   }
   events.addEventListener('updates.recovery',onRecovery)
   events.addEventListener('updates.result',onUpdate)
   events.addEventListener('changedSinceScan',onChanged)
   events.addEventListener('unexpectedStreams',onStreams)
   events.addEventListener('metrics',sample)
   events.addEventListener('stage',progress)
   events.addEventListener('theme',theme)
   events.addEventListener('shortcut',onShortcut)
   events.addEventListener('meter',onMeter)
   call<Prefs>('init').then(async p=>{
     apply(p)
     await tick()
     void call('ready').then(async()=>{
       revealed=true
     })
   }).catch(()=>{
     error=t('Unavailable')
   })
   return ()=>{
     for(const tid of toastTimers)clearTimeout(tid)
     toastTimers.clear()
     events.removeEventListener('updates.recovery',onRecovery)
     events.removeEventListener('updates.result',onUpdate)
     events.removeEventListener('changedSinceScan',onChanged)
     events.removeEventListener('unexpectedStreams',onStreams)
     events.removeEventListener('metrics',sample)
     events.removeEventListener('stage',progress)
     events.removeEventListener('theme',theme)
     events.removeEventListener('shortcut',onShortcut)
     events.removeEventListener('meter',onMeter)
   }
 })
 async function run(clean=false){
   if(busy)return
   busy=clean?'clean':'scan'
   error=stage=''
   result=undefined
   previews=[]
   try{
     if(clean && plan){
       const {planId}=await call<{planId:string}>('cleanup.prepare',{scanId:plan.scanId,direct,ids:selected.map(r=>r.id)})
       const r=await call<Result>('cleanup.execute',{planId})
       if(!r.declined){result=r;plan=undefined;home=false}
     }else{
       plan=undefined
       cleanupQuery='';reviewOnly=false;inspectedRow=undefined
       direct=false;plan=await call<Plan>('cleanup.scan',{profile})
       home=false
     }
   }catch(code){
     plan=undefined
     error=code===-32800?t('Cancelled'):t('Operation unavailable. Check exclusions and scan again.')
   }finally{if(clean)await badge();busy=stage=''}
 }
 async function drop(e:DragEvent){
   e.preventDefault()
   dragDepth=0
   if(space==='settings'){settings?.drop(Array.from(e.dataTransfer?.files??[]));return}
   if(space==='dup'||space==='unlock')return
   if(busy)return
   previews=[];error=''
   const files=Array.from(e.dataTransfer?.files??[])
   try{
    const rows=await call<Preview[]>('drop',{},files)
    dropped=files;previews=rows
    if(rows.length===1){
     const item=rows[0]
     if(item.kind==='model')space='ai'
     if(item.kind==='folder'){previews=[];await startDisk(false,item.id)}
    }
   }
   catch{error=t('Drop 1–32 local files')}
 }
 function line(data:number[]){
   return data.map((v,i)=>(i?'L':'M')+(300-5*(data.length-1-i))+' '+(63-.6*v)).join(' ')
 }
 let auditUndoKey=$state<string|undefined>()
 $effect(()=>{if(space!=='undo')auditUndoKey=undefined})

</script>

<svelte:window bind:innerWidth={viewport} onkeydown={hotkey} ondragenter={e=>{if(e.dataTransfer?.types?.includes('Files'))dragDepth++}} ondragleave={()=>{dragDepth=Math.max(0,dragDepth-1)}} ondragover={e=>e.preventDefault()} ondrop={drop}/>
{#if prefs&&dragDepth>0}
 <div class="drop-veil" aria-hidden="true">
  <div class="drop-card"><HardDrive/><strong>{t('Drop folder to analyze or find duplicates')}</strong></div>
 </div>
{/if}
{#if prefs}
<header class={{ compact }}>
 <strong><svg class="brand-mark" width="30" height="30" viewBox="0 0 64 64" fill="none" aria-hidden="true"><rect x="3" y="3" width="58" height="58" rx="15" fill="#0d1d27" stroke="var(--mint)" stroke-opacity="0.48" stroke-width="2.6"/><path d="M15 41 L32 50 L49 41" stroke="#28849a" stroke-width="5.2" stroke-linecap="round" stroke-linejoin="round"/><path d="M15 31.5 L32 40.5 L49 31.5" stroke="#31c7b2" stroke-width="5.2" stroke-linecap="round" stroke-linejoin="round"/><path d="M32 13 L49 22 L32 31 L15 22 Z" fill="var(--mint)"/><circle cx="32" cy="22" r="2.6" fill="#0d1d27"/></svg><span>{prefs.brand}</span><button class="collapse" aria-expanded={!compact} title={t('Sidebar')} aria-label={t('Sidebar')} onclick={()=>manual=!compact}><PanelLeft/></button></strong>
 <button class="trigger" title={t('Commands')} aria-label={t('Commands')} disabled={!!busy} onclick={()=>palette()}><Search/><span>{t('Commands')}</span> <kbd>Ctrl K</kbd></button>
 <nav>
  <button title={t('Dashboard')} aria-label={t('Dashboard')} disabled={!!busy} class={{ active: !space&&home }} aria-current={!space&&home?'page':undefined} onclick={()=>{space='';home=true}}><LayoutDashboard/><span>{t('Dashboard')}</span></button>
  <button title={t('Cleanup')} aria-label={t('Cleanup')} disabled={!!busy} class={{ 'parent-active':space==='dup'||space==='sweeper'||space==='storage'||!home&&!space, active: (!space&&!home)||space==='storage'||space==='sweeper' }} aria-current={(!space&&!home)||space==='storage'||space==='sweeper'?'page':undefined} onclick={()=>{space='';home=false}}><Brush/><span>{t('Cleanup')}</span></button>
  {#if space==='dup'||space==='sweeper'||space==='storage'||!home&&!space}
   <div class="subnav">
  <button title={t('Duplicates')} aria-label={t('Duplicates')} disabled={!!busy||prefs.probe} class={{ active: space==='dup' }} aria-current={space==='dup'?'page':undefined} onclick={()=>space='dup'}><Copy/><span>{t('Duplicates')}</span></button>
   </div>
  {/if}
  <button title={t('Disk Space')} aria-label={t('Disk Space')} disabled={!!busy} class={{ active: space==='disk' }} aria-current={space==='disk'?'page':undefined} onclick={()=>space='disk'}><HardDrive/><span>{t('Disk Space')}</span></button>
  <button title={t('AI Radar')} aria-label={t('AI Radar')} disabled={!!busy||prefs.probe} class={{ active: space==='ai' }} aria-current={space==='ai'?'page':undefined} onclick={()=>space='ai'}><BrainCircuit/><span>{t('AI Radar')}</span></button>
  <button data-dev title={t('Dev Space')} aria-label={t('Dev Space')} disabled={!!busy} class={{ 'parent-active':space==='dev'||space==='games', active: space==='dev' }} aria-current={space==='dev'?'page':undefined} onclick={()=>{focus='';space='dev'}}><CodeXml/><span>{t('Dev Space')}</span></button>
  {#if space==='dev'||space==='games'}
   <div class="subnav">
  <button title={t('Games')} aria-label={t('Games')} disabled={!!busy||prefs.probe} class={{ active: space==='games' }} aria-current={space==='games'?'page':undefined} onclick={()=>space='games'}><Gamepad2/><span>{t('Games')}</span></button>
   </div>
  {/if}
  <button title={t('Apps')} aria-label={t('Apps')} disabled={!!busy||prefs.probe} class={{ 'parent-active':['apps','startup','unlock'].includes(space), active: space==='apps' }} aria-current={space==='apps'?'page':undefined} onclick={()=>space='apps'}><PanelsTopLeft/><span>{t('Apps')}</span></button>
  {#if ['apps','startup','unlock'].includes(space)}
   <div class="subnav">
  <button title={t('Startup')} aria-label={t('Startup')} disabled={!!busy||prefs.probe} class={{ active: space==='startup' }} aria-current={space==='startup'?'page':undefined} onclick={()=>{startupFromDashboard='';space='startup'}}><Rocket/><span>{t('Startup')}</span></button>
  <button title={t('Unlocker')} aria-label={t('Unlocker')} disabled={!!busy||prefs.probe} class={{active:space==='unlock'}} aria-current={space==='unlock'?'page':undefined} onclick={()=>space='unlock'}><LockOpen/><span>{t('Unlocker')}</span></button>
   </div>
  {/if}
  <button title={t('Tweaks')} aria-label={t('Tweaks')} disabled={!!busy||prefs.probe} class={{ active: space==='tweaks' }} aria-current={space==='tweaks'?'page':undefined} onclick={()=>space='tweaks'}><SlidersHorizontal/><span>{t('Tweaks')}</span></button>
 </nav>
 <button title={t('Quarantine')} aria-label={t('Quarantine')} class={['vault', { active: space==='vault'||space==='undo' }]} disabled={!!busy||prefs.probe} aria-current={space==='vault'||space==='undo'?'page':undefined} onclick={()=>{badgeRevision++;space='vault'}}><ShieldCheck/><span>{t('Quarantine')}</span> <b>{count??'—'}</b></button>
 <button data-settings title={t('Settings')} aria-label={t('Settings')} disabled={!!busy||prefs.probe} class={{ active: space==='settings' }} aria-current={space==='settings'?'page':undefined} onclick={()=>space='settings'}><Settings2/><span>{t('Settings')}</span></button>
</header>
<ShortcutsDialog bind:this={help}/>
<dialog {@attach confirmationKeys} class="command-dialog" bind:this={dialog} aria-label={finding?t('Find on page'):t('Commands')}>
 <small class="keys">{#if !finding}↑ ↓ · {/if}↵ · {t("Close")} ⎋</small>
 <input bind:this={search} class="field" role={finding?undefined:'combobox'} aria-expanded={finding?undefined:true} aria-controls={finding?undefined:'command-list'} aria-activedescendant={!finding&&commands[cursor]?'active-command':undefined} aria-label={finding?t('Find on page'):t('Search commands…')} placeholder={finding?t('Find on page'):t('Search commands…')} bind:value={query} oninput={()=>cursor=0}/>
 {#if !finding}<div id="command-list" role="listbox">{#each commands as c,i (c.id)}{const Icon=$derived(symbols[c.id.split("/")[0]]??ArrowRight)}<button role="option" aria-selected={cursor===i} class={{ active: cursor===i }} id={cursor===i?'active-command':undefined} onclick={()=>choose(c.id)}><Icon/>{c.name}{#if cursor===i}<kbd aria-hidden="true">↵</kbd>{/if}</button>{:else}<small role="status">{t('No matches')}</small>{/each}</div>{/if}
</dialog>
{#if toasts.length}
 <div class="toast-stack" aria-live="polite">
  {#each toasts as item (item.id)}
   <article class="toast" role="status">
    <span>{item.text}</span>
    {#if item.undo}<button type="button" onclick={()=>{toasts=toasts.filter(x=>x.id!==item.id);space='undo'}}>{t('Undo Center')}</button>{/if}
   </article>
  {/each}
 </div>
{/if}
<section>
{#key revision}
 {#if space&&['space','ai','sweeper','dev-inspect','dup','unlock'].includes(busy)}
 <article class="meter">
  <strong class="scan-path" aria-live="polite">
   {#if meter.action==='transfer'}
    {#if meter.totalBytes&&meter.totalBytes>0}
     {#if meter.bytes>0}
      {t('Moving to quarantine')} · {meter.files.toLocaleString(prefs.lang)}/{meter.totalFiles??1} ({size(meter.bytes)} / {size(meter.totalBytes)}){meter.item&&!prefs.privacy?' · '+meter.item:''}
     {:else}
      {t('Moving ')}{items(meter.totalFiles??1)} ({size(meter.totalBytes)}){meter.item&&!prefs.privacy?' · '+meter.item:''}…
     {/if}
    {:else if meter.totalFiles}
     {t('Processing ')}{meter.files.toLocaleString(prefs.lang)}/{meter.totalFiles}{meter.item&&!prefs.privacy?' · '+meter.item:''}…
    {:else}
     {t('Moving to quarantine…')}
    {/if}
   {:else if meter.phase==='hash'}
    {t('Checking duplicate models (SHA-256)')}{meter.totalBytes&&meter.totalBytes>0?' · '+size(meter.bytes)+' / '+size(meter.totalBytes):''}{meter.item&&!prefs.privacy?' · '+meter.item:''}
   {:else if meter.phase==='metadata'}
    {t('Reading model metadata')}{meter.totalFiles?' · '+meter.files.toLocaleString(prefs.lang)+'/'+meter.totalFiles.toLocaleString(prefs.lang):''}{meter.item&&!prefs.privacy?' · '+meter.item:''}
   {:else if meter.phase==='inspect'}
    {t('Checking…')}{meter.totalFiles?' · '+meter.files.toLocaleString(prefs.lang)+'/'+meter.totalFiles.toLocaleString(prefs.lang):''}{meter.item&&!prefs.privacy?' · '+meter.item:''}
   {:else if meter.directories||meter.files>0||meter.bytes>0}
    {meter.phase==='map'?t('Building disk map'):meter.phase==='snapshot'?t('Comparing snapshots'):meter.phase==='verify'?t('Checking…'):busy==='sweeper'?t('Scanned'):t('Scanning')} · {t('Files')} {meter.files.toLocaleString(prefs.lang)}{meter.directories!=null?' · '+t('Folders')+' '+meter.directories.toLocaleString(prefs.lang):''} · {size(meter.bytes)}
   {:else if meter.item&&!prefs.privacy}
    {t('Scanning')}
   {:else}
    {t('Preparing…')}
   {/if}
  </strong>
  <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
  {#if meter.item&&!prefs.privacy&&meter.action!=='transfer'&&meter.phase!=='hash'&&meter.phase!=='metadata'&&meter.phase!=='inspect'}
   <div class="meter-current"><small>{t('Current folder')}</small><span title={meter.item}>{meter.item}</span></div>
  {/if}
  {#if meter.totalBytes&&meter.totalBytes>0&&meter.bytes>0}
   <progress aria-label={t('Progress')} max={meter.totalBytes} value={Math.min(meter.bytes,meter.totalBytes)}></progress>
  {:else if meter.totalFiles&&meter.totalFiles>0&&meter.files>0&&(meter.phase==='metadata'||meter.phase==='inspect')}
   <progress aria-label={t('Progress')} max={meter.totalFiles} value={Math.min(meter.files,meter.totalFiles)}></progress>
  {:else}
   <progress aria-label={t('Progress')}></progress>
  {/if}
  {#if meter.top?.length}
   <div class="meter-top-head">{t('Largest files found so far')}</div>
   {#each meter.top as file}
    <div class="preview"><span>{prefs.privacy?'••••':file.name}</span><b>{size(file.bytes)}</b></div>
   {/each}
  {/if}
 </article>
 {/if}
 {#if space==='storage'||space==='sweeper'}
  <div class="heading"><div class="segmented" role="group" aria-label={t('Cleanup')}>
   <button disabled={!!busy} aria-pressed={!space} class={{ active: !space }} onclick={()=>{space='';home=false}}>{t('Categories')}</button>
   <button disabled={!!busy||prefs.probe} aria-pressed={space==='sweeper'} class={{ active: space==='sweeper' }} onclick={()=>space='sweeper'}>{t('Smart Downloads')}</button>
   <button disabled={!!busy||prefs.probe} aria-pressed={space==='storage'} class={{ active: space==='storage' }} onclick={()=>space='storage'}>{t('System reserves')}</button>
  </div></div>
 {/if}
 {#if recoveryCopy}
  <article role="alert">
   <p>{t('An interrupted update left a backup of the previous version. Closing this notice keeps the backup.')}</p>
   <button onclick={()=>recoveryCopy=false}>{t('Close')}</button>
  </article>
 {/if}
 {#if error}<p role="alert">{error}</p>{/if}
 {#if previews.length}
 <article style="overflow-wrap:anywhere">
  <div class="heading"><strong>{t('Files received for preview only')}</strong><button onclick={()=>{previews=[];dropped=[]}}>{t('Close')}</button></div>
  {#each previews as item,i}
   <p>{prefs.privacy?item.alias:item.name??item.alias} · {new Date(item.modified).toLocaleString(prefs.lang)}
    {#if item.kind==='folder'}
     <button disabled={!!busy} onclick={()=>startDisk(false,item.id)}>{t('Analyze folder')}</button>
     <button disabled={!!busy} onclick={async()=>{const file=dropped[i];previews=[];dropped=[];space='dup';await tick();tools?.pick('duplicates.drop',[file])}}>{t('Duplicates')}</button>
    {:else}
     · {size(item.bytes)} · {t('Read only')}
     {#if item.kind==='virtual'} · {t('Virtual disks expand dynamically and do not shrink automatically after deleting files inside Linux or Docker.')}
     {:else if item.kind==='model'} · {t('AI Radar')} · {item.linked?t('Shared or linked data'):t('Model')}{/if}
    {/if}
   </p>
  {/each}
 </article>
 {/if}
 {#if space==='undo'}
  <Undo target={auditUndoKey} bind:busy {badge} privacy={prefs.privacy} onNavigate={next=>{space=next;home=false}}/>
 {:else if space==='ai'}
  <AiRadar deferScan={previews.some(x=>x.kind==='model')} {badge} privacy={prefs.privacy} {size} bind:busy disabled={prefs.probe}/>
 {:else if space==='sweeper'}
  <Sweeper {badge} privacy={prefs.privacy} {size} bind:busy disabled={prefs.probe}/>
 {:else if space==='games'}
 <Library bind:data={library} bind:query={gameQuery} bind:sort={gameSort} {badge} lang={prefs.lang} {t} {size} privacy={prefs.privacy} bind:busy/>
 {:else if space==='settings'}
 <Settings bind:this={settings} {prefs} {save} {apply} {t} {themes} {report} {size} initialTab={settingsTab} onReplayWelcome={replayWelcome} onUndo={key=>{auditUndoKey=key;space='undo'}} bind:busy/>
 {:else if ['apps','startup','tweaks','storage'].includes(space)}
  {#key space}<Hub bind:this={hub} mode={space} privacy={prefs.privacy} {size} bind:busy {badge} {startupFromDashboard} onUndo={()=>space='undo'}/>{/key}
 {:else if ['vault','dup','unlock'].includes(space)}
  {#key space}<Tools bind:this={tools} mode={space} lang={prefs.lang} privacy={prefs.privacy} {size} bind:busy bind:count {badge} onNavigate={next=>{space=next;home=false}}/>{/key}
 {:else if space}
  {#key space}<Space {startingDisk} bind:this={explorer} {badge} dev={space==='dev'} privacy={prefs.privacy} {size} bind:busy disabled={prefs.probe} {focus} onSafeActions={safeActions} onFindDuplicates={findDuplicatesFromDisk}/>{/key}
 {:else}
 <div class="heading"><h1>{home?t('Dashboard'):t('Cleanup')}</h1>
 {#if !home}
  <div class="segmented" role="group" aria-label={t('Cleanup')}>
   <button disabled={!!busy} aria-pressed={!space} class={{ active: !space }} onclick={()=>space=''}>{t('Categories')}</button>
   <button disabled={!!busy||prefs.probe} aria-pressed={space==='sweeper'} class={{ active: space==='sweeper' }} onclick={()=>space='sweeper'}>{t('Smart Downloads')}</button>
   <button disabled={!!busy||prefs.probe} aria-pressed={space==='storage'} class={{ active: space==='storage' }} onclick={()=>space='storage'}>{t('System reserves')}</button>
  </div>
 {/if}
 {#if prefs.privacy||prefs.user}<small><i></i>{prefs.privacy?t('Private session'):prefs.user}</small>{/if}</div>

 {#if result&&!home}
 <article class="result" role="status">
  <CheckCircle2/>
  <div><h2>{summary(result)}</h2><b>{result.outcome==='Completed'?t('Cleanup complete'):result.outcome==='Cancelled'?t('Cancelled'):t('Partial cleanup')}</b>
  <div>{t('Skipped')} {result.skipped} · {t('Errors')} {result.failed}</div></div>
  <strong>{result.delta!==null?t('Measured free space change · system volume')+' '+(result.delta>0?'+':'')+size(result.delta):t('Space change unknown')}</strong>
  <button class="dismiss" aria-label={t('Dismiss')} title={t('Dismiss')} onclick={()=>result=undefined}><X/></button>
  <div class="result-footer">
   <button onclick={()=>result&&share(result)}><Copy/>{t('Copy summary')}</button>
   <button disabled={!!busy} title={t('Export report')} onclick={()=>report(false,true)}>HTML ↗</button>
   <button disabled={!!busy} title={t('Export report')} onclick={()=>report(true,true)}>JSON ↗</button>
   <Share bytes={result.bytes} seconds={result.seconds} groups={result.groups} mode={result.quarantined?"quarantine":"delete"}/>
  </div>
 </article>
 {/if}
 {#if home}
 {#if !prefs.probe&&!welcomed}
 <article class="welcome" data-welcome>
  <Illustration kind="welcome"/>
  <div class="welcome-body">
   <strong>{t('Welcome to Cleanup Studio')}</strong>
   <p class="welcome-lead">{t('Scan first, review every item, and confirm before anything moves or changes.')}</p>
   <div class="welcome-pills">
    <span class="pill-badge" style:--tone="var(--c-emerald)">{t('No admin required')}</span>
    <span class="pill-badge" style:--tone="var(--c-sky)">{t('Offline & zero telemetry')}</span>
    <span class="pill-badge" style:--tone="var(--c-violet)">{t('Reversible Quarantine')}</span>
   </div>
   <div class="welcome-prefs">
    <select aria-label={t('Theme')} value={prefs.theme} onchange={e=>save({theme:e.currentTarget.value})}>
     {#each themes as th}<option value={th}>{t(th)}</option>{/each}
    </select>
    <label class="welcome-compact"><input type="checkbox" class="switch" role="switch" aria-checked={compactLists} checked={compactLists} onchange={e=>setCompact(e.currentTarget.checked)}/>{t('Compact lists')}</label>
   </div>
  </div>
  <div class="welcome-actions">
   <button class="primary" disabled={!!busy} onclick={()=>{dismissWelcome();void startDisk(true)}}><ScanLine/>{t('Run first scan')}</button>
   <button type="button" onclick={dismissWelcome}>{t('Skip')}</button>
  </div>
 </article>
 {/if}
 <article class="xray">
  <div class="volume"><HardDrive/>{t('Disk')} {disk?.label??''}</div>
  {#if disk}
   <div class="amount"><strong>{size(disk.free)}</strong> {t('free of')} {size(disk.total)}</div>
   <div class="dial-svg" style:--ring={ringColor}>
    <svg viewBox="0 0 120 120" aria-hidden="true">
     <circle class="dial-track" cx="60" cy="60" r="50"/>
     <circle class="dial-arc" cx="60" cy="60" r="50" stroke-dasharray={314.16} stroke-dashoffset={314.16*(1-Math.min(100,Math.max(0,usagePct))/100)}/>
    </svg>
    <div class="dial-center"><b>{usagePct.toLocaleString(prefs.lang,{maximumFractionDigits:1})}%</b>{t('Used')}</div>
   </div>
   <StorageSpectrum {size} volume={disk}/>
  {:else}<div class="skeleton"></div>
  {/if}
  <div class="bar">
   <button class="primary" disabled={!!busy||prefs.probe} onclick={()=>startDisk(true)}><ScanLine/>{t('X-Ray')} {disk?.label??''}</button>
   <button disabled={!!busy||prefs.probe} onclick={()=>startDisk(false)}>{t('Analyze folder')}</button>
   {#if count&&count>0}<button type="button" class="insight-pill" disabled={!!busy||prefs.probe} onclick={()=>{badgeRevision++;space='vault'}}><ShieldCheck/>{t('Quarantine')} · {count}</button>{/if}
   {#if !prefs.probe}<button type="button" class="insight-pill" disabled={!!busy} onclick={()=>space='undo'}><History/>{t('Undo Center')}</button>{/if}
  </div>
  <p class="scan-hint">{t('See what takes up space. Scanning leaves your files in place.')}</p>
 </article>
 <div class="shortcuts">
  <button disabled={!!busy||prefs.probe} onclick={()=>space='ai'}><span class="sc-icon"><BrainCircuit/></span><span class="sc-text"><strong>{t('AI Radar')}</strong><small>{t('Local LLM weights and caches')}</small></span></button>
  <button disabled={!!busy||prefs.probe} onclick={()=>plan?home=false:run()}><span class="sc-icon"><Brush/></span><span class="sc-text"><strong>{plan?t('Review'):t('Smart Scan')}</strong><small>{t('Caches, temp files and Recycle Bin')}</small></span></button>
  <button disabled={!!busy||prefs.probe} onclick={()=>{space='apps';void tick().then(()=>hub?.jump('tab','winget'))}}><span class="sc-icon"><PanelsTopLeft/></span><span class="sc-text"><strong>{t('Updates')}</strong><small>{t('20 package sources + system updates')}</small></span></button>
  <button disabled={!!busy||prefs.probe} onclick={()=>space='dup'}><span class="sc-icon"><Copy/></span><span class="sc-text"><strong>{t('Duplicates')}</strong><small>{t('Exact SHA-256 copy finder')}</small></span></button>
 </div>
 {#if !prefs.probe}<SpacePlan bind:this={actions} {size} disabled={!!busy} open={route=>{if(route==='cleanup'){space='';home=false}else space=route}}/>{/if}
 {#if revealed&&!prefs.probe&&!prefs.privacy}<StartupDrift disabled={!!busy} open={compare=>{startupFromDashboard=compare?'compare':'history';space='startup'}}/>{/if}
 {#if !prefs.probe}<Workflows bind:this={workflows} privacy={prefs.privacy} disabled={prefs.probe} {size} bind:busy onOpenCleanup={async p=>{profile=p;space='';home=false;await run()}} onNavigate={route=>{if(route==='cleanup'){space='';home=false}else space=route}}/>{/if}
 <details class="diagnostics"><summary>{t('System Information')}{#if metrics&&history[0].length}<span class="summary-stats">{t('Processor')} {history[0].at(-1)?.toLocaleString(prefs.lang,{maximumFractionDigits:0})}% · {t('Memory')} {history[1].at(-1)?.toLocaleString(prefs.lang,{maximumFractionDigits:0})}%</span>{/if}</summary>
 <div class="overview">
 {#each history as data,i}
  <article class={['metric', { ram: i===1 }]}>
   <div class="row">{#if i}<MemoryStick/>{t('Memory')}{:else}<Cpu/>{t('Processor')}{/if}
    <small>{i && metrics?size(metrics.ram)+' / '+size(metrics.total):'60 '+t('s')}</small></div>
   <b>{metrics&&data.length?data.at(-1)?.toLocaleString(prefs.lang,{maximumFractionDigits:1})+'%':'—'}</b>
   <svg class="graph" viewBox="0 0 300 68" preserveAspectRatio="none">
   <defs><linearGradient id={'fill'+i} x2="0" y2="1"><stop stop-color="currentColor" stop-opacity=".4"/><stop offset="1" stop-color="currentColor" stop-opacity="0"/></linearGradient></defs>
   {#if data.length}<path d={line(data)+' L300 68 H'+(300-5*(data.length-1))+' Z'} fill={'url(#fill'+i+')'}/>
   <path d={line(data)} fill="none" stroke="currentColor" stroke-width="2" vector-effect="non-scaling-stroke"/>{/if}
   </svg>
  </article>
 {/each}
 </div>
 </details>
 {#if revealed}<StorageChangesCard onCount={value=>{if(!space&&home){badgeRevision++;count=value}}} privacy={prefs.privacy} {size} disabled={prefs.probe||!!busy} onSafeActions={safeActions}/><ForecastCard privacy={prefs.privacy} {size} disabled={prefs.probe}/><ImpactCard {size} disabled={prefs.probe||!!busy} refreshKey={count??0}/>{/if}
 {/if}
 {#if !home||busy==='scan'||busy==='clean'}
 <article class={['action', { pinned: !!plan&&!home }]}>
  <div class="symbol"><ScanLine/></div>
  <div aria-live="polite"><b>{busy?busy==='scan'?t('Scanning…'):t('Cleaning…'):t('Smart Scan')}</b>
  <div>{#if busy==='scan'&&meter.phase==='cleanup'&&meter.totalFiles}{meter.files} / {meter.totalFiles} · {size(meter.bytes)}{meter.item?' · '+label(meter.item):''}{:else if busy}{label(stage)}{:else if plan?.preview}{t('Preview only')}{:else if plan}{t('Selected')+' · '+items(selected.reduce((n,r)=>n+r.count,0))+' · '+size(sum)}{:else}{t('Find temporary files and caches. Review before deleting.')}{/if}</div></div>
  {#if busy}<button onclick={()=>call('cancel')}>{t('Cancel')}</button>
  {:else}
   {#if plan}<button aria-label={t('Rescan')} onclick={()=>run()}><RefreshCw/></button>{/if}
   {#if plan&&!home&&!plan.preview}
    <span title={detectedTotal.toLocaleString(prefs.lang)+' '+t('B')}>{t('Detected')} · {size(detectedTotal)}</span>
    <label><input type="checkbox" class="switch" role="switch" aria-checked={direct} bind:checked={direct} onchange={()=>{reviewOnly=false;plan?.rows.forEach(r=>r.selected=false)}}/>{t('Permanent deletion · safe caches and Recycle Bin only')}</label>
   {/if}
   {#if !plan?.preview || home}<button class="primary hero" disabled={!!plan&&!home&&(!selected.length||prefs.probe)} onclick={()=>plan&&home?home=false:run(!!plan)}>
   {plan?home?t('Review'):direct?t('Delete'):t('Move to Quarantine'):t('Start scan')}<ArrowRight/></button>{/if}
  {/if}
  {#if busy==='scan'}
   <progress class="action-progress" aria-label={t('Progress')} max={meter.phase==='cleanup'&&meter.totalFiles?meter.totalFiles:undefined} value={meter.phase==='cleanup'&&meter.totalFiles?Math.min(meter.files,meter.totalFiles):undefined}></progress>
  {/if}
 </article>
 {/if}
 {#if !home}
 <div class="filters">
  <select value={profile} aria-label={t('Profile')} disabled={!!busy} onchange={e=>{
   const i=Number(e.currentTarget.value)
   if(plan&&plan.profile!==undefined&&plan.profile!==i&&plan.profile!==3)plan=undefined
   reviewOnly=false
   save({profile:i})
  }}>
   {#each [t('Basic'),t('Gaming and media'),t('Developer'),t('All safe')] as p,i}<option value={i}>{p}</option>{/each}
  </select>
  {#if plan}
   <input class="cleanup-search" type={prefs.privacy?'password':'search'} data-search placeholder={t('Search')} aria-label={t('Search')} bind:value={cleanupQuery}/>
  {/if}
  <select bind:value={group} aria-label={t('Group')}>
  {#each [t('All groups'),t('System'),t('Browsers'),t('Games and graphics'),t('Media and chats'),t('Development'),t('Recycle Bin')] as g,i}<option value={i-1}>{g}</option>{/each}</select>
  {#if plan&&!plan.preview}
   <button aria-pressed={reviewOnly} class={{active:reviewOnly}} disabled={!!busy||(!reviewOnly&&!selected.length)} onclick={()=>reviewOnly=!reviewOnly}>{t('Selected')} · {selected.length}</button>
   {const eligible=$derived(rows.filter(r=>r.enabled&&(direct?r.direct:r.id!=='bin')))}
   <button disabled={!!busy||!eligible.length} onclick={()=>{const on=selected.length<eligible.length;for(const r of eligible)r.selected=on}}>{selected.length&&selected.length>=eligible.length?t('Clear selection'):t('Select all')}</button>
  {/if}
 </div>
 {/if}
 {#if !home&&!prefs.privacy}<RuleEditor {size} bind:busy/>{/if}
 {#if !home && plan}
  {#if !plan.preview&&!direct}
   <details class="saved-selection">
    <summary>{t('Saved selection for this profile')}{#if savedIds.length} · {restorable.length}/{savedIds.length}{/if}</summary>
    <div class="filters">
     <button disabled={saving||!!busy||!selected.length||selected.some(r=>r.status==='partial'||r.status==='busy')} onclick={()=>save({slot:profile,selection:selected.map(r=>r.id)})}>{t('Save selection')} · {selected.length}</button>
     <button disabled={saving||!!busy||!restorable.length} onclick={restoreSelection}>{t('Restore selection')} · {size(restorable.reduce((n,r)=>n+r.bytes,0))}</button>
     <button disabled={saving||!!busy||!savedIds.length} onclick={()=>save({slot:profile,selection:[]})}>{t('Reset')}</button>
    </div>
    {#each savedIds as id}<span>{label(id)}{restorable.some(r=>r.id===id)?'':' · '+t('Unavailable')}</span>{/each}
   </details>
  {/if}
  {#if plan.preview}<p role='alert'>{t('Preview only. Exclusions unavailable. Estimates include excluded files. Deletion disabled.')}</p>{:else}
  <p>{direct?t('Permanent deletion after confirmation. Selection expires in 5 minutes.'):t('Quarantined · space is freed after permanent deletion')}</p>{/if}
  <div class={['cleanup-split', { single: !inspectedRow||!rows.some(r=>r.id===inspectedRow?.id) }]}>
   <article class="list">
    {#each [t('System'),t('Browsers'),t('Games and graphics'),t('Media and chats'),t('Development'),t('Recycle Bin')] as caption,index}
     {const entries=$derived(rows.filter(r=>r.group===index||(index===5&&r.group<0)).sort((a,b)=>b.bytes-a.bytes))}
     {#if entries.length}<h3 class="category">{caption}<span>{size(entries.reduce((n,r)=>n+r.bytes,0))}</span></h3>{/if}
    {#each entries as row}
     {const badgeInfo=$derived(safetyBadge(row))}
     {const rowEmpty=$derived(row.bytes===0&&row.count===0&&row.status==='ok')}
     {const rowBlocked=$derived(!row.enabled||(direct?!row.direct:row.id==='bin'))}
     <div class={['cleanup-row', { empty: rowEmpty, muted: rowBlocked&&!rowEmpty }]}>
      <label><input type="checkbox" disabled={rowBlocked||!!busy} bind:checked={row.selected}/>
       <span>{label(row.id)}</span>
       <span class="pill-badge" style:--tone={badgeInfo.tone}>{badgeInfo.label}</span>
       <small class="cleanup-status">{#if row.status==='busy'}{t('In use')} · {t('Close app to clean')}{:else if row.status==='partial'}{t('Incomplete')}{:else if row.id==='bin'&&!direct&&row.count>0}{items(row.count)} · {t('Permanent deletion only')}{:else if rowEmpty}{t('Empty')}{:else}{items(row.count)}{/if}</small>
       {#if detectedTotal>0&&row.bytes>0}<span class="cleanup-bar" aria-hidden="true"><i style:width={Math.max(4,Math.round(100*row.bytes/detectedTotal))+'%'}></i></span>{/if}
       <b title={row.bytes.toLocaleString(prefs.lang)+" "+t("B")}>{size(row.bytes)}</b>
      </label>
      {#if row.files.length&&!prefs.privacy}
       <button type="button" aria-expanded={inspectedRow?.id===row.id} class={{ active: inspectedRow?.id===row.id }} onclick={()=>inspectedRow=inspectedRow?.id===row.id?undefined:row}>{t('Details')}</button>
      {/if}
     </div>
    {/each}
    {/each}
    {#if !rows.length}
     {#if group>=0||cleanupQuery||reviewOnly}
      <p role="status">{t('No matches')}</p>
      <button onclick={()=>{group=-1;cleanupQuery='';reviewOnly=false}}>{t('Reset')}</button>
     {:else}<div class="cleanup-empty"><Illustration kind="search"/><p role="status">{t('Nothing to clean in this profile. Try another profile or scan again.')}</p></div>{/if}
    {/if}
   </article>
   {#if inspectedRow&&rows.some(r=>r.id===inspectedRow?.id)}
    <article class="inspector-pane" aria-label={t('Inspector')}>
     <div class="row" style="justify-content:space-between">
      <strong>{t('Inspector')}</strong>
      <button type="button" class="dismiss" aria-label={t('Close')} onclick={()=>inspectedRow=undefined}><X/></button>
     </div>
     <h3>{label(inspectedRow.id)}</h3>
     <div class="row" style="flex-wrap:wrap">
      <span class="pill-badge" style:--tone={safetyBadge(inspectedRow).tone}>{safetyBadge(inspectedRow).label}</span>
      <b>{size(inspectedRow.bytes)}</b>
      <small>{items(inspectedRow.count)}</small>
     </div>
     <div class="inspector-explain">
      <strong>{t('What resets')}</strong>
      <p>{explainCleanup(inspectedRow)}</p>
     </div>
     <small>{direct?t('Permanent deletion after confirmation. Selection expires in 5 minutes.'):t('Quarantined · space is freed after permanent deletion')}</small>
     {#if inspectedRow.files.length&&!prefs.privacy}
      <div class="inspector-paths">
       {#each inspectedRow.files as path}<code>{path}</code>{/each}
      </div>
     {/if}
    </article>
   {/if}
  </div>
 {/if}
 {/if}
 <footer><ShieldCheck/>{t('Local processing')}{#if prefs.probe}<small>{'PROBE'}</small>{:else}<button type="button" class="footer-keys" disabled={!!busy} onclick={()=>help.show()}><kbd>?</kbd><span>{t('Shortcuts')}</span></button>{/if}</footer>
{/key}
</section>
{:else if error}
<section style="padding:2rem">
 <p role="alert">{error}</p>
 <button onclick={()=>location.reload()}>{t('Refresh')}</button>
</section>
{/if}

<style>
 :global(html.compact-lists :is(.model-row,.list>.row,.tl-item article,.wg-res-row,.startup-ctrl,.entry,.s-row)){
  padding-block:5px!important;row-gap:4px!important
 }
 :global(html.compact-lists .tl-item){padding-block:3px}

 .saved-selection{font-size:13px;margin:8px 0;color:var(--muted)}
 .saved-selection summary{cursor:pointer;color:var(--ink)}
 .saved-selection span{display:inline-block;padding:4px 10px 4px 0}
 .toast-stack{position:fixed;right:20px;bottom:20px;z-index:20;display:flex;flex-direction:column;gap:8px;max-width:min(380px,90vw)}
 .toast-stack .toast{position:static;margin:0;display:flex;align-items:center;justify-content:space-between;gap:10px}
 .welcome-prefs{display:flex;flex-wrap:wrap;align-items:center;gap:10px;margin-top:8px}
 .welcome-compact{display:inline-flex;align-items:center;gap:6px;font-size:13px;color:var(--muted)}
</style>
