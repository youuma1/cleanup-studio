<script lang="ts">
 import {confirmationKeys} from './confirmation'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'
 import {Download,ExternalLink,PinOff,FileOutput,Info,RefreshCw,Trash2} from '@lucide/svelte'
 import Tweaks from './Tweaks.svelte'
 import {onMount} from 'svelte'
 import {call,events} from './rpc'
 let {mode,privacy,ru,size,busy=$bindable(),badge}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,badge:()=>Promise<void>}=$props()
 type Row={pinsUnknown?:boolean,reversible?:boolean,manager?:string,id:string,name:string,publisher?:string,label?:string,info?:string,date?:string,sort?:string,bytes:number,files:number,days:number,reason?:string,refresh?:string,blocked?:boolean,on?:boolean,admin?:boolean,broken?:boolean,critical?:boolean,privacy?:boolean,saved?:boolean,conflict?:boolean,risk?:string,key?:string,error?:boolean,idText?:string,installed?:string,available?:string,source?:string,scope?:string,pinned?:boolean}
 type Listing={rows:Row[],worker:string,state?:string,detail?:string,partial?:boolean,storage?:{label:string,hint:string,status:string,bytes:number|null,drive:string}[],readiness?:{label:string,key:string,status:string,count:number|null}[]}
 type UpdateResult={id?:string,key?:string,name:string,state:string,code?:number,success?:boolean}
 import {t} from './locale.svelte'
 type Batch={name:string,error?:string,reason?:string,rows:Row[]}
 type MissingSource={name:string,reason:string}
 let extended=$state(false),source=$state(''),manual=$state(false)
 let batches=$state.raw<Batch[]>([])
 let missing=$state.raw<MissingSource[]>([])
 const sourceBatch=$derived(source?batches.find(b=>b.name===source):undefined)
 const selectedReason=$derived(sourceBatch?.reason??'')
 const failedSources=$derived(batches.filter(b=>b.error==='Failed'||b.error==='TimedOut').map(b=>b.name))
 const isManual=(r:Row)=>!!r.manager&&r.manager!=='WinGet'&&!r.available
 function receive(batch:Batch){
  batches=[...batches.filter(b=>b.name!==batch.name),batch]
  rows=batches.flatMap(b=>b.rows)
 }
 function center(){
  extended=!extended
  return open('winget')
 }
 let current=$state<{step:number,total:number,name:string,key?:string}>()
 $effect(()=>{
  const update=(e:Event)=>current=(e as CustomEvent).detail
  events.addEventListener('package',update)
  return ()=>events.removeEventListener('package',update)
 })
 const mask=(s:string)=>privacy?'••••••':s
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
 let showSystem=$state(false)
 const matched=$derived.by(()=>{
  const matches=searchMatcher(query)
  return rows.filter(x=>matches((x.label??x.name)+' '+(x.info??'')+' '+(x.idText??'')+' '+(x.source??'')+' '+(x.manager??'')))
 })
 const protectedCount=$derived(matched.filter(x=>x.risk==='protected').length)
 const startupMatch=(x:Row,k:string)=>k==='all'||(k==='broken'?x.broken:k==='on'?x.on:!x.on)
 const visible=$derived.by(()=>{
  const list=matched.filter(x=>{
   if(tab==='winget')return (!extended||isManual(x)===manual&&(!source||source===x.manager))&&
    (wingetFilter==='all'||(wingetFilter==='pinned'?!!x.pinned:!x.pinned))
   if(tab==='appx')return showSystem||x.risk!=='protected'
   return tab!=='startup'||startupMatch(x,filter)
  })
  if(tab==='appx')list.sort((a,b)=>Number(a.risk==='protected')-Number(b.risk==='protected'))
  if(tab==='apps')list.sort((a,b)=>order==='size'?b.bytes-a.bytes:order==='date'?(b.sort??'').localeCompare(a.sort??''):a.name.localeCompare(b.name))
  return list
 })
 async function run(fn:()=>Promise<void>,copy=false){
  if(busy)return
  busy='hub';note=details='';refreshError=false
  try{await fn()}catch(e){note=e===-32800?t('Cancelled'):copy?t('Copy failed'):t('Operation unavailable or failed')}
  finally{current=undefined;busy='';loading=false}
 }
 function reset(key:string){
  tab=key;query='';filter='all';wingetFilter='all';picked=[];rows=[];data=undefined
 }
 async function load(key:string){
  reset(key);source='';manual=false;batches=[];missing=[];if(key==='tweaks')return
  loading=true
  if(key==='winget'&&extended){
   const onBatch=(e:Event)=>receive((e as CustomEvent<Batch>).detail)
   events.addEventListener('source.ready',onBatch)
   try{
    const response=await call<{batches:Batch[],missing?:MissingSource[]}>('hub.list',{tab:'center',unknown})
    batches=response.batches
    missing=response.missing??[]
    rows=batches.flatMap(b=>b.rows)
    data={worker:'',rows:[],state:actionable.length?'updates':'current'}
   }catch(e){rows=[];batches=[];missing=[];throw e}
   finally{events.removeEventListener('source.ready',onBatch);loading=false}
   return
  }
  const result=await call<Row[]|Listing>('hub.list',{tab:key,unknown})
  if(Array.isArray(result))rows=result
  else {
   data=result
   rows=key==='winget'?result.rows.filter(x=>!x.installed||x.installed.trim()!==x.available?.trim()):result.rows
   if(key==='winget'&&result.state==='updates'&&!rows.length)data.state='current'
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
 function retryFailedSources(){
  const retry=failedSources
  if(!retry.length||busy)return
  return run(async()=>{
   loading=true
   const onBatch=(e:Event)=>receive((e as CustomEvent<Batch>).detail)
   events.addEventListener('source.ready',onBatch)
   try{
    const response=await call<{batches:Batch[],missing?:MissingSource[]}>('hub.list',{tab:'center',unknown,sources:retry})
    for(const b of response.batches)receive(b)
    if(response.missing)missing=response.missing
    data={worker:'',rows:[],state:actionable.length?'updates':'current'}
   }finally{events.removeEventListener('source.ready',onBatch);loading=false}
  })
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
 const unpinnedVisible=$derived(visible.filter(x=>!x.pinsUnknown&&!x.pinned&&known(x.installed)&&known(x.available)))
 function known(value?:string){
  return !!value?.trim()&&!['unknown','неизвестно','—','-','?'].includes(value.trim().toLowerCase())
 }
 function eligible(x:Row){return tab==='left'||tab==='winget'&&!x.pinsUnknown&&!(x.pinned&&x.manager&&x.manager!=='WinGet')||tab==='appx'&&x.risk==='safe'}
 const selection=$derived.by(()=>{
  const ids=new Set(picked)
  return ids.size?visible.filter(x=>eligible(x)&&ids.has(x.id)):[]
 })
 async function act(action:string,ids=selection.map(x=>x.id),single=false){
  if(!ids.length)return
  if(busy||confirmation?.open)return
  if(action==='update'){
   const wanted=new Set(ids)
   confirmRows=rows.filter(x=>wanted.has(x.id))
   if(extended||!single||confirmRows.length!==1||confirmRows[0].pinsUnknown||confirmRows[0].pinned||!known(confirmRows[0].installed)||!known(confirmRows[0].available)){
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
  return run(async()=>{
   const plan=await call<{planId:string}>('hub.prepare',{action,ids})
   const result=await call<any>('hub.execute',{planId:plan.planId,...(action==='update'?{confirmed:true}:{})})
   if(action==='update'){current=undefined;results=result.results??[]}
   if(action==='show'){details=mask(result.details);return}
   if(action==='copy'){note=t('Copied');return}
   if(action==='uninstall'){
    reset('left')
    rows=result.rows??[]
    note=t('Post-uninstall scan')
    if(result.scanFailed)refreshError=true
    return
   }
   note=(result?.historySaved===false?t('History')+' · '+t('Failed'):t('Completed'))+(result?.done==null?'':' · '+result.done+' / '+ids.length)
   if(action==='export')return
   picked=[];confirmRows=[]
   if(action==='update'){
    if(tab==='winget'){
     try{await load('winget')}catch{refreshError=true}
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
 let pending='',pendingQuery='',focusNonce=$state(0)
 function flushPending(){
   if(!pending)return
   const target=pending,q=pendingQuery
   pending='';pendingQuery=''
   const applyQuery=()=>{if(q){query=q;focusNonce++}}
   if(target===tab)applyQuery()
   else void open(target).then(applyQuery)
 }
 export function jump(key:string,value:string){
   pending=key==='item'?'tweaks':value
   pendingQuery=key==='item'?value:''
   if(!busy)flushPending()
 }
 onMount(()=>{void open(mode).then(flushPending)})
</script>
<div class="heading"><h1>{mode==='apps'?t('Apps'):labels[mode]}</h1>
 {#if tabs.length}
  <div class="segmented hub-tabs">{#each tabs as key}
   <button disabled={!!busy} class={{active:key===tab||key==='winget'&&wing}} aria-pressed={key===tab||key==='winget'&&wing} onclick={()=>open(key)} aria-label={labels[key]}>{labels[key]}{#if key==='winget'&&tab==='winget'&&data?.state!=='missing'&&data?.state!=='error'} · {actionable.length}{/if}</button>
  {/each}</div>
 {/if}
 {#if tab==='winget'}
    <div class="wg-summary-actions">
     <button class="scope" disabled={!!busy} aria-pressed={extended} onclick={center}>{extended?'WinGet':t('Scan all sources')}</button>
     <details {@attach attachMenu} class="more">
      <summary aria-label={t('Settings')}>•••</summary>
      <div class="menu">
       {#each ['pins','history'] as key}<button disabled={!!busy} onclick={()=>open(key)}>{labels[key]}</button>{/each}
       <label><input disabled={!!busy} type="checkbox" checked={unknown} onchange={()=>{unknown=!unknown;open(tab)}}/>{t('Include unknown versions')}</label>
       <button disabled={!data||!!busy||extended} onclick={()=>act('export',[data!.worker])}><FileOutput/>{t('Export software')}</button>
       <button disabled={!!busy} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void copyDiagnostics()}}><FileOutput/>{t('Copy diagnostics')}</button>
      </div>
     </details>
     {#if !manual}<button type="button" class="primary active" disabled={!!busy||!unpinnedVisible.length} onclick={()=>act('update',unpinnedVisible.map(x=>x.id))}><Download/>{t('Update all')} · {unpinnedVisible.length}</button>{/if}
     <button type="button" class="wg-check" aria-label={t('Check again')} title={t('Check again')} disabled={!!busy} onclick={()=>open('winget')}><RefreshCw/></button>
    </div>
 {:else if tab!=='tweaks'}<button disabled={!!busy} title={t('Refresh')} aria-label={t('Refresh')} onclick={()=>open(tab)}><RefreshCw/></button>{/if}</div>
 {#if busy&&!current&&!(extended&&loading&&tab==='winget')}<article class="meter" aria-live="polite">{loading?(labels[tab]??t('Apps'))+' · '+t('Scanning…'):t('Working…')}<button onclick={()=>call('cancel')}>{t('Cancel')}</button><progress aria-label={t('Progress')}></progress></article>{#if loading}<div class="skeleton"></div>{/if}{/if}
<dialog {@attach confirmationKeys} bind:this={confirmation} aria-label={t('Update')}>
 <form method="dialog">
  <strong>{tab==='history'?t('Undo'):t('Update')} ({confirmRows.length})?</strong>
  {#if extended||tab==='history'}<p>{t('Managers contact registries and may run install scripts.')}</p>{/if}
  {#each confirmRows as x}<p>{mask(x.name)} · {x.source} · {x.installed}{x.available?' → '+x.available:''}{#if x.pinsUnknown}<span class="pill-badge">{t('Pinned')} · {t('Unknown')}</span>{:else if x.pinned} <span class="pill-badge">{t('Pinned')}</span>{/if}</p>{/each}
  <div class="confirm-actions"><button value="no">{t('Cancel')}</button><button class="active" value="yes">{tab==='history'?t('Undo'):t('Update')}</button></div>
 </form>
</dialog>
{#if tab==='winget'&&extended}
 <div class="sources" aria-live="polite">
  <button disabled={!!busy&&!loading} aria-pressed={!source&&!manual} onclick={()=>{source='';manual=false;picked=[];wingetFilter='all'}}>{t('All')} · {actionable.length}</button>
  {#each batches as b (b.name)}
   <button class={{issue:!!b.error}} aria-pressed={source===b.name} disabled={!!busy&&!loading}
    onclick={()=>{source=source===b.name?'':b.name;manual=!!source&&b.rows.some(isManual);picked=[];wingetFilter='all'}}>
    {b.name} <b>{b.rows.length}</b>{#if b.error} · {t(b.error)}{/if}
   </button>
  {/each}
  {#if tools.length}<button disabled={!!busy&&!loading} aria-pressed={manual&&!source} onclick={()=>{manual=true;source='';picked=[];wingetFilter='all'}}>{t('On demand')} · {tools.length}</button>{/if}
  {#if !loading&&failedSources.length}<button class="issue" data-retry-sources disabled={!!busy} onclick={retryFailedSources}><RefreshCw/>{t('Retry failed sources')} · {failedSources.length}</button>{/if}
  {#if loading}<button onclick={()=>call('cancel')}>{t('Checking…')} · {t('Cancel')}</button>{/if}
 </div>
 {#if manual}<p class="wg-warn">{t('No version comparison. The manager checks when you update.')}</p>{/if}
 {#if selectedReason}<p class="wg-warn">{t(selectedReason)}</p>{/if}
 {#if !loading&&missing.length}
  <details class="source-diag" data-source-diag>
   <summary>{t('Unavailable sources')} · {missing.length}</summary>
   <div class="source-diag-list">
    {#each missing as item (item.name)}
     <div class="source-diag-row"><b>{item.name}</b><span>{t(item.reason)}</span></div>
    {/each}
   </div>
  </details>
 {/if}
{/if}
<fieldset disabled={!!busy&&!current}>
 {#if results.length&&(tab==='history'||tab==='winget')}
  <article class="wg-results" data-update-results aria-live="polite">
   <strong>{failedResults.length?t('Update failed')+' · '+failedResults.length+' / '+results.length:t('Completed')+' · '+results.length+' / '+results.length}</strong>
   {#each results as result}
    <p>{mask(result.name)} · {t(result.state)} {result.code?'0x'+(result.code>>>0).toString(16):''}</p>
   {/each}
   {#if failedResults.length&&tab==='winget'}<button type="button" class="primary active" onclick={retryFailed}><RefreshCw/>{t('Retry')} · {failedResults.length}</button>{/if}
  </article>
 {/if}
 {#if tab==='tweaks'}<Tweaks {privacy} {focusNonce} bind:busy bind:query/>{:else}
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
     {#if !manual&&visible.length&&!selection.length}<button disabled={wingetFilter!=='pinned'&&!unpinnedVisible.length} onclick={()=>picked=(wingetFilter==='pinned'?visible.filter(eligible):unpinnedVisible).map(x=>x.id)}>{t('Select all')}</button>{/if}
     <input class="field" data-search aria-label={t('Search')} type={privacy?'password':'search'} placeholder={t('Search')} bind:value={query} oninput={()=>picked=[]}/>
     {#if !manual}<div class="segmented" role="group" aria-label={t('Source')}>
      <button type="button" class={{ active: wingetFilter==='all' }} aria-pressed={wingetFilter==='all'} onclick={()=>wingetFilter='all'}>{t('All')}</button>
      <button type="button" class={{ active: wingetFilter==='pinned' }} aria-pressed={wingetFilter==='pinned'} onclick={()=>wingetFilter='pinned'}>{t('Pinned')}</button>
      <button type="button" class={{ active: wingetFilter==='unpinned' }} aria-pressed={wingetFilter==='unpinned'} onclick={()=>wingetFilter='unpinned'}>{t('Not pinned')}</button>
     </div>{/if}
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
   {#if tab==='apps'}<select aria-label={t("Sort by")} bind:value={order}><option value="name">{t('Name')}</option><option value="date">{t('Date')}</option><option value="size">{t('Size')}</option></select>
    {:else if tab==='startup'}
    <div class="segmented" data-startup-filters>
     {#each ['all','on','off','broken'] as k}
      <button class={{ active: filter===k }} aria-pressed={filter===k} onclick={()=>filter=k}>{labels[k]} · {matched.filter(x=>startupMatch(x,k)).length}</button>
     {/each}
    </div>
   {/if}
  </div>
  {#if tab==='appx'}
   <label><input class="switch" type="checkbox" role="switch" aria-checked={showSystem} bind:checked={showSystem}/>{t('Show Windows system packages')} ({protectedCount})</label>
   <p>{t('Only safe packages can be removed. Reinstall via Store or WinGet.')}</p>{/if}
 {/if}
 {#if tab==='startup'}<p>{t('CompanyName comes from file metadata. The signature is unchecked.')}</p>{/if}
 {#if note}<article role="status">{note}</article>{/if}
 {#if refreshError}<p role="alert">{t('Operation unavailable. Check access and scan again.')}</p>{/if}
 {#if details}<article><button onclick={()=>details=''}>{t('Close')}</button><pre>{mask(details)}</pre></article>{/if}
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
    {#if ru&&!privacy&&data.detail}<p class="wg-diagnostic">{data.detail}</p>{/if}
    <button type="button" class="primary active" onclick={()=>open('winget')}><RefreshCw/>{t('Retry')}</button>
   </article>
  {:else if visible.length}
   <div class="wg-list">
    {#each visible as x,i (x.id)}
     <div class={{'wg-card':true,pinned:!!x.pinned}}>
      {#if !manual}<input type="checkbox" disabled={!!busy||!eligible(x)} aria-label={t('Select')} value={x.id} bind:group={picked}/>{/if}
      <span class="app-avatar" style:--tone={avatarTone(x.name)} aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
      <div class="wg-main">
       <div class="wg-title"><b>{mask(x.name)}</b>{#if x.pinsUnknown}<span class="pill-badge">{t('Pinned')} · {t('Unknown')}</span>{:else if x.pinned}<span class="pill-badge">{t('Pinned')}</span>{/if}</div>
       <p class="wg-meta">{mask([x.idText===x.name?undefined:x.idText??x.key,x.source].filter(known).join(' · '))}</p>
      </div>
      <p class="wg-version">{#if manual}{x.installed}{:else if known(x.installed)&&known(x.available)}<span class="old">{x.installed}</span><span aria-hidden="true">→</span><span class="new">{x.available}</span>{:else}{known(x.installed)?x.installed:t('Unknown')} · {known(x.available)?x.available:t('Unknown')}{/if}</p>
      <div class="wg-actions">
       {#if current&&(current.key?current.key===x.key:current.name===x.name)}
        <div class="inline-progress" role="status">{current.step} / {current.total}<progress aria-label={t('Progress')}></progress></div>
        <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
       {:else}
        <details {@attach attachMenu} class="more">
         <summary aria-label={t('Details')+' · '+mask(x.name)}>•••</summary>
         <div class="menu">
          {#if !x.manager||x.manager==='WinGet'}
           <button disabled={!!busy} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('show',[x.id])}}><Info/>{t('Details')}</button>
           <button disabled={!!busy||!!x.pinned} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('pin',[x.id])}}>{x.pinned?t('Pinned'):t('Pin')}</button>
          {/if}
          <button disabled={!!busy||!!(x.pinned&&x.manager&&x.manager!=='WinGet')} onclick={e=>{(e.currentTarget as HTMLElement).closest('details')?.removeAttribute('open');void act('copy',[x.id])}}><FileOutput/>{t('Copy command')}</button>
         </div>
        </details>
        <button type="button" disabled={!!busy||!!(x.pinned&&x.manager&&x.manager!=='WinGet')} class="primary active wg-update" onclick={()=>act('update',[x.id],true)}><Download/>{t('Update')}</button>
       {/if}
      </div>
     </div>
    {/each}
   </div>
  {:else if extended&&!busy&&sourceBatch&&!sourceBatch.rows.length}
   <p role="status">{sourceBatch.name} · {sourceBatch.error?t(sourceBatch.error):t('No updates were found. Check again later or include unknown versions.')}</p>
  {:else if rows.length>0&&!busy&&(actionable.length||source||manual||query)}
   <article class="empty-card"><Illustration kind="search"/><p role="status">{t('No matches')}</p>
    <button type="button" onclick={()=>{picked=[];source='';manual=false;query='';wingetFilter='all'}}>{t('Reset')}</button></article>
  {:else if extended&&!busy&&(!batches.length||batches.some(b=>b.error)||source||manual)}
   <p role="status">{!batches.length?t('Unavailable'):batches.some(b=>b.error)?t('Partial list: some rows could not be read.'):t('No matches')}</p>
  {:else if data?.state==='current'&&!busy}
   <article class="empty-card" data-winget-state="current">
    <Illustration kind="vault"/>
    <h2>{t('All apps are up to date')}</h2>
    <p role="status">{t('No updates were found. Check again later or include unknown versions.')}</p>
    <button type="button" class="primary active" onclick={()=>open('winget')}><RefreshCw/>{t('Check again')}</button>
   </article>
  {/if}
 {:else if visible.length}<article>
 {#each visible as x,i (x.id)}
  {#if tab==='startup'&&x.info?.split(' · ')[0]!==visible[i-1]?.info?.split(' · ')[0]}
   <h3>{mask(x.info?.split(' · ')[0]??t('Startup'))}</h3>
  {/if}
  <div class="entry">
   {#if eligible(x)}
    {#if !manual}<input type="checkbox" disabled={!!busy||!eligible(x)} aria-label={t('Select')} value={x.id} bind:group={picked}/>{/if}
   {/if}
   {#if tab!=='storage'}
    <span class="app-avatar" style:--tone={avatarTone(x.name)} aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
   {/if}
    <div class="text"><b>{tab==='storage'?x.name:mask(tab==='startup'&&x.name.includes('\\')?(x.publisher?.trim()||t('Startup')):x.name)}</b>
     {#if x.info}<p class={{'startup-detail':tab==='startup'}} title={mask(x.info)}>{mask(tab==='startup'&&x.name.includes('\\')?x.name+' · '+x.info:x.info)}</p>{/if}
    {#if x.reason}<p>{t(x.reason)}</p>{:else if x.refresh}<p>{t(x.refresh)}</p>{/if}
    {#if x.date}<p>{x.date}</p>{/if}
    {#if x.files!=null}<p>{t('Items')} · {x.files} {x.days!=null?' · '+x.days+t(' days'):''}</p>{/if}
   </div>
   {#if x.bytes!=null}<span>{x.bytes<0||(tab==='apps'&&!x.bytes)?'—':size(x.bytes)}</span>{/if}
   {#if tab==='apps'}
    {#if x.blocked}
     <button class="row-btn" onclick={()=>run(async()=>{await call('readiness.open',{key:'apps'})})} title={t('Settings')}><ExternalLink/>{t('Settings')}</button>
    {:else}
     <button class="row-btn danger-subtle" onclick={()=>act('uninstall',[x.id])}><Trash2/>{t('Uninstall')}</button>
    {/if}
   {:else if tab==='pins'}<button class="row-btn" onclick={()=>act('unpin',[x.id])}><PinOff/>{t('Unpin')}</button>
   {:else if tab==='history'}{x.on?t('Success'):t('Failed')}
    {#if x.reversible}<button disabled={!!busy} onclick={()=>act('update',[x.id])}>{t('Undo')} · {x.available}</button>{/if}
   {:else if tab==='startup'}
    <div class="startup-ctrl">
     {#if x.broken}<span class="badge warn">{labels.broken}</span>{/if}
     {#if x.critical}<span class="badge critical">{t('Critical')}</span>{:else if x.admin}<span class="badge uac">HKLM · UAC</span>{/if}
     <label class="toggle" title={x.critical?t('Protected system startup entry'):x.on?t('Disable startup item'):t('Enable startup item')}>
      <input type="checkbox" role="switch" class="switch" checked={!!x.on} aria-checked={!!x.on} disabled={x.critical||!!busy} aria-label={mask(x.name)} onchange={e=>{e.currentTarget.checked=!!x.on;void act('toggle',[x.id])}}/>
      <span class={{ on: x.on }}>{x.on?labels.on:labels.off}</span>
     </label>
    </div>
   {:else if tab==='appx'}{labels[x.risk!]}
{/if}
  </div>
 {/each}
 </article>{:else if !busy&&!note&&tab!=='storage'}
 <article class="empty-card">
  <Illustration kind="search"/>
  {#if tab==='appx'&&!showSystem&&protectedCount}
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
 .sources{display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin:4px 0 12px}
 .sources button,.scope{min-height:34px;background:var(--panel);border:1px solid var(--hairline);font-size:13px;border-radius:12px}
 .sources b{color:var(--muted);font-variant-numeric:tabular-nums}
 .sources button[aria-pressed=true]{color:var(--mint);background:var(--tint);border-color:currentColor}
 .sources .issue{border-style:dashed}
 .source-diag{margin:0 0 12px;padding:8px 12px;background:var(--panel);border:1px solid var(--hairline);border-radius:12px;font-size:12.5px}
 .source-diag summary{cursor:pointer;color:var(--muted);font-weight:600}
 .source-diag-list{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:6px 14px;margin-top:8px}
 .source-diag-row{display:flex;align-items:baseline;justify-content:space-between;gap:8px;min-width:0;overflow-wrap:anywhere}
 .source-diag-row b{font-size:12.5px;white-space:nowrap}
 .source-diag-row span{color:var(--muted);font-size:12px;text-align:right;overflow-wrap:anywhere}
 .wg-version{overflow-wrap:anywhere}
 dialog form{max-height:70vh;overflow:auto}
 dialog .confirm-actions{position:sticky;bottom:0;background:var(--panel)}

 .heading>button{margin-left:auto}
 .searchbar{position:sticky;top:0;background:color-mix(in srgb,var(--bg) 88%,transparent);backdrop-filter:blur(12px);z-index:2;padding:10px 0}
 .searchbar .field{flex:1 1 200px;min-width:120px;width:auto}
 .row-btn{padding:6px 11px;font-size:12.5px;border-radius:10px;background:var(--surface-recessed);color:var(--ink)}
 .row-btn:hover:not(:disabled){background:var(--hover)}
 .row-btn.danger-subtle:hover:not(:disabled){background:color-mix(in srgb,#e58268 18%,var(--panel));color:#e58268}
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
 .wg-controls .field{flex:1 1 220px;min-width:0;width:auto}
 .wg-warn{margin:0;padding:8px 12px;border-radius:10px;background:var(--tint);color:var(--ink);font-size:12.5px}
 .wg-list{display:flex;flex-direction:column;gap:0;margin:12px 0;border-radius:16px;background:var(--panel)}
 .wg-card{display:flex;flex-wrap:wrap;align-items:center;gap:12px;padding:12px 16px;border:0;border-radius:0;background:none}
 .wg-card+.wg-card{border-top:1px solid var(--hairline)}
 .wg-card.pinned{border-color:var(--hairline)}
 .wg-main{flex:1 1 175px;min-width:0;display:flex;flex-direction:column;gap:3px}
 .wg-title{display:flex;flex-wrap:wrap;align-items:center;gap:8px;min-width:0}
 .wg-title b{font-size:14.5px;overflow-wrap:anywhere}
 .wg-meta{margin:0;font-size:12.5px;color:var(--muted);white-space:normal;overflow-wrap:anywhere}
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
 .inline-progress{display:grid;gap:4px;min-width:100px}
 .inline-progress progress{width:110px}
 .startup-detail{white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
 @media(max-width:1040px){
  .wg-card{gap:8px;padding:10px}
  .wg-actions{min-width:174px}
  .wg-version{flex-basis:135px}
  .wg-update{min-width:90px;padding:8px 12px}
 }
</style>
