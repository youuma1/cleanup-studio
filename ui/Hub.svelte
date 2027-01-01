<script lang="ts">
 import BootHistory from './BootHistory.svelte'
 import Environment from './Environment.svelte'
 import VirtualList from './VirtualList.svelte'
 import {confirmationKeys} from './confirmation'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'
 import {Download,ExternalLink,PinOff,FileOutput,Info,RefreshCw,Trash2} from '@lucide/svelte'
 import Tweaks from './Tweaks.svelte'
 import {onMount} from 'svelte'
 import {call,events} from './rpc'
 let {mode,privacy,size,busy=$bindable(),badge,onUndo=()=>{},startupFromDashboard=''}:{mode:string,privacy:boolean,size:(n:number)=>string,busy:string,badge:()=>Promise<void>,onUndo?:()=>void,startupFromDashboard?:'history'|'compare'|''}=$props()
 type StartupRow={id:string,name:string,publisher:string|null,info:string,source:string,sig:string|null,impact:string|null,permTags:string[]|null,permRisk:string|null,canToggle:boolean,isMicrosoft:boolean,readOnly:boolean,on:boolean,broken:boolean,duplicateTarget:boolean,admin:boolean,critical:boolean}
 type Row={policyReason?:string|null,reviewOn?:string|null,reviewDue?:boolean,confidence?:string,pinsUnknown?:boolean,reversible?:boolean,rollbackCmd?:string|null,manager?:string,id:string,name:string,publisher?:string,label?:string,info?:string,date?:string,sort?:string,bytes:number,files:number,days:number,reason?:string,refresh?:string,blocked?:boolean,on?:boolean,admin?:boolean,broken?:boolean,duplicateTarget?:boolean,missingLocation?:boolean,brokenUninstall?:boolean,critical?:boolean,privacy?:boolean,saved?:boolean,conflict?:boolean,risk?:string,key?:string,error?:boolean,idText?:string,installed?:string,available?:string,source?:string,scope?:string,pinned?:boolean,local?:boolean,localPin?:boolean,ignoredVersion?:string|null,change?:string,mayNeedAdmin?:boolean,duplicateOf?:string|null,running?:boolean,system?:boolean,kind?:string,severity?:string,kb?:string,sizeBytes?:number,requiresAdmin?:boolean,rebootRequired?:boolean,canInstall?:boolean,readOnly?:boolean,detailCode?:string,sig?:string,impact?:string,permTags?:string[],permRisk?:string,canToggle?:boolean,isMicrosoft?:boolean,env?:string|null,riskTag?:string|null,tier?:string|null,cached?:boolean,wingetHint?:{id:string,confidence:string}|null,footprintDetail?:{installBytes:number,appDataBytes:number,files:number,truncated:boolean},depRisk?:{level:string,reason:string,suggestedCheck:string}|null}
 type DeadAssociation={id:string,kind:string,name:string,subKey:string,targetPath:string,eligible:boolean,command:string}
 type AssociationRemoval={removed:number,skipped:number}
 type ManagerConfig={manager:string,detected:boolean,sources:string[],cacheBytes:number,secretsRedacted:boolean,settings:string[],sourcesAvailable:boolean,installMode:string}
 type ShellNewRow={extension:string,kind:string,canDisable:boolean,signature:string|null,publisher:string|null,reason:string|null}
 type SendToRow={name:string,signature:string,publisher:string|null}
 let sendTo=$state<SendToRow[]|null>(null),shellNewUndo=$state(false)
 let shellNew=$state<ShellNewRow[]|null>(null)
 type SavingsSummary={totalBytes:number,last30DaysBytes:number,totalActions:number,last30DaysActions:number}
 type NetworkReport={hosts:{exists:boolean,sizeBytes:number,activeEntries:number,duplicateHosts:number,commentLines:number,anomalyCount:number,truncated:boolean,hostsIcsExists:boolean},proxy:{envProxySet:boolean,envProxyVars:string[],winInetEnabled:boolean,winInetAutoConfig:boolean,winInetAutoConfigScheme:string,credentialsDetected:boolean},dnsGuidance:string}
 type PlatformReport={tpm:string,bitLocker:string,driversStatus:string,drivers:{kind:string,publisher:string,date:string}[],eventsStatus:string,events:{shutdowns:number,bugchecks:number,critical:number}|null}
 type PathAuditReport={totalEntries:number,duplicateCount:number,missingCount:number,shadowedCount:number,entries:{index:number,scope:string,path:string,exists:boolean,duplicate:boolean,windowsAppsTrap:boolean}[],shadows:{binary:string,winner:string,shadowed:string[],windowsAppsTrap:boolean}[]}
 type HealthSnapshot={schemaVersion:number,id:string,capturedAtUtc:string,label:string,freeBytes:number,totalBytes:number,pendingReboot:boolean,defenderStatus:string,secureBoot:string,powerPlan:string}
 type HealthDiffResult={beforeId:string,afterId:string,freeBytesDelta:number,flagChanges:{field:string,before:string,after:string}[]}
 let platform=$state.raw<PlatformReport>()
 let pathAudit=$state.raw<PathAuditReport>()
 let healthSnaps=$state.raw<HealthSnapshot[]>([])
 let healthDiff=$state.raw<HealthDiffResult>()
 let deadAssocs=$state.raw<DeadAssociation[]|null>(null)
 let associationIds=$state<string[]>([]),associationRemoval=$state<AssociationRemoval>()
 let configs=$state.raw<ManagerConfig[]|null>(null)
 let savings=$state.raw<SavingsSummary|null>(null)
 let netDiag=$state.raw<NetworkReport|null>(null)
 function checkNetworkDiag(){
  return run(async()=>{netDiag=await call<NetworkReport>('hub.networkDiag')})
 }
 function checkPlatform(){
  return run(async()=>{platform=undefined;platform=await call<PlatformReport>('hub.platform')})
 }
 function checkPathAudit(){
  return run(async()=>{pathAudit=await call<PathAuditReport>('hub.pathAudit')})
 }
 function checkDeadAssociations(){
  return run(async()=>{associationIds=[];deadAssocs=await call<DeadAssociation[]>('hub.deadAssociations')})
 }
 function removeAssociations(){
  return run(async()=>{
   associationRemoval=await call<AssociationRemoval>('hub.deadAssociations.remove',{ids:$state.snapshot(associationIds)})
   deadAssocs=deadAssocs?.filter(x=>!associationIds.includes(x.id))??null
   associationIds=[]
  })
 }
 function loadConfigs(){
  return run(async()=>{configs=await call<ManagerConfig[]>('hub.packageConfig')})
 }
 function loadSavings(){
  return run(async()=>{savings=await call<SavingsSummary>('hub.savings')})
 }
 function saveHealthSnapshot(){
  return run(async()=>{
   healthSnaps=await call<HealthSnapshot[]>('hub.healthSnapshotSave')
   if(healthSnaps.length>=2)healthDiff=await call<HealthDiffResult>('hub.healthSnapshotDiff',{a:healthSnaps[1].id,b:healthSnaps[0].id})
  })
 }
 type HealthReport={secureBoot:string,powerPlan:string,elevated:boolean,reboot:{cbsPending:boolean,windowsUpdatePending:boolean,pendingFileRenames:number,anyPending:boolean},defender:{status:string,signatureVersion:string,ageDays:number|null,realTimeEnabled:boolean|null},drives:{device:string,mediaType:string,status:string,wearPercent:number|null,tempC:number|null,note:string|null}[],stores:{name:string,status:string,bytes:number|null,guidance:string}[],powerBattery:{batteryStatus:string,wearPercent:number|null,designCapacityMwh:number|null,fullChargeCapacityMwh:number|null,cycleCount:number|null,hiberfilBytes:number|null,pagefileBytes:number|null,fastStartup:boolean|null,guidance:string}}
 type BrowserProfile={browser:string,profile:string,running:boolean,bytes:number,files:number,caches:string[],protectedData:string[]}
 type Listing={rows:Row[],worker:string,state?:string,detail?:string,partial?:boolean,checkedAt?:string,rebootRequired?:boolean,systemFreeBytes?:number,indexStale?:boolean,storage?:{label:string,hint:string,status:string,bytes:number|null,drive:string}[],readiness?:{label:string,key:string,status:string,count:number|null}[],health?:HealthReport,browsers?:BrowserProfile[]}
 type UpdateResult={stillOffered?:boolean,id?:string,key?:string,name:string,manager?:string,fromVersion?:string,toVersion?:string,state:string,code?:number,reason?:string,retryable?:boolean,detail?:string|null,success?:boolean}
 type BundleRow={manager:string,source:string,id:string,name:string,installed:string,available:string,command:string}
 type TrackedRepo={repo:string,notes?:string,assetName?:string|null,hasChecksums?:boolean,installedTag?:string,latestTag?:string,checkedUtc?:string|null}
 import {t} from './locale.svelte'
 type Batch={manager:string,state?:string,reason?:string,rows:Row[],elapsedMs?:number,exitCode?:number,timedOut?:boolean,truncated?:boolean,safeError?:string|null,environments?:string[]|null,maskedPath?:string|null,tier?:string|null}
 type MissingSource={manager:string,reason:string}
 let extended=$state(false),source=$state(''),manual=$state(false)
 try{extended=localStorage.getItem('cleanup-studio-all-sources')==='1'}catch{}
 let batches=$state.raw<Batch[]>([])
 let missing=$state.raw<MissingSource[]>([])
 let planned=$state.raw<string[]>([])
 let checkedAt=$state<number|null>(null)
 let showingCached=$state(false)
 let excludeMlSdk=$state(false)
 let snapshotSaved=$state(false)
 let pipCheckWarning=$state('')
 let trackedRepos=$state.raw<TrackedRepo[]>([])
 let ghRepoInput=$state(''),ghTagInput=$state('')
 let ghReveals=$state<Record<string,string>>({})
 let pipDiagNote=$state('')
 let bundlePreview=$state.raw<BundleRow[]>([])
 const sourceBatch=$derived(source?batches.find(b=>b.manager===source):undefined)
 const selectedReason=$derived(sourceBatch?.reason??(!source&&batches.some(b=>b.reason==='Cached Windows Update results')?'Cached Windows Update results':''))
 const failedSources=$derived(batches.filter(b=>b.state==='Failed'||b.state==='TimedOut').map(b=>b.manager))
 let pendingSources=$state.raw<string[]>([])
 let now=$state(Date.now())
 $effect(()=>{
  if(tab!=='winget'||!checkedAt)return
  now=Date.now()
  const timer=setInterval(()=>now=Date.now(),60000)
  return ()=>clearInterval(timer)
 })
 const inventoryOnly=(x:Row)=>['GitHub Releases','Go','Poetry','vcpkg'].includes(x.manager??'')
 const isManual=(r:Row)=>!r.system&&!!r.manager&&r.manager!=='WinGet'&&!r.available
 function classifyChange(r:Row){
  if(r.change)return r.change
  if(isManual(r))return 'manual'
  if(!known(r.installed)||!known(r.available))return 'unknown'
  const parse=(v:string)=>/^[vV=]?(\d+(?:\.\d+){1,3})$/.exec(v.trim())?.[1].split('.').map(Number)
  const a=parse(r.installed!),b=parse(r.available!)
  if(!a||!b||[...a,...b].some(n=>n>2147483647))return 'unknown'
  const first=[0,1,2,3].find(i=>(a[i]??0)!==(b[i]??0))
  if(first===undefined||(b[first]??0)<(a[first]??0))return 'unknown'
  if((a[0]??0)!==(b[0]??0))return 'major'
  if((a[1]??0)!==(b[1]??0))return 'minor'
  return 'patch'
 }
 function changeLabel(kind:string){
  return kind==='major'?t('Major'):kind==='minor'?t('Minor'):kind==='patch'?t('Patch'):kind==='calver'?t('CalVer'):kind==='post'?t('Post-release'):kind==='system'?t('System'):kind==='component'?t('Component'):''
 }
 function tierRank(r:Row){
  const tier=r.tier??(r.system?'system':r.manager==='WinGet'||r.manager==='Scoop'||r.manager==='Chocolatey'?'app':r.manager==='uv'||r.manager==='pipx'||r.manager==='.NET'||r.manager==='Cargo'||r.manager==='rustup'||r.manager==='GitHub CLI'||r.manager==='Bun'||r.manager==='Deno'||r.manager==='Go'||r.manager==='vcpkg'||r.manager==='Poetry'?'cli':'ecosystem')
  return tier==='app'?0:tier==='system'?1:tier==='cli'?2:3
 }
 function tierLabel(tier?:string|null){
  return tier==='app'||tier==='system'?t('Apps & system'):tier==='cli'?t('CLI tools'):t('Libraries & extensions')
 }
 function systemKindLabel(kind:string){
  return kind==='driver'?t('Drivers'):kind==='windows'?t('Windows Update'):kind==='defender'?t('Defender'):kind==='wsl'?'WSL':kind==='runtime'?t('Runtimes'):t('System')
 }
 function systemDetail(x:Row){
  if(x.detailCode==='defenderReady')return t('Updates Microsoft Defender antivirus definitions.')
  if(x.detailCode==='defenderDisabled')return t('Microsoft Defender is disabled or managed by another security product.')
  if(x.detailCode==='wslReady')return t('Updates WSL 2 using the official wsl --update command.')
  if(x.detailCode==='wslMissing')return t('WSL is not installed. Install it from Windows Features or Microsoft Store.')
  if(x.detailCode==='runtimeManaged')return t('Updates arrive with Windows Update or the app installer.')
  return x.info??''
 }
 function ageLabel(ts:number|null){
  if(!ts)return ''
  const mins=Math.max(0,Math.floor((now-ts)/60000))
  return mins<1?t('Just checked'):t('Checked {0}m ago',mins)
 }
 function receive(batch:Batch){
  batches=[...batches.filter(b=>b.manager!==batch.manager),batch]
  rows=batches.flatMap(b=>b.rows)
 }
 function center(){
  extended=!extended
  try{localStorage.setItem('cleanup-studio-all-sources',extended?'1':'0')}catch{}
  return open('winget')
 }
 let current=$state<{step:number,total:number,name:string,key?:string,stage?:string,percent?:number|null,detail?:string}>()
 let paused=$state(false),queueStarted=$state<number|null>(null),queueElapsed=$state(0)
 function updateStageLabel(stage?:string){
  if(stage==='downloading')return t('Downloading')
  if(stage==='verifying')return t('Verifying')
  if(stage==='installing')return t('Installing')
  if(stage==='finishing')return t('Finishing')
  return t('Checking…')
 }
 let leftoverPreview=$state<{appName:string,count:number,totalBytes:number,entries:{path:string,bytes:number,files:number,confidence?:string}[]}|null>(null)
 let appScope=$state('all')
 $effect(()=>{
  if(!current){queueStarted=null;queueElapsed=0;return}
  if(queueStarted===null)queueStarted=Date.now()
  const timer=setInterval(()=>{if(queueStarted)queueElapsed=Math.max(0,Math.floor((Date.now()-queueStarted)/1000))},1000)
  return ()=>clearInterval(timer)
 })
 const fmtElapsed=(sec:number)=>Math.floor(sec/60)+':'+String(sec%60).padStart(2,'0')
 async function togglePause(){
  if(!current||busy!=='hub')return
  try{
   await call(paused?'queue.resume':'queue.pause')
   paused=!paused
  }catch{note=t('Operation unavailable or failed')}
 }
 $effect(()=>{
  const update=(e:Event)=>current=(e as CustomEvent).detail
  events.addEventListener('package',update)
  return ()=>events.removeEventListener('package',update)
 })
 const mask=(s:string)=>privacy?'••••••':s?.replace(/[\p{Cc}\p{Cf}]/gu,' ')
 const avatarTones=['var(--c-emerald)','var(--c-sky)','var(--c-violet)','var(--c-cyan)','var(--c-indigo)','var(--c-amber)']
 function avatarTone(name:string){
  let h=0;for(let i=0;i<name.length;i++)h=(h*31+name.charCodeAt(i))>>>0
  return avatarTones[h%avatarTones.length]
 }
 function monogram(name:string){
  const clean=name.replace(/[^a-zA-Z0-9\u0400-\u04FF]+/g,' ').trim()
  const parts=clean.split(/\s+/).filter(Boolean)
  if(parts.length>=2)return (parts[0][0]+parts[1][0]).toUpperCase()
  return (clean.slice(0,2)||'••').toUpperCase()
 }
 let tab=$state(''),rows=$state<Row[]>([]),data=$state<Listing>(),unknown=$state(false),query=$state(''),filter=$state('all'),order=$state('name')
 const actionable=$derived(rows.filter(x=>!isManual(x)))
 const tools=$derived(rows.filter(isManual))
 let picked=$state<string[]>([]),note=$state(''),refreshError=$state(false),details=$state(''),loading=$state(false),wingetFilter=$state('all')
 import {labelsFor} from './labels'
 const labels=$derived(labelsFor(t))
 const tabs=$derived(mode==='apps'?['apps','winget','left']:mode==='tweaks'?['tweaks','appx']:[])
 const wing=$derived(['winget','pins','history'].includes(tab))
 let showSystem=$state(false),hideMicrosoft=$state(false),groupByPublisher=$state(false)
 function permLabel(tag:string){
  if(tag==='sideloaded')return t('Installed externally')
  if(tag==='all-sites')return t('Access to all websites')
  if(tag==='native')return t('Native messaging / debugger')
  if(tag==='tabs-history')return t('Tabs and browsing history')
  if(tag==='clipboard')return t('Clipboard access')
  if(tag==='downloads')return t('Downloads access')
  return t('Low permissions')
 }
 function impactLabel(lvl:string){
  if(lvl==='high')return t('High impact (est.)')
  if(lvl==='medium')return t('Medium impact (est.)')
  if(lvl==='low')return t('Low impact (est.)')
  return ''
 }
 const startupGroupKey=(x:Row)=>groupByPublisher?(x.publisher?.trim()||t('Unknown')):(x.info?.split(' · ')[0]??t('Startup'))
 const matched=$derived.by(()=>{
  if(!query.trim())return rows
  const matches=searchMatcher(query)
  return rows.filter(x=>matches((x.label??x.name)+' '+(x.info??'')+' '+(x.idText??'')+' '+(x.source??'')+' '+(x.manager??'')+' '+(x.env??'')+' '+(tab==='winget'?classifyChange(x):'')+' '+(x.duplicateOf??'')))
 })
 const protectedCount=$derived(matched.filter(x=>x.risk==='protected').length)
 // Remember exact repeated offers only for the lifetime of this view.
 let repeated=$state.raw(new Set<string>())
 const offer=(x:Row)=>JSON.stringify([x.key,x.installed,x.available])
 const repeats=(x:Row)=>!!repeated.size&&repeated.has(offer(x))
 function bulkCandidate(x:Row){
  if(inventoryOnly(x)||x.cached||x.system||x.pinned||x.pinsUnknown||x.duplicateOf||x.running||repeats(x)||!known(x.installed)||!known(x.available))return false
  // Exclude numeric downgrades and equivalent versions. Opaque hashes still need manual review in the plan.
  return classifyChange(x)!=='unknown'||![x.installed,x.available].every(v=>/^[vV=]?[0-9]+(?:[.][0-9]+){1,3}$/.test(v!.trim()))
 }
 const startupMatch=(x:Row,k:string)=>(!hideMicrosoft||!x.isMicrosoft)&&(k==='all'||(k==='tasks'?x.source==='ScheduledTask':k==='ext'?x.source==='BrowserExtension':k==='shell'?x.source==='ShellExtension':k==='critical'?x.critical:k==='broken'?x.broken:k==='unsigned'?x.sig==='unsigned'||x.sig==='invalid':k==='on'?x.on:!x.on))
 let dueCount=$state(0),dueOnly=$state(false)
 const visible=$derived.by(()=>{
  const list=matched.filter(x=>{
   if(tab==='pins'&&dueOnly)return !!x.reviewDue
   if(tab==='winget'){
    if(extended&&(isManual(x)!==manual||(source&&source!==x.manager)))return false
    if(excludeMlSdk&&x.riskTag==='ml-sdk')return false
    if(wingetFilter==='pinned')return !!x.pinned
    if(wingetFilter==='unpinned')return !x.pinned
    if(wingetFilter==='safe')return bulkCandidate(x)&&['patch','minor'].includes(classifyChange(x))
    if(wingetFilter==='system')return !!x.system
    if(wingetFilter==='driver')return x.kind==='driver'
    if(wingetFilter==='review')return repeats(x)||classifyChange(x)==='unknown'
    if(wingetFilter==='major')return classifyChange(x)==='major'
    if(wingetFilter==='calver')return classifyChange(x)==='calver'
    if(wingetFilter==='post')return classifyChange(x)==='post'
    if(wingetFilter==='running')return !!x.running
    if(wingetFilter==='dup')return !!x.duplicateOf
    return true
   }
   if(tab==='apps'){
    if(appScope==='64')return x.scope==='HKLM 64'
    if(appScope==='32')return x.scope==='HKLM 32'
    if(appScope==='user')return x.scope==='HKCU'
    if(appScope==='large')return x.bytes>=100*1024*1024
    return true
   }
   if(tab==='appx')return filter==='all'?(showSystem||x.risk!=='protected'):x.risk===filter
   return tab!=='startup'||startupMatch(x,filter)
  })
  if(tab==='winget'&&extended)list.sort((a,b)=>tierRank(a)-tierRank(b))
  if(tab==='appx')list.sort((a,b)=>Number(a.risk==='protected')-Number(b.risk==='protected'))
  if(tab==='apps')list.sort((a,b)=>order==='size'?b.bytes-a.bytes:order==='date'?(b.sort??'').localeCompare(a.sort??''):a.name.localeCompare(b.name))
  if(tab==='startup')list.sort((a,b)=>startupGroupKey(a).localeCompare(startupGroupKey(b))||a.name.localeCompare(b.name))
  return list
 })
 const appsTotalBytes=$derived(tab==='apps'?visible.reduce((n,x)=>n+(x.bytes>0?x.bytes:0),0):0)
 const isReadOnlySystem=(x:Row)=>!!x.system&&!!x.readOnly&&!x.canInstall
 const collapseReadOnly=$derived(tab==='winget'&&extended&&wingetFilter==='all'&&!source&&!query.trim()&&!manual)
 const primaryVisible=$derived(collapseReadOnly?visible.filter(x=>!isReadOnlySystem(x)):visible)
 const readOnlySystemRows=$derived(collapseReadOnly?visible.filter(isReadOnlySystem):[])
 const groupedEcosystems=$derived.by(()=>{
  if(tab!=='winget'||!extended||source||manual)return {top:primaryVisible,groups:[] as {manager:string,rows:Row[],hasMlSdk:boolean}[]}
  const ecoMap=new Map<string,Row[]>()
  for(const r of primaryVisible){
   if(tierRank(r)===3&&r.manager){
    const arr=ecoMap.get(r.manager)??[]
    arr.push(r)
    ecoMap.set(r.manager,arr)
   }
  }
  const bigManagers=new Set([...ecoMap.entries()].filter(([,arr])=>arr.length>=4).map(([k])=>k))
  if(!bigManagers.size)return {top:primaryVisible,groups:[] as {manager:string,rows:Row[],hasMlSdk:boolean}[]}
  const top=primaryVisible.filter(r=>!r.manager||!bigManagers.has(r.manager))
  const groups=[...bigManagers].map(manager=>{
   const list=ecoMap.get(manager)!
   return {manager,rows:list,hasMlSdk:list.some(r=>r.riskTag==='ml-sdk')}
  })
  return {top,groups}
 })
 const hasAnyMlSdk=$derived(rows.some(r=>r.riskTag==='ml-sdk'))
 const hubPageSize=80
 let hubOffset=$state(0)
 $effect(()=>{void visible;hubOffset=0})
 async function run(fn:()=>Promise<void>,copy=false){
  if(busy)return
  busy='hub';note=details='';refreshError=false
  try{await fn()}catch(e){note=e===-32800?t('Cancelled'):copy?t('Copy failed'):t('Operation unavailable or failed')}
  finally{current=undefined;busy='';loading=false;paused=false}
 }
 function reset(key:string){
  tab=key;query='';filter='all';appScope='all';wingetFilter='all';picked=[];rows=[];data=undefined;bundlePreview=[];leftoverPreview=null
 }
 function applyCenterMeta(duplicates?:Record<string,string>,runningList?:string[]){
  const runSet=runningList?new Set(runningList):undefined
  if(!duplicates&&!runSet)return
  batches=batches.map(b=>({...b,rows:b.rows.map(r=>({
   ...r,
   duplicateOf:duplicates&&r.key?duplicates[r.key]??null:r.duplicateOf??null,
   running:runSet&&r.key?runSet.has(r.key):r.running
  }))}))
  rows=batches.flatMap(b=>b.rows)
 }
 async function load(key:string){
  reset(key);checkedAt=null;source='';manual=false;batches=[];missing=[];planned=[];if(key==='tweaks')return
  loading=true
  if(key!=='pins')dueOnly=false
  if(key==='winget')dueCount=await call<number>('hub.due')
  if(key==='winget'&&extended)return scanCenter()
  const result=await call<Row[]|Listing>('hub.list',{tab:key,unknown})
  if(Array.isArray(result))rows=key==='startup'?result as (Row&StartupRow)[]:result
  else {
   data=result
   rows=key==='winget'?result.rows.filter(x=>!x.installed||x.installed.trim()!==x.available?.trim()):result.rows
   if(key==='winget'){
    checkedAt=result.checkedAt?Date.parse(result.checkedAt):Date.now()
    if(result.state==='updates'&&!rows.length)data.state='current'
   }
  }
  if(key==='startup')rows.sort((a,b)=>(a.info??'').localeCompare(b.info??'')||a.name.localeCompare(b.name))
  loading=false
 }
 function open(key:string){results=[];return run(()=>load(key))}
 function attachMenu(details:HTMLDetailsElement){
  const menu=details.querySelector<HTMLElement>('.menu')!
  const outside=(e:Event)=>{if(!details.contains(e.target as Node))details.open=false}
  function position(){
   const rect=details.getBoundingClientRect()
   const above=rect.top-8,below=innerHeight-rect.bottom-8
   const up=below<menu.scrollHeight+2&&above>below
   menu.classList.toggle('above',up)
   menu.style.maxHeight=Math.max(0,up?above:below)+'px'
  }
  function detach(){
   document.removeEventListener('pointerdown',outside,true)
   document.removeEventListener('focusin',outside)
   window.removeEventListener('resize',position)
  }
  function toggle(){
   if(!details.open)return detach()
   position()
   document.addEventListener('pointerdown',outside,true)
   document.addEventListener('focusin',outside)
   window.addEventListener('resize',position)
  }
  const onKey=(e:KeyboardEvent)=>{
   if(e.key!=='Escape'||!details.open)return
   e.preventDefault();e.stopPropagation()
   details.open=false
   details.querySelector('summary')?.focus()
  }
  details.addEventListener('keydown',onKey)
  details.addEventListener('toggle',toggle)
  return ()=>{
   detach()
   details.removeEventListener('keydown',onKey)
   details.removeEventListener('toggle',toggle)
  }
 }
 function copyDiagnostics(){
  return run(async()=>{
   await call('trust.diagnostics',{save:false})
   note=t('Copied')
  },true)
 }
 async function scanCenter(targets?:string[]){
  loading=true;showingCached=false
  planned=pendingSources=targets??[]
  if(!targets){
   void call<{cached?:boolean,savedUtc?:string,batches?:Batch[]}>('hub.cache').then(snap=>{
    if(loading&&snap?.cached&&snap.batches?.length&&!batches.length){
     batches=snap.batches
     rows=batches.flatMap(b=>b.rows)
     checkedAt=snap.savedUtc?Date.parse(snap.savedUtc):null
     showingCached=true
    }
   }).catch(()=>{})
  }
  const onPlan=(e:Event)=>{planned=pendingSources=(e as CustomEvent<{sources:string[]}>).detail.sources}
  const onBatch=(e:Event)=>{
   const batch=(e as CustomEvent<Batch>).detail
   pendingSources=pendingSources.filter(name=>name!==batch.manager)
   if(!targets){receive(batch);showingCached=rows.some(x=>x.cached)}
  }
  events.addEventListener('source.plan',onPlan)
  events.addEventListener('updates.batch',onBatch)
  events.addEventListener('source.ready',onBatch)
  try{
   const response=await call<{worker:string,checkedAt?:string,indexStale?:boolean,systemFreeBytes?:number,duplicates?:Record<string,string>,running?:string[],batches:Batch[],missing?:MissingSource[],rebootRequired?:boolean}>('hub.list',{tab:'center',unknown,sources:targets})
   const next=response.batches
   void call<TrackedRepo[]>('hub.github.list').then(list=>{if(Array.isArray(list))trackedRepos=list}).catch(()=>{})
   showingCached=false
   batches=targets?[...batches.filter(b=>!targets.includes(b.manager)),...next]:next
   if(source){
    const active=batches.find(b=>b.manager===source)
    if(!active)source=''
    manual=!!active?.rows.some(isManual)
   }else if(!batches.some(b=>b.rows.some(isManual)))manual=false
   missing=response.missing??[]
   rows=batches.flatMap(b=>b.rows)
   applyCenterMeta(response.duplicates,response.running)
   if(!targets)checkedAt=response.checkedAt?Date.parse(response.checkedAt):Date.now()
   data={worker:response.worker,rows:[],state:actionable.length?'updates':'current',rebootRequired:response.rebootRequired,systemFreeBytes:response.systemFreeBytes,indexStale:response.indexStale}
  }catch(e){
   if(!targets&&!showingCached){rows=[];batches=[];missing=[]}
   throw e
  }finally{
   events.removeEventListener('source.plan',onPlan)
   events.removeEventListener('updates.batch',onBatch)
   events.removeEventListener('source.ready',onBatch)
   planned=pendingSources=[];loading=false
  }
 }
 function refreshIndexes(){
  return run(async()=>{
   const res=await call<{ok:boolean,elapsedMs?:number}>('hub.refreshIndexes')
   note=res?.ok?t('Index refreshed'):t('Operation unavailable or failed')
   if(res?.ok&&data)data={...data,indexStale:false}
  })
 }
 function addTrackedRepo(){
  const repo=ghRepoInput.trim()
  if(!repo)return
  return run(async()=>{
   const list=await call<TrackedRepo[]>('hub.github.add',ghTagInput.trim()?{repo,installedTag:ghTagInput.trim()}:{repo})
   if(Array.isArray(list))trackedRepos=list
   ghRepoInput='';ghTagInput=''
  })
 }
 function removeTrackedRepo(repo:string){
  return run(async()=>{
   const list=await call<TrackedRepo[]>('hub.github.remove',{repo})
   if(Array.isArray(list))trackedRepos=list
  })
 }
 function downloadTrackedRepo(repo:string){
  return run(async()=>{
   const res=await call<{ok:boolean,sha256Verified?:boolean,errorCode?:string,revealId?:string}>('hub.github.download',{repo})
   if(res?.ok){
    if(res.revealId)ghReveals={...ghReveals,[repo]:res.revealId}
    note=res.sha256Verified?t('Download verified'):t('Completed')
   }else{
    note=t('Operation unavailable or failed')+(res?.errorCode?' · '+res.errorCode:'')
   }
  })
 }
 function revealDownload(repo:string){
  const id=ghReveals[repo]
  if(!id)return
  return run(async()=>{await call('hub.reveal',{id})})
 }
 function managedTool(x:Row){
  return run(async()=>{
   current={name:x.name,key:x.key,step:1,total:1,stage:'checking'}
   const r=await call<{before:string,after:string}>('hub.managed',{id:x.id})
   note=x.manager+' · '+r.before+' → '+r.after
  })
 }
 function runPipCheck(){
  return run(async()=>{
   const res=await call<{ok:boolean,warning?:string|null}>('hub.pipCheck')
   pipDiagNote=res?.ok?t('Dependencies OK'):(res?.warning||t('Dependency check warning'))
  })
 }
 function refreshSources(targets:string[]){
  if(targets.length)return run(()=>scanCenter(targets))
 }
 function retryFailedSources(){return refreshSources(failedSources)}
 function copyText(text:string){
  return run(async()=>{
   await call('share',{text})
   note=t('Copied')
  },true)
 }
 function retry(){
  const latest=new Map([...rows].reverse().map(x=>[x.key,x.on]))
  return run(async()=>{
   await load('winget')
   picked=rows.filter(x=>latest.get(x.key)===false).map(x=>x.id)
   if(!picked.length)note=t('No failed updates available')
  })
 }
 let confirmation:HTMLDialogElement
 let results=$state<UpdateResult[]>([])
 let confirmRows=$state<Row[]>([])
 const failedResults=$derived(results.filter(r=>r.success===false||(r.success==null&&!['Updated','Current'].includes(r.state))))
 function retryFailed(){
  const keys=new Set(failedResults.map(r=>r.key??r.id).filter(Boolean))
  const ids=rows.filter(x=>x.key&&keys.has(x.key)).map(x=>x.id)
  if(ids.length)return act('update',ids)
  return open('winget')
 }
 const unpinnedVisible=$derived(visible.filter(bulkCandidate))
 const safeVisible=$derived(unpinnedVisible.filter(x=>['patch','minor'].includes(classifyChange(x))))
 const hasMajorVisible=$derived(unpinnedVisible.some(x=>classifyChange(x)==='major'))
 const confirmMajorCount=$derived(confirmRows.filter(x=>classifyChange(x)==='major').length)
 const confirmAdminCount=$derived(confirmRows.filter(x=>!!x.mayNeedAdmin).length)
 const confirmRunning=$derived(confirmRows.filter(x=>!!x.running))
 function known(value?:string){
  return !!value?.trim()&&!value.trim().startsWith('<')&&!['unknown','неизвестно','-','—','?'].includes(value.trim().toLowerCase())
 }
 function hexCode(code?:number){
  return code===undefined||code===null?'':'0x'+(code>>>0).toString(16)
 }
 const isSecurityOrRuntime=(x:Row)=>/defender|security|runtime|vc\+\+|redist|webview2|\.net|dotnet|java|python|node|git|openssl|chrome|edge|firefox|7-zip|7zip/i.test(x.name+' '+(x.idText??'')+' '+(x.kind??''))
 function selectPolicy(policy:'safe'|'security'){
  if(policy==='safe'){
   wingetFilter='safe'
   picked=safeVisible.map(x=>x.id)
  }else{
   wingetFilter='all'
   picked=unpinnedVisible.filter(isSecurityOrRuntime).map(x=>x.id)
  }
 }
 const lowSystemSpace=$derived(data?.systemFreeBytes!=null&&data.systemFreeBytes>=0&&data.systemFreeBytes<2*1024*1024*1024)
 function reasonLabel(reason?:string,state?:string){
  const labels:Record<string,string>={
   failed:"Update failed without a clear reason",
   cancelled:"Update cancelled before completion",
   timedOut:"Update timed out before finishing",
   rebootRequired:"Restart Windows to finish the update",
   msiFatal:"Windows Installer reported a fatal error (1603)",
   installerBusy:"Another installation is already in progress (1618)",
   policyBlocked:"Blocked by system installation policy (1625)",
   alreadyInstalled:"Another version of this product is already installed (1638)",
   installerFailed:"Installer exited with an error",
   sourceUnavailable:"Package source is temporarily unavailable",
   rateLimited:"Package source rate limit reached"
  }
  if(reason&&labels[reason])return t(labels[reason])
  if(reason&&!['ok','alreadyCurrent'].includes(reason))return t(reason)
  return t(state??'Failed')
 }
 function reasonHint(reason?:string){
  const hints:Record<string,string>={
   adminRequired:"Close Cleanup Studio and run it as administrator, or update from the app's own updater.",
   appRunning:"Close the listed app completely, including tray icons, then retry.",
   hashMismatch:"Clear the package manager cache or download the installer again from the publisher.",
   network:"Check your internet connection, proxy or DNS settings, then retry.",
   dependencyConflict:"Resolve the dependency conflict with the manager's own tools, then retry.",
   versionUnchanged:"Restart the app or clear the manager cache, then check for updates again.",
   msiFatal:"Close the app, verify free disk space, or run the vendor installer directly.",
   installerBusy:"Wait for the other installer to finish, then press Retry.",
   policyBlocked:"This machine restricts software installation by policy.",
   alreadyInstalled:"Uninstall the older variant first, or skip this version.",
   installerFailed:"Open Details for the installer exit code, or skip this version.",
   sourceUnavailable:"Retry in a few minutes or refresh sources.",
   rateLimited:"Wait a few minutes before retrying this source.",
   failed:"Open Details for the manager output, or copy diagnostics when reporting the issue.",
   timedOut:"Retry when the system is less busy, or update from the app itself.",
   cancelled:"Check the installed version before retrying.",
   wuDisabled:"Enable the Windows Update service or check Windows Update settings.",
   wuUnavailable:"Check Windows Update settings or retry later."
  }
  return reason&&hints[reason]?t(hints[reason]):''
 }
 function eligible(x:Row){return tab==='left'&&!privacy||tab==='winget'&&!x.cached&&!inventoryOnly(x)&&!x.system&&!x.pinsUnknown&&!(x.pinned&&!x.localPin&&x.manager&&x.manager!=='WinGet')||tab==='appx'&&x.risk==='safe'}
 const selection=$derived.by(()=>{
  const ids=new Set(picked)
  return ids.size?visible.filter(x=>eligible(x)&&ids.has(x.id)):[]
 })
 function patchRow(id:string,patch:Partial<Row>){
  rows=rows.map(r=>r.id===id?{...r,...patch}:r)
  if(batches.length)batches=batches.map(b=>({...b,rows:b.rows.map(r=>r.id===id?{...r,...patch}:r)}))
  picked=picked.filter(x=>x!==id)
 }
 function setUpdatePolicy(event:MouseEvent,action:'pin'|'skip',id:string){
  const menu=(event.currentTarget as HTMLElement).closest('details')
  const reason=menu?.querySelector<HTMLInputElement>('[data-update-policy] input')?.value??''
  const reviewDays=Number(menu?.querySelector<HTMLSelectElement>('[data-update-policy] select')?.value??0)
  menu?.removeAttribute('open')
  void act(action,[id],false,{reason,reviewDays})
 }
 type QueuePreview={order:{manager:string,name:string}[],snapshots:string[],commands:string[],freeBytes:number}
 let queuePreview=$state<QueuePreview|null>(null)
 async function act(action:string,ids=selection.map(x=>x.id),single=false,policy?:{reason:string,reviewDays:number}){
  if(!ids.length||ids.some(id=>id.startsWith('cached:')))return
  if(busy||confirmation?.open)return
  if(action==='update'){
   queuePreview=null
   if(ids.length>1){
    await run(async()=>{queuePreview=await call<QueuePreview>('hub.prepare',{action,ids,preview:true})})
    if(!queuePreview)return
   }
   const wanted=new Set(ids)
   confirmRows=rows.filter(x=>wanted.has(x.id))
   if(extended||!single||confirmRows.length!==1||confirmRows[0].system||confirmRows[0].pinsUnknown||confirmRows[0].pinned||confirmRows[0].running||!['minor','patch'].includes(classifyChange(confirmRows[0]))||!known(confirmRows[0].installed)||!known(confirmRows[0].available)){
    confirmation.returnValue=''
   const accepted=await new Promise<boolean>(resolve=>{
    confirmation.onclose=()=>{
     confirmation.onclose=null
     resolve(confirmation.returnValue==='yes')
    }
    confirmation.showModal()
   })
   if(!accepted)return
   }
  }
  const updatedManagers=action==='update'?[...new Set(confirmRows.map(r=>r.manager||(r.system?r.source:'WinGet')).filter((m):m is string=>!!m))]:[]
  return run(async()=>{
   const plan=await call<{planId:string}>('hub.prepare',{action,ids})
   const result=await call<any>('hub.execute',{planId:plan.planId,...(action==='update'?{confirmed:true}:policy?{reason:privacy?'':policy.reason,reviewDays:policy.reviewDays}:{})})
   if(action==='update'){current=undefined;results=result.results??[];snapshotSaved=!!result.snapshotSaved;pipCheckWarning=result.pipCheckWarning??''}
   if(action==='show'){details=mask(result.details);return}
   if(action==='preview'){leftoverPreview=result;return}
   if(action==='footprint'){
    patchRow(ids[0],{bytes:result.bytes??0,footprintDetail:{installBytes:result.installBytes??0,appDataBytes:result.appDataBytes??0,files:result.files??0,truncated:!!result.truncated}})
    return
   }
   if(action==='copy'){note=t('Copied');return}
   if(action==='import'){bundlePreview=result?.entries??[];note=t('Package bundle')+' · '+bundlePreview.length;return}
   if(action==='skip'){patchRow(ids[0],{pinned:true,localPin:true,ignoredVersion:result?.skipped??null,on:true});note=t('Skipped');return}
   if(action==='pin'&&result?.pinned){patchRow(ids[0],{pinned:true,localPin:true,ignoredVersion:null,on:true});note=t('Pinned');return}
   if(action==='unpin'&&result?.unpinned&&tab==='winget'){patchRow(ids[0],{pinned:false,localPin:false,ignoredVersion:null,on:false});note=t('Unpin');return}
   if(action==='uninstall'){
    reset('left')
    rows=result.rows??[]
    note=t('Post-uninstall scan')
    if(result.scanFailed)refreshError=true
    return
   }
   if(action==='update'){
    const done=result?.done??0
    note=result?.historySaved===false?t('History')+' · '+t('Failed')
     :done===ids.length?'':done===0?t('Update failed')+' · '+done+' / '+ids.length:t('Completed')+' · '+done+' / '+ids.length
   }else note=(result?.historySaved===false?t('History')+' · '+t('Failed'):t('Completed'))+(result?.done==null?'':' · '+result.done+' / '+ids.length)
   if(action==='export')return
   picked=[];confirmRows=[]
   if(action==='update'){
    if(tab==='winget'){
     // Refresh only the updated manager(s) in center mode so slow Windows Update / Drivers probes never linger.
     const before=new Map(rows.filter(r=>r.key&&known(r.installed)&&known(r.available)).map(r=>[r.key,r]))
     try{
      if(extended&&updatedManagers.length){
       await scanCenter(updatedManagers)
       wingetFilter='all';query=''
       if(source){
        const active=batches.find(b=>b.manager===source)
        if(!active||!active.rows.length){source='';manual=false}
       }
       checkedAt=Date.now()
      }else{
       await load('winget')
      }
      const after=new Map(rows.map(r=>[r.key,r]))
      results=results.map(result=>{
       const prev=before.get(result.key),next=after.get(result.key)
       return result.success&&result.state==='Updated'&&prev&&next&&prev.installed===next.installed&&prev.available===next.available
        ?{...result,stillOffered:true}:result
      })
      const unchanged=results.filter(r=>r.stillOffered)
      if(unchanged.length){
       repeated=new Set([...repeated,...unchanged.map(r=>offer(after.get(r.key)!))])
       if(result.historySaved!==false)note=t('Review')
      }
     }catch{refreshError=true}
     return
    }
    rows=[];data=undefined
    try{await load('history')}catch{refreshError=true}
    return
   }
   rows=[];data=undefined
   if(action==='move')await badge().catch(()=>{})
   try{await load(tab)}catch{refreshError=true}
  },action==='copy')
 }
 let pending='',pendingQuery='',pendingPreset='',focusNonce=$state(0),presetKey=$state(''),presetNonce=$state(0)
 function flushPending(){
   if(!pending)return
   const target=pending,q=pendingQuery,pr=pendingPreset
   pending='';pendingQuery='';pendingPreset=''
   const applyQuery=()=>{
    if(q){query=q;focusNonce++}
    if(pr){presetKey=pr;presetNonce++}
   }
   if(target===tab)applyQuery()
   else void open(target).then(applyQuery)
 }
 export function jump(key:string,value:string){
   pending=key==='item'||key==='preset'?'tweaks':value
   pendingQuery=key==='item'?value:''
   pendingPreset=key==='preset'?value:''
   if(!busy)flushPending()
 }
 onMount(()=>{void open(mode).then(flushPending)})
