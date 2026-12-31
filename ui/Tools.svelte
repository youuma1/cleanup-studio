<script lang="ts">
 import {ChevronLeft,ChevronRight,Copy as CopyIcon,FolderOpen,RefreshCw,LockOpen,ShieldCheck,RotateCcw,Trash2} from '@lucide/svelte'
 import FolderPreview from './FolderPreview.svelte'
 import Illustration from './Illustration.svelte'
 import {confirmationKeys} from './confirmation'
 import {onMount,tick} from 'svelte'
 import {call,events,perform,type PerformResult} from './rpc'
 import {searchMatcher} from './command-search'
 import {canAutoPickByDate,parseDuplicateTimestamp,selectDuplicatesByStrategy,type DuplicateGroup,type DuplicateStrategy} from './duplicate-selection'
 let unresolved=$state(false)
 let feedback=$state('')
 type Entry={count:number,files:number,old14:boolean,old30:boolean,grouped:boolean,id:string,name:string,kind:string,bytes:number,date:string,expired:boolean}
 type Group=DuplicateGroup
 type Target={id:string,name:string,rows:{id:string,name:string,pid:number,path:string,allowed:boolean}[]}
 let {mode,privacy,lang,size,busy=$bindable(),count=$bindable(),badge,onNavigate}:{mode:string,privacy:boolean,lang:string,size:(n:number)=>string,busy:string,count:number|null,badge:()=>Promise<void>,onNavigate?:(next:string)=>void}=$props()
 import {t} from './locale.svelte'
 const mask=(s:string)=>privacy?'••••••':s
 let entries=$state.raw<Entry[]>([]),query=$state(''),kind=$state(''),ids=$state.raw<string[]>([])
 let order=$state('date')
 let review=$state.raw<{action:string,rows:Entry[],days:number}>()
 type PurgeResult={delta:number|null,purged:number,entriesDeleted:number,locked:number,unverified:number,failed:number,notProcessed:number,results:{id:string,status:string,reason:string,entries:number}[],labels:Record<string,string>}
 let purgeProgress=$state.raw<{done:number,total:number,deleted:number,deletedFiles?:number,deletedBytes?:number}>()
 let purgeResult=$state.raw<PurgeResult>()
 let purgeFailedRows=$derived(purgeResult?.results??[])
 const total=(rows:Entry[],key:'count'|'files'|'bytes')=>rows.reduce((n,e)=>n+e[key],0)
 const relative=$derived(new Intl.RelativeTimeFormat(lang,{numeric:'auto'}))
 const dateTime=$derived(new Intl.DateTimeFormat(lang,{dateStyle:'short',timeStyle:'short'}))
 function when(date:string){
  const stamp=Date.parse(date)
  if(!Number.isFinite(stamp))return t('Unknown')
  return relative.format(-Math.floor((Date.now()-stamp)/86400000),'day')+' · '+dateTime.format(stamp)
 }
 const days=(n:number)=>new Intl.NumberFormat(lang,{style:'unit',unit:'day',unitDisplay:'long'}).format(n)
 let groups=$state<Group[]>(),file=$state<Target>(),error=$state('')
 let expiredOnly=$state(false)
 let filtered=$derived(!!(query.trim()||kind||expiredOnly))
 let expiredCount=$derived(entries.filter(e=>e.expired).length)
 let visible=$derived.by(()=>{
  const term=privacy?'':query
  const matches=searchMatcher(term)
  return entries.filter(e=>(!expiredOnly||e.expired)&&(!kind||kind===e.kind)&&matches(e.name??''))
   .sort((a,b)=>order==='bytes'?b.bytes-a.bytes:(b.date??'').localeCompare(a.date??''))
 })
 const pageSize=100,batchSize=4096,dupPageSize=30
 let stopping=$state(false)
 let offset=$state(0),previewOffset=$state(0),dupOffset=$state(0)
 $effect(()=>{void groups;dupOffset=0})
 let rows=$derived(review?.rows??visible)
 let start=$derived(review?previewOffset:offset)
 let page=$derived(rows.slice(start,start+pageSize))
 function turn(delta:number){
  if(review)previewOffset=Math.max(0,Math.min(previewOffset+delta,Math.floor((rows.length-1)/pageSize)*pageSize))
  else offset=Math.max(0,Math.min(offset+delta,Math.floor((rows.length-1)/pageSize)*pageSize))
 }
 let chosen=$derived(new Set(ids))
 let selection=$derived(visible.filter(e=>chosen.has(e.id)))
 const eligible=(e:Entry,n:number)=>n===14?e.old14:e.old30
 function chooseId(id:string,checked:boolean){
  ids=checked?[...ids,id]:ids.filter(value=>value!==id)
 }
 function resetSelection(){ids=[];review=undefined;offset=0}
 function selectPage(){
  const keep=visible.filter(e=>chosen.has(e.id)).map(e=>e.id)
  ids=[...new Set([...keep,...page.map(e=>e.id)])]
 }
 function reasonText(status:string,reason:string){
  if(status==='locked')return t('Item is in use. Close apps using these files and try again.')
  if(status==='unverified')return t('Could not verify')
  if(status==='notProcessed')return t('Cancelled')
  return t('Operation incomplete. Check permissions and rescan.')
 }
 let purgeDialog=$state<HTMLDialogElement>(null!)
 let cancelButton=$state<HTMLButtonElement>()
 let reviewTrigger:HTMLElement|null=null
 async function cancelReview(){
  purgeDialog.close()
  review=undefined
  await tick()
  reviewTrigger?.focus()
 }
 async function previewPurge(trigger:HTMLElement,n=0,explicit?:Entry[]){
  const rows=explicit??(n?visible.filter(e=>eligible(e,n)):selection)
  if(unresolved||!rows.length)return
  previewOffset=0
  reviewTrigger=trigger
  review={action:n?'purge'+n:'purge',rows,days:n}
  await tick()
  purgeDialog.showModal()
  cancelButton?.focus()
 }
 function confirmPurge(){
  if(!review)return
  purgeDialog.close()
  const {action,rows}=review
  review=undefined
  void tick().then(()=>reviewTrigger?.focus())
  act(action,rows.map(e=>e.id))
 }
 $effect(()=>{if(mode==='vault'){void privacy;query='';resetSelection()}})
 let dup=$derived(mode==='dup')
 function typeName(k:string){
  return k==='Duplicate'?t('Duplicate'):k==='Leftover'?t('Leftover'):k==='AiModel'?t('AI models'):k==='Downloads'?t('Downloads'):t('Disk')
 }
 type Integrity='verified'|'summary'|'occupied'|'unverified'
 let checks=$state.raw(new Map<string,Integrity>())
 let restored=$state(0),restoreTotal=$state(0),restoreBase=0
 let inspected=$state(0)
 const statusText=$derived({
  verified:t('SHA-256 verified'),summary:t('Count and size only'),
  occupied:t('Original location occupied'),unverified:t('Could not verify')
 })
 async function inspect(){
  if(busy||!selection.length)return
  busy='verifyVault';error='';feedback='';inspected=0
  checks=new Map()
  let base=0
  stopping=false
  const progress=(event:Event)=>inspected=base+(event as CustomEvent<number>).detail
  events.addEventListener('vault.progress',progress)
  try{
   const selected=selection.map(e=>e.id)
   const verified=new Map<string,Integrity>()
   for(let i=0;i<selected.length&&!stopping;i+=batchSize){
    const part=await call<{id:string,status:Integrity}[]>('vault.inspect',{ids:selected.slice(i,i+batchSize)})
    for(const row of part)verified.set(row.id,row.status)
    base+=part.length
   }
   checks=verified
  }catch(code){error=code===-32800?t('Cancelled'):t('Operation incomplete. Check permissions and rescan.')}
  finally{events.removeEventListener('vault.progress',progress);busy=''}
 }
 async function refresh(){
  if(mode!=='vault')return badge()
  resetSelection();checks=new Map()
  entries=[];count=null
  type VaultPage={entries:Entry[],unresolved:boolean,scanId:string,total:number}
  const result=await call<VaultPage>('vault')
  const loaded=result.entries
  while(loaded.length<result.total){
   const part=await call<VaultPage>('vault.page',{scanId:result.scanId,offset:loaded.length})
   if(part.scanId!==result.scanId||!part.entries.length||part.total!==result.total)throw new Error()
   loaded.push(...part.entries)
  }
  entries=loaded
  unresolved=result.unresolved
  if(!entries.some(e=>e.kind===kind))kind=''
  count=total(entries,'count')
 }
 type Thumb={width:number,height:number,pixels:string}
 let photo=$state<{id:string,thumb:Thumb|null}>()
 $effect(()=>{if(privacy)photo=undefined})
 function paint(canvas:HTMLCanvasElement,data:Thumb){
  const bytes=Uint8ClampedArray.from(atob(data.pixels),c=>c.charCodeAt(0))
  canvas.getContext('2d')?.putImageData(new ImageData(bytes,data.width,data.height),0,0)
 }
 function preview(id:string){
  return run(async()=>{
   photo=undefined
   if(privacy)return
   const thumb=await call<Thumb|null>('duplicates.preview',{id})
   if(!privacy)photo={id,thumb}
  })
 }
 async function run(fn:()=>Promise<void>){
  if(busy)return
  stopping=false
  busy=mode;error='';feedback=''
  try{await fn()}catch(e){
   error=e===-32001?t('Item changed. Scan again.'):e===-32003?t('Alternate data streams (ADS) are not supported.'):
    e===-32002?t('Restore conflict'):e===-32800?t('Cancelled'):t('Operation incomplete. Check permissions and rescan.')}
  finally{busy=''}
 }
 onMount(()=>{if(mode==='vault')void run(refresh)})
 export function pick(method:string,files?:File[],folder?:string,nodeId?:string){void run(async()=>{
  ids=[]
  if(dup){photo=undefined;groups=undefined;groups=await call<Group[]>(method,nodeId?{id:nodeId}:{},files)}
  else{file=undefined;file=await call<Target>(method,folder?{folder}:{},files)}
 })}
 function drop(e:DragEvent){
  if(mode==='vault')return
  e.preventDefault()
  if(e.dataTransfer?.files.length===1)pick(dup?'duplicates.drop':'unlock.drop',[e.dataTransfer.files[0]])
 }
 function stop(){
  stopping=true
  void call('cancel')
 }
 async function purgeBatches(action:string,list:string[]){
  const summary={delta:0 as number|null,purged:0,entriesDeleted:0,locked:0,unverified:0,failed:0,notProcessed:0,
   results:[] as PurgeResult['results']}
  let base=0,files=0,bytes=0
  const onProgress=(event:Event)=>{
   const p=(event as CustomEvent).detail
   purgeProgress={done:base+p.done,total:list.length,deleted:summary.purged+p.deleted,
    deletedFiles:files+(p.deletedFiles??p.deleted),deletedBytes:bytes+(p.deletedBytes??0)}
  }
  events.addEventListener('vault.purge',onProgress)
  try{
   while(base<list.length&&!stopping){
    const chunk=list.slice(base,base+batchSize)
    const result:PerformResult=await perform(action,chunk)
    for(const key of ['purged','entriesDeleted','locked','unverified','failed','notProcessed'] as const)summary[key]+=result[key]??0
    summary.delta=summary.delta==null||result.delta==null?null:summary.delta+result.delta
    for(const row of result.results??[])if(row.status!=='deleted'&&summary.results.length<100)summary.results.push(row)
    files+=result.deletedFiles??result.entriesDeleted??0
    bytes+=result.deletedBytes??0
    base+=chunk.length
    if(result.notProcessed)break
   }
   summary.notProcessed+=list.length-base
   return summary
  }finally{events.removeEventListener('vault.purge',onProgress)}
 }
 function act(action:string,list:string[]){void run(async()=>{
  const isPurge=action.startsWith('purge')
  try{
   const targets=new Set(list)
   const originals=action==='copies'?groups?.filter(g=>g.rows.some(r=>targets.has(r.id))).map(g=>{
    const keepers=g.rows.filter(r=>r.keep)
    if(keepers.length!==1||targets.has(keepers[0].id))throw -32602
    return keepers[0].id
   }):undefined
   if(isPurge){
    purgeResult=undefined
    const labels:Record<string,string>={}
    for(const e of entries)if(targets.has(e.id))labels[e.id]=e.name
    purgeProgress={done:0,total:list.length,deleted:0}
    busy='purgeVault'
    const result=await purgeBatches(action,list)
    purgeProgress=undefined
    busy='vault'
    review=undefined
    const errors=(result.locked??0)+(result.unverified??0)+(result.failed??0)+(result.notProcessed??0)
    purgeResult={delta:result.delta,purged:result.purged??0,entriesDeleted:result.entriesDeleted??0,locked:result.locked??0,unverified:result.unverified??0,failed:result.failed??0,notProcessed:result.notProcessed??0,results:result.results??[],labels}
    feedback=errors?t('Some items could not be deleted.')+' '+(result.purged??0)+' / '+list.length
     :result.delta==null?t('Space change unknown'):t('Freed on quarantine volume (measured)')+' · '+size(Math.max(0,result.delta))
    await refresh()
    return
   }
   if(action==='restore'||action==='folder'){
    busy='restoreVault';restored=restoreBase=0;restoreTotal=list.length
    const progress=(event:Event)=>restored=restoreBase+(event as CustomEvent).detail.files
    events.addEventListener('meter',progress)
    try{
     while(restoreBase<list.length&&!stopping){
      const chunk=list.slice(restoreBase,restoreBase+batchSize)
      await perform(action,chunk)
      restoreBase+=chunk.length
      restored=restoreBase
     }
    }finally{events.removeEventListener('meter',progress)}
   }else await perform(action,list,originals)
   feedback=['copies','file'].includes(action)?t('Quarantined · space not freed'):''
   if(action==='copies')groups=groups?.map(g=>({...g,rows:g.rows.filter(r=>!targets.has(r.id))})).filter(g=>g.rows.length>1)
   if(action==='file')file=undefined
   if(action==='close')file=await call<Target>('unlock.refresh')
  }catch(e){
   if(action==='copies'){groups=undefined;photo=undefined}
   if(action==='file')file=undefined
   if(action!=='show'&&action!=='close')await refresh().catch(()=>{feedback=t('Operation unavailable or failed')})
   throw e
  }finally{if(isPurge)purgeProgress=undefined}
  if(action!=='show'&&action!=='close')await refresh()
 })}
 function selectCopies(){ids=groups?.filter(g=>!g.rows.some(r=>r.blocked)).flatMap(g=>g.rows.filter(r=>!r.keep&&!r.blocked).map(r=>r.id))??[]}
 const canPickByDate=$derived(canAutoPickByDate(groups))
 const hasEligibleDupGroups=$derived(!!groups?.some(g=>!g.rows.some(r=>r.blocked)&&g.rows.length>=2))
 function dupDateLabel(r:{lastWriteUtc?:string|null,hasDate?:boolean}){
  const ms=parseDuplicateTimestamp(r)
  return ms===null?t('Unknown'):dateTime.format(ms)
 }
 let keeperFolder=$state('')
 function autoPick(strategy:DuplicateStrategy){
  if(!groups?.length)return
  if((strategy==='newest'||strategy==='oldest')&&!canPickByDate){
   feedback=t('Date')+': '+t('Unknown')
   return
  }
  const res=selectDuplicatesByStrategy(groups,strategy,keeperFolder)
  for(const g of groups){
   const keepId=res.keepers.get(g.hash)
   if(!keepId)continue
   for(const r of g.rows)r.keep=r.id===keepId
  }
  feedback=''
  ids=res.ids
 }
 const dupStats=$derived.by(()=>{
  if(!groups?.length)return {groups:0,copies:0,bytes:0,selectedBytes:0}
  let copies=0,bytes=0,selectedBytes=0
  for(const g of groups){
   const blocked=g.rows.some(x=>x.blocked)
   for(const r of g.rows){
    if(!blocked&&!r.keep){copies++;bytes+=r.bytes}
    if(chosen.has(r.id))selectedBytes+=r.bytes
   }
  }
  return {groups:groups.length,copies,bytes,selectedBytes}
 })
