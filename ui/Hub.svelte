<script lang="ts">
 import {confirmationKeys} from './confirmation'
 import {searchMatcher} from './command-search'
 import Illustration from './Illustration.svelte'
 import {Download,ExternalLink,PinOff,FileOutput,Info,RefreshCw,Trash2} from '@lucide/svelte'
 import Tweaks from './Tweaks.svelte'
 import {onMount} from 'svelte'
 import {call,events} from './rpc'
 let {mode,privacy,ru,size,busy=$bindable(),badge}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,badge:()=>Promise<void>}=$props()
 type Row={id:string,name:string,label?:string,info?:string,date?:string,sort?:string,bytes:number,files:number,days:number,reason?:string,refresh?:string,blocked?:boolean,on?:boolean,admin?:boolean,broken?:boolean,critical?:boolean,privacy?:boolean,saved?:boolean,conflict?:boolean,risk?:string,key?:string,error?:boolean}
 type Listing={rows:Row[],worker:string,storage?:{label:string,hint:string,status:string,bytes:number|null,drive:string}[],readiness?:{label:string,key:string,status:string,count:number|null}[]}
 import {t} from './locale.svelte'
 let current=$state<{step:number,total:number,name:string}>()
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
 let picked=$state<string[]>([]),note=$state(''),refreshError=$state(false),details=$state(''),loading=$state(false)
 import {labelsFor} from './labels'
 const labels=$derived(labelsFor(t))
 const tabs=$derived(mode==='apps'?['apps','winget','left']:mode==='tweaks'?['tweaks','appx']:[])
 const wing=$derived(['winget','pins','history'].includes(tab))
 let showSystem=$state(false)
 const protectedCount=$derived(rows.filter(x=>x.risk==='protected').length)
 const visible=$derived.by(()=>{
  const matches=searchMatcher(query)
  const list=rows.filter(x=>(tab!=='appx'||showSystem||x.risk!=='protected')&&matches((x.label??x.name)+' '+(x.info??''))&&
   (filter==='all'||(filter==='broken'?x.broken:filter==='on'?x.on:!x.on)))
  if(tab==='appx')list.sort((a,b)=>Number(a.risk==='protected')-Number(b.risk==='protected'))
  if(tab==='apps')list.sort((a,b)=>order==='size'?b.bytes-a.bytes:order==='date'?(b.sort??'').localeCompare(a.sort??''):a.name.localeCompare(b.name))
  return list
 })
 async function run(fn:()=>Promise<void>){
  if(busy)return
  busy='hub';note=details='';refreshError=false
  try{await fn()}catch(e){note=e===-32800?t('Cancelled'):t('Operation unavailable or failed')+' · '+e}
  finally{current=undefined;busy='';loading=false}
 }
 function reset(key:string){
  tab=key;query='';filter='all';picked=[];rows=[];data=undefined
 }
 async function load(key:string){
  reset(key);if(key==='tweaks')return
  loading=true
  const result=await call<Row[]|Listing>('hub.list',{tab:key,unknown})
  if(Array.isArray(result))rows=result
  else {data=result;rows=result.rows}
  loading=false
 }
 function open(key:string){return run(()=>load(key))}
 function retry(){
  const latest=new Map([...rows].reverse().map(x=>[x.key,x.on]))
  return run(async()=>{
   await load('winget')
   picked=rows.filter(x=>!x.on&&latest.get(x.key)===false).map(x=>x.id)
   if(!picked.length)note=t('No failed updates available')
  })
 }
 let confirmation:HTMLDialogElement
 let results=$state<{name:string,state:string,code?:number}[]>([])
 function eligible(x:Row){return tab==='left'||tab==='winget'&&!x.on||tab==='appx'&&x.risk==='safe'}
 const selection=$derived.by(()=>{
  const ids=new Set(picked)
  return ids.size?visible.filter(x=>eligible(x)&&ids.has(x.id)):[]
 })
 async function act(action:string,ids=selection.map(x=>x.id)){
  if(!ids.length)return
  if(busy||confirmation.open)return
  if(action==='update'){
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
  return run(async()=>{
   const plan=await call<{planId:string}>('hub.prepare',{action,ids})
   const result=await call<any>('hub.execute',{planId:plan.planId,...(action==='update'?{confirmed:true}:{})})
   if(action==='update')results=result.results
   if(action==='show'){details=mask(result.details);return}
   if(action==='uninstall'){
    reset('left')
    rows=result.rows??[]
    note=t('Post-uninstall scan')
    if(result.scanFailed)refreshError=true
    return
   }
   note=(result?.historySaved===false?t('History')+' · '+t('Failed'):t('Completed'))+(result?.done==null?'':' · '+result.done+' / '+ids.length)
   if(action==='export')return
   picked=[];rows=[];data=undefined
   if(action==='move')await badge().catch(()=>{})
   try{await load(action==='update'?'history':tab)}
   catch{refreshError=true}
  })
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
 {#if tab!=='tweaks'}<button disabled={!!busy} onclick={()=>open(tab)}><RefreshCw/>{t('Refresh')}</button>{/if}</div>
 {#if busy}<article class="meter" aria-live="polite">{current?current.step+' / '+current.total+' · '+mask(current.name):loading?(labels[tab]??t('Apps'))+' · '+t('Scanning…'):t('Working…')}<button onclick={()=>call('cancel')}>{t('Cancel')}</button><progress aria-label={t('Progress')}></progress></article>{#if loading}<div class="skeleton"></div>{/if}{/if}
<dialog {@attach confirmationKeys} bind:this={confirmation} aria-label={t('Update')}>
 <form method="dialog">
  <strong>{t('Update')} ({selection.length})?</strong>
  {#each selection as x}<p>{mask(x.name)}</p>{/each}
  <div class="confirm-actions"><button value="no">{t('Cancel')}</button><button class="active" value="yes">{t('Update')}</button></div>
 </form>
</dialog>
<fieldset disabled={!!busy}>
 {#if tab==='history'&&results.length}
  <article aria-live="polite">{#each results as result}
   <p>{mask(result.name)} · {t(result.state)} {result.code?'0x'+(result.code>>>0).toString(16):''}</p>
  {/each}</article>
 {/if}
 {#if tabs.length}<div class="bar"><div class="segmented">{#each tabs as key}
  <button class={{ active: key===tab||key==='winget'&&wing }} aria-pressed={key===tab||key==='winget'&&wing} onclick={()=>open(key)}>{labels[key]}</button>
 {/each}</div></div>{/if}
 {#if tab==='tweaks'}<Tweaks {privacy} {focusNonce} bind:busy bind:query/>{:else}
 {#if wing}<div class="bar packages">
  <div class="segmented">{#each ['winget','pins','history'] as key}<button class={{ active: tab===key }} aria-pressed={tab===key} onclick={()=>open(key)}>{labels[key]}</button>{/each}</div>
  {#if tab==='winget'}
   <label><input class="switch" type="checkbox" role="switch" aria-checked={unknown} title="--include-unknown" checked={unknown} onchange={()=>{unknown=!unknown;open(tab)}}/>{t('Include unknown versions')}</label>
   <button class="subtle-action" disabled={!data} onclick={()=>act('export',[data!.worker])}><FileOutput/>{t('Export software')}</button>
  {:else if tab==='history'}<button onclick={retry}>{t('Retry failed')}</button>{/if}
 </div>{/if}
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
 {:else}
  <div class="bar searchbar">
   <input class="field" aria-label={t("Search")} type={privacy?'password':'search'} placeholder={t('Search')} bind:value={query} oninput={()=>picked=[]}/>{#if tab!=='history'}<b>{visible.length.toLocaleString(document.documentElement.lang)}</b>{/if}
   {#if tab==='apps'}<select aria-label={t("Sort by")} bind:value={order}><option value="name">{t('Name')}</option><option value="date">{t('Date')}</option><option value="size">{t('Size')}</option></select>
   {:else if tab==='startup'}<div class="segmented">{#each ['all','on','off','broken'] as k}<button class={{ active: filter===k }} aria-pressed={filter===k} onclick={()=>filter=k}>{labels[k]}</button>{/each}</div>
   {/if}
  </div>
  {#if tab==='appx'}
   <label><input class="switch" type="checkbox" role="switch" aria-checked={showSystem} bind:checked={showSystem}/>{t('Show Windows system packages')} ({protectedCount})</label>
   <p>{t('Only safe packages can be removed. Reinstall via Store or WinGet.')}</p>{/if}
 {/if}
 {#if tab==='startup'}<p>{t('CompanyName comes from file metadata. The signature is unchecked.')}</p>{/if}
 {#if note}<article role="status">{note}</article>{/if}
 {#if refreshError}<p role="alert">{t('Operation unavailable. Check access and scan again.')}</p>{/if}
 {#if details}<article><button onclick={()=>details=''}>{t('Close')}</button><pre>{details}</pre></article>{/if}
 {#if visible.length}<article>
 {#each visible as x (x.id)}
  <div class="entry">
   {#if eligible(x)}
    <input type="checkbox" aria-label={t('Select')} value={x.id} bind:group={picked}/>
   {/if}
   {#if tab!=='storage'}
    <span class="app-avatar" style:--tone={avatarTone(x.name)} aria-hidden="true">{privacy?'••':monogram(x.name)}</span>
   {/if}
    <div class="text"><b>{tab==='storage'?x.name:mask(x.name)}</b>
     {#if x.info}<p>{mask(x.info)}</p>{/if}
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
   {:else if tab==='winget'}
    <button class="row-btn" onclick={()=>act('show',[x.id])}><Info/>{t('Details')}</button>
    <button class="row-btn" disabled={x.on} onclick={()=>act('pin',[x.id])}>{x.on?t('Pinned'):t('Pin')}</button>
   {:else if tab==='pins'}<button class="row-btn" onclick={()=>act('unpin',[x.id])}><PinOff/>{t('Unpin')}</button>
   {:else if tab==='history'}{x.on?t('Success'):t('Failed')}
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
  {#if rows.length>0&&(query.trim()||filter!=='all')}
   <p role="status">{t('No matches')}</p>
   <button type="button" onclick={()=>{picked=[];query='';filter='all'}}>{t('Reset')}</button>
  {:else}
   <p>{t('No results')}</p>
  {/if}
 </article>
{/if}
 {#if tab==='winget'||tab==='left'||tab==='appx'}
  {const allEligible=$derived(visible.filter(eligible))}
  <div class="action-dock">
   <div class="dock-start">
    <b>{selection.length} / {allEligible.length}</b>
    <button disabled={!!busy||!allEligible.length} onclick={()=>picked=selection.length===allEligible.length?[]:allEligible.map(x=>x.id)}>
     {selection.length&&selection.length===allEligible.length?t('Clear'):t('Select all')}
    </button>
   </div>
   <div class="dock-center">
    {#if tab==='winget'}
     <button class="primary hero active update-cta" disabled={!selection.length} onclick={()=>act('update')}><Download/>{t('Update')} · {selection.length}</button>
    {:else}
     <button class="primary hero active" disabled={!selection.length} onclick={()=>act(tab==='left'?'move':'remove')}><Trash2/>{tab==='left'?t('Move to Quarantine'):t('Remove')} · {selection.length}</button>
    {/if}
   </div>
  </div>
 {/if}
{/if}
</fieldset>
<style>
 .heading>button{margin-left:auto}
 .searchbar{position:sticky;top:0;background:color-mix(in srgb,var(--bg) 88%,transparent);backdrop-filter:blur(12px);z-index:2;padding:10px 0}
 .searchbar .field{flex:1 1 200px;min-width:120px;width:auto}
 .row-btn{padding:6px 11px;font-size:12.5px;border-radius:10px;background:var(--surface-recessed);color:var(--ink)}
 .row-btn:hover:not(:disabled){background:var(--hover)}
 .row-btn.danger-subtle:hover:not(:disabled){background:color-mix(in srgb,#e58268 18%,var(--panel));color:#e58268}
 .empty-card{padding:32px 24px;text-align:center;display:flex;flex-direction:column;align-items:center;gap:10px}
 .empty-card p{margin:0;font-size:14px}
 .app-avatar{flex:none;display:grid;place-items:center;width:36px;height:36px;border-radius:10px;font-size:12px;font-weight:700;background:color-mix(in srgb,var(--tone,var(--mint)) 16%,var(--surface-recessed));color:var(--tone,var(--mint));border:1px solid color-mix(in srgb,var(--tone,var(--mint)) 28%,transparent)}
 .packages{display:flex;align-items:center;flex-wrap:wrap;gap:10px}
 .packages label{font-size:13px}
 .packages .subtle-action{margin-left:auto;background:var(--surface-recessed);color:var(--muted);font-size:12.5px;padding:6px 12px}
 .packages .subtle-action:hover:not(:disabled){color:var(--ink);background:var(--hover)}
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
</style>