</script>
<div class="heading"><h1>{mode==='apps'?t('Apps'):labels[mode]}</h1>
 {#if tab==='pins'&&dueOnly}<button onclick={()=>dueOnly=false}>{t('Review reminder due')} · {t('Reset')}</button>{/if}
 {#if tabs.length}
  <div class="segmented hub-tabs">{#each tabs as key}
   <button disabled={!!busy} class={{active:key===tab||key==='winget'&&wing}} aria-pressed={key===tab||key==='winget'&&wing} onclick={()=>open(key)} aria-label={labels[key]}>{labels[key]}{#if key==='winget'&&tab==='winget'&&data?.state!=='missing'&&data?.state!=='error'} · {actionable.length}{/if}</button>
  {/each}</div>
 {/if}
 {#if tab==='winget'}
    <div class="wg-summary-actions">
     {#if dueCount}<span data-due><button disabled={!!busy} onclick={()=>{dueOnly=true;open('pins')}}>{t('{0} reminders due',dueCount)}</button></span>{/if}
     <button class="scope" disabled={!!busy} aria-pressed={extended} onclick={center}>{extended?t('WinGet only'):t('Scan all sources')}</button>
     <details {@attach attachMenu} class="more">
      <summary aria-label={t('Settings')}>•••</summary>
      <div class="menu">
       {#each ['pins','history'] as key}<button disabled={!!busy} onclick={()=>open(key)}>{labels[key]}</button>{/each}
       <label><input disabled={!!busy} type="checkbox" checked={unknown} onchange={()=>{unknown=!unknown;open(tab)}}/>{t('Include unknown versions')}</label>
       <button disabled={privacy||!data?.worker||!!busy} title={privacy?t('Privacy Mode'):undefined} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('export',[data!.worker])}}><FileOutput/>{t('Export software')}</button>
       {#if extended}<button disabled={privacy||!data?.worker||!!busy} title={privacy?t('Privacy Mode'):undefined} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('import',[data!.worker])}}><FileOutput/>{t('Import bundle')}</button>{/if}
       <button disabled={!!busy} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void copyDiagnostics()}}><FileOutput/>{t('Copy diagnostics')}</button>
      </div>
     </details>
     {#if !manual&&!selection.length&&safeVisible.length&&hasMajorVisible}<button type="button" disabled={!!busy} onclick={()=>act('update',safeVisible.map(x=>x.id))}><Download/>{t('Safe updates')} · {safeVisible.length}</button>{/if}
     {#if !manual&&!selection.length}<button type="button" class="primary active" disabled={!!busy||!unpinnedVisible.length} onclick={()=>act('update',unpinnedVisible.map(x=>x.id))}><Download/>{source||query.trim()||wingetFilter!=='all'?t('Update'):t('Update all')} · {unpinnedVisible.length}</button>{/if}
     <button type="button" class="wg-check" aria-label={t('Check again')} title={t('Check again')} disabled={!!busy} onclick={()=>open('winget')}><RefreshCw/></button>
    </div>
 {:else if tab!=='tweaks'}<button disabled={!!busy} title={t('Refresh')} aria-label={t('Refresh')} onclick={()=>open(tab)}><RefreshCw/></button>{/if}</div>
 {#if busy&&!current&&!(extended&&loading&&tab==='winget')}<article class="meter" aria-live="polite">{loading?(labels[tab]??t('Apps'))+' · '+t('Scanning…'):t('Working…')}<button onclick={()=>call('cancel')}>{t('Cancel')}</button><progress aria-label={t('Progress')}></progress></article>{#if loading}<div class="skeleton-list" aria-hidden="true">{#each [0,1,2] as _}<div class="skeleton skeleton-row"></div>{/each}</div>{/if}{/if}
<dialog {@attach confirmationKeys} bind:this={confirmation} aria-label={t('Update')}>
 <form method="dialog">
  <strong>{tab==='history'?t('Undo'):t('Update')} ({confirmRows.length})?</strong>
  {#if extended||tab==='history'}<p>{t('Managers contact registries and may run install scripts.')}</p>{/if}
  {#if confirmMajorCount||confirmAdminCount}
   <div class="plan-badges">
    {#if confirmMajorCount}<span class="pill-badge warn">{t('Major')} · {confirmMajorCount}</span>{/if}
    {#if confirmAdminCount}<span class="pill-badge">{t('May request UAC')} · {confirmAdminCount}</span>{/if}
   </div>
  {/if}
  {#if confirmRunning.length}
   <p class="wg-warn" role="alert">{t('Close running apps before updating')} {confirmRunning.map(x=>mask(x.name)).join(', ')}</p>
  {/if}
  {#if lowSystemSpace&&data?.systemFreeBytes!=null}
   <p class="wg-warn" role="alert">{t('Low free space on system drive ({0}). Free space before batch updates.',size(data.systemFreeBytes))}</p>
  {:else if data?.systemFreeBytes!=null&&data.systemFreeBytes>0}
   <p><small>{t('Free space')}: {size(data.systemFreeBytes)}</small></p>
  {/if}
  {#if confirmRows.some(x=>x.riskTag==='ml-sdk')}<p class="wg-warn" role="alert">{t('Heavy ML/SDK packages selected. A pre-update snapshot will be saved automatically.')}</p>{/if}
  {#if confirmRows.some(x=>x.kind==='driver')}<p class="wg-warn" role="alert">{t('Driver updates can affect system stability. Install only when you know this device needs it.')}</p>{/if}
  {#if confirmRows.some(x=>x.system&&x.requiresAdmin)}<p class="wg-warn">{t('Windows will ask for administrator approval. One UAC prompt will appear.')}</p>{/if}
  {#if queuePreview}
   <section data-queue-preview>
    <strong>{t('Execution plan')}</strong>
    <p>{t('Free space')} · {size(queuePreview.freeBytes)}</p>
    {#if queuePreview.commands?.length}<button type="button" onclick={()=>copyText(queuePreview?.commands.join('\n')??'')}>{t('Copy commands')}</button>{/if}
    {#if confirmRows.some(row=>row.running)}<p class="wg-warn">{t('Running now')}</p>{/if}
    <ol>{#each queuePreview.order as step}<li>{step.manager} · {step.name}</li>{/each}</ol>
    {#if queuePreview.snapshots.length}<p>{t('Snapshots')} · {queuePreview.snapshots.join(' · ')}</p>{/if}
   </section>
  {/if}
  {#each confirmRows as x}
   {const ch=$derived(classifyChange(x))}
   <p>{mask(x.name)} · {x.source} · {x.installed}{x.available?' → '+x.available:''}
    {#if ch==='major'||ch==='minor'||ch==='patch'} <span class={['pill-badge',{warn:ch==='major'}]}>{changeLabel(ch)}</span>{/if}
    {#if x.depRisk&&x.depRisk.level!=='none'} <span class="pill-badge warn">{t(x.depRisk.reason)}</span>{/if}
    {#if x.duplicateOf} <span class="pill-badge">{t('Duplicate of {0}',x.duplicateOf)}</span>{/if}
    {#if x.pinsUnknown}<span class="pill-badge">{t('Pinned')} · {t('Unknown')}</span>{:else if x.pinned} <span class="pill-badge">{x.ignoredVersion?t('Skipped {0}',x.ignoredVersion):t('Pinned')}</span>{/if}
   </p>
  {/each}
  <div class="confirm-actions"><button value="no">{t('Cancel')}</button><button class="active" value="yes">{tab==='history'?t('Undo'):t('Update')}</button></div>
 </form>
</dialog>
{#if tab==='winget'&&!privacy}<article class="env-card"><Environment bind:busy/></article>{/if}
{#if tab==='winget'}
   <details class="source-diag" data-package-config>
    <summary>{t('Source diagnostics')} · {t('Local package configuration')}</summary>
    <button class="row-btn" disabled={!!busy} onclick={loadConfigs}>{t('Check')}</button>
    {#each configs??[] as config (config.manager)}
     <div class="source-diag-card">
      <b>{config.manager}{#if config.manager==='WinGet'} · {config.installMode==='packaged'?'MSIX':config.installMode==='unpackaged'?t('Unpackaged'):t('Unavailable')}{/if}</b>
      {#if !config.detected}<small>{t('Unavailable')}</small>{/if}
      {#if config.detected&&config.sourcesAvailable&&config.sources.length}<small>{config.sources.join(' · ')}</small>{/if}
      {#if config.detected&&!config.sourcesAvailable}<small>{t('Unavailable sources')}</small>{/if}
      {#if config.cacheBytes>0}<small>{t('Cache')} · {size(config.cacheBytes)}</small>{/if}
      {#each config.settings as flag}<small>{flag}</small>{/each}
     </div>
    {/each}
   </details>
{/if}
{#if tab==='winget'&&extended}
 <div class="sources" aria-live="polite">
  {#if !loading&&source}<button type="button" data-refresh-source disabled={!!busy} onclick={()=>refreshSources([source])}><RefreshCw/>{t('Refresh source')}</button>{/if}
  {#if !loading&&failedSources.length}<button class="issue" data-retry-sources disabled={!!busy} onclick={retryFailedSources}><RefreshCw/>{t('Retry failed sources')} · {failedSources.length}</button>{/if}
  {#if loading}
   <button data-scan-progress onclick={()=>call('cancel')}>
    {planned.length?t('Checking {0}/{1}: {2}',planned.length-pendingSources.length,planned.length,pendingSources.slice(0,2).join(', ')||'…'):t('Checking…')} · {t('Cancel')}
   </button>
  {/if}
 </div>
 {#if manual}<p class="wg-warn">{t('No version comparison. The manager checks when you update.')}</p>{/if}
 {#if selectedReason}<p class="wg-warn" role="status">{reasonLabel(selectedReason)}</p>{/if}
 {#if data?.rebootRequired&&!manual}<p class="wg-warn" role="status">{t('Windows restart is pending. Save your work before installing more updates.')}</p>{/if}
 {#if !loading}
  <details class="source-diag" data-active-source-diag>
   <summary>{t('Source diagnostics')} · {batches.length}{#if data?.indexStale} · {t('Refresh indexes')}{/if}</summary>
   <div class="source-diag-bar">
    <button type="button" class="row-btn" data-refresh-indexes disabled={!!busy} onclick={refreshIndexes}><RefreshCw/>{t('Refresh indexes')}</button>
    <button type="button" class="row-btn" disabled={!!busy} onclick={runPipCheck}>{t('Check dependencies')}</button>
    <button type="button" class="row-btn" disabled={!!busy} onclick={copyDiagnostics}><FileOutput/>{t('Copy diagnostics')}</button>
   </div>
   {#if pipDiagNote}<p class="diag-meta" role="status">{pipDiagNote}</p>{/if}
   <div class="source-diag-list active-diag-list">
    {#each batches as b (b.manager)}
     <div class="source-diag-card">
      <div class="source-diag-head">
       <b>{b.manager}</b>
       <span class="pill-badge">{tierLabel(b.tier)}</span>
       <span>{b.rows.length}{#if b.elapsedMs!=null&&b.elapsedMs>0}{' · '+b.elapsedMs+' ms'}{/if}</span>
       {#if b.exitCode&&b.exitCode!==0}<span class="pill-badge warn">{t('Exit code')} {b.exitCode}</span>{/if}
       {#if b.timedOut}<span class="pill-badge warn">{t('TimedOut')}</span>{/if}
       {#if b.truncated}<span class="pill-badge warn">{t('Truncated')}</span>{/if}
       <button type="button" class="row-btn" disabled={!!busy} onclick={()=>refreshSources([b.manager])}>{t('Check')}</button>
      </div>
      {#if b.environments?.length}<small class="diag-meta">{t('Environment')}: {b.environments.join(', ')}</small>{/if}
      {#if !privacy&&b.maskedPath}<small class="diag-meta">{b.maskedPath}</small>{/if}
      {#if !privacy&&b.safeError}<small class="diag-meta diag-err">{b.safeError}</small>{/if}
     </div>
    {/each}
   </div>
   {#if !privacy}
    <div class="gh-tracker" data-github-tracker>
     <strong>{t('GitHub Releases')}</strong>
     <div class="gh-form">
      <input class="field" aria-label={t('owner/repo')} placeholder={t('owner/repo')} bind:value={ghRepoInput}/>
      <input class="field" aria-label={t('Optional tag (e.g. v1.0.0)')} placeholder={t('Optional tag (e.g. v1.0.0)')} bind:value={ghTagInput}/>
      <button type="button" class="row-btn" disabled={!!busy||!ghRepoInput.trim()} onclick={addTrackedRepo}>{t('Track')}</button>
     </div>
     {#if trackedRepos.length}
      <div class="gh-list">
       {#each trackedRepos as tr (tr.repo)}
        <div class="gh-row">
         <span><b>{tr.repo}</b>{#if tr.installedTag} · {tr.installedTag}{/if}{#if tr.latestTag} → {tr.latestTag}{/if}{#if tr.assetName} <span class="pill-badge">{tr.assetName}</span>{/if}{#if tr.hasChecksums} <span class="pill-badge">{'SHA-256'}</span>{/if}{#if tr.notes}<small class="diag-meta">{tr.notes}</small>{/if}</span>
         <div class="bar" style="padding:0;gap:4px">
          {#if tr.assetName}<button type="button" class="row-btn" disabled={!!busy} onclick={()=>downloadTrackedRepo(tr.repo)}><Download/>{t('Update')}</button>{/if}
          {#if ghReveals[tr.repo]}<button type="button" class="row-btn" disabled={!!busy} onclick={()=>revealDownload(tr.repo)}>{t('Show in Explorer')}</button>{/if}
          <button type="button" class="row-btn" disabled={!!busy} onclick={()=>removeTrackedRepo(tr.repo)}>{t('Remove')}</button>
         </div>
        </div>
       {/each}
      </div>
     {:else}
      <small class="diag-meta">{t('No tracked repositories. Add owner/repo to check releases opt-in.')}</small>
     {/if}
    </div>
   {/if}
  </details>
 {/if}
 {#if !loading&&missing.length}
  <details class="source-diag" data-source-diag>
   <summary>{t('Unavailable sources')} · {missing.length}</summary>
   <div class="source-diag-list">
    {#each missing as item (item.manager)}
     <div class="source-diag-row"><b>{item.manager}</b><span>{t(item.reason)}</span></div>
    {/each}
   </div>
  </details>
 {/if}
{/if}
<fieldset disabled={!!busy&&!current}>
 {#if results.length&&(tab==='history'||tab==='winget')}
  <article class="wg-results" data-update-results aria-live="polite">
   <strong>{failedResults.length?t('Update failed')+' · '+failedResults.length+' / '+results.length:results.some(r=>r.stillOffered)?t('Review')+' · '+results.filter(r=>r.stillOffered).length:t('Completed')+' · '+results.length+' / '+results.length}{#if snapshotSaved} · {t('Pre-update snapshot saved')}{/if}</strong>
   {#if pipCheckWarning}<p class="wg-warn" role="status">{t('Dependency check warning')}: {pipCheckWarning}</p>{/if}
   {#each results as result}
    <div class={['wg-res-row',{'wg-warn':result.stillOffered}]}>
     <p>{mask(result.name)}{known(result.fromVersion)&&known(result.toVersion)?' · '+result.fromVersion+' → '+result.toVersion:''} · {result.stillOffered?t('Still offered after refresh'):reasonLabel(result.reason,result.state)}</p>
     {#if reasonHint(result.reason)}<small class="res-hint">{reasonHint(result.reason)}</small>{/if}
     {#if !privacy&&(result.detail||result.code)}
      <details class="res-detail"><summary>{t('Details')}{result.code?' · '+hexCode(result.code):''}</summary>
       {#if result.detail}<pre>{result.detail}</pre>{/if}
      </details>
     {/if}
    </div>
   {/each}
   {#if failedResults.length&&tab==='winget'}<button type="button" class="primary active" onclick={retryFailed}><RefreshCw/>{t('Retry')} · {failedResults.length}</button>{/if}
  </article>
 {/if}
 {#if bundlePreview.length&&tab==='winget'}
  <article class="wg-results" data-bundle-preview aria-live="polite">
   <div class="bar" style="justify-content:space-between;padding:0">
    <strong>{t('Package bundle')} · {bundlePreview.length}</strong>
    <button type="button" onclick={()=>bundlePreview=[]}>{t('Close')}</button>
   </div>
   {#each bundlePreview as item (item.manager+'|'+item.source+'|'+item.id)}
    <div class="bundle-row">
     <div><b>{mask(item.name)}</b> <small>{item.manager} · {mask(item.id)}</small></div>
     <button type="button" class="row-btn" disabled={!!busy} onclick={()=>copyText(item.command)}><FileOutput/>{t('Copy command')}</button>
    </div>
   {/each}
  </article>
 {/if}
 {#if tab==='tweaks'}<Tweaks {privacy} {focusNonce} {presetKey} {presetNonce} bind:busy bind:query/>{:else}
 {#if wing&&tab!=='winget'}
  <div class="bar">
   <strong>{labels[tab]}</strong>
   {#if tab==='history'}<button onclick={retry}>{t('Retry failed')}</button>{/if}
  </div>
 {/if}
 {#if tab==='winget'}
  <article class="wg-summary" data-winget-summary data-state={data?.state??''}>
   <h2 class="wg-count">{t('Available updates: {0}', actionable.length.toLocaleString(document.documentElement.lang))}</h2>
   {#if data?.state!=='missing'&&data?.state!=='error'}
    <div class="wg-controls" inert={!!busy}>
     {#if !manual&&!selection.length}<button disabled={!visible.length||wingetFilter!=='pinned'&&!unpinnedVisible.length} onclick={()=>picked=(wingetFilter==='pinned'?visible.filter(eligible):unpinnedVisible).map(x=>x.id)}>{t('Select all')}</button>{/if}
     {#if !manual&&unpinnedVisible.length}
      <button type="button" disabled={!safeVisible.length} onclick={()=>selectPolicy('safe')}>{t('Patch + minor')}</button>
      <button type="button" onclick={()=>selectPolicy('security')}>{t('Security & runtimes')}</button>
     {/if}
     <input class="field" data-search aria-label={t('Search')} type={privacy?'password':'search'} placeholder={t('Search')} bind:value={query} oninput={()=>picked=[]}/>
     {#if extended}
      <select class="manager-filter" aria-label={t('Source')} value={source||(manual?'manual':'')} onchange={e=>{
       const key=e.currentTarget.value
       source=key==='manual'?'':key
       manual=key==='manual'||!!batches.find(b=>b.manager===key)?.rows.some(isManual)
       picked=[];wingetFilter='all'
      }}>
       <option value="">{t('Source')} · {t('All')}</option>
       {#if tools.length}<option value="manual">{t('On demand')} · {tools.length}</option>{/if}
       {#each batches as b (b.manager)}
        <option value={b.manager}>{b.manager} · {b.rows.length}{b.state?' · '+t(b.state):''}</option>
       {/each}
      </select>
     {/if}
     {#if !manual}
      <select class="update-filter" aria-label={t('Filter')} bind:value={wingetFilter} onchange={()=>picked=[]}>
       {#each [['all','All'],['safe','Patch + minor'],['major','Major'],['calver','CalVer'],['post','Post-release'],['system','System'],['driver','Drivers'],['review','Needs review'],['pinned','Pinned'],['unpinned','Not pinned'],['running','Running now'],['dup','Duplicates']] as [value,label]}
        <option {value}>{value==='all'?t('Filter')+' · ':''}{t(label)}</option>
       {/each}
      </select>
     {/if}
     {#if !manual&&hasAnyMlSdk}
      <button type="button" class={{active:excludeMlSdk}} aria-pressed={excludeMlSdk} onclick={()=>{excludeMlSdk=!excludeMlSdk;picked=[]}}>{t('Exclude ML/SDK')}</button>
     {/if}
     {#if checkedAt&&(showingCached||!loading)}<small class="checked-age">{#if showingCached}{t('Cached')} · {/if}{ageLabel(checkedAt)}</small>{/if}
    </div>
    {#if data?.partial}<p class="wg-warn" role="status">{t('Partial list: some rows could not be read.')}</p>{/if}
   {/if}
  </article>
 {/if}
 {#if tab==='storage'}
  {#if data?.storage}
   <article class="reserve" data-storage>
    {#each data.storage as x}
     <div class="entry"><div class="text"><b>{t(x.label)} {x.drive}</b><p>{t(x.hint)}</p></div>
      <span>{x.bytes==null?'':size(x.bytes)+' · '}{t(x.status)}</span>
     </div>
    {/each}
   </article>
  {/if}
  {#if data?.health}
   <article class="reserve" data-system-health>
    <div class="bar" style="justify-content:space-between;padding:0">
     <strong>{t('System health')}</strong>
     <span class={['pill-badge',{warn:data.health.reboot.anyPending}]}>{data.health.reboot.anyPending?t('Pending reboot'):t('No reboot pending')}</span>
    </div>
    <div class="entry">
     <b>{t('Secure Boot')}</b><span>{t(data.health.secureBoot)}</span>
    </div>
    <div class="entry"><b>{t('Power plan')}</b><span>{t(data.health.powerPlan)}</span></div>
    {#if data.health.powerBattery}
     <div class="entry" data-power-battery>
      <div class="text">
       <b>{t('Battery & power')}</b>
       <p>
        {t('Fast Startup')}: {data.health.powerBattery.fastStartup==null?t('Unavailable'):t(data.health.powerBattery.fastStartup?'Enabled':'Disabled')}
        {#if data.health.powerBattery.hiberfilBytes!=null}{' · hiberfil.sys '+size(data.health.powerBattery.hiberfilBytes)}{/if}
        {#if data.health.powerBattery.pagefileBytes!=null}{' · pagefile.sys '+size(data.health.powerBattery.pagefileBytes)}{/if}
       </p>
      </div>
      <span>{t(data.health.powerBattery.batteryStatus)}{#if data.health.powerBattery.wearPercent!=null}{' · '+data.health.powerBattery.wearPercent+'%'}{/if}</span>
     </div>
    {/if}
    <div class="entry">
     <div class="text"><b>{t('Defender signatures')}</b>{#if data.health.defender.signatureVersion}<p>{data.health.defender.signatureVersion}</p>{/if}</div>
     <span>{t(data.health.defender.status)}{#if data.health.defender.ageDays!=null}{' · '+data.health.defender.ageDays+t(' days')}{/if}</span>
    </div>
    <div class="bar" style="padding:0;flex-wrap:wrap;gap:6px">
     <button data-platform disabled={!!busy} onclick={checkPlatform}>{t('Check')} · {t('TPM')} / {t('BitLocker')} / {t('Drivers')} / {t('System events')}</button>
     <button data-path-audit disabled={!!busy} onclick={checkPathAudit}>{t('PATH audit')}</button>
     <button data-health-snap disabled={!!busy} onclick={saveHealthSnapshot}>{t('Save snapshot')}</button>
     <button data-dead-assoc disabled={!!busy} onclick={checkDeadAssociations}>{t('Dead file associations')}</button>
     <button data-savings-btn disabled={!!busy} onclick={loadSavings}>{t('Freed via Cleanup Studio')}</button>
     <button data-network-diag disabled={!!busy} onclick={checkNetworkDiag}>{t('Network & hosts')}</button>
    </div>
    {#if netDiag}
     <div role="status" data-network-results>
      <div class="entry"><b>{t('Network & hosts')}</b><span>{netDiag.hosts.activeEntries} · {t('Proxy override')}: {netDiag.proxy.envProxySet||netDiag.proxy.winInetEnabled?t('Enabled'):t('Disabled')}</span></div>
     </div>
    {/if}
    {#if savings}
     <div role="status" data-savings-summary>
      <div class="entry"><b>{t('Freed via Cleanup Studio')}</b><span>{t('30 days')}: {size(savings.last30DaysBytes)} ({savings.last30DaysActions}) · {size(savings.totalBytes)} ({savings.totalActions})</span></div>
     </div>
    {/if}
    {#if deadAssocs!==null&&!privacy}
     <div data-dead-assoc-results>
      <div class="entry"><b>{t('Dead file associations')}</b><span>{deadAssocs.length}</span></div>
      {#each deadAssocs as da (da.id)}
       <label class="association-row">
        <input type="checkbox" value={da.id} bind:group={associationIds} disabled={!da.eligible||!!busy||associationIds.length>=16&&!associationIds.includes(da.id)}/>
        <span><b>{da.name} · {da.eligible?t('High confidence'):t('Manual review')}</b>
         <small>{da.subKey}</small><small>{da.command||da.targetPath}</small></span>
       </label>
      {/each}
      <button data-association-remove disabled={!!busy||!associationIds.length} onclick={removeAssociations}>{t('Remove with .reg backup')} · {associationIds.length}</button>
      {#if associationRemoval}
       <p role="status">{t('Removed')}: {associationRemoval.removed} · {t('Skipped')}: {associationRemoval.skipped}</p>
       {#if associationRemoval.removed>0}<button disabled={!!busy} onclick={onUndo}>{t('Undo Center')}</button>{/if}
      {/if}
     </div>
    {/if}
    {#if pathAudit}
     <div role="status" data-path-audit-results>
      <div class="entry">
       <b>{t('PATH audit')}</b>
       <span>{pathAudit.totalEntries} · {t('Duplicates')} {pathAudit.duplicateCount} · {t('Missing')} {pathAudit.missingCount} · {t('Shadowed binaries')} {pathAudit.shadowedCount}</span>
      </div>
      {#each pathAudit.shadows as sh}
       <div class="entry"><b>{sh.binary}</b><span>{mask(sh.winner)}</span></div>
      {/each}
     </div>
    {/if}
    {#if healthSnaps.length}
     <div role="status" data-health-snapshots>
      <div class="entry">
       <b>{t('Health snapshots')}</b>
       <span>{healthSnaps.length}{#if healthDiff}{' · '+(healthDiff.freeBytesDelta>=0?'+':'-')+size(Math.abs(healthDiff.freeBytesDelta))}{/if}</span>
      </div>
     </div>
    {/if}
    {#if platform}
     <div role="status" data-platform-results>
      <div class="entry"><b>{t('TPM')}</b><span>{t(platform.tpm)}</span></div>
      <div class="entry"><b>{t('BitLocker')}</b><span>{t(platform.bitLocker)}</span></div>
      <div class="entry"><b>{t('System events')} · {t('30 days')}</b>
       {#if platform.events}
        <span>{t('Unexpected shutdowns')} {platform.events.shutdowns} · {t('BSOD')} {platform.events.bugchecks} · {t('Critical')} {platform.events.critical}</span>
       {:else}<span>{t(platform.eventsStatus)}</span>{/if}
      </div>
      <details>
       <summary>{t('Drivers')} · {platform.driversStatus==='Available'?platform.drivers.length:t(platform.driversStatus)}</summary>
       {#each platform.drivers as d}
        <div class="entry"><b>{d.kind}</b><span>{mask(d.publisher)} · {d.date}</span></div>
       {/each}
      </details>
     </div>
    {/if}
    {#each data.health.drives as dr}
     <div class="entry">
      <div class="text"><b>{dr.device+' · '+dr.mediaType}</b>{#if dr.note}<p>{dr.note}</p>{/if}</div>
      <span>{t(dr.status)}{#if dr.wearPercent!=null}{' · '+dr.wearPercent+'%'}{/if}</span>
     </div>
    {/each}
    {#each data.health.stores as st}
     <div class="entry">
      <div class="text"><b>{st.name}</b><p>{st.guidance}</p></div>
      <span>{st.bytes!=null?size(st.bytes)+' · ':''}{t(st.status)}</span>
     </div>
    {/each}
   </article>
  {/if}
  {#if data?.browsers?.length}
   <details class="reserve" data-browser-profiles>
    <summary>{t('Browser profiles')} · {data.browsers.length}</summary>
    <p>{t('Protected data (never touched)')}</p>
    {#each data.browsers as bp}
     <div class="entry">
      <div class="text">
       <b>{bp.browser+' · '+bp.profile}</b>
       {#if bp.running} <span class="pill-badge warn">{t('Running now')}</span>{/if}
       {#if bp.protectedData?.length}<p>{bp.protectedData.join(' · ')}</p>{/if}
      </div>
      <span>{size(bp.bytes)}</span>
     </div>
    {/each}
   </details>
  {/if}
  {#if data?.readiness}
   <details class="reserve" data-readiness>
    <summary>{t('Gaming readiness')}</summary>
    <p>{t('Configuration note')}</p>
    {#each data.readiness as x}
     <div class="entry"><b>{t(x.label)}</b><span>{x.count??t(x.status)}</span>
      <button aria-label={t(x.label)+' · '+t('Settings')} onclick={()=>run(async()=>{await call('readiness.open',{key:x.key})})}><ExternalLink/></button>
     </div>
    {/each}
    <p>{t('Security note')}</p>
   </details>
  {/if}
 {:else if tab!=='winget'}
  <div class="bar searchbar">
   <input class="field" data-search aria-label={t("Search")} type={privacy?'password':'search'} placeholder={t('Search')} bind:value={query} oninput={()=>picked=[]}/>{#if tab!=='history'}<b>{visible.length.toLocaleString(document.documentElement.lang)}</b>{/if}
   {#if tab==='apps'}
    <select aria-label={t('Filter')} bind:value={appScope}>
     <option value="all">{t('All')}</option>
     <option value="64">{t('64-bit')}</option>
     <option value="32">{t('32-bit')}</option>
     <option value="user">{t('User')}</option>
     <option value="large">≥ 100 {t('MB')}</option>
    </select>
    <select aria-label={t("Sort by")} bind:value={order}><option value="name">{t('Name')}</option><option value="date">{t('Date')}</option><option value="size">{t('Size')}</option></select>
    {#if appsTotalBytes>0}<small class="checked-age">{size(appsTotalBytes)}</small>{/if}
    {#if visible.length&&!privacy}<button type="button" class="row-btn" disabled={!!busy} onclick={()=>act('export',visible.map(x=>x.id))}><FileOutput/>{t('Export list')}</button>{/if}
    {:else if tab==='appx'}
     <select aria-label={t('Filter')} bind:value={filter} onchange={()=>picked=[]}>
      {#each ['all','safe','caution'] as risk}
       <option value={risk}>{labels[risk]} · {matched.filter(x=>risk==='all'?(showSystem||x.risk!=='protected'):x.risk===risk).length}</option>
      {/each}
     </select>
    {:else if tab==='startup'}
    <div class="segmented" data-startup-filters role="group" aria-label={t('Filter')}>
     {#each ['all','on','off','tasks','ext','shell','unsigned','broken','critical'] as k}
      <button class={{ active: filter===k }} aria-pressed={filter===k} onclick={()=>filter=k}>{k==='critical'?t('Critical'):k==='unsigned'?t('Unsigned'):k==='tasks'?t('Scheduled tasks'):k==='ext'?t('Browser extensions'):k==='shell'?t('Shell extensions'):labels[k]} · {matched.filter(x=>startupMatch(x,k)).length}</button>
     {/each}
    </div>
    <label class="hide-ms"><input class="switch" type="checkbox" role="switch" aria-checked={hideMicrosoft} bind:checked={hideMicrosoft}/>{t('Hide Microsoft')}</label>
    <label class="hide-ms"><input class="switch" type="checkbox" role="switch" aria-checked={groupByPublisher} bind:checked={groupByPublisher}/>{t('Group by publisher')}</label>
   {/if}
  </div>
  {#if tab==='appx'}
   <label><input class="switch" type="checkbox" role="switch" aria-checked={showSystem} bind:checked={showSystem} onchange={()=>{filter='all';picked=[]}}/>{t('Show Windows system packages')} ({protectedCount})</label>
   <p>{t('Only safe packages can be removed. Reinstall via Store or WinGet.')}</p>{/if}
 {/if}
 {#if tab==='startup'}<BootHistory bind:busy initial={startupFromDashboard} {privacy}/>{/if}
 {#if (tab==='startup'||tab==='left')&&!privacy}
  <details data-shell-new>
   <summary>{'ShellNew / SendTo'}</summary>
   <button disabled={!!busy} onclick={()=>run(async()=>{shellNew=await call<ShellNewRow[]>('hub.shellNew');sendTo=await call<SendToRow[]>('hub.sendTo')})}>{t('Check')}</button>
   {#if shellNew}<p role="status">{shellNew.length}</p>
    {#each shellNew as row}<p>{row.extension} · {row.kind}{#if row.reason} · {t(row.reason)}{/if}{#if row.signature} · {t(row.signature)} {row.publisher??''}{/if}
     {#if row.canDisable}<button disabled={!!busy} onclick={()=>run(async()=>{
      if(await call<boolean>('hub.shellNew.disable',{extension:row.extension})){
       shellNewUndo=true;shellNew=await call<ShellNewRow[]>('hub.shellNew')
      }
     })}>{t('Disable')}</button>{/if}</p>{/each}
    {#if shellNewUndo}<button onclick={onUndo}>{t('Undo Center')}</button>{/if}
   {/if}
   {#each sendTo??[] as row}<p>{row.name} · {t(row.signature)} {row.publisher??''}</p>{/each}
  </details>
 {/if}
 {#if tab==='startup'}<p>{t('Digital signatures are checked offline (no network). Scheduled tasks and RunOnce entries are read-only.')}</p>{/if}
 {#if note}<article role="status">{note}</article>{/if}
 {#if refreshError}<p role="alert">{t('Operation unavailable. Check access and scan again.')}</p>{/if}
 {#if details}<article><button onclick={()=>details=''}>{t('Close')}</button><pre>{mask(details)}</pre></article>{/if}
 {#if leftoverPreview&&tab==='apps'}
  <article class="wg-results" aria-live="polite">
   <div class="bar" style="justify-content:space-between;padding:0">
    <strong>{t('Preview leftovers')} · {mask(leftoverPreview.appName)}{#if leftoverPreview.count>0} · {leftoverPreview.count} · {size(leftoverPreview.totalBytes)}{/if}</strong>
    <button type="button" onclick={()=>leftoverPreview=null}>{t('Close')}</button>
   </div>
   {#if leftoverPreview.entries.length}
    {#each leftoverPreview.entries as item}
     <div class="bundle-row">
      <small>{mask(item.path)} {item.confidence?' · '+t('Confidence')+' '+t(item.confidence):''}</small>
      <span>{item.files} · {size(item.bytes)}</span>
     </div>
    {/each}
   {:else}
    <p>{t('No leftovers found for this app.')}</p>
   {/if}
  </article>
 {/if}
 {#if tab==='winget'}
  {#if data?.state==='missing'}
   <article class="empty-card" data-winget-state="missing">
    <Illustration kind="search"/>
    <h2>{t('WinGet is not installed')}</h2>
    <p role="status">{t('Install or repair App Installer (winget) and check again.')}</p>
    <button type="button" class="primary active" onclick={()=>open('winget')}><RefreshCw/>{t('Check again')}</button>
   </article>
  {:else if data?.state==='error'}
   <article class="empty-card" data-winget-state="error" role="alert">
    <Illustration kind="search"/>
    <h2>{t('WinGet check failed')}</h2>
    <p>{t('Check App Installer and available sources, then try again.')}</p>
    {#if !privacy&&data.detail}<p class="wg-diagnostic">{data.detail}</p>{/if}
    <button type="button" class="primary active" onclick={()=>open('winget')}><RefreshCw/>{t('Retry')}</button>
   </article>
  {:else if visible.length}
   {#snippet packageCard(x:Row)}
    {const ch=$derived(classifyChange(x))}
    <div class={{'wg-card':true,pinned:!!x.pinned,dup:!!x.duplicateOf}}>
     {#if !manual&&!x.system}<input type="checkbox" disabled={!!busy||!eligible(x)||!!x.cached} aria-label={t('Select')} value={x.id} bind:group={picked}/>{/if}
     <span class="app-avatar" style:--tone={x.kind==='driver'?'var(--c-amber)':x.kind==='windows'?'var(--c-sky)':x.kind==='defender'?'var(--c-emerald)':x.kind==='wsl'?'var(--c-cyan)':'var(--c-violet)'} aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
     <div class="wg-main">
      <div class="wg-title">
       <b>{mask(x.name)}</b>
       {#if x.system}<span class="pill-badge" style:--tone={x.kind==='driver'?'var(--c-amber)':x.kind==='windows'?'var(--c-sky)':'var(--c-violet)'}>{systemKindLabel(x.kind??'')}</span>{:else if ch==='major'}<span class="pill-badge warn">{t('Major')}</span>{:else if ch==='minor'||ch==='patch'||ch==='calver'||ch==='post'}<span class="pill-badge">{changeLabel(ch)}</span>{/if}
       {#if x.env}<span class="pill-badge">{x.env}</span>{/if}
       {#if x.riskTag==='ml-sdk'}<span class="pill-badge warn" title={t('Heavy ML/SDK packages selected. A pre-update snapshot will be saved automatically.')}>{t('ML/SDK')}</span>{/if}
       {#if x.depRisk}<button type="button" class="pill-badge warn" data-dep-risk title={x.depRisk.reason+' ('+x.depRisk.suggestedCheck+')'} onclick={runPipCheck}>{t('Dependency caution')}</button>{/if}
       {#if x.system&&x.severity}<span class="pill-badge warn">{t(x.severity)}</span>{/if}
       {#if x.rebootRequired}<span class="pill-badge warn">{t('May restart')}</span>{/if}
       {#if x.duplicateOf}<span class="pill-badge">{t('Duplicate of {0}',x.duplicateOf)}</span>{/if}
       {#if repeats(x)}<span class="pill-badge warn">{t('Still offered after refresh')}</span>{/if}
       {#if x.running}<span class="pill-badge warn">{t('Running now')}</span>{/if}
       {#if x.mayNeedAdmin}<span class="pill-badge">UAC</span>{/if}
       {#if x.readOnly}<span class="pill-badge">{t('Read only')}</span>{/if}
       {#if x.reviewDue}<span class="pill-badge">{t('Review reminder due')}</span>{/if}
       {#if x.pinsUnknown}<span class="pill-badge">{t('Pinned')} · {t('Unknown')}</span>{:else if x.ignoredVersion}<span class="pill-badge">{t('Skipped {0}',x.ignoredVersion)}</span>{:else if x.pinned}<span class="pill-badge">{t('Pinned')}</span>{/if}
      </div>
      {#if x.system}
       <p class="wg-meta">{mask([x.kb||x.idText,x.source].filter(known).join(' · '))}</p>
       {#if systemDetail(x)}<p class="wg-meta sys-detail" title={privacy?undefined:systemDetail(x)}>{mask(systemDetail(x))}</p>{/if}
      {:else}
       <p class="wg-meta">{mask([x.idText===x.name?undefined:x.idText??x.key,x.source].filter(known).join(' · '))}</p>
      {/if}
     </div>
     <p class="wg-version">{#if x.system}{#if known(x.installed)}<span class="old">{x.installed}</span>{:else if x.canInstall}<span class="new">{t('Available')}</span>{/if}{#if x.sizeBytes&&x.sizeBytes>0}<small>{size(x.sizeBytes)}</small>{/if}{:else if manual}{x.installed}{:else if known(x.installed)&&known(x.available)}<span class="old">{x.installed}</span><span aria-hidden="true">→</span><span class="new">{x.available}</span>{:else}{known(x.installed)?x.installed:t('Unknown')} · {known(x.available)?x.available:t('Unknown')}{/if}</p>
     <div class="wg-actions">
      {#if current&&(current.key?current.key===x.key:current.name===x.name)}
       <div class="inline-progress" role="status">
        <span class="prog-line">{#if paused}<small>{t('Paused')}</small>{:else}<b>{updateStageLabel(current.stage)}</b>{/if}{' · '}{current.step}/{current.total}{#if current.percent!=null}{' · '+current.percent+'%'}{/if}{#if queueElapsed>0}{' · '+fmtElapsed(queueElapsed)}{/if}</span>
        {#if current.percent!=null}<progress aria-label={t('Progress')} max="100" value={current.percent}></progress>{:else}<progress aria-label={t('Progress')}></progress>{/if}
        {#if queueElapsed>=45&&!paused}<small class="prog-hint">{t('Waiting for installer or UAC prompt…')}</small>{/if}
        {#if !privacy&&current.detail}<details class="prog-log"><summary>{t('Live output')}</summary><code>{current.detail}</code></details>{/if}
       </div>
       {#if current.total>1&&busy==='hub'}<button type="button" onclick={togglePause}>{paused?t('Resume'):t('Pause')}</button>{/if}
       <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
      {:else if x.system||inventoryOnly(x)}
       {#if !privacy&&['Go','Poetry','vcpkg'].includes(x.manager??'')}
        <button disabled={!!busy||!!x.pinned||!!x.cached} onclick={()=>managedTool(x)}>{t('Update')} · {x.manager==='Poetry'?'Poetry':x.manager}</button>
       {:else if x.system&&x.canInstall}
        <button type="button" disabled={!!busy} class="primary active wg-update" onclick={()=>act('update',[x.id],true)}><Download/>{x.kind==='windows'||x.kind==='driver'?t('Install'):t('Update')}</button>
       {:else}
        <span class="wg-readonly">{t('Read only')}</span>
       {/if}
      {:else}
       <details {@attach attachMenu} class="more">
        <summary aria-label={t('Details')+' · '+mask(x.name)}>•••</summary>
        <div class="menu">
         {#if !x.manager||x.manager==='WinGet'}
          <button disabled={!!busy||!!x.cached} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('show',[x.id])}}><Info/>{t('Details')}</button>
         {/if}
         {#if x.localPin}
          <button disabled={!!busy||!!x.cached} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('unpin',[x.id])}}><PinOff/>{t('Unpin')}</button>
         {:else}
          {#if !x.pinned&&!x.cached}
           <div data-update-policy class="policy-fields">
           {#if !privacy}<label>{t('Optional reason')} <input maxlength="120"/></label>{/if}
           <label>{t('Review reminder')} <select><option value={0}>{t('Off')}</option>{#each [14,30,90] as days}<option value={days}>{days} {t('days')}</option>{/each}</select></label>
           </div>
          {/if}
          <button disabled={!!busy||!!x.pinned||!!x.cached} onclick={e=>setUpdatePolicy(e,'pin',x.id)}>{x.pinned?t('Pinned'):t('Pin')}</button>
          {#if !manual&&known(x.available)}
           <button disabled={!!busy||!!x.pinned||!!x.cached} onclick={e=>setUpdatePolicy(e,'skip',x.id)}>{t('Skip version')}</button>
          {/if}
         {/if}
         <button disabled={!!busy||!!x.cached||!!(x.pinned&&!x.localPin&&x.manager&&x.manager!=='WinGet')} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('copy',[x.id])}}><FileOutput/>{t('Copy command')}</button>
        </div>
       </details>
       <button type="button" disabled={!!busy||!!x.cached||!!(x.pinned&&!x.localPin&&x.manager&&x.manager!=='WinGet')} class="primary active wg-update" onclick={()=>act('update',[x.id],true)}><Download/>{t('Update')}</button>
      {/if}
     </div>
    </div>
   {/snippet}
   {#if groupedEcosystems.top.length}
    <div class="wg-list">
     {#if groupedEcosystems.top.length>120}
      <VirtualList items={groupedEcosystems.top} itemHeight={76} height={540}>
       {#snippet row(item)}{@render packageCard(item)}{/snippet}
      </VirtualList>
     {:else}
      {#each groupedEcosystems.top as x (x.id)}
       {@render packageCard(x)}
      {/each}
     {/if}
    </div>
   {/if}
   {#each groupedEcosystems.groups as grp (grp.manager)}
    {const grpBulk=$derived(grp.rows.filter(bulkCandidate))}
    <details class="eco-group" data-eco-group={grp.manager} open>
     <summary>
      <span><b>{grp.manager}</b> · {grp.rows.length}</span>
      <span class="eco-actions">
       {#if grp.hasMlSdk}
        <button type="button" class="row-btn" onclick={e=>{e.preventDefault();excludeMlSdk=!excludeMlSdk;picked=[]}}>{t('Exclude ML/SDK')}</button>
       {/if}
       {#if grpBulk.length}
        <button type="button" class="row-btn" disabled={!!busy} onclick={e=>{e.preventDefault();void act('update',grpBulk.map(r=>r.id))}}><Download/>{t('Update group')} · {grpBulk.length}</button>
       {/if}
      </span>
     </summary>
     <div class="wg-list">
      {#if grp.rows.length>120}
       <VirtualList items={grp.rows} itemHeight={76} height={540}>
        {#snippet row(item)}{@render packageCard(item)}{/snippet}
       </VirtualList>
      {:else}
       {#each grp.rows as x (x.id)}
        {@render packageCard(x)}
       {/each}
      {/if}
     </div>
    </details>
   {/each}
   {#if readOnlySystemRows.length}
    <details class="sys-readonly-group">
     <summary>{t('System components (read only)')} · {readOnlySystemRows.length}</summary>
     <div class="wg-list">
      {#each readOnlySystemRows as x (x.id)}
       <div class="wg-card">
        <span class="app-avatar" style:--tone="var(--c-violet)" aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
        <div class="wg-main">
         <div class="wg-title">
          <b>{mask(x.name)}</b>
          <span class="pill-badge" style:--tone="var(--c-violet)">{systemKindLabel(x.kind??'')}</span>
          <span class="pill-badge">{t('Read only')}</span>
         </div>
         <p class="wg-meta">{mask([x.kb||x.idText,x.source].filter(known).join(' · '))}</p>
         {#if systemDetail(x)}<p class="wg-meta sys-detail" title={privacy?undefined:systemDetail(x)}>{mask(systemDetail(x))}</p>{/if}
        </div>
        <p class="wg-version">{#if known(x.installed)}<span class="old">{x.installed}</span>{/if}</p>
        <div class="wg-actions"><span class="wg-readonly">{t('Read only')}</span></div>
       </div>
      {/each}
     </div>
    </details>
   {/if}
  {:else if extended&&!busy&&sourceBatch&&!sourceBatch.rows.length}
   <p role="status">{sourceBatch.manager} · {sourceBatch.state?t(sourceBatch.state):t('No updates were found. Check again later or include unknown versions.')}</p>
  {:else if rows.length>0&&!busy&&(actionable.length||source||manual||query)}
   <article class="empty-card"><Illustration kind="search"/><p role="status">{t('No matches')}</p>
    <button type="button" onclick={()=>{picked=[];source='';manual=false;query='';wingetFilter='all'}}>{t('Reset')}</button></article>
  {:else if extended&&!busy&&(!batches.length||batches.some(b=>b.state)||source||manual)}
   <p role="status">{!batches.length?t('Unavailable'):batches.some(b=>b.state)?t('Partial list: some rows could not be read.'):t('No matches')}</p>
  {:else if data?.state==='current'&&!busy}
   <article class="empty-card" data-winget-state="current">
    <Illustration kind="vault"/>
    <h2>{t('All apps are up to date')}</h2>
    <p role="status">{t('No updates were found. Check again later or include unknown versions.')}</p>
    <button type="button" class="primary active" onclick={()=>open('winget')}><RefreshCw/>{t('Check again')}</button>
   </article>
  {/if}
 {:else if visible.length}<article>
 {#if visible.length>hubPageSize}
  <div class="bar">
   <button type="button" disabled={!hubOffset} onclick={()=>hubOffset=Math.max(0,hubOffset-hubPageSize)}>{t('Previous page')}</button>
   <span role="status">{hubOffset+1}–{Math.min(hubOffset+hubPageSize,visible.length)} / {visible.length}</span>
   <button type="button" disabled={hubOffset+hubPageSize>=visible.length} onclick={()=>hubOffset+=hubPageSize}>{t('Next page')}</button>
  </div>
 {/if}
 {#each visible.slice(hubOffset,hubOffset+hubPageSize) as x,i (x.id)}
  {#if tab==='startup'&&startupGroupKey(x)!==(i>0?startupGroupKey(visible[hubOffset+i-1]):'')}
   <h3>{mask(startupGroupKey(x))}</h3>
  {/if}
  <div class="entry">
   {#if eligible(x)}
    {#if !manual}<input type="checkbox" disabled={!!busy||!eligible(x)} aria-label={t('Select')} value={x.id} bind:group={picked}/>{/if}
   {/if}
   {#if tab!=='storage'}
    <span class="app-avatar" style:--tone={avatarTone(x.name)} aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
   {/if}
    <div class="text"><b>{tab==='storage'?x.name:mask(tab==='startup'&&x.name.includes('\\')?(x.publisher?.trim()||t('Startup')):x.name)}</b>
     {#if tab==='apps'&&x.wingetHint&&!privacy}<span class="pill-badge" title={t('WinGet hint')}>{'WinGet: '+x.wingetHint.id+' · '+t('Confidence')+' '+t(x.wingetHint.confidence)}</span>{/if}
     {#if tab==='startup'&&(x.impact||(x.permTags?.length??0)>0)}
      <div class="startup-meta-pills">
       {#if x.impact}<span class="pill-badge" style:--tone={x.impact==='high'?'var(--c-coral)':x.impact==='medium'?'var(--c-amber)':'var(--c-emerald)'} title={t('Estimated startup impact (heuristic based on type and binary size).')}>{impactLabel(x.impact)}</span>{/if}
       {#if x.permTags?.length}
        {#each x.permTags as tag}
         <span class="pill-badge" style:--tone={tag==='all-sites'||tag==='native'?'var(--c-coral)':tag==='low'?'var(--c-emerald)':'var(--c-amber)'}>{permLabel(tag)}</span>
        {/each}
       {/if}
      </div>
     {/if}
     {#if tab==='startup'&&x.info&&!privacy}
      <details class="startup-detail">
       <summary>{x.publisher||x.info.split(' · ')[0]} · {t('Details')}</summary>
       <p>{x.name.includes('\\')?x.name+' · ':''}{x.info}</p>
      </details>
     {:else if x.info}<p title={mask(x.info)}>{mask(x.info)}</p>{/if}
    {#if x.reason}<p>{t(x.reason)}</p>{:else if x.refresh}<p>{t(x.refresh)}</p>{/if}
    {#if x.date}<p>{x.date}</p>{/if}
    {#if x.confidence}<small>{#if tab==='left'&&x.kind}<span class="pill-badge" style:--tone={x.kind==='folder'?'var(--c-sky)':'var(--c-amber)'}>{x.kind==='shortcut'?t('Dead shortcut'):x.kind==='apppath'?t('App Paths'):x.kind==='run'?t('Startup Run'):t('Folder')}</span> · {/if}{t('Confidence')} · {t(x.confidence)}</small>{/if}
    {#if x.files!=null}<p>{t('Items')} · {x.files} {x.days!=null?' · '+x.days+t(' days'):''}</p>{/if}
   </div>
   {#if x.bytes!=null}<span>{x.bytes<0||(tab==='apps'&&!x.bytes)?'—':size(x.bytes)}{#if tab==='apps'&&x.footprintDetail}<small class="fp-sub"> ({size(x.footprintDetail.installBytes)} + {size(x.footprintDetail.appDataBytes)}{x.footprintDetail.truncated?'+':''})</small>{/if}</span>{/if}
   {#if tab==='apps'}
    <button class="row-btn" disabled={!!busy} onclick={()=>act('footprint',[x.id])} title={t('Measure disk footprint')}>{t('Measure size')}</button>
    <button class="row-btn" disabled={!!busy} onclick={()=>act('preview',[x.id])} title={t('Preview leftovers')}><Info/>{t('Preview leftovers')}</button>
    {#if x.blocked}
     <button class="row-btn" onclick={()=>run(async()=>{await call('readiness.open',{key:'apps'})})} title={t('Settings')}><ExternalLink/>{t('Settings')}</button>
    {:else}
     <button class="row-btn danger-subtle" onclick={()=>act('uninstall',[x.id])}><Trash2/>{t('Uninstall')}</button>
    {/if}
   {:else if tab==='pins'}{#if x.policyReason||x.reviewOn}<small>{x.policyReason??''} {x.reviewOn??''} {x.reviewDue?t('Review reminder due'):''}</small>{/if}
     {#if x.local&&x.reviewDue}<span data-review>
      <button onclick={()=>act('review',[x.id],false,{reason:'',reviewDays:0})}>{t('Clear reminder')}</button>
      {#each [14,30,90] as days}<button onclick={()=>act('review',[x.id],false,{reason:'',reviewDays:days})}>{t('Extend')} · {days} {t('days')}</button>{/each}
     </span>{/if}
     <button class="row-btn" onclick={()=>act('unpin',[x.id])}><PinOff/>{t(x.local?'Remove restriction':'Unpin')}</button>
   {:else if tab==='history'}{x.on?t('Success'):t('Failed')}
    {#if x.reversible}<button disabled={!!busy} onclick={()=>act('update',[x.id])}>{t('Undo')} · {x.available}</button>{/if}
    {#if !privacy&&x.rollbackCmd}<button type="button" class="row-btn" disabled={!!busy} title={x.rollbackCmd} onclick={()=>copyText(x.rollbackCmd!)}><FileOutput/>{t('Copy command')}</button>{/if}
   {:else if tab==='startup'}
    <div class="startup-ctrl">
     {#if x.sig==='signed'}<span class="pill-badge" style:--tone="var(--c-emerald)">{t('Signed')}</span>
     {:else if x.sig==='unsigned'}<span class="pill-badge warn">{t('Unsigned')}</span>
     {:else if x.sig==='invalid'}<span class="pill-badge" style:--tone="var(--c-coral)">{t('Invalid signature')}</span>{/if}
     {#if x.broken}<span class="badge warn">{labels.broken}</span>{/if}
     {#if x.duplicateTarget}<span class="badge warn">{t('Duplicate target')}</span>{/if}
     {#if x.missingLocation}<span class="badge warn">{t('Missing folder')}</span>{/if}
     {#if x.brokenUninstall}<span class="badge warn">{t('Broken uninstaller')}</span>{/if}
     {#if x.critical}<span class="badge critical">{t('Critical')}</span>{:else if x.admin&&x.canToggle!==false}<span class="badge uac">HKLM · UAC</span>{/if}
     {#if x.canToggle===false}
      <span class="badge">{t('Read only')}</span>
     {:else}
      <label class="toggle" title={x.critical?t('Protected system startup entry'):x.on?t('Disable startup item'):t('Enable startup item')}>
       <input type="checkbox" role="switch" class="switch" checked={!!x.on} aria-checked={!!x.on} disabled={x.critical||!!busy} aria-label={mask(x.name)} onchange={e=>{e.currentTarget.checked=!!x.on;void act('toggle',[x.id])}}/>
       <span class={{ on: x.on }}>{x.on?labels.on:labels.off}</span>
      </label>
     {/if}
    </div>
   {:else if tab==='appx'}{labels[x.risk!]}
{/if}
  </div>
 {/each}
 </article>{:else if !busy&&!note&&tab!=='storage'}
 <article class="empty-card">
  <Illustration kind="search"/>
  {#if tab==='appx'&&filter==='all'&&!showSystem&&protectedCount}
   <p role="status">{t('Protected by Windows')} · {protectedCount}</p>
   <button onclick={()=>showSystem=true}>{t('Show Windows system packages')}</button>
  {:else if rows.length>0&&(query.trim()||filter!=='all')}
   <p role="status">{t('No matches')}</p>
   <button type="button" onclick={()=>{picked=[];query='';filter='all'}}>{t('Reset')}</button>
  {:else}
   <p>{t('No results')}</p>
  {/if}
 </article>
{/if}
 {#if (tab==='left'||tab==='appx')&&!selection.length&&visible.some(eligible)}
  <button onclick={()=>picked=visible.filter(eligible).map(x=>x.id)}>{t('Select all')}</button>
 {/if}
 {#if selection.length&&!busy&&(tab==='winget'||tab==='left'||tab==='appx')}
  {const allEligible=$derived(tab==='winget'&&wingetFilter!=='pinned'?unpinnedVisible:visible.filter(eligible))}
  <div class="action-dock">
   <div class="dock-start">
    <b>{selection.length} / {visible.filter(eligible).length}</b>
    <button disabled={!!busy} onclick={()=>picked=[]}>
     {t('Clear selection')}
    </button>
    {#if allEligible.some(item=>!picked.includes(item.id))}
     <button disabled={!!busy} onclick={()=>picked=[...new Set([...picked,...allEligible.map(item=>item.id)])]}>{t('Select all')}</button>
    {/if}
   </div>
   <div class="dock-center">
    {#if tab==='winget'}
     <button class="primary hero active update-cta" disabled={!selection.length} onclick={()=>act('update')}><Download/>{t('Update selected')} · {selection.length}</button>
    {:else}
     <button class="primary hero active" disabled={!selection.length} onclick={()=>act(tab==='left'?'move':'remove')}><Trash2/>{tab==='left'?t('Move to Quarantine'):t('Remove')} · {selection.length}</button>
    {/if}
   </div>
  </div>
 {/if}
{/if}
</fieldset>
<style>
 .association-row{display:grid;grid-template-columns:auto minmax(0,1fr);align-items:start;gap:8px;padding:6px 0}
 .association-row small{display:block;overflow-wrap:anywhere}
 .sources{display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin:4px 0 12px}
 .sources button,.scope{min-height:34px;background:var(--panel);border:1px solid var(--hairline);font-size:13px;border-radius:12px}
 .sources:not(:has(button)){display:none}
 .wg-controls select{max-width:190px;min-width:0;flex:0 1 155px}
 @media(max-width:980px){.wg-controls select{flex-basis:135px}}
 .sources .issue{border-style:dashed}
 .source-diag{margin:0 0 12px;padding:8px 12px;background:var(--panel);border:1px solid var(--hairline);border-radius:12px;font-size:12.5px}
 .source-diag summary{cursor:pointer;color:var(--muted);font-weight:600}
 .source-diag-list{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:6px 14px;margin-top:8px}
 .source-diag-row{display:flex;align-items:baseline;justify-content:space-between;gap:8px;min-width:0;overflow-wrap:anywhere}
 .source-diag-row b{font-size:12.5px;white-space:nowrap}
 .source-diag-row span{color:var(--muted);font-size:12px;text-align:right;overflow-wrap:anywhere}
 .source-diag-bar{display:flex;flex-wrap:wrap;gap:8px;margin:8px 0}
 .active-diag-list{grid-template-columns:repeat(auto-fit,minmax(260px,1fr))}
 .source-diag-card{display:flex;flex-direction:column;gap:3px;padding:8px 10px;border-radius:10px;background:var(--surface-recessed);border:1px solid var(--hairline)}
 .source-diag-head{display:flex;flex-wrap:wrap;align-items:center;gap:6px}
 .source-diag-head button{margin-left:auto;padding:4px 9px;font-size:11.5px}
 .diag-meta{font-size:11.5px;color:var(--muted);overflow-wrap:anywhere}
 .diag-err{color:var(--c-amber)}
 .gh-tracker{margin-top:10px;padding-top:10px;border-top:1px solid var(--hairline);display:flex;flex-direction:column;gap:6px}
 .gh-form{display:flex;flex-wrap:wrap;gap:6px;align-items:center}
 .gh-form .field{flex:1 1 150px;min-width:110px;padding:7px 10px;font-size:12.5px}
 .gh-list{display:flex;flex-direction:column;gap:4px}
 .gh-row{display:flex;align-items:center;justify-content:space-between;gap:8px;font-size:12.5px}
 .eco-group{margin:10px 0;padding:8px 12px;border-radius:14px;border:1px solid var(--hairline);background:var(--panel)}
 .eco-group summary{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:8px;cursor:pointer;padding:4px 2px;list-style:none}
 .eco-actions{display:flex;flex-wrap:wrap;gap:6px}
 .eco-group .wg-list{margin:8px 0 0;background:transparent}
 .wg-version{overflow-wrap:anywhere}
 dialog form{max-height:70vh;overflow:auto}
 dialog .confirm-actions{position:sticky;bottom:0;background:var(--panel)}

 .heading>button{margin-left:auto}
 .searchbar{position:sticky;top:0;background:color-mix(in srgb,var(--bg) 88%,transparent);backdrop-filter:blur(12px);z-index:2;padding:10px 0}
 .searchbar .field{flex:1 1 200px;min-width:120px;width:auto}
 .row-btn{padding:6px 11px;font-size:12.5px;border-radius:10px;background:var(--surface-recessed);color:var(--ink)}
 .row-btn:hover:not(:disabled){background:var(--hover)}
 .row-btn.danger-subtle:hover:not(:disabled){background:color-mix(in srgb,#e58268 18%,var(--panel));color:#e58268}
 .skeleton-list{display:flex;flex-direction:column;gap:8px;margin:10px 0}
 .skeleton-row{min-height:58px;border-radius:14px}
 .empty-card{padding:32px 24px;text-align:center;display:flex;flex-direction:column;align-items:center;gap:10px}
 .empty-card p{margin:0;font-size:14px}
 .app-avatar{flex:none;display:grid;place-items:center;width:36px;height:36px;border-radius:10px;font-size:12px;font-weight:700;background:color-mix(in srgb,var(--tone,var(--mint)) 16%,var(--surface-recessed));color:var(--tone,var(--mint));border:1px solid color-mix(in srgb,var(--tone,var(--mint)) 28%,transparent)}
 details.reserve{margin:16px 0;padding:16px;background:var(--panel);border:1px solid var(--hairline);border-radius:16px}
 details.reserve summary{cursor:pointer;font-weight:600}

 .reserve .entry{flex-wrap:wrap;overflow-wrap:anywhere}
 .reserve .text,.reserve b{flex-basis:45%}
 dialog{background:var(--panel);color:inherit;border:1px solid #8886;border-radius:16px;max-height:75vh;overflow:auto;overflow-wrap:anywhere}
 dialog::backdrop{background:#0007}
 .confirm-actions{display:flex;align-items:center;justify-content:flex-end;gap:8px;flex-wrap:nowrap;margin:14px 0 0;max-height:none;overflow:visible}
 .confirm-actions button{max-width:100%;flex:0 1 auto;padding:10px 16px;text-align:center;white-space:normal;overflow-wrap:anywhere}
 .confirm-actions button[value=no]{border:1px solid var(--line);color:var(--ink);background:transparent}
 .confirm-actions button[value=no]:hover{background:var(--hover)}
 .confirm-actions button[value=yes]{background:var(--mint);color:var(--bg)}
 fieldset{border:none;margin:0;padding:0;min-width:0}
 .entry,.bar{display:flex;flex-wrap:wrap;align-items:center;gap:12px;padding:12px 0;font-size:14px}
 .bar{gap:8px}
 .bar button,.entry button{max-width:100%;overflow-wrap:anywhere;text-wrap:pretty}
 .entry+.entry{border-top:1px solid var(--line)}
 .text,.entry>b{flex:1;min-width:0;overflow-wrap:anywhere}
 p,pre{color:var(--muted);font-size:13px;margin:5px 0;white-space:pre-wrap;overflow-wrap:anywhere}
 input:not([type=checkbox]){background:var(--hover);color:inherit;border:1px solid var(--line);border-radius:8px;padding:10px}
 input{accent-color:var(--mint)}
 article{margin:12px 0}
 .startup-ctrl{display:flex;align-items:center;gap:8px;flex-wrap:wrap;justify-content:flex-end}
 .badge{font-size:11px;font-weight:600;padding:3px 8px;border-radius:7px;background:var(--hover);color:var(--muted);white-space:nowrap}
 .badge.critical{background:var(--tint);color:var(--blue)}
 .badge.uac{border:1px solid var(--line);color:var(--ink)}
 .badge.warn{color:var(--ink);border:1px solid var(--blue)}
 .toggle{display:inline-flex;align-items:center;gap:8px;padding:4px 6px;min-width:128px;justify-content:flex-end;border-radius:10px}
 .toggle:hover{background:var(--hover)}
 .toggle span{font-size:13px;color:var(--muted);min-width:74px;text-align:left}
 .toggle span.on{color:var(--mint);font-weight:600}
 .wg-count{position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%);white-space:nowrap}
 .wg-summary-actions{margin-left:auto;display:flex;flex-wrap:wrap;align-items:center;gap:8px}
 .wg-summary-actions .primary{min-height:40px}
 .wg-check{display:inline-flex;align-items:center;gap:7px;min-height:40px;padding:8px 16px;border-radius:999px;border:1px solid var(--line);background:var(--surface-recessed);color:var(--ink);font-weight:600;font-size:13px}
 .wg-check:hover:not(:disabled){background:var(--hover)}
 .wg-controls{display:flex;flex-wrap:wrap;align-items:center;gap:10px}
 .wg-controls .field{flex:1 1 115px;min-width:0;width:auto}
 .wg-warn{margin:0;padding:8px 12px;border-radius:10px;background:var(--tint);color:var(--ink);font-size:12.5px}
 .wg-list{display:flex;flex-direction:column;gap:0;margin:12px 0;border-radius:16px;background:var(--panel)}
 .wg-card{display:flex;flex-wrap:wrap;align-items:center;gap:12px;padding:12px 16px;border:0;border-radius:0;background:none}
 .wg-card+.wg-card{border-top:1px solid var(--hairline)}
.policy-fields{display:grid;gap:4px;padding:.3rem;min-width:0}.policy-fields label{display:grid;gap:2px}.policy-fields input,.policy-fields select{width:100%;min-width:0}
 .wg-card.pinned,.wg-card.dup{border-color:var(--hairline)}
 .wg-card.dup .wg-title b{opacity:.82}
 .pill-badge.warn{color:var(--c-amber);border-color:color-mix(in srgb,var(--c-amber) 45%,transparent);background:color-mix(in srgb,var(--c-amber) 14%,transparent)}
 .plan-badges{display:flex;gap:6px;flex-wrap:wrap;margin:6px 0}
 .checked-age{font-size:12px;color:var(--muted);white-space:nowrap}
 .wg-res-row{display:flex;flex-direction:column;gap:2px}
 .res-hint{display:block;color:var(--muted);font-size:12.5px;margin-top:2px}
 .res-detail summary{cursor:pointer;font-size:12px;color:var(--muted)}
 .res-detail pre{margin:4px 0;padding:8px;border-radius:8px;background:var(--surface-recessed);font-size:11.5px;max-height:110px;overflow:auto}
 .bundle-row{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:6px 0;border-top:1px solid var(--hairline);flex-wrap:wrap}
 .bundle-row small{color:var(--muted);font-size:12px}
 .wg-main{flex:1 1 175px;min-width:0;display:flex;flex-direction:column;gap:3px}
 .wg-title{display:flex;flex-wrap:wrap;align-items:center;gap:8px;min-width:0}
 .wg-title b{font-size:14.5px;overflow-wrap:anywhere}
 .wg-meta{margin:0;font-size:12.5px;color:var(--muted);white-space:normal;overflow-wrap:anywhere}
 .sys-detail{display:-webkit-box;-webkit-line-clamp:2;line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
 .wg-readonly{font-size:12.5px;color:var(--muted);white-space:nowrap}
 .wg-version{flex:0 1 190px;margin:2px 0 0;display:inline-flex;align-items:center;gap:6px;font-variant-numeric:tabular-nums;font-size:13.5px;color:var(--muted);flex-wrap:wrap}
 .wg-version .old{text-decoration:line-through;text-decoration-color:color-mix(in srgb,var(--muted) 55%,transparent)}
 .wg-version .new{color:var(--mint);font-weight:700;font-size:14.5px}
 .wg-actions{min-width:206px;display:flex;flex-wrap:wrap;align-items:center;justify-content:flex-end;gap:8px;margin-left:auto}
 .wg-update{min-height:38px;padding:8px 18px;min-width:112px;font-size:13.5px;justify-content:center;white-space:nowrap}
 .wg-results{padding:14px 16px;border:1px solid var(--hairline);border-radius:16px;background:var(--panel);display:flex;flex-direction:column;gap:4px}
 .wg-results .primary{align-self:flex-start;margin-top:6px}
 .empty-card h2{margin:2px 0 0;font-size:17px}
 .wg-diagnostic{font-size:12px}
 .wg-summary{display:flex;flex-direction:column;padding:0;border:0;background:none;margin:0 0 12px;gap:8px;box-shadow:none}
 .more{position:relative}
 .more summary{padding:9px;list-style:none;border-radius:9px;cursor:pointer;font-weight:650}
 .more summary:hover,.more[open] summary{background:var(--hover)}
 .menu:global(.above){top:auto;bottom:100%}
 .menu{overflow:auto;position:absolute;z-index:6;top:100%;right:0;min-width:190px;max-width:70vw;padding:8px;background:var(--panel);box-shadow:var(--shadow);border:1px solid var(--line);border-radius:12px}
 .menu button,.menu label{width:100%;padding:9px;font-size:13px;overflow-wrap:anywhere}
 .inline-progress{display:grid;gap:4px;min-width:165px;max-width:260px}
 .inline-progress progress{width:100%}
 .prog-line{font-size:12.5px;color:var(--ink);font-variant-numeric:tabular-nums}
 .prog-hint{font-size:11.5px;color:var(--c-amber)}
 .prog-log summary{font-size:11.5px;color:var(--muted);cursor:pointer}
 .prog-log code{display:block;margin-top:3px;font-size:11px;color:var(--muted);overflow-wrap:anywhere}
 .sys-readonly-group{margin:12px 0;padding:8px 14px;border-radius:14px;border:1px solid var(--hairline);background:var(--panel)}
 .sys-readonly-group summary{cursor:pointer;font-size:13px;font-weight:600;color:var(--muted);padding:4px 0}
 .sys-readonly-group .wg-list{margin:8px 0 0;background:transparent}
 [data-startup-filters]{flex-wrap:wrap}
 .startup-meta-pills{display:flex;flex-wrap:wrap;gap:5px;margin:3px 0}
 .fp-sub{display:block;font-size:11px;color:var(--muted)}
 .hide-ms{font-size:13px;color:var(--muted);gap:6px;white-space:nowrap}
 .startup-detail summary{cursor:pointer;color:var(--muted);font-size:13px;overflow-wrap:anywhere}
 .startup-detail p{white-space:normal;overflow-wrap:anywhere;user-select:text}
 @media(max-width:1040px){
  .wg-card{gap:8px;padding:10px}
  .wg-actions{min-width:174px}
  .wg-version{flex-basis:135px}
  .wg-update{min-width:90px;padding:8px 12px}
 }
</style>
