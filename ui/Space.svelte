<script lang="ts">
 import FolderPreview from './FolderPreview.svelte'
 import Share from "./Share.svelte"
 import Treemap from './Treemap.svelte'
 import Sunburst from './Sunburst.svelte'
 import StorageSpectrum from './StorageSpectrum.svelte'
 import ForecastCard from './ForecastCard.svelte'
 import StorageChangesCard from './StorageChangesCard.svelte'
 import DeveloperStorage from './DeveloperStorage.svelte'
 import VirtualList from './VirtualList.svelte'
 import {call,perform} from './rpc'
 import {buildFilterMatcher,parseFilterQuery} from './filter-query'
 import {markers,usageLabel} from './storage-markers'
 import {FolderOpen,CodeXml,ChartNoAxesCombined,ChevronLeft,ChevronRight,X} from '@lucide/svelte'
 type ExtStat={ext:string,bytes:number,files:number}
 type Row={kind?:string,alias?:string,locked?:boolean,id:string,code?:string,name:string,bytes:number,physical?:number|null,storageFlags?:number,cloudBytes?:number,files?:number,directories?:number,delta?:number,fresh?:boolean,self?:number,folder?:boolean,date?:string,category?:boolean,extensions?:ExtStat[]|null,ru?:string}
 type Artifact=Row & {modified?:string,git?:string,needsGit?:boolean,safe?:boolean,commit?:string,kind:string,path:string,restore:string,days:number,eligible:number,partial:boolean}
 type Page<T>={total:number,rows:T[]}
 let map=$state<Row[]>([])
 type Branch={trail?:Row[],map:Row[],node:Row,page:Page<Row>}
 type Base={errors:number,skipped:number}
 let redact=$state(true)
 function report(markdown:boolean){run(async()=>{
   await call('disk.report',{markdown,private:privacy||redact})
   message=t('Copied')
 },true)}
 function exportSlice(){run(async()=>{
   const ids=rows.map(r=>r.id).filter(Boolean)
   if(!ids.length)return
   if(await call<boolean>('disk.exportSlice',{ids}))message=t('Saved')
 })}
 type Disk=Base & {breakdown:{accessDenied:number,reparseSkipped:number,cloudOnly:number,cloudLogical:number,cloudPhysical:number,sparseCompressed?:number,sparseLogical?:number,sparsePhysical?:number,hardlinkDuplicates?:number,hardlinkSavedBytes?:number},cloud?:{path:string,logical:number,bytes:number}[],largest?:Row[],branch:Branch,recent:Page<Row>[],categories:{id:string,code:string,bytes:number,files?:number,extensions?:ExtStat[]|null}[],directories?:number,previous?:string}
 type Projects=Base & {page:Page<Artifact>,scanId:string,containers:{disks:number[],docker?:string}}
 type Outcome={declined?:boolean,bytes:number,skipped:number,dryRun:boolean,seconds:number}
 let {focus="",startingDisk=false,badge,dev,privacy,size,busy=$bindable(),disabled,onSafeActions=()=>{},onFindDuplicates}:{focus?:string,startingDisk?:boolean,badge:()=>Promise<void>,dev:boolean,privacy:boolean,size:(n:number)=>string,busy:string,disabled:boolean,onSafeActions?:(route:string)=>void,onFindDuplicates?:(id:string)=>void}=$props()
 let refreshKey=$state(0)
 import {untrack} from 'svelte'
 let devTab=$state<'projects'|'inspector'>(untrack(()=>focus?'inspector':'projects'))
 type VenvScanResult={items:{id:string,kind:string,name:string,path:string,pythonVersion:string,sizeBytes:number,fileCount:number,linkedProject:boolean,blocked:string,longPath:boolean}[],totalBytes:number,skipped:number}
 type VenvMove={id:string,moved:boolean,reason:string,bytes:number,files:number,groupId:string}
 let venvResult=$state.raw<VenvScanResult|null>(null)
 let venvIds=$state<string[]>([]),venvMoves=$state.raw<VenvMove[]>([])
 function scanVenvs(){
  return run(async()=>{
   venvIds=[]
   venvResult=await call<VenvScanResult>('dev.venvScan')
  })
 }
 function moveVenvs(){
  return run(async()=>{
   const results=await call<VenvMove[]>('dev.venvMove',{ids:$state.snapshot(venvIds)})
   venvMoves=[...venvMoves.filter(m=>m.reason==='partial-failure'),...results]
   if(venvResult)venvResult={...venvResult,items:venvResult.items.filter(v=>!venvIds.includes(v.id))}
   venvIds=[]
   await badge()
  })
 }
 function restoreVenv(groupId:string){
  return run(async()=>{
   if(!await call<boolean>('dev.venvRestore',{id:groupId}))throw new Error(t('Quarantine failed. Rescan and try again.'))
   venvMoves=venvMoves.filter(m=>m.groupId!==groupId)
   message=t('Restored successfully')
   await badge()
  })
 }
 function venvReason(reason:string){
  if(reason==='linked-project')return t('Linked to a project')
  if(reason==='python-running')return t('Python is running or could not be checked')
  if(reason==='incomplete-scan')return t('Scan incomplete: blocked paths or junctions')
  if(reason==='private')return t('Privacy Mode')
  return t('Quarantine failed. Rescan and try again.')
 }
 import {t} from './locale.svelte'
 const categories:Record<string,string>=$derived({video:t('Video'),images:t('Images'),audio:t('Audio'),archives:t('Archives'),installers:t('Images and installers'),documents:t('Documents'),code:t('Code and builds'),other:t('Other')})
 const title=(r:Row)=>r.category?categories[r.code??r.name]??r.code??r.name:privacy?r.alias??'••••':r.name
 const methods=['getNode','getCategories','getLargest','getStale','getGrowth']
 let tabs=$derived([t('Tree + Treemap'),t('File Categories'),t('Largest Files'),t('Forgotten Giants'),t('Where did my space go?'),t('Recently modified files')])
 let windowIndex=$state(0)
 let message=$state(''),disk=$state<Disk>(),trail=$state<Row[]>([]),tab=$state(0),offset=$state(0)
 let page=$state<Page<Row>>({total:0,rows:[]}),selected=$state(''),category=$state<Row>()
 type Drive={Letter:string,Name:string,Format:string,Used:number,Total:number,Free:number,Percent:number,LastSnapshotUtc?:string|null,SnapshotCount?:number}
 type Bookmark={id:string,name:string,path:string,stale?:boolean}
 type Shot={id:string,name:string,date:string,path:string,bytes:number}
 type Diff={delta:number,groups:{path:string,alias:string,delta:number,id?:string}[][]}
 let drives=$state<Drive[]>([]),bookmarks=$state<Bookmark[]>([]),shots=$state<Shot[]>([]),shotsLoaded=$state(false),diff=$state<Diff>()
 let vlist=$state<{scrollToIndex:(i:number)=>void}>()
 let drivesFailed=$state(false),driveRetry=$state(0)
 const diskPresets=[['>1gb','>1gb'],['>90d','>90d'],['Disk images','ext:iso ext:vhd ext:vhdx'],['Caches and builds','@build'],['Cloud-only / Hard links','@storage']]
 function treePreset(value:string){treeQuery=treeQuery===value?'':value;selected=''}
 let label=$state(''),a=$state(''),b=$state(''),kind=$state(''),query=$state(''),treeQuery=$state(''),minSize=$state(0),minAgeDays=$state(0),viewMode=$state<'treemap'|'sunburst'|'list'>('treemap')
 let sortBy=$state<'size'|'name'|'kind'|'date'>('size'),sortDir=$state<'asc'|'desc'>('desc')
 let fileKinds=$derived({video:t('Video'),model:t('AI models'),archive:t('Archives'),image:t('Disk images'),other:t('Other')})
 let extension=$state('')
 const suffix=(row:Row)=>/\.([\p{L}\p{N}_+-]{1,16})$/u.exec(row.name)?.[0].toLowerCase()??''
 const extensions=$derived.by(()=>{
   const totals=new Map<string,number>()
   if(tab===2&&!privacy)for(const row of page.rows){
     const key=suffix(row)
     if(key)totals.set(key,(totals.get(key)??0)+row.bytes)
   }
   return [...totals].sort((a,b)=>b[1]-a[1])
 })
 let rows=$derived.by(()=>{
   if(tab===0&&treeQuery.trim()){
     if(treeQuery==='@storage')return page.rows.filter(r=>((r.storageFlags??0)&3)!==0)
     if(treeQuery==='@build')return page.rows.filter(r=>/^(?:\.cache|cache|node_modules|obj|bin|dist|build|target)$/i.test(r.name))
     const matches=buildFilterMatcher(treeQuery)
     return page.rows.filter(r=>matches(r,title(r)))
   }
   if(tab!==2)return page.rows
   const matches=buildFilterMatcher(query)
   const ageCutoff=minAgeDays>0?Date.now()-minAgeDays*86400000:0
   const filtered=page.rows.filter(r=>{
     if(!(privacy||!extension||suffix(r)===extension))return false
     if(kind&&r.kind!==kind)return false
     if(minSize&&r.bytes<minSize)return false
     if(ageCutoff){
       const ts=r.date?Date.parse(r.date):NaN
       if(!Number.isFinite(ts)||ts>ageCutoff)return false
     }
     return matches(r,title(r))
   })
   const dir=sortDir==='asc'?1:-1
   return filtered.sort((x,y)=>{
     if(sortBy==='size')return ((Number(x.bytes)||0)-(Number(y.bytes)||0))*dir
     if(sortBy==='name')return title(x).localeCompare(title(y))*dir
     if(sortBy==='kind')return (x.kind??'').localeCompare(y.kind??'')*dir
     const tx=x.date?Date.parse(x.date):NaN
     const ty=y.date?Date.parse(y.date):NaN
     const vx=!Number.isFinite(tx),vy=!Number.isFinite(ty)
     if(vx&&vy)return 0
     if(vx)return 1
     if(vy)return -1
     return (tx-ty)*dir
   })
 })
 const filteredExtSummary=$derived.by(()=>{
   if(tab!==2||privacy||!rows.length)return []
   const totals=new Map<string,{bytes:number,count:number}>()
   for(const r of rows){
     const ext=suffix(r)||'—'
     const cur=totals.get(ext)??{bytes:0,count:0}
     cur.bytes+=r.bytes;cur.count++
     totals.set(ext,cur)
   }
   return [...totals].sort((a,b)=>b[1].bytes-a[1].bytes).slice(0,6)
 })
 const queryHasStructured=$derived(parseFilterQuery(tab===0?treeQuery:query).hasStructured)
 const signed=(n:number)=>(n>0?'+':n<0?'−':'')+size(Math.abs(n))
 $effect(()=>{
   void privacy;void refreshKey
   shots=[];diff=undefined;label=query=treeQuery=kind=extension=a=b='';minSize=minAgeDays=0
 })
 $effect(()=>{
   void privacy;void refreshKey;void driveRetry
   let active=true
   drivesFailed=false
   if(!dev&&!disabled){
     call<Drive[]>('disk.drives').then(result=>{
       if(active)drives=result
     },()=>{
       if(active)drivesFailed=true
     })
     if(!privacy){
       call<Bookmark[]>('disk.bookmarks').then(res=>{if(active&&Array.isArray(res))bookmarks=res},()=>{})
     }else bookmarks=[]
   }
   return ()=>{active=false}
 })
 function focusRow(id:string){
   selected=id
   const idx=rows.findIndex(r=>r.id===id)
   if(idx>=0&&vlist){vlist.scrollToIndex(idx);return}
   const row=document.getElementById(id)?.parentElement,list=row?.parentElement
   if(row&&list)list.scrollTop+=row.getBoundingClientRect().top-list.getBoundingClientRect().top
 }
 function addBookmark(currentFolder=false){run(async()=>{
   bookmarks=await call<Bookmark[]>('disk.bookmarks.add',currentFolder?{current:true}:{})
 })}
 function removeBookmark(id:string,stale=false){run(async()=>{
   bookmarks=await call<Bookmark[]>('disk.bookmarks.remove',stale?{id,staleOnly:true}:{id})
 })}
 function snapshots(save=false){run(async()=>{
   shots=save?await call<Shot[]>('disk.saveSnapshot',{name:label.trim()}):await call<Shot[]>('disk.snapshots')
   shotsLoaded=true
   a=shots[1]?.id??'';b=shots[0]?.id??'';diff=undefined
   if(save)label=''
 })}
 function up(event:KeyboardEvent){
   if(event.defaultPrevented||busy||dev||!disk||tab!==0)return
   if(event.key==='Escape'&&(treeQuery||selected)){
     treeQuery='';selected='';document.querySelector<HTMLElement>('.breadcrumbs .current')?.focus();return
   }
   if(event.key!=='Backspace'||!past.length&&trail.length<2)return
   if(event.target instanceof Element&&event.target.closest('input,textarea,select,[contenteditable],[role=textbox]'))return
   event.preventDefault();back()
 }
 const otherExtensions=$derived(disk?.categories.find(c=>c.code==='other')?.extensions??[])
 function inspectOtherExtension(ext:string){
   if(!disk?.largest||!ext)return
   const hasSuffix=disk.largest.some(r=>suffix(r)===ext)
   page={rows:disk.largest,total:disk.largest.length}
   offset=0;tab=2;category=undefined;selected=''
   query=hasSuffix?'':ext;kind='';minSize=0;minAgeDays=0
   extension=hasSuffix?ext:''
 }
 let tiles=$derived(tab===0&&!offset&&!treeQuery.trim()?map:tab===4?page.rows.map(r=>({...r,bytes:r.delta??0})):
   tab===0&&treeQuery.trim()?rows:
   tab===0||tab===5||tab===1&&!category?page.rows:[])
 let hasMap=$derived(tiles.some(r=>r.bytes>0))
 let current=$derived(trail.at(-1)),choice=$derived(rows.find(r=>r.id===selected))
 let projects=$state<Projects>(),days=$state(0),ids=$state<string[]>([]),result=$state<Outcome>()
 let visible=$derived(projects?.page.rows.filter(a=>!days||a.days>days)??[])
 let kinds=$derived([...new Set(visible.map(a=>a.kind))])
 let sum=$derived(visible.reduce((s,a)=>s+(ids.includes(a.id)?a.eligible:0),0))
 let stats=$derived(projects??disk)
 async function run(fn:()=>Promise<void>,copy=false){
   if(busy)return
   busy='space';message=''
   try{await fn()}catch(e){message=e===-32800?t('Cancelled'):copy?t('Copy failed'):t('Operation unavailable. Check access and scan again.')}
   finally{busy=''}
 }
 export function resume(path:Row[]){run(async()=>{
   if(!path.length)return
   const snapshot=await call<Disk>('disk.current')
   const branch=await call<Branch>('disk.getNode',{offset:0,id:path[path.length-1].id})
   tab=offset=0;selected='';category=undefined;disk=snapshot;past=[];future=[];trail=branch.trail??path;page=branch.page;map=branch.map;refreshKey++
 })}
 let past=$state<Row[][]>([]),future=$state<Row[][]>([])
 export function back(){
   if(tab!==0||dev)return
   if(past.length)show(0,0,past.at(-1)!,undefined,-1)
   else if(trail.length>1)show(0,0,trail.slice(0,-1),undefined,-1)
 }
 export function forward(){if(tab===0&&!dev&&future.length)show(0,0,future.at(-1)!,undefined,1)}
 export function scan(system=false,dropId?:string,drive?:string,folder?:string,bookmarkId?:string){run(async()=>{
   if(dev){
     projects=undefined;ids=[];result=undefined
     projects=await call<Projects>('dev.scan',folder?{folder}:{})
   }else{
     disk=await call<Disk>('disk.analyze',bookmarkId?{bookmarkId}:dropId?{dropId}:drive?{drive}:{system})
     shots=[];shotsLoaded=false;a=b=label='';diff=undefined
     past=[];future=[];trail=[disk.branch.node];map=disk.branch.map;page=disk.branch.page;category=undefined;selected='';tab=0
     refreshKey++
   }
   offset=0
 })}
 function show(index:number,start=0,path=trail,cat?:Row,direction=0){run(async()=>{
   if(!disk||!path.length)return
   if(index===0){
     const branch=await call<Branch>('disk.getNode',{offset:start,id:path[path.length-1].id})
     if(trail.length&&trail.at(-1)?.id!==branch.node.id){
       if(direction<0){past=past.slice(0,-1);future=[...future.slice(-49),trail]}
       else{past=[...past.slice(-49),trail];future=direction>0?future.slice(0,-1):[]}
     }
     map=branch.map;page=branch.page;trail=branch.trail??path;treeQuery=''
   }else if(index===2&&disk?.largest)page={rows:disk.largest,total:disk.largest.length}
   else if(index===5)page=disk.recent[windowIndex]
   else page=await call<Page<Row>>('disk.'+(cat?'getLargest':methods[index]),cat?{id:cat.id,offset:start}:{offset:start})
   offset=start;tab=index;category=cat;selected=''
 })}
 function open(row:Row){
   if(row.category)show(1,0,trail,row)
   else if(row.folder)show(0,0,tab===4?[trail[0],row]:[...trail,row])
 }
 function paginate(start:number){
   if(projects)run(async()=>{
     projects!.page=await call<Page<Artifact>>('dev.page',{scanId:projects!.scanId,offset:start})
     ids=[];offset=start
   })
   else show(tab,start,trail,category)
 }
 function action(method:string){const copy=method==='shell.copyPath';run(async()=>{
   if(await call<boolean>(method,{id:selected}))message=t(copy?'Copied':'Done')
 },copy)}
 function execute(dryRun:boolean){run(async()=>{
   result=undefined
   const plan=await call<{planId:string}>('dev.prepare',{scanId:projects!.scanId,ids,dryRun})
   try{result=await call<Outcome>('dev.execute',{planId:plan.planId})}
   finally{if(!dryRun&&!result?.declined){projects=undefined;ids=[];await badge().catch(()=>{})}}
 })}
 let count=$derived(projects?.page.total??page.total)
