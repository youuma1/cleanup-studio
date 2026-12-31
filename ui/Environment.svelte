<script lang="ts">
 import {onMount} from 'svelte'
 import {call,events} from './rpc'
 import {t} from './locale.svelte'
 let {busy=$bindable()}:{busy:string}=$props()
 const labels:Record<string,string>={clean:'Clean & Safe',dev:'Developer',gaming:'Gaming & Speed',privacy:'Fewer recommendations',minimal:'Minimalism',battery:'Laptop & Battery'}
 type EnvItem={id:string,status:string,localPin?:string|null,profilePin?:string|null}
 type MigrationDifference={id:string,before:string|null,after:string|null}
 type Summary={items:EnvItem[],differences?:MigrationDifference[],profiles:string[],rules:{mask:string,days:number,depth?:number}[],sets:number,pins:string[],skips:string[]}
 type AvailInfo={id:string,available:boolean,version?:string|null,publisher?:string|null}
 type QueueProgress={step:number,total:number,id:string,stage:string,percent?:number|null}
 type QueueResult={id:string,status:string,reason:string,retryable:boolean,detail?:string|null}
 type QueueReport={total:number,installed:number,failed:number,cancelled:number,results:QueueResult[]}
 let profiles=$state<string[]>([]),result=$state<Summary>(),message=$state(''),limit=$state(40)
 let selected=$state<string[]>([])
 let filter=$state<'all'|'missing'|'conflict'>('all')
 let availability=$state<Record<string,AvailInfo>>({})
 let queueProgress=$state<QueueProgress|null>(null)
 let queuePaused=$state(false)
 let report=$state<QueueReport|null>(null)

 const conflictCount=$derived((result?.items??[]).filter(x=>x.status==='Conflict').length)
 const missingCount=$derived((result?.items??[]).filter(x=>x.status==='Missing locally').length)
 const visibleItems=$derived.by(()=>{
  const list=result?.items??[]
  if(filter==='missing')return list.filter(x=>x.status==='Missing locally')
  if(filter==='conflict')return list.filter(x=>x.status==='Conflict')
  return list
 })
 const retryIds=$derived((report?.results??[]).filter(r=>r.retryable&&r.status!=='Completed'&&r.status!=='RebootRequired').map(r=>r.id))

 async function importRule(rule:Summary['rules'][number]){
  if(busy)return
  busy='environment'
  try{
   await call('filters.save',{id:'',name:rule.mask,days:rule.days,mask:rule.mask,depth:rule.depth??0,enabled:false})
   message=t('Saved')+' · '+t('Disabled')
  }catch(e){if(e!==-32800)message=t('Operation unavailable or failed')}finally{busy=''}
 }
 async function script(){
  if(busy)return
  busy='environment'
  try{if(await call<boolean>('env.script',{ids:selected}))message=t('Saved')}
  catch(e){if(e!==-32800)message=t('Operation unavailable or failed')}finally{busy=''}
 }
 async function checkOnline(){
  if(busy||!selected.length)return
  busy='environment';queueProgress=null;message=''
  try{
   const res=await call<{checkedItems:AvailInfo[]}>('env.check',{ids:selected.slice(0,50)})
   const next={...availability}
   for(const row of res.checkedItems??[])next[row.id]=row
   availability=next
   message=t('Check online')+' · '+(res.checkedItems?.length??0)
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy='';queueProgress=null}
 }
 async function installQueue(targetIds?:string[]){
  const ids=targetIds??selected
  if(busy||!ids.length)return
  busy='environment';queueProgress=null;queuePaused=false;report=null;message=''
  try{
   report=await call<QueueReport>('env.install',{ids:ids.slice(0,100)})
   message=t('Install selected packages')+' · '+report.installed+'/'+report.total
  }catch(e){message=e===-32800?t('Cancelled'):t('Operation unavailable or failed')}finally{busy='';queueProgress=null;queuePaused=false}
 }
 async function togglePause(){
  if(!queueProgress||busy!=='environment')return
  try{
   await call(queuePaused?'queue.resume':'queue.pause')
   queuePaused=!queuePaused
  }catch{message=t('Operation unavailable or failed')}
 }
 async function run(save:boolean){
  if(busy)return
  busy='environment';result=undefined;message='';limit=40;selected=[];filter='all';availability={};report=null;queueProgress=null
  try{
   result=save?await call<Summary>('env.export',{profiles}):await call<Summary>('env.preview')
   message=t(save?'Export preset':'Preview')
  }catch{message=t('Operation unavailable or failed')}finally{busy=''}
 }
 onMount(()=>{
  const onQueue=(e:Event)=>{if(busy==='environment')queueProgress=(e as CustomEvent).detail}
  events.addEventListener('env.queue',onQueue)
  return ()=>events.removeEventListener('env.queue',onQueue)
 })