</script>
<svelte:window ondrop={drop}/>
{#snippet pager()}
 {#if rows.length>pageSize}
  <div class="actions pages">
   <button aria-label={t('Previous page')} disabled={!start} onclick={()=>turn(-pageSize)}><ChevronLeft/></button>
   <span aria-live="polite">{(start+1).toLocaleString(lang)}–{(start+page.length).toLocaleString(lang)} / {rows.length.toLocaleString(lang)}</span>
   <button aria-label={t('Next page')} disabled={start+pageSize>=rows.length} onclick={()=>turn(pageSize)}><ChevronRight/></button>
  </div>
 {/if}
{/snippet}
<div class="heading"><h1>{#if dup}<CopyIcon/>{:else if mode==='vault'}<ShieldCheck/>{:else}<LockOpen/>{/if}{dup?t('Duplicates'):mode==='vault'?t('Quarantine'):t('Unlocker')}</h1>
{#if mode==='vault'&&onNavigate}
 <small>{total(visible,'count').toLocaleString(lang)} · {size(total(visible,'bytes'))}</small>
 <button class="vault-history" disabled={!!busy||!!review} onclick={()=>onNavigate('undo')}>{t('Undo Center')}</button>
 <button class="danger-cta" data-empty-vault disabled={unresolved||!!busy||!!review||!visible.length}
  onclick={e=>previewPurge(e.currentTarget,0,visible)}><Trash2/>{filtered?t('Delete filtered'):t('Empty quarantine')} · {visible.length}</button>
{/if}</div>
{#if error}<p role="alert">{error}</p>{/if}
{#if feedback}<p role="status">{feedback}</p>{/if}
{#if busy==='verifyVault'}
 <div class="actions">
  <strong role="status">{t('Checking…')} {inspected} / {selection.length}</strong>
  <progress aria-label={t('Check selected')} value={inspected} max={selection.length}></progress>
  <button onclick={stop} disabled={stopping}>{t('Stop')}</button>
 </div>
{:else if busy==='restoreVault'}
 <div class="actions">
  <strong role="status">{t('Restore')} · {restored} / {restoreTotal}</strong>
  <progress aria-label={t('Restore')} value={restored} max={restoreTotal}></progress>
  <button disabled={stopping} onclick={stop}>{t('Stop')}</button>
 </div>
{:else if busy==='purgeVault'&&purgeProgress}
 <div class="actions purge-progress" data-purge-progress>
  <strong role="status">{t('Working…')} {purgeProgress.done} / {purgeProgress.total} · {t('Deleted')} {purgeProgress.deletedFiles??0} · {size(purgeProgress.deletedBytes??0)}</strong>
  <progress aria-label={t('Delete permanently')} value={purgeProgress.done} max={Math.max(1,purgeProgress.total)}></progress>
  <button type="button" onclick={stop} disabled={stopping}>{t('Stop')}</button>
 </div>
{/if}
{#if purgeResult&&!purgeProgress}
 <div class="review purge-result" role="status" data-purge-result>
  <strong>{t('Deleted')}: {purgeResult.purged} / {purgeResult.purged+purgeResult.failed+purgeResult.unverified+purgeResult.locked+purgeResult.notProcessed} · {t('Errors')}: {purgeResult.failed+purgeResult.unverified+purgeResult.locked}</strong>
  <p>{t('Locked')}: {purgeResult.locked} · {t('Unverified')}: {purgeResult.unverified} · {t('Failed')}: {purgeResult.failed}{#if purgeResult.notProcessed} · {t('Not processed')}: {purgeResult.notProcessed}{/if}</p>
  {#if purgeFailedRows.length}
   <ul class="purge-errors">
    {#each purgeFailedRows as row (row.id)}
     <li><strong>{mask(purgeResult.labels[row.id]||t('Unknown'))}</strong> — {reasonText(row.status,row.reason)}</li>
    {/each}
   </ul>
  {/if}
  <div class="actions"><button type="button" onclick={()=>purgeResult=undefined}>{t('Close')}</button></div>
 </div>
{/if}
<fieldset disabled={!!busy}>
{#if mode==='vault'}
 {#if unresolved}<p class="review" role="alert">{t('Quarantine recovery is incomplete. Close apps using these files and refresh. Changes are blocked.')}</p>{/if}
 {#if review}
  <dialog {@attach confirmationKeys} bind:this={purgeDialog} data-preview aria-labelledby="purge-title" oncancel={e=>{e.preventDefault();void cancelReview()}}>
   <strong id="purge-title">{t('Delete permanently?')} · {review.days?t('Purge older than')+' '+days(review.days):t('Selected')}</strong>
   <p role="status">{t('Items')} {total(review.rows,'count').toLocaleString(lang)} · {t('Files')} {total(review.rows,'files').toLocaleString(lang)} · {t('Total bytes')} {total(review.rows,'bytes').toLocaleString(lang)} ({size(total(review.rows,'bytes'))})</p>
   <p class="danger-note">{t('This cannot be undone.')} {t('Files will be permanently removed from the quarantine vault.')}</p>
   <div class="review-files">
    {#each page as e (e.id)}<div><span>{mask(e.name||t('Unknown'))}</span><b>{size(e.bytes)}</b></div>{/each}
   </div>
   {#if rows.length>pageSize}{@render pager()}{/if}
   <div class="actions">
    <button bind:this={cancelButton} onclick={cancelReview}>{t('Cancel')}</button>
    <button class="danger" data-confirm onclick={confirmPurge}>{t('Delete permanently')} · {review.rows.length.toLocaleString(lang)}</button>
   </div>
  </dialog>
 {/if}
 <div hidden={!!review}>
  <div class="actions filters">
   {#if !privacy}<input type="search" aria-label={t('Search path')} placeholder={t('Search path')} bind:value={query} oninput={resetSelection}/>{/if}
   <select aria-label={t('All types')} bind:value={kind} onchange={resetSelection}><option value="">{t('All types')}</option>
    {#each [...new Set(entries.map(e=>e.kind))] as k}<option value={k}>{typeName(k)}</option>{/each}
   </select>
   <select aria-label={t('Sort by')} bind:value={order} onchange={()=>offset=0}><option value="date">{t('Date')} ↓</option><option value="bytes">{t('Largest first')}</option></select>
   {#if expiredCount||expiredOnly}
    <button data-expired aria-pressed={expiredOnly} class={{active:expiredOnly}} onclick={()=>{expiredOnly=!expiredOnly;resetSelection()}}>{t('TTL expired')} · {expiredCount}</button>
   {/if}
   <button onclick={()=>run(refresh)}><RefreshCw/>{unresolved?t('Retry recovery'):t('Refresh')}</button>
  </div>
  <div class="actions selection-bar">
   {#if visible.length>pageSize}
    <button type="button" data-select-page disabled={!page.length} onclick={selectPage}>{t('Select page')} · {page.length}</button>
    <button type="button" data-select-all disabled={!visible.length||selection.length===visible.length} onclick={()=>ids=visible.map(e=>e.id)}>{t('Select all')} · {visible.length}</button>
   {:else}
    <button type="button" data-select-all disabled={!visible.length} onclick={()=>ids=selection.length===visible.length?[]:visible.map(e=>e.id)}>{visible.length&&selection.length===visible.length?t('Clear'):t('Select all')} · {visible.length}</button>
   {/if}
   {#if ids.length}<button type="button" data-clear-selection onclick={()=>resetSelection()}>{t('Clear selection')}</button>{/if}
   <span class="selected-live" aria-live="polite">{t('Selected')}: {selection.length.toLocaleString(lang)} · {size(total(selection,'bytes'))}</span>
   {#each [14,30] as n}
    {const candidates=$derived(visible.filter(e=>eligible(e,n)).length)}
    <button data-days={n} disabled={unresolved||!candidates} onclick={event=>previewPurge(event.currentTarget,n)}>{t('Purge older than')} {days(n)}</button>
   {/each}
  </div>
  {#if checks.size}
   <div class="check-results" role="status">
    {#each Object.entries(statusText) as [key,title]}
     {const matched=$derived(visible.filter(e=>checks.get(e.id)===key))}
     {#if matched.length}
      {const same=$derived(selection.length===matched.length&&matched.every(e=>chosen.has(e.id)))}
      <button type="button" data-check-filter={key} aria-pressed={same} class={{ active: same, verified: key==='verified' }} onclick={()=>ids=matched.map(e=>e.id)}>{title} · {matched.length}</button>
     {/if}
    {/each}
   </div>
  {/if}
 </div>
 {#if !review}{@render pager()}{/if}
 {#if page.length&&!review}
  <article class="list vault-list">
   {#each page as e (e.id)}
   {const state=$derived(checks.get(e.id))}
   <div class="vault-row">
    <label>{#if !review}<input type="checkbox" checked={chosen.has(e.id)} onchange={event=>chooseId(e.id,event.currentTarget.checked)}/>{/if}
     <span class="vault-meta">
      <strong class="vault-name">{mask(e.name||t('Unknown'))}</strong>
      <small class="vault-tags">
       <span class="v-pill">{typeName(e.kind)}</span>
       {#if e.files>1}<span class="v-pill muted">{t('Files')}: {e.files}</span>{/if}
       {#if e.expired}<span class="v-pill expired">{t('TTL expired')}</span>{/if}
       <span class="v-date">{when(e.date)}</span>
      </small>
      {#if state}<small class={{ verified: state==='verified' }} data-integrity={state}>{statusText[state]}</small>{/if}
     </span>
     <b>{size(e.bytes)}</b>
    </label>
    {#if !review&&!unresolved}
     <div class="row-actions">
      <button type="button" class="icon-btn restore-one" title={t('Restore')} aria-label={t('Restore')+' · '+mask(e.name||t('Unknown'))} onclick={()=>act('restore',[e.id])}><RotateCcw/></button>
      <button type="button" class="icon-btn danger-one" title={t('Delete permanently')} aria-label={t('Delete permanently')+' · '+mask(e.name||t('Unknown'))} onclick={event=>previewPurge(event.currentTarget,0,[e])}><Trash2/></button>
     </div>
    {/if}
   </div>
   {/each}
  </article>
 {:else}
  {#if busy}<article class="empty-card"><p role="status">{t('Working…')}</p></article>
  {:else if !review&&!error&&!unresolved}
   <article class="empty-card"><Illustration kind={entries.length?'search':'vault'}/><p role="status">{entries.length?t('No matches'):t('No entries')}</p>
    {#if filtered}<button type="button" onclick={()=>{query='';kind='';expiredOnly=false;resetSelection()}}>{t('Reset')}</button>{/if}
   </article>
  {/if}
 {/if}
 {#if selection.length}
 <div class="action-dock sticky-bar vault-dock" hidden={!!review}>
  <div class="dock-start">
   <strong aria-live="polite">{t('Selected')} {total(selection,'count')} · {size(total(selection,'bytes'))}</strong>
   <button class="verify" disabled={!selection.length} onclick={inspect}><ShieldCheck/>{t('Check selected')}</button>
   <button disabled={unresolved||!selection.length||selection.some(e=>e.grouped)} onclick={()=>act('folder',selection.map(e=>e.id))}>{t('Restore to…')}</button>
  </div>
  <div class="dock-center">
   <button class="primary hero" disabled={unresolved||!selection.length} onclick={()=>act('restore',selection.map(e=>e.id))}><RotateCcw/>{t('Restore')}</button>
   <button class="danger-cta" disabled={unresolved||!selection.length} onclick={event=>previewPurge(event.currentTarget)}><Trash2/>{t('Delete permanently')}</button>
  </div>
 </div>
 {/if}
{:else}
 <article class={['drop', { compact: !!(groups?.length||file) }]}>
 {#if dup}<CopyIcon/>{:else}<LockOpen/>{/if}
 <div class="drop-copy">
  <strong>{dup?t('Drop a folder here · 1 MiB and up'):t('Drop a file to check for locks')}</strong>
  {#if !(groups?.length||file)}<p>{dup?t('Equal sizes are sampled at the start, middle and end (64 KiB each). Copies require a full SHA-256 match.'):t('Inspect locks before requesting an app to close.')}</p>{/if}
 </div>
 <button class="primary" onclick={()=>pick(dup?'duplicates.pick':'unlock.pick')}><FolderOpen/>{dup?t('Choose folder'):t('Choose file')}</button></article>
 {#if !groups&&!file}<FolderPreview {size} {busy} choose={key=>dup?pick(key):pick('unlock.pick',undefined,key)}/>{/if}
 {#if dup}
 {#if groups?.length}
 <div class="summary dup-summary">
  <div>{t('Duplicates')}<strong>{dupStats.copies.toLocaleString(lang)}</strong></div>
  <div>{t('Size')}<strong>{size(dupStats.bytes)}</strong></div>
  <div>{t('Selected')}<strong>{ids.length.toLocaleString(lang)} · {size(dupStats.selectedBytes)}</strong></div>
 </div>
 {#if groups.length>dupPageSize}
  <div class="actions pages">
   <button aria-label={t('Previous page')} disabled={!dupOffset} onclick={()=>dupOffset=Math.max(0,dupOffset-dupPageSize)}><ChevronLeft/></button>
   <span aria-live="polite">{dupOffset+1}–{Math.min(dupOffset+dupPageSize,groups.length)} / {groups.length}</span>
   <button aria-label={t('Next page')} disabled={dupOffset+dupPageSize>=groups.length} onclick={()=>dupOffset+=dupPageSize}><ChevronRight/></button>
  </div>
 {/if}
 {#each groups.slice(dupOffset,dupOffset+dupPageSize) as g}
 {const blocked=$derived(g.rows.some(x=>x.blocked))}
 <article><b>{size(g.rows[0].bytes)} · {g.hash.slice(0,16)}{#if g.rows[0].ext} · <code>{g.rows[0].ext}</code>{/if}{#if g.rows[0].dimensions} · {g.rows[0].dimensions}{/if}</b>
 {#each g.rows as r}
 <div class="line"><input type="checkbox" aria-label={t('Select copy')+' · '+mask(r.name)} disabled={r.keep||blocked||!!r.hardLinked} checked={chosen.has(r.id)} onchange={event=>chooseId(r.id,event.currentTarget.checked)}/>
 <button aria-pressed={r.keep} class={{ active: r.keep }} disabled={blocked||!!r.hardLinked} onclick={()=>{g.rows.forEach(x=>x.keep=x.id===r.id);ids=ids.filter(id=>id!==r.id)}}>{r.keep?t('Original'):t('Copy')}</button>
 <span>{mask(r.name)}
 <small class="dup-date">{t('Date')}: {dupDateLabel(r)}{#if r.hardLinked} · <span class="pill-badge warn">{t('Hard link · read only')} ({r.links})</span>{/if}</small>
 {#if !privacy&&photo?.id===r.id}
  {#if photo.thumb}
   {const thumb=$derived(photo.thumb)}
   <canvas aria-label={t('Photo preview')} width={thumb.width} height={thumb.height} {@attach (canvas) => paint(canvas, thumb)} style="display:block;max-width:100%;height:auto"></canvas>
  {:else}<small>{t('Preview unavailable')}</small>{/if}
 {/if}</span>
 {#if privacy}<small>{t('Privacy Mode')}</small>
 {:else if /\.(jpe?g|png)$/i.test(r.name)}<button disabled={!!busy} onclick={()=>preview(r.id)}>{t('Photo preview')}</button>{/if}
 </div>{/each}</article>
 {/each}
 <div class={["dup-dock",{"action-dock":ids.length>0}]}>
  <div class="dock-start">
   <strong aria-live="polite">{t('Selected')} {ids.length} · {size(dupStats.selectedBytes)}</strong>
   <button onclick={selectCopies}>{t('Keep one per group')}</button>
   <button type="button" onclick={()=>autoPick('shortest')}>{t('Keep shortest path')}</button>
   <button type="button" disabled={!canPickByDate} title={!canPickByDate?t('Date')+': '+t('Unknown'):undefined} onclick={()=>autoPick('newest')}>{t('Keep newest')}</button>
   <button type="button" disabled={!canPickByDate} title={!canPickByDate?t('Date')+': '+t('Unknown'):undefined} onclick={()=>autoPick('oldest')}>{t('Keep oldest')}</button>
   {#if !privacy}
    <label>{t('Folder')} <input bind:value={keeperFolder}/></label>
    <button type="button" disabled={!keeperFolder.trim()} onclick={()=>autoPick('folder')}>{t('Keep in folder')}</button>
   {/if}
   {#if hasEligibleDupGroups&&!canPickByDate}<small role="status">{t('Date')}: {t('Unknown')}</small>{/if}
   {#if ids.length}<button onclick={()=>ids=[]}>{t('Clear')}</button>{/if}
  </div>
  {#if ids.length}<div class="dock-center"><button class="primary hero" onclick={()=>act('copies',ids)}><ShieldCheck/>{t('Move to Quarantine')} · {ids.length}</button></div>{/if}
 </div>
 {:else if groups}<article class="empty-card"><Illustration kind="dups"/><p>{t('No duplicates')}</p></article>{/if}
 {:else if file}
 <article class="unlock-card">
  <div class="line"><span>{mask(file.name)}</span><button onclick={()=>pick('unlock.refresh')}><RefreshCw/>{t('Check again')}</button></div>
  {#each file.rows as r}
  <div class="line"><span>{mask(r.name)} · PID {r.pid} · {r.allowed?t('Application'):t('System or protected')}<small>{mask(r.path)}</small></span>
  <button disabled={!r.path} onclick={()=>act('show',[r.id])}>{t('Open location')}</button>
  <button disabled={!r.allowed} onclick={()=>act('close',[r.id])}>{t('Request close')}</button></div>
  {:else}<div class="unlock-free"><button class="primary hero" onclick={()=>file&&act('file',[file.id])}><ShieldCheck/>{t('Move to Quarantine')}</button></div>{/each}
 </article>
 {/if}
{/if}
</fieldset>
<style>
 fieldset{margin:0;padding:0;border:0;min-width:0}
 .actions,.line,label,.drop{display:flex;align-items:center;gap:10px;padding:12px 0}
 .actions{flex-wrap:wrap;padding:6px 0}
 .dup-summary{display:flex;flex-wrap:wrap;gap:12px}
 .dup-summary div{flex:1;background:var(--panel);padding:10px 14px;border-radius:12px}
 .review{background:var(--panel);border-radius:16px;padding:16px}

 .pages{justify-content:center;font-variant-numeric:tabular-nums}
 .filters input{flex:1;min-width:120px}
 .filters select{margin:0}
 .review{margin-top:16px;border-inline-start:4px solid #e58268}
 .review-files{max-height:24vh;overflow:auto;font-size:13px}
 .review-files div{display:flex;justify-content:space-between;gap:12px;padding:5px 0;overflow-wrap:anywhere}
 .review-files b{white-space:nowrap}
 dialog .actions{justify-content:flex-end}
 dialog .pages{justify-content:center}
 .danger-note{color:#e58268;font-weight:600;margin:8px 0 0}
 .purge-errors{margin:8px 0;padding-inline-start:20px;font-size:13px}
 .purge-errors li{margin:4px 0}
 .selected-live{margin-left:auto;color:var(--muted);font-size:13px;font-variant-numeric:tabular-nums;white-space:nowrap}
 .purge-progress{background:var(--panel);border:1px solid var(--hairline);border-radius:14px;padding:12px 16px;margin:10px 0}
 .purge-progress progress{flex:1;min-width:140px}
 @media (max-width:720px){.selected-live{margin-left:0;white-space:normal}}
 dialog .actions{padding-bottom:0}
 .check-results{display:flex;flex-wrap:wrap;gap:8px;padding:10px 12px;background:var(--panel);border-radius:12px;font-size:13px}
 .check-results button{padding:6px 10px;font-size:13px;font-weight:600;border-radius:9px}
 .verified,button.verify{color:var(--mint)}
 [data-integrity]{font-weight:600}
 dialog button.danger{color:var(--ink);border-color:#e58268;background:color-mix(in srgb,#e58268 12%,var(--panel))}
 dialog button.danger:hover{background:color-mix(in srgb,#e58268 28%,var(--panel))}
 .line span,label span{min-width:0;overflow-wrap:anywhere}
 .line,label{border-bottom:1px solid var(--hairline)}
 .vault-history{margin-left:auto}
 .vault-list,.unlock-card{margin:10px 0;padding:4px 20px}
 .vault-row{display:flex;align-items:center;gap:10px;border-bottom:1px solid var(--hairline)}
 .vault-dock .dock-start{gap:6px}
 .vault-dock .dock-start strong{font-size:13.5px;white-space:nowrap}
 .vault-dock .dock-start button{padding:7px 11px;font-size:12.5px}
 .vault-row:last-child,.unlock-card .line:last-child{border-bottom:0}
 .vault-row label{flex:1;min-width:0;border-bottom:0;cursor:pointer;padding:7px 0}
 .vault-row label b{margin-left:auto;flex:none;font-variant-numeric:tabular-nums;min-width:82px;text-align:right}
 .vault-meta{display:flex;flex-direction:column;gap:4px;min-width:0;flex:1}
 .vault-name{font-size:13.5px;font-weight:620;color:var(--ink);overflow-wrap:anywhere}
 .line>span{flex:1;overflow-wrap:anywhere}
 .vault-tags{display:flex;align-items:center;flex-wrap:wrap;gap:6px;margin:0}
 .v-pill{flex:none;display:inline-flex;align-items:center;padding:2px 9px;border-radius:999px;font-size:11.5px;font-weight:600;line-height:1.4;background:var(--tint);color:var(--mint);white-space:nowrap}
 .v-pill.muted{background:var(--hover);color:var(--muted)}
 .v-pill.expired{background:color-mix(in srgb,#e58268 18%,var(--panel));color:#e58268}
 .v-date{flex:none;color:var(--muted);font-size:12px;white-space:nowrap}
 .row-actions{display:flex;align-items:center;gap:6px;flex:none}
 .icon-btn{padding:7px;border-radius:10px;background:var(--surface-recessed);color:var(--muted);min-width:34px;min-height:34px;justify-content:center}
 .icon-btn.restore-one:hover:not(:disabled){background:var(--tint);color:var(--mint)}
 .icon-btn.danger-one:hover:not(:disabled){background:color-mix(in srgb,#e58268 22%,var(--panel));color:#e58268}
 .empty-card{margin:10px 0;padding:34px 24px;text-align:center;display:flex;flex-direction:column;align-items:center;gap:10px}
 .empty-card :global(svg){width:34px;height:34px;color:var(--mint);opacity:.85}
 .sticky-bar{margin-top:10px;z-index:2}
 .drop{flex-direction:column;background:linear-gradient(140deg,var(--tint),var(--panel) 62%);border:1px dashed var(--mint);justify-content:center;padding:clamp(24px,8vh,82px) 24px;text-align:center}
 .drop.compact{flex-direction:row;flex-wrap:wrap;justify-content:space-between;padding:14px 20px;text-align:left;gap:14px}
 .drop.compact .drop-copy{flex:1 1 220px;min-width:0}
 .drop.compact :global(svg){width:22px;height:22px;flex:none}
 .drop.compact button{margin:0}
 .unlock-free{display:flex;justify-content:center;padding:14px 0 8px}
 .drop :global(svg){color:var(--mint);width:38px;height:38px}
 .drop button{margin:6px auto}.drop button :global(svg){width:18px;height:18px;color:inherit}
 .drop p{max-width:54ch;margin:4px 0 10px}
 small{display:block;margin-top:5px}
 input[type=search]{padding:7px 12px;border:1px solid var(--hairline);border-radius:10px;color:inherit;background:var(--surface-recessed)}
</style>