</script>
<svelte:window onkeydown={up}/>
<div class="heading">
 <h1>{#if dev}<CodeXml/>{t('Dev Space')}{:else}<ChartNoAxesCombined/>{t('Disk Space')}{/if}</h1>
 {#if dev}
  <div class="segmented" role="group" aria-label={t('Dev Space')}>
   <button aria-pressed={devTab==='projects'} class={{ active: devTab==='projects' }} disabled={!!busy} onclick={()=>devTab='projects'}>{t('Project artifacts')}</button>
   <button aria-pressed={devTab==='inspector'} class={{ active: devTab==='inspector' }} disabled={!!busy} onclick={()=>devTab='inspector'}>Docker / WSL2 & {t('Caches')}</button>
   <button data-venv-scan disabled={!!busy} onclick={scanVenvs}>{t('Scan Python .venv')}</button>
  </div>
  {#if venvResult}
   <div data-venv-results class="venv-results">
    <p>{t('Scan Python .venv')}: {venvResult.items.length} · {size(venvResult.totalBytes)}</p>
    {#each venvResult.items as v (v.id)}
     <label class="venv-row">
      <input type="checkbox" bind:group={venvIds} value={v.id} disabled={disabled||!!busy||privacy||v.linkedProject||!!v.blocked||venvIds.length>=16&&!venvIds.includes(v.id)}/>
      <span><b>{v.name} · {v.kind} {v.pythonVersion}</b><small>{privacy?'••••':v.path}</small>
       <small>{v.blocked?venvReason(v.blocked):v.longPath?t('Long path supported'):''}</small></span>
      <span>{size(v.sizeBytes)}</span>
     </label>
    {/each}
    <button data-venv-move disabled={disabled||!!busy||privacy||!venvIds.length} onclick={moveVenvs}>{t('Move to Quarantine')} · {venvIds.length}</button>
   </div>
  {/if}
  {#each venvMoves as move (move.id)}
   <div class="venv-results" data-venv-outcome>
    <p role="status">{move.moved?t('Quarantined'):move.reason==='partial-failure'?t('Partial cleanup'):venvReason(move.reason)} · {move.files} · {size(move.bytes)}</p>
    {#if move.reason==='partial-failure'&&move.groupId}
     <button data-venv-restore disabled={disabled||!!busy||privacy} onclick={()=>restoreVenv(move.groupId)}>{t('Restore')}</button>
    {/if}
   </div>
  {/each}
 {/if}
 {#if !busy&&(!dev||devTab==='projects')}
  <div class="heading-actions">
   {#if !dev}
    <button disabled={disabled} onclick={()=>scan()}><FolderOpen/>{t('Analyze folder')}</button>
    <button class="primary" {disabled} onclick={()=>scan(true)}><ChartNoAxesCombined/>{t('X-Ray')}</button>
   {:else}
    <button class="primary" disabled={disabled} onclick={()=>scan()}><FolderOpen/>{t('Analyze folder')}</button>
   {/if}
  </div>
 {/if}
</div>

{#if dev&&devTab==='inspector'}
 <DeveloperStorage {focus} {privacy} {size} {badge} bind:busy {disabled}/>
{:else}

{#if message}<p role="status">{message}</p>{/if}
{#if !dev&&drivesFailed}
 <div class="bar">
  <span role="status">{t('Multi-Drive Overview')} · {t('Unavailable')}</span>
  <button disabled={disabled||!!busy} onclick={()=>driveRetry++}>{t('Refresh')}</button>
 </div>
{/if}
{#if !dev&&drives.length}
 <details open={!disk}><summary>{t('Multi-Drive Overview')}</summary>
 <div class="drives">
 {#each drives as d}
  <button disabled={disabled||!!busy} onclick={()=>scan(false,undefined,d.Letter)}>
   <b>{d.Letter}: {privacy?'••••':d.Name} · {d.Format}</b>
   <div class="drive-meter"><span>{t('X-Ray')} →</span>{d.Percent.toLocaleString(document.documentElement.lang,{maximumFractionDigits:1})}%</div>
   <progress class={{ warn: d.Percent>85, critical: d.Percent>95 }} max="100" value={d.Percent}></progress>
   <span>{t("Used")} · {size(d.Used)} / {size(d.Total)}</span>
   <span>{t('Free space')} · {size(d.Free)}</span>
   <small>{d.LastSnapshotUtc?t('Last snapshot')+': '+new Date(d.LastSnapshotUtc).toLocaleDateString(document.documentElement.lang)+' ('+(d.SnapshotCount??1)+')':t('No snapshot yet')}</small>
  </button>
 {/each}
 </div></details>
{/if}
{#if !dev&&!privacy&&!disabled}
 <div class="bar bookmarks">
  <small>{t('Bookmarked folders')}</small>
  {#each bookmarks as bm (bm.id)}
   <span class="bm-chip">
    <button type="button" disabled={!!busy} title={bm.path} onclick={()=>scan(false,undefined,undefined,undefined,bm.id)}>{bm.name}</button>
    <button type="button" class="dismiss" aria-label={t(bm.stale?'Remove stale bookmark?':'Remove')+' · '+bm.name} disabled={!!busy} onclick={()=>removeBookmark(bm.id,bm.stale)}><X/>{#if bm.stale}{t('Stale references')}{/if}</button>
   </span>
  {/each}
  <button type="button" disabled={!!busy||bookmarks.length>=16} onclick={()=>addBookmark(!!disk)}>+ {disk?t('Bookmark current'):t('Add folder')}</button>
 </div>
{/if}
{#if !dev&&!disk}{#key refreshKey}<ForecastCard {privacy} {size} {disabled}/>{/key}{/if}
{#if !dev&&!disk&&!startingDisk&&!busy}<StorageChangesCard {privacy} {size} {disabled} {refreshKey} {onSafeActions}/>{/if}
{#if result&&!result.declined}
 <article class="summary" role="status">
  <div class="summary-head">
   <div>{result.dryRun?t('Preview'):t('Quarantined · space not freed')} <b>{size(result.bytes)}</b> · {result.seconds.toFixed(2)} {t('s')} · {t('Skipped')} {result.skipped}</div>
   <button class="dismiss" aria-label={t('Dismiss')} title={t('Dismiss')} onclick={()=>result=undefined}><X/></button>
  </div>
  {#if dev}<div class="result-footer"><Share bytes={result.bytes} seconds={result.seconds} groups={[{group:4,bytes:result.bytes}]} mode={result.dryRun?"preview":"processed"}/></div>{/if}
 </article>
{/if}
{#if !stats&&!busy}
 <article class="intro">
  <h2><FolderOpen/>{dev?t('Build less clutter'):t('Analyze folder')}</h2>
  <p>{dev?t('Find project outputs by manifest. Review generated files before removal.'):t('Map a folder now. Scan it again later to compare with this snapshot.')}</p>
  {#if dev}<div class="examples">{#each ['node_modules','target','bin','obj','.venv'] as hint}<code>{hint}</code>{/each}</div>{/if}
  <div class="bar">{#each (dev?['Node.js','Rust','.NET','Python','JVM','CMake','Zig']:tabs.slice(0,4)) as name}<strong>{name}</strong>{/each}</div>
 </article>
 {#if dev&&!disabled}<FolderPreview {size} {busy} choose={key=>scan(false,undefined,undefined,key)}/>{/if}
{/if}
{#if stats&&dev}<p>{t('Skipped')} {stats.skipped} · {t('Errors')} {stats.errors}</p>{/if}
{#if disk&&current}
 {#if tab===0||(tab===1&&!category)}
 <StorageSpectrum {size} files={disk.branch.node.files} directories={disk.directories??disk.branch.node.directories}
  segments={disk.categories.map(c=>({...c,label:categories[c.code]}))}
  choose={id=>{
   const c=disk?.categories.find(item=>item.id===id)
   if(c)open({...c,name:c.code,category:true})
   else show(1)
  }}/>
 {/if}
 <div class="bar disk-toolbar">
  <div class="bar mapModes segmented" role="group" aria-label={tabs[0]}>
   <strong>{tabs[0]}</strong>
   {#each [{i:0,label:'Size'},{i:4,label:'Growth'},{i:5,label:'Recent'},{i:1,label:'Categories'}] as {i,label}}
    <button class={{ active: tab===i }} aria-pressed={tab===i} title={tabs[i]} onclick={()=>show(i)}>{t(label)}</button>
   {/each}
  </div>
  {#each [2,3] as i}<button class={{ active: tab===i }} aria-pressed={tab===i} onclick={()=>show(i)}>{tabs[i]}</button>{/each}
  {#if hasMap||tab===0}
  <div class="toolbar-right">
   {#if hasMap}
   <div class="segmented" role="group" aria-label={t('Preview')}>
    <button type="button" class={{ active: viewMode==='treemap' }} aria-pressed={viewMode==='treemap'} onclick={()=>viewMode='treemap'}>{t('Treemap')}</button>
    <button type="button" class={{ active: viewMode==='sunburst' }} aria-pressed={viewMode==='sunburst'} onclick={()=>viewMode='sunburst'}>{t('Sunburst')}</button>
    <button type="button" class={{ active: viewMode==='list' }} aria-pressed={viewMode==='list'} onclick={()=>viewMode='list'}>{t('List')}</button>
   </div>
   {/if}
   {#if tab===0}<Share mode="disk" bytes={disk.branch.node.bytes} count={disk.branch.node.files} groups={disk.categories.map(c=>({group:Object.keys(categories).indexOf(c.code),bytes:c.bytes}))}/>{/if}
  </div>
  {/if}
 </div>
 <article>
 {#if tab===0}
  <div class="bar breadcrumbs">
   <button disabled={!past.length&&trail.length<2} title={t('Back')+' (Alt+←)'} onclick={back}><ChevronLeft/>{t('Back')}</button>
   <button disabled={!future.length} title={t('Forward')+' (Alt+→)'} aria-label={t('Forward')} onclick={forward}><ChevronRight/></button>
   {#each trail as n,i}<button class={{ crumb: true, current: i===trail.length-1 }} onclick={()=>show(0,0,trail.slice(0,i+1))}>/ {title(n)}</button>{/each}
   <b>{size(current.bytes)}</b>
  </div>
  <div class="bar" data-tree-presets>
   {#each diskPresets as [title,query]}<button aria-pressed={treeQuery===query} onclick={()=>treePreset(query)}>{t(title)}</button>{/each}
  </div>
  <div class="bar tree-meta">
   <p>{t('Direct files')} · {size(current.self??0)}</p>
   {#if page.rows.length>3}<input class="file-search" data-search type={privacy?'password':'search'} aria-label={t('Search')} placeholder={t('Search')+' (*.vhdx >1gb >90d)'} bind:value={treeQuery}/>{/if}
   {#if treeQuery.trim()}<b role="status">{rows.length} / {page.rows.length} · {size(rows.reduce((n,r)=>n+r.bytes,0))}</b>{/if}
   {#if onFindDuplicates&&!disabled&&!privacy&&trail.length>1}<button type="button" disabled={!!busy} onclick={()=>onFindDuplicates?.(current.id)}>{t('Find duplicates here')}</button>{/if}
  </div>
 {:else if category}
  <button onclick={()=>show(1)}><ChevronLeft/>{title(category)} · {tabs[2]}</button>
 {:else if tab===1&&!privacy&&otherExtensions.length}
  <div class="other-exts" role="region" aria-label={t('Top extensions in Other')}>
   <small>{t('Top extensions in Other')}</small>
   <div class="ext-chips">
    {#each otherExtensions as item (item.ext)}
     {#if item.ext}
      <button type="button" class="ext-chip" title={item.ext+' · '+size(item.bytes)+' ('+item.files.toLocaleString(document.documentElement.lang||'en')+')'} onclick={()=>inspectOtherExtension(item.ext)}>
       <code>{item.ext}</code><b>{size(item.bytes)}</b>
      </button>
     {:else}
      <span class="ext-chip static" title={t('No extension')+' · '+size(item.bytes)}>
       <span>{t('No extension')}</span><b>{size(item.bytes)}</b>
      </span>
     {/if}
    {/each}
   </div>
  </div>
 {:else if tab===2&&disk.largest}
  <div class="bar file-filters">
   <input class="file-search" data-search type={privacy?'password':'search'} aria-label={t('Search')} placeholder={t('Search')+' (*.vhdx >10gb >90d)'} bind:value={query}/>
   <select class="file-kind" aria-label={t('Type')} bind:value={kind}>
    <option value="">{t('All types')}</option>
    {#each Object.entries(fileKinds) as [key,text]}<option value={key}>{text}</option>{/each}
   </select>
   <select class="file-min" aria-label={t('Size')} bind:value={minSize}>
    <option value={0}>{t('All sizes')}</option>
    <option value={100_000_000}>≥ 100 {t('MB')}</option>
    <option value={1_000_000_000}>≥ 1 {t('GB')}</option>
   </select>
   <select class="file-age" aria-label={t('Date')} bind:value={minAgeDays}>
    <option value={0}>{t('All ages')}</option>
    <option value={90}>{t('> 90 days')}</option>
    <option value={180}>{t('> 180 days')}</option>
    <option value={365}>{t('> 1 year')}</option>
   </select>
   {#if extensions.length}
    <select class="extensions" aria-label={t('File extension')} bind:value={extension}>
     <option value="">{t('File extension')}</option>
     {#each extensions as [ext,bytes]}<option value={ext}>{ext} · {size(bytes)}</option>{/each}
    </select>
   {/if}
   <select bind:value={sortBy} aria-label={t('Sort')}>
    <option value="size">{t('Size')}</option>
    <option value="name">{t('Name')}</option>
    <option value="kind">{t('Type')}</option>
    <option value="date">{t('Date')}</option>
   </select>
   <button onclick={()=>sortDir=sortDir==='desc'?'asc':'desc'} title={t('Sort')} aria-label={t('Sort')}>{sortDir==='desc'?'↓':'↑'}</button>
   <b role="status">{rows.length} / {page.total} · {size(rows.reduce((n,r)=>n+r.bytes,0))}</b>
   {#if queryHasStructured}<span class="pill-badge" style:--tone="var(--c-cyan)">{t('Smart filter')}</span>{/if}
   {#if rows.length&&!privacy}<button type="button" onclick={exportSlice}>{t('Export list')}</button>{/if}
   {#if query||kind||extension||minSize||minAgeDays}<button onclick={()=>{query='';kind=extension='';minSize=minAgeDays=0}}>{t('Clear')}</button>{/if}
  </div>
  {#if filteredExtSummary.length>1&&(query.trim()||kind||minSize||minAgeDays)}
   <div class="ext-chips filter-summary">
    {#each filteredExtSummary as [ext,stat]}
     <button type="button" class="ext-chip" onclick={()=>{if(ext!=='—')extension=extension===ext?'':ext}}>
      <code>{ext}</code><b>{size(stat.bytes)}</b><small>×{stat.count}</small>
     </button>
    {/each}
   </div>
  {/if}
 {:else if tab===5}
 <div class="bar"><div class="segmented">{#each [t('24 hours'),t('7 days'),t('30 days')] as label,i}
   <button aria-pressed={windowIndex===i} class={{ active: windowIndex===i }} onclick={()=>{windowIndex=i;show(5)}}>{label}</button>
  {/each}</div></div>
 {:else if tab===3}<p>{t('At least 100 MiB and 180 days old')}</p>
 {:else if tab===4}
  <StorageChangesCard {privacy} {size} {disabled} {refreshKey} onOpenBranch={branchTrail=>show(0,0,branchTrail)} {onSafeActions}/>
  <p>{disk.previous?t('Growth since ')+new Date(disk.previous).toLocaleString(document.documentElement.lang):t('First snapshot. Scan this folder again to compare.')}</p>
  <p>{t('Parent totals include subfolders. New means absent from the previous top 200 (10 MiB minimum).')}</p>
 {/if}
  {#if viewMode!=='list'&&hasMap}
   {#key viewMode+':'+tab+':'+tiles[0]?.id}
   {#if viewMode==='sunburst'}
    <Sunburst items={tiles.map(r=>({...r,name:r.id==='other'?t('Other folders'):r.id==='self'?t('Files in this folder'):title(r)}))} total={tiles.reduce((sum,r)=>sum+r.bytes,0)} {size} {selected}
      choose={focusRow}
      canOpen={id=>{const row=tiles.find(r=>r.id===id);return !!(row&&(row.category||row.folder))}}
      open={id=>open(tiles.find(r=>r.id===id)!)}/>
   {:else}
    <Treemap items={tiles.map(r=>({...r,name:r.id==='other'?t('Other folders'):r.id==='self'?t('Files in this folder'):title(r)}))} total={tiles.reduce((sum,r)=>sum+r.bytes,0)} {size} {selected}
      choose={focusRow} open={id=>open(tiles.find(r=>r.id===id)!)}/>
   {/if}
   {/key}
  {/if}
 <h3>{title(current)}</h3>
 <div class={['xray-grid', { split: !!choice }]}>
 {#snippet rowEntry(r:Row,compact:boolean)}
  <div class={['entry', { chosen: selected===r.id, compact }]}>
   <button class="item" aria-pressed={selected===r.id} title={r.storageFlags?title(r)+' · '+usageLabel(r,size):title(r)} id={r.id} onfocus={()=>selected=r.id} onkeydown={e=>{
    if(e.altKey||tab!==0)return
    if(e.key==='Enter'&&(r.category||r.folder)){e.preventDefault();open(r);return}
    const step=['ArrowDown','ArrowRight'].includes(e.key)?1:['ArrowUp','ArrowLeft'].includes(e.key)?-1:0
    if(!step)return
    e.preventDefault()
    const buttons=Array.from(e.currentTarget.closest('.xray-grid')?.querySelectorAll<HTMLButtonElement>('button.item')??[])
    buttons[(buttons.indexOf(e.currentTarget)+step+buttons.length)%buttons.length]?.focus()
   }} onclick={()=>selected=r.id} ondblclick={()=>(r.category||r.folder)&&open(r)}>
    <span>{title(r)}</span>
    {#if r.category||tab===4}
     <svg width="26%" height="7"><rect rx="3" height="7" fill="currentColor" width={Math.max(0,Math.min(100,100*(tab===4?r.delta!:r.bytes)/((tab===4?page.rows[0].delta:disk?.branch.node.bytes)||1)))+'%'}/></svg>
    {/if}
    {#if r.date}<time>{new Date(r.date).toLocaleDateString(document.documentElement.lang)}</time>{/if}
    {#if r.fresh}<em class="delta-pill fresh">{t('New')}</em>{:else if r.delta}<em class={['delta-pill', { up: r.delta>0, down: r.delta<0 }]}>{signed(r.delta)}</em>{/if}
    <b>{size(r.bytes)}{#if !r.folder&&r.physical!=null&&r.physical<r.bytes} ({t('On disk')} {size(r.physical)}){/if}</b>
    {#if r.storageFlags}<small class="storage-marker" data-storage-marker>{markers(r.storageFlags)}</small>{/if}
   </button>
   {#if !compact&&selected===r.id&&tab>=2&&tab!==4&&!privacy&&!r.locked}
    <div class="file-actions">
     <button onclick={()=>action('shell.openApprovedLocation')}>{t('Explorer')}</button>
     <button onclick={()=>action('shell.copyPath')}>{t('Copy path')}</button>
     <button onclick={()=>action('disk.exclude')}>{t('Exclude')}</button>
     <button onclick={()=>run(async()=>{await perform('disk',[r.id]);disk=undefined;message=t('Quarantined · space not freed');await badge().catch(()=>{})})}>{t('Move to Quarantine')}</button>
    </div>
   {/if}
   {#if r.folder}<button aria-label={t('Explore')} onclick={()=>open(r)}><ChevronRight/></button>{/if}
  </div>
 {/snippet}
 {#if rows.length>80}
  <VirtualList bind:this={vlist} items={rows} itemHeight={44} height={360}>
   {#snippet row(r)}
    {@render rowEntry(r,true)}
   {/snippet}
  </VirtualList>
 {:else}
  <div class="list">
  {#each rows as r (r.id)}
   {@render rowEntry(r,false)}
  {:else}
   {#if tab===2&&(query.trim()||kind||extension||minSize||minAgeDays)}
    <div class="bar"><p role="status">{t('No matches')}</p><button type="button" onclick={()=>{query='';kind=extension='';minSize=minAgeDays=0}}>{t('Reset')}</button></div>
   {:else if tab===0&&treeQuery.trim()}
    <div class="bar"><p role="status">{t('No matches')}</p><button type="button" onclick={()=>treeQuery=''}>{t('Reset')}</button></div>
   {:else}<p>{t('No entries')}</p>{/if}
  {/each}
  </div>
 {/if}
 {#if choice}
  <aside class="xray-inspector" aria-label={t('Inspector')}>
   <div class="row" style="justify-content:space-between">
    <strong>{t('Inspector')}</strong>
    <button type="button" class="dismiss" aria-label={t('Close')} onclick={()=>selected=''}><X/></button>
   </div>
   <div class="xi-name">{title(choice)}</div>
   <div class="xi-grid">
    <div><small>{t('Logical size')}</small><b>{size(choice.bytes)}</b></div>
    <div><small>{t('Share of parent')}</small><b>{(100*choice.bytes/(current.bytes||1)).toFixed(1)}%</b></div>
    {#if choice.files!=null}<div><small>{t('Files')}</small><b>{choice.files.toLocaleString(document.documentElement.lang||'en')}</b></div>{/if}
    {#if choice.directories!=null}<div><small>{t('Folders')}</small><b>{choice.directories.toLocaleString(document.documentElement.lang||'en')}</b></div>{/if}
    {#if choice.physical!=null}<div><small>{t('On disk')}</small><b>{size(choice.physical)}</b></div>{/if}
    {#if choice.delta}<div><small>Δ</small><b>{signed(choice.delta)}</b></div>{/if}
    {#if choice.date}<div><small>{t('Date')}</small><b>{new Date(choice.date).toLocaleDateString(document.documentElement.lang)}</b></div>{/if}
   </div>
   {#if !privacy&&choice.category&&choice.extensions?.length}
    <div class="xi-exts">
     <small>{t('Top extensions in Other')}</small>
     <div class="ext-chips">
      {#each choice.extensions.slice(0,8) as item (item.ext)}
       {#if item.ext}
        <button type="button" class="ext-chip" onclick={()=>inspectOtherExtension(item.ext)}><code>{item.ext}</code><b>{size(item.bytes)}</b></button>
       {:else}
        <span class="ext-chip static"><span>{t('No extension')}</span><b>{size(item.bytes)}</b></span>
       {/if}
      {/each}
     </div>
    </div>
   {/if}
   <div class="xi-actions">
    {#if choice.category||choice.folder}<button class="primary" onclick={()=>choice&&open(choice)}>{t('Explore')}</button>{/if}
    {#if choice.folder&&onFindDuplicates&&!disabled&&!privacy}<button disabled={!!busy} onclick={()=>choice&&onFindDuplicates?.(choice.id)}>{t('Find duplicates here')}</button>{/if}
    {#if !privacy&&!choice.category&&!choice.locked}
     <button onclick={()=>action('shell.openApprovedLocation')}>{t('Show in Explorer')}</button>
     <button onclick={()=>action('shell.copyPath')}>{t('Copy path')}</button>
     <button onclick={()=>action('disk.exclude')}>{t('Exclude')}</button>
     {#if tab>=2&&tab!==4}<button onclick={()=>run(async()=>{await perform('disk',[choice.id]);disk=undefined;message=t('Quarantined · space not freed');await badge().catch(()=>{})})}>{t('Move to Quarantine')}</button>{/if}
    {/if}
   </div>
  </aside>
 {/if}
 </div>
 </article>
 <details class="breakdown">
  <summary>{t('Why disk properties differ')} · {t('Access denied')} {disk.breakdown.accessDenied} · {t('Skipped reparse points')} {disk.breakdown.reparseSkipped} · {t('Cloud-only')} {disk.breakdown.cloudOnly}</summary>
  <div>{t('Cloud-only')} {disk.breakdown.cloudOnly} · {t('Logical size')} {size(disk.breakdown.cloudLogical)} · {t('On disk')} {size(disk.breakdown.cloudPhysical)}</div>
  {#if (disk.breakdown.sparseCompressed??0)>0}
   <div>{t('Sparse / compressed')} {disk.breakdown.sparseCompressed} · {t('Logical size')} {size(disk.breakdown.sparseLogical??0)} · {t('On disk')} {size(disk.breakdown.sparsePhysical??0)}</div>
  {/if}
  {#if (disk.breakdown.hardlinkDuplicates??0)>0}
   <div>{t('Hard links deduplicated')} {disk.breakdown.hardlinkDuplicates} · {size(disk.breakdown.hardlinkSavedBytes??0)}</div>
  {/if}
  <small>{t('Volume usage explained')}</small>
 </details>
 {#if disk.cloud?.length}
  <details class="disk-extra"><summary>{t('Cloud-only')} ({disk.cloud.length}) · {t('Skipped to prevent download')}</summary>
   {#each disk.cloud as file}
    <p style="overflow-wrap:anywhere">{privacy?'••••':file.path} · {size(file.logical)} · {t('On disk')} {size(file.bytes)}</p>
   {/each}
  </details>
 {/if}
 {#if disk.largest}
 {#key refreshKey}
 <details class="disk-extra" ontoggle={e=>{if(e.currentTarget.open)snapshots()}}>
  <summary>{t('Snapshot Diff')} · ① → ②</summary>
  <div class="bar">
   <input aria-label={t("Snapshot")} maxlength="80" placeholder={t('Snapshot')} bind:value={label}/>
   <button disabled={!!busy||!label.trim()} onclick={()=>snapshots(true)}>{t('Save')}</button>
  </div>
  {#if shots.length}
   <p>{privacy?'••••':shots[0].path}</p>
   {#if shots.length===1}
    <p role="status">{t('One saved snapshot found. Scan the same folder again to compare.')}</p>
   {:else}
    <div class="bar">
     {#snippet options()}
      <option value="">—</option>
      {#each shots as s,i}
       <option value={s.id}>{privacy?'#'+(shots.length-i):s.name} · {new Date(s.date).toLocaleString(document.documentElement.lang)} · {size(s.bytes)}</option>
      {/each}
     {/snippet}
     <label>① <select bind:value={a} onchange={()=>diff=undefined} disabled={!!busy}>{@render options()}</select></label>
     <label>→ ② <select bind:value={b} onchange={()=>diff=undefined} disabled={!!busy}>{@render options()}</select></label>
     <button disabled={!!busy||!a||!b||a===b} onclick={()=>run(async()=>{diff=await call<Diff>('disk.diff',{a,b})})}>{t('Compare')}</button>
     {#if diff}<button disabled={!!busy} onclick={()=>{diff=undefined}}>{t('Clear')}</button>{/if}
    </div>
   {/if}
  {:else if shotsLoaded}
   <p role="status">{t('No saved folder snapshots yet. Analyze a folder to save a baseline snapshot.')}</p>
  {/if}
  {#if diff}
   <strong>Δ {signed(diff.delta)}</strong>
   {#each diff.groups as group,i}
    <details open={i===0}>
     <summary>{[t('Growth'),t('Freed'),t('New folders'),t('Removed folders')][i]} · {group.length}</summary>
     <div class="list">
      {#each group as item}
       <button class="item" disabled={!item.id||!!busy} onclick={()=>item.id&&show(0,0,[{id:item.id,name:item.path,bytes:0}])}>
        <span>{privacy?item.alias:item.path}</span><b>{signed(item.delta)}</b>
       </button>
      {:else}<p>{t('No entries')}</p>{/each}
     </div>
    </details>
   {/each}
  {/if}
 </details>
 {/key}
 {/if}
 <div class="bar export">
  <label><input type="checkbox" checked={privacy||redact} disabled={privacy} onchange={e=>redact=e.currentTarget.checked}/> {t('Hide personal data')}</label>
  <button disabled={!!busy} onclick={()=>report(true)}>{t('Copy report')} · {'Markdown'}</button>
  <button disabled={!!busy} onclick={()=>report(false)}>{t('Copy report')} · {'JSON'}</button>
 </div>
{:else if projects}
 <article>
  <div class="bar"><b>{t('Recoverable on this page')} · {size(visible.reduce((s,a)=>s+(a.needsGit&&!a.safe?0:a.eligible),0))}</b>
   {#each [0,30,90] as d}<button disabled={!!busy} class={{ active: days===d }} onclick={()=>{days=d;ids=[];result=undefined}}>{d?'> '+d+t(' days'):t('All')}</button>{/each}
   <button onclick={()=>ids=ids.length?[]:visible.filter(a=>!a.needsGit&&a.eligible&&!a.partial&&!a.kind.includes('venv')).map(a=>a.id)}>{ids.length?t('Clear'):t('Select page')}</button>
  </div>
  <p>{t('Eligible artifact folders include all contents. Sizes show recoverable / total.')}</p>
  {#each kinds as kind}
   <h3>{kind} · {size(visible.filter(a=>a.kind===kind).reduce((s,a)=>s+(a.needsGit&&!a.safe?0:a.eligible),0))}</h3>
   {#if kind.includes('venv')}<p>{t('Recreating an environment requires reinstalling dependencies.')}</p>{/if}
   {#each visible.filter(a=>a.kind===kind) as a}
    <label><input type="checkbox" disabled={!!busy||!a.eligible||a.partial||(a.needsGit&&!a.safe)} bind:group={ids} value={a.id}/>
     <span>{privacy?'••••':a.path}<br/><code>{a.restore}</code> · {a.days} {t('days inactive')} {a.modified?' · '+t('Date')+' '+new Date(a.modified).toLocaleDateString(document.documentElement.lang):''} {a.partial?t('· incomplete'):''}</span>
     <b>{size(a.eligible)} / {size(a.bytes)}</b>
    </label>
    {#if !privacy}<div class="bar">
     <button disabled={!!busy} onclick={()=>run(async()=>{a.safe=false;ids=ids.filter(id=>id!==a.id);const r=await call<{status:string,commit?:string,safe:boolean}>('dev.git',{scanId:projects!.scanId,id:a.id});a.git=r.status;a.safe=r.safe;a.commit=r.commit})}>{t('Git status')}</button>
     {#if a.needsGit&&!a.safe}<small>{t('Read only')}</small>{/if}
     {#if a.commit}<small>{t('Last commit')} · {new Date(a.commit).toLocaleDateString(document.documentElement.lang)}</small>{/if}
     {#if a.git}<span>{a.git==='unknown'?t('Unknown'):a.git.startsWith('dirty')?t('Uncommitted changes'):'✓'} {a.git.endsWith('-local')?t('No remote'):''}</span>{/if}
    </div>{/if}
   {/each}
  {:else}<p>{t('No matching projects on this page')}</p>{/each}
  {#if ids.length}<div class="action-dock">
   <div class="dock-start">
    <b>{ids.length} · {size(sum)}</b>
    <button disabled={!ids.length||!!busy} onclick={()=>execute(true)}>{t('Dry run')}</button>
   </div>
   <div class="dock-center">
    <button class="primary hero" disabled={!ids.length||!!busy} onclick={()=>execute(false)}>{t('Move to Quarantine')}</button>
   </div>
  </div>{/if}
 </article>
 <article><strong>WSL2 · {size(projects.containers.disks.reduce((s,n)=>s+n,0))} / Docker · {t('Read only')}</strong>
  {#if !privacy}<pre>{projects.containers.docker&&projects.containers.docker!=='unavailable'?projects.containers.docker:t('Docker unavailable')}</pre>{/if}
 </article>
{/if}
{#if count>50&&!(tab===2&&disk?.largest)}<div class="bar"><button aria-label={t("Previous page")} disabled={!!busy||!offset} onclick={()=>paginate(offset-50)}><ChevronLeft/></button>
 {offset+1}–{Math.min(count,offset+50)} / {count}<button aria-label={t("Next page")} disabled={!!busy||offset+50>=count} onclick={()=>paginate(offset+50)}><ChevronRight/></button></div>{/if}
{/if}
<style>
 .item:focus-visible{outline:2px solid var(--text);outline-offset:2px}
 .storage-marker{grid-column:1/-1;color:var(--text);overflow-wrap:anywhere;white-space:normal;text-align:start}
 .venv-results{min-width:0;margin-block:8px;overflow-wrap:anywhere}
 .venv-row{display:grid;grid-template-columns:auto minmax(0,1fr) auto;align-items:start;gap:8px;padding:6px 0}
 .venv-row small{display:block}
 .export{border:1px solid var(--hairline);background:var(--panel);border-radius:14px;padding:8px 14px;margin-top:8px}
 .breakdown,.disk-extra{text-align:left;margin:8px 0;padding:8px 14px;border:1px solid var(--hairline);background:var(--panel);border-radius:14px;line-height:1.5;overflow-wrap:anywhere}
 .toolbar-right{margin-left:auto;display:flex;align-items:center;gap:8px}
 .drives{display:grid;grid-template-columns:repeat(auto-fit,minmax(225px,1fr));gap:10px;margin:10px 0}
 .drives button{background:var(--panel);border:1px solid var(--hairline);box-shadow:var(--shadow);padding:18px;border-radius:16px;display:grid;text-align:left;justify-content:stretch;gap:6px;overflow-wrap:anywhere}
 .drives button:hover:not(:disabled){background:var(--hover)}
 progress{width:100%;height:7px;accent-color:#26b486}
 progress.warn{accent-color:#e09821}
 progress.critical{accent-color:#ef4959}
 summary{cursor:pointer;padding:8px;font-weight:600}
 select{max-width:min(36vw,400px)}

 .bar,h1,.entry,.summary-head{display:flex;align-items:center;gap:6px}
 .summary-head{justify-content:space-between;flex-wrap:wrap}
 .bar{flex-wrap:wrap;margin:10px 0}
 .bar.mapModes{padding:3px 6px 3px 12px;border-radius:12px;margin:0;gap:2px}
 .bar.mapModes strong{font-size:12.5px;color:var(--muted);margin-right:4px}
 .bar button{max-width:100%;overflow:hidden;text-overflow:ellipsis}
 article{margin:12px 0;padding:20px}
 .intro{padding:36px;background:var(--panel);border:1px solid var(--hairline)}
 .intro strong{padding:7px 13px;background:var(--surface-recessed);border:0;border-radius:999px;font-size:13px;color:var(--muted)}
 p,time,pre{color:var(--muted);font-size:14px}
 pre{overflow:auto}
 code,h3,.summary b{color:var(--mint);font-style:normal}
 .summary b{font-size:25px}
 .list{max-height:335px;overflow:auto;margin-top:16px}
 .drive-meter{display:flex;color:var(--mint);align-items:center}
 .file-filters{gap:6px}
 .file-filters select{min-width:72px;max-width:18%}
 .file-filters .extensions{max-width:23%}
 .file-search{flex:1 1 150px;min-width:125px}
 .file-actions{order:1;display:flex;flex-wrap:wrap;gap:6px;flex-basis:100%;padding:0 10px 10px}
 .entry{flex-wrap:wrap;border-bottom:1px solid var(--hairline)}
 .entry.compact{height:44px;flex-wrap:nowrap;overflow:hidden}
 .delta-pill{flex:none;font-style:normal;font-size:11px;font-weight:620;padding:2px 7px;border-radius:999px;white-space:nowrap;font-variant-numeric:tabular-nums}
 .delta-pill.fresh{background:color-mix(in srgb,var(--c-sky) 18%,transparent);color:var(--c-sky)}
 .delta-pill.up{background:color-mix(in srgb,var(--c-coral,#d9534f) 18%,transparent);color:var(--c-coral,#d9534f)}
 .delta-pill.down{background:color-mix(in srgb,var(--c-emerald) 18%,transparent);color:var(--c-emerald)}
 .filter-summary{margin:4px 0 8px}
 .chosen{background:var(--tint)}
 .item{flex:1;min-width:0;color:var(--ink);background:transparent}
 span{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;text-align:left}
 .drives span{white-space:normal;overflow-wrap:anywhere;text-overflow:clip;flex:none}
 label span{white-space:normal;overflow-wrap:anywhere}
 label b{width:auto}
 .item b{min-width:90px;text-align:right}
 .item time{white-space:nowrap}
 .item[aria-pressed=true] span{white-space:normal;overflow-wrap:anywhere}
 @media(max-width:1150px){.item{flex-wrap:wrap}.item span{flex-basis:40%}}
 svg{color:var(--blue)}
 .breadcrumbs .crumb.current{background:var(--tint);color:var(--mint);font-weight:620}
 .xray-grid{display:grid;grid-template-columns:minmax(0,1fr);gap:14px;align-items:start}
 .xray-grid.split{grid-template-columns:minmax(0,1fr) 290px}
 .xray-inspector{padding:16px;border-radius:14px;background:var(--surface-recessed);border:1px solid var(--hairline);display:flex;flex-direction:column;gap:10px;margin-top:16px}
 .xi-name{font-weight:650;font-size:15px;color:var(--ink);overflow-wrap:anywhere}
 .xi-grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px}
 .xi-grid div{padding:8px 10px;border-radius:10px;background:var(--panel);border:1px solid var(--hairline)}
 .xi-grid small{display:block;font-size:11.5px;margin-bottom:2px}
 .xi-grid b{font-size:13.5px;color:var(--ink)}
 .xi-actions{display:flex;flex-wrap:wrap;gap:6px}
 .other-exts,.xi-exts{display:flex;flex-direction:column;gap:6px;margin:8px 0 4px}
 .other-exts{padding:10px 12px;border-radius:12px;background:var(--surface-recessed);border:1px solid var(--hairline)}
 .other-exts small,.xi-exts small{font-size:12px;font-weight:600;color:var(--muted)}
 .ext-chips{display:flex;flex-wrap:wrap;gap:6px}
 .ext-chip{display:inline-flex;align-items:center;gap:6px;padding:4px 9px;border-radius:999px;font-size:12px;background:var(--panel);border:1px solid var(--hairline);color:var(--ink);min-height:0}
 .ext-chip:hover:not(.static){background:var(--tint);border-color:color-mix(in srgb,var(--mint) 40%,var(--hairline))}
 .ext-chip code{font-size:12px;color:var(--mint)}
 .ext-chip b{font-size:12px;font-weight:600;color:var(--ink)}
 .ext-chip.static{color:var(--muted)}
 .ext-chip.static span{flex:none}
 @media(max-width:960px){.xray-grid.split{grid-template-columns:minmax(0,1fr)}}
</style>
