<script lang="ts">
 import {onMount} from 'svelte'
 import {HardDrive,ShieldCheck,Copy,AlertTriangle,RefreshCw,Layers,Cpu,X} from '@lucide/svelte'
 import {call} from './rpc'
 import QuickActions from './QuickActions.svelte'
 import {t} from './locale.svelte'

 type DevItem={
  id:string,
  category:'vhdx'|'developer'|'engine'|'shader',
  platform:string,
  label?:string,
  name:string,
  path:string,
  bytes:number,
  allocatedBytes?:number|null,
  availability?:string,
  files:number,
  readOnly:boolean,
  canQuarantine:boolean,
  reasonCode:string,
  commands:string[],
  samples:string[]
 }
 type DockerRow={type:string,total:string,active:string,size:string,reclaimable:string,reclaimableBytes:number}
 type InspectResult={
  scanId:string,
  dockerSummary:string|null,
  dockerRows?:DockerRow[],
  totalVhdxBytes:number,
  totalCacheBytes:number,
  skipped:number,
  errors:number,
  rows:DevItem[]
 }
 type Outcome={declined?:boolean,bytes:number,quarantined:number,skipped:number,seconds:number}

 let {focus="",privacy,size,badge,busy=$bindable(),disabled=false}:{
  focus?:string,
  privacy:boolean,
  size:(n:number)=>string,
  badge:()=>Promise<void>,
  busy:string,
  disabled?:boolean
 }=$props()

 let data=$state<InspectResult>()
 let selected=$state<string[]>([])
 let message=$state('')
 let outcome=$state<Outcome>()
 let copied=$state('')
 let copyTimer:number|undefined
 onMount(()=>()=>clearTimeout(copyTimer))

 let vhdxRows=$derived((data?.rows??[]).filter(r=>r.category==='vhdx'&&(!focus||focus==='virtual')))
 let cacheFilter=$state<'all'|'developer'|'engine'|'shader'>('all')
 let allCacheRows=$derived((data?.rows??[]).filter(r=>r.category!=='vhdx'&&(!focus||r.category===focus)))
 let cacheRows=$derived(cacheFilter==='all'?allCacheRows:allCacheRows.filter(r=>r.category===cacheFilter))
 let dockerReclaimable=$derived((data?.dockerRows??[]).reduce((s,d)=>s+(d.reclaimableBytes??0),0))
 let selectedBytes=$derived(cacheRows.filter(r=>selected.includes(r.id)).reduce((s,r)=>s+r.bytes,0))
 function devTone(cat:string){
  if(cat==='vhdx')return 'var(--c-cyan)'
  if(cat==='shader')return 'var(--c-amber)'
  if(cat==='engine')return 'var(--c-violet)'
  return 'var(--c-emerald)'
 }

 function reasonText(code:string){
  if(code==='vhdx-growth')return t('Virtual disks expand dynamically and do not shrink automatically after deleting files inside Linux or Docker.')
  if(code==='shader-recompile')return t('Games and graphics apps may recompile shaders on next launch, causing brief stutter.')
  if(code==='engine-ddc')return t('Rebuildable engine cache. Game saves, projects, and mods are excluded.')
  if(code==='overlapping-cache')return t('This folder overlaps another cache. Review both paths before removing files manually.')
  if(code==='ai-radar-ref')return t('Read-only reference tracked in AI Radar (not double-counted here).')
  return t('Rebuildable build cache. Projects and source files are not touched.')
 }

 async function inspect(){
  if(busy||disabled)return
  busy='dev-inspect';message='';outcome=undefined;selected=[];data=undefined
  try{
   data=await call<InspectResult>('dev.inspect')
  }catch(e){
   message=e===-32800?t('Cancelled'):t('Inspection unavailable. Check folder access.')
  }finally{busy=''}
 }

 async function copyCommand(cmd:string){
  try{
   await call('share',{text:cmd})
   copied=cmd
   clearTimeout(copyTimer)
   copyTimer=window.setTimeout(()=>{if(copied===cmd)copied=''},2000)
  }catch{message=t('Copy failed')}
 }

 async function quarantine(){
  if(busy||disabled||!data||!selected.length)return
  busy='dev-inspect';message='';outcome=undefined
  try{
   const plan=await call<{planId:string}>('dev.inspect.prepare',{scanId:data.scanId,ids:selected})
   const res=await call<Outcome>('dev.inspect.execute',{planId:plan.planId})
   if(res.declined){message=t('Cancelled');return}
   outcome=res
   selected=[]
   await badge()
   data=await call<InspectResult>('dev.inspect')
  }catch(e){
   selected=[];data=undefined
  if(!outcome)await badge()
  message=outcome?t('Operation unavailable. Check access and scan again.'):e===-32800?t('Cancelled'):t('Operation unavailable. Check access and scan again.')
  }finally{busy=''}
 }