</script>
<details>
 <summary>{t('Environment')} · {t('Preview')}</summary>
 <p>{t('WinGet inventory, pins, skipped versions and simple masks (*.ext). Preview only. Availability is not checked.')}</p>
 <fieldset disabled={!!busy}><legend>{t('Quick profiles')}</legend>
  {#each Object.entries(labels) as [key,label]}<label><input type="checkbox" value={key} bind:group={profiles}/> {t(label)}</label>{/each}
 </fieldset>
 <div class="actions">
  <button disabled={!!busy} onclick={()=>run(true)}>{t('Export preset')}</button>
  <button disabled={!!busy} onclick={()=>run(false)}>{t('Import preset')} · {t('Preview')}</button>
 </div>
 {#if result?.differences?.length}
  <details data-migration-diff>
   <summary>{t('New')} {result.differences.filter(d=>d.before===null).length} · {t('Changed')} {result.differences.filter(d=>d.before!==null).length}</summary>
   {#each result.differences.slice(0,limit) as d (d.id)}
    <p>{d.id} · {d.before===null?t('New')+(d.after?' · '+d.after:''):d.before+' → '+(d.after??'—')}</p>
   {/each}
   {#if result.differences.length>limit}<button onclick={()=>limit+=40}>{t('Next page')}</button>{/if}
  </details>
 {/if}
 {#if queueProgress&&busy==='environment'}
  <div class="queue-bar" role="status" aria-live="polite">
   <span>{queueProgress.step}/{queueProgress.total} · <b>{queueProgress.id}</b> · {queuePaused?t('Paused'):queueProgress.stage==='checking'?t('Checking…'):t('Installing')}{#if queueProgress.percent!=null} ({queueProgress.percent}%){/if}</span>
   <button type="button" onclick={togglePause}>{queuePaused?t('Resume'):t('Pause')}</button>
   <button type="button" onclick={()=>call('cancel')}>{t('Cancel')}</button>
  </div>
 {/if}
 <div role="status">{busy==='environment'&&!queueProgress?t('Checking…'):message}</div>
 {#if report}
  <div class="report-card" role="status">
   <div class="actions">
    <strong>{t('Migration report')} · {report.installed}/{report.total}</strong>
    {#if report.failed>0}<span class="pill-badge warn">{t('Failed')}: {report.failed}</span>{/if}
    {#if report.cancelled>0}<span class="pill-badge">{t('Cancelled')}: {report.cancelled}</span>{/if}
    {#if retryIds.length}<button type="button" disabled={!!busy} onclick={()=>installQueue(retryIds)}>{t('Retry')} ({retryIds.length})</button>{/if}
   </div>
   {#each report.results as r}
    <div class="entry">
     <b>{r.id}</b>
     <span>{r.status==='Completed'||r.status==='RebootRequired'?t('Success'):r.status==='Cancelled'?t('Cancelled'):t('Failed')}{#if r.detail} · {r.detail}{/if}</span>
    </div>
   {/each}
  </div>
 {/if}
 {#if result}
  <p>{t('Quick profiles')} · {result.profiles.map(x=>t(labels[x])).join(', ')||'—'} · {t('Cleanup')} × {result.sets}</p>
  <p>{t('Custom cleanup rules')} · {result.rules.map(r=>r.mask+' > '+r.days+' · '+t('Subfolder depth')+' '+(r.depth??0)).join(', ')||'—'}</p>
  {#each result.rules as rule}
   <button disabled={!!busy} onclick={()=>importRule(rule)}>{t('Choose folder')} · {rule.mask} · {rule.days} · {t('Disabled')}</button>
  {/each}
  <p>{t('Pinned')} · {result.pins.join(', ')||'—'}</p><p>{t('Skipped')} · {result.skips.join(', ')||'—'}</p>
  <div class="actions">
   <button type="button" class={{ active: filter==='all' }} onclick={()=>{filter='all';limit=40}}>{t('All')} ({result.items.length})</button>
   <button type="button" class={{ active: filter==='missing' }} onclick={()=>{filter='missing';limit=40}}>{t('Missing locally')} ({missingCount})</button>
   {#if conflictCount>0}<button type="button" class={{ active: filter==='conflict' }} onclick={()=>{filter='conflict';limit=40}}>{t('Conflict')} ({conflictCount})</button>{/if}
  </div>
  <div class="actions">
   <button class="primary" disabled={!!busy||!selected.length||selected.length>100} onclick={()=>installQueue()}>{t('Install selected packages')} ({selected.length})</button>
   <button disabled={!!busy||!selected.length||selected.length>50} onclick={checkOnline}>{t('Check online')} ({Math.min(selected.length,50)})</button>
   <button disabled={!!busy||!selected.length||selected.length>500} onclick={script}>{t('Save install script (.ps1)')} ({selected.length})</button>
  </div>
  {#each visibleItems.slice(limit-40,limit) as item}
   {const avail=$derived(availability[item.id])}
   <div class="entry">
    <label>
     {#if item.status==='Missing locally'}<input type="checkbox" value={item.id} bind:group={selected}/>{/if}
     <b>{item.id}</b>
    </label>
    <span class="meta-end">
     {#if item.status==='Conflict'}<small>{item.localPin||'*'} ↔ {item.profilePin||'—'}</small>{/if}
     {#if avail}<span class="pill-badge" style:--tone={avail.available?'var(--c-emerald)':'var(--c-coral)'}>{avail.available?(avail.version||t('Available')):t('Unavailable')}</span>{/if}
     <span>{t(item.status)}</span>
    </span>
   </div>
  {/each}
   {#if limit>40}<button onclick={()=>limit-=40}>{t('Previous page')}</button>{/if}
  {#if visibleItems.length>limit}<button onclick={()=>limit+=40}>+ {visibleItems.length-limit}</button>{/if}
 {/if}
</details>
<style>
 details{width:100%;overflow-wrap:anywhere}
 summary{font-weight:600;cursor:pointer}
 fieldset,.actions,.entry,.queue-bar,.meta-end{display:flex;flex-wrap:wrap;align-items:center;gap:8px 14px;padding:8px 0;border:none}
 .entry{justify-content:space-between;border-top:1px solid var(--hairline,var(--border))}
 .queue-bar,.report-card{padding:10px 12px;border-radius:10px;border:1px solid var(--hairline,var(--border));background:var(--surface-recessed);margin:6px 0}
 label{display:flex;align-items:center;gap:5px}
</style>