</script>

<article class="intro-box">
 <div class="head">
  <div>
   <h2><Layers/>{t('Docker, WSL2, Developer & Shader Storage')}</h2>
   <p>{t('On-demand inspection. Virtual disks (.vhdx) are strictly read-only with safe maintenance commands. Rebuildable caches can be previewed and moved to Quarantine.')}</p>
  </div>
  <button class="primary" disabled={!!busy||disabled} onclick={inspect}><RefreshCw/>{data?t('Rescan'):t('Inspect storage')}</button>
 </div>
</article>

{#if message}<p role="status">{message}</p>{/if}

{#if outcome&&!outcome.declined}
 <article class="result" role="status">
  <ShieldCheck/>
  <div>
   <h2>{t('Quarantined ')+size(outcome.bytes)}</h2>
   <div>{t('Items moved')}: {outcome.quarantined}{#if outcome.skipped>0}{' · '}{t('Skipped')}: {outcome.skipped}{/if}</div>
  </div>
  <button class="dismiss" aria-label={t('Dismiss')} title={t('Dismiss')} onclick={()=>outcome=undefined}><X/></button>
 </article>
{/if}

{#if data}
 <div class="bar">
  <b>WSL2 / Docker: {size(data.totalVhdxBytes)}</b>
  <b>{t('Rebuildable caches')}: {size(data.totalCacheBytes)}</b>
  <small>{t('Skipped')}: {data.skipped} · {t('Errors')}: {data.errors}</small>
 </div>

 <article>
  <h3><HardDrive/>Docker & WSL2 · {t('Read only')}</h3>
  <p class="note">{t('Virtual disks (.vhdx) are never included in cleanup, deletion, move, or auto-compaction plans. Use the maintenance commands below manually.')}</p>
  {#each vhdxRows as item (item.id)}
   {const allocPct=$derived(item.allocatedBytes!=null&&item.bytes>0?Math.min(100,Math.max(4,Math.round(100*item.allocatedBytes/item.bytes))):0)}
   <div class="vhdx-card">
    <div class="row-top">
     <span class="pill-badge" style:--tone="var(--c-cyan)">{item.platform}</span>
     <span class="tag ro">{t('Read only')}</span>
     <strong>{privacy?'••••':(item.label??item.name)}</strong>
     {#if !privacy}<QuickActions id={item.id}/>{/if}
     <b>{size(item.bytes)}</b>
    </div>
    <small>{privacy?'••••':item.path}</small>
    {#if allocPct>0}<div class="alloc-bar" aria-hidden="true"><i style:width={allocPct+'%'}></i></div>{/if}
    <small>{t('Size on disk')}: {item.allocatedBytes==null?'—':size(item.allocatedBytes)} · {item.availability==='available'?t('Disk available'):item.availability==='busy'?t('Disk busy'):t('Status unknown')}</small>
    <div class="cmds">
     {#each item.commands as cmd}
      <button onclick={()=>copyCommand(cmd)} title={t('Copy command')}>
       <code>{cmd}</code>
       <Copy/>
       {#if copied===cmd}<em>{t('Copied')}</em>{/if}
      </button>
     {/each}
    </div>
   </div>
  {:else}
   <p>{t('No Docker Desktop or WSL2 virtual disks detected.')}</p>
  {/each}
  {#if !privacy&&(data.dockerRows?.length??0)>0}
   <div class="vhdx-card">
    <div class="row-top">
     <span class="pill-badge" style:--tone="var(--c-sky)">Docker</span>
     <span class="tag ro">{t('Read only')}</span>
     {#if dockerReclaimable>0}<b>{t('Reclaimable')}: {size(dockerReclaimable)}</b>{/if}
    </div>
    {#each data.dockerRows! as d}
     <div class="row-top">
      <strong>{d.type}</strong>
      <small>{d.active}/{d.total}</small>
      <span>{d.size}</span>
      <small>{d.reclaimable}</small>
     </div>
    {/each}
    <div class="cmds">
     {#each ['docker system df','docker builder prune','docker image prune'] as cmd}
      <button onclick={()=>copyCommand(cmd)} title={t('Copy command')}>
       <code>{cmd}</code><Copy/>{#if copied===cmd}<em>{t('Copied')}</em>{/if}
      </button>
     {/each}
    </div>
   </div>
  {:else if !privacy&&data.dockerSummary&&data.dockerSummary!=='unavailable'}
   <pre>{data.dockerSummary}</pre>
  {/if}
 </article>

 <article>
  <h3><Cpu/>{t('Developer, Engine & Shader Caches')}</h3>
  {#if allCacheRows.length}
   <div class="bar">
    <div class="segmented" role="group" aria-label={t('Filter')}>
     {#each [['all',t('All')],['developer',t('Package caches')],['engine',t('Engines')],['shader',t('Shaders')]] as [k,lbl]}
      <button type="button" class={{ active: cacheFilter===k }} aria-pressed={cacheFilter===k} onclick={()=>{cacheFilter=k as any;selected=[]}}>{lbl}</button>
     {/each}
    </div>
    {#if cacheRows.length&&!selected.length}<button disabled={!!busy} onclick={()=>selected=cacheRows.filter(r=>r.canQuarantine).map(r=>r.id)}>{t('Select all')}</button>{/if}
   </div>
   <div class="cache-list">
    {#each cacheRows as item (item.id)}
     <div class="cache-row">
      <div class="cache-line">
       <label>
        <input type="checkbox" disabled={!!busy||!item.canQuarantine} bind:group={selected} value={item.id}/>
        <div class="meta">
         <div class="row-top">
          <strong>{item.label??item.name}</strong>
          <span class="pill-badge" style:--tone={devTone(item.category)}>{item.platform}</span>
          {#if item.category==='shader'}<span class="tag warn-tag"><AlertTriangle/>{t('Shader recompile warning')}</span>{/if}
          {#if item.readOnly}<span class="tag ro">{t('Read only')}</span>{/if}
         </div>
         <small>{privacy?'••••':item.path} · {item.files}</small>
         <p class="reason">{reasonText(item.reasonCode)}</p>
        </div>
       </label>
       <div class="cache-end">
        {#if !privacy}<QuickActions id={item.id}/>{/if}
        <b>{size(item.bytes)}</b>
       </div>
      </div>
      {#if !privacy&&item.samples.length}
       <details>
        <summary>{t('Preview')} · {item.samples.length}</summary>
        {#each item.samples as sample}<p>{sample}</p>{/each}
       </details>
      {/if}
     </div>
    {/each}
   </div>
   {#if selected.length}<div class="action-dock">
    <div class="dock-start">
     <b>{selected.length} · {size(selectedBytes)}</b>
     <button disabled={!!busy} onclick={()=>selected=[]}>{t('Clear')}</button>
    </div>
    <div class="dock-center">
     <button class="primary hero" disabled={!selected.length||!!busy} onclick={quarantine}>
      <ShieldCheck/>{t('Move to Quarantine')}
     </button>
    </div>
   </div>{/if}
  {:else}
   <p>{t('No rebuildable developer, engine, or shader caches found.')}</p>
  {/if}
 </article>
{/if}

<style>
 .intro-box{margin:12px 0;padding:20px}
 .head,.bar,.row-top,.cmds{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 .head{justify-content:space-between}
 .head h2{margin:0 0 6px;display:flex;align-items:center;gap:8px;font-size:19px}
 .bar{margin:10px 0}
 .bar small{margin-left:auto}
 article{margin:12px 0;padding:20px}
 h3{display:flex;align-items:center;gap:8px;margin:0 0 8px;color:var(--mint);font-size:15px}
 .note,.reason{font-size:13px;color:var(--muted);margin:4px 0 8px}
 .vhdx-card{padding:14px 16px;border:1px solid var(--hairline);border-radius:14px;margin:10px 0;background:var(--surface-recessed)}
 .alloc-bar{height:5px;border-radius:99px;background:var(--panel);overflow:hidden;margin:8px 0 4px}
 .alloc-bar i{display:block;height:100%;border-radius:99px;background:linear-gradient(90deg,var(--c-cyan),var(--blue))}
 .vhdx-card small{display:block;margin-top:4px;overflow-wrap:anywhere}
 .row-top strong{font-size:15px;overflow-wrap:anywhere}
 .row-top b{margin-left:auto}
 .cmds button{padding:6px 10px;border:0;background:var(--hover);color:var(--ink);font-size:13px}
 .cmds code{font-size:12px;color:var(--mint)}
 .cmds em{font-style:normal;color:var(--mint);font-size:12px}
 .tag{font-size:11px;padding:2px 8px;border-radius:999px;background:var(--tint);color:var(--mint);font-weight:600;display:inline-flex;align-items:center;gap:4px}
 .tag.ro{background:var(--hover);color:var(--muted)}
 .tag.warn-tag{background:var(--hover);color:var(--blue)}
 .cache-row{border-top:1px solid var(--hairline)}
 .cache-row:first-child{border-top:none}
 .cache-line{display:flex;align-items:center;gap:10px;flex-wrap:wrap}
 .cache-line label{flex:1 1 280px;min-width:0}
 .cache-end{display:flex;align-items:center;gap:8px;margin-left:auto;flex:none}
 .cache-end b{min-width:86px;text-align:right;font-weight:620}
 .meta{flex:1;min-width:0}
 .meta small{display:block;overflow-wrap:anywhere;margin-top:2px}
 pre{overflow:auto;font-size:13px;color:var(--muted);margin-top:12px}
</style>
