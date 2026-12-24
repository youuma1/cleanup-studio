<script lang="ts">
 import {Copy as CopyIcon,FolderOpen,RefreshCw,LockOpen,ShieldCheck} from '@lucide/svelte'
 import FolderPreview from './FolderPreview.svelte'
 import {onMount,tick} from 'svelte'
 import {call,events,perform} from './rpc'
 let unresolved=$state(false)
 let feedback=$state('')
 type Entry={count:number,files:number,old14:boolean,old30:boolean,grouped:boolean,id:string,name:string,kind:string,bytes:number,date:string,expired:boolean}
 type Copy={id:string,name:string,bytes:number,keep:boolean,blocked:boolean}
 type Group={hash:string,rows:Copy[]}
 type Target={id:string,name:string,rows:{id:string,name:string,pid:number,path:string,allowed:boolean}[]}
 let {mode,privacy,ru,size,busy=$bindable(),count=$bindable(),vaultBytes=$bindable()}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,count:number,vaultBytes:number|undefined}=$props()
 import {t} from './locale.svelte'
 const mask=(s:string)=>privacy?'••••••':s
 let entries=$state.raw<Entry[]>([]),query=$state(''),kind=$state(''),ids=$state<string[]>([])
 let order=$state('date')
 let review=$state.raw<{action:string,rows:Entry[],days:number}>()
 let oldest=$derived(entries.reduce((first,e)=>!first||e.date<first?e.date:first,''))
 const total=(rows:Entry[],key:'count'|'files'|'bytes')=>rows.reduce((n,e)=>n+e[key],0)
 const relative=$derived(new Intl.RelativeTimeFormat(document.documentElement.lang,{numeric:'auto'}))
 const dateTime=$derived(new Intl.DateTimeFormat(document.documentElement.lang,{dateStyle:'short',timeStyle:'short'}))
 const age=(date:string)=>relative.format(-Math.floor((Date.now()-Date.parse(date))/86400000),'day')
 const days=(n:number)=>new Intl.NumberFormat(document.documentElement.lang,{style:'unit',unit:'day',unitDisplay:'long'}).format(n)
 let groups=$state<Group[]>(),file=$state<Target>(),error=$state('')
 let visible=$derived.by(()=>{
  const term=privacy?'':query.toLowerCase()
  return entries.filter(e=>(!kind||kind===e.kind)&&(!term||e.name.toLowerCase().includes(term)))
   .sort((a,b)=>order==='bytes'?b.bytes-a.bytes:b.date.localeCompare(a.date))
 })
 let chosen=$derived(new Set(ids))
 let selection=$derived(visible.filter(e=>chosen.has(e.id)))
 const eligible=(e:Entry,n:number)=>n===14?e.old14:e.old30
 function chooseId(id:string,checked:boolean){
  ids=checked?[...ids,id]:ids.filter(value=>value!==id)
 }
 function resetSelection(){ids=[];review=undefined}
 let cancelButton=$state<HTMLButtonElement>()
 let reviewTrigger:HTMLElement|null=null
 async function cancelReview(){
  review=undefined
  await tick()
  reviewTrigger?.focus()
 }
 async function previewPurge(trigger:HTMLElement,n=0){
  const rows=n?visible.filter(e=>eligible(e,n)):selection
  if(unresolved||!rows.length)return
  reviewTrigger=trigger
  review={action:n?'purge'+n:'purge',rows,days:n}
  await tick()
  cancelButton?.focus()
 }
 function confirmPurge(){
  if(!review)return
  const {action,rows}=review
  review=undefined
  act(action,rows.map(e=>e.id))
 }
 $effect(()=>{if(mode==='vault'){void privacy;query='';resetSelection()}})
 let dup=$derived(mode==='dup')
 function typeName(k:string){
  return k==='Duplicate'?t('Duplicate'):k==='Leftover'?t('Leftover'):k==='AiModel'?t('AI models'):k==='Downloads'?t('Downloads'):t('Disk')
 }
 type Integrity='verified'|'summary'|'occupied'|'unverified'
 let checks=$state.raw(new Map<string,Integrity>())
 let inspected=$state(0)
 const statusText=$derived({
  verified:t('SHA-256 verified'),summary:t('Count and size only'),
  occupied:t('Original location occupied'),unverified:t('Could not verify')
 })
 async function inspect(){
  if(busy||!selection.length)return
  busy='verifyVault';error='';feedback='';inspected=0
  checks=new Map()
  const progress=(event:Event)=>inspected=(event as CustomEvent<number>).detail
  events.addEventListener('vault.progress',progress)
  try{
   const result=await call<{id:string,status:Integrity}[]>('vault.inspect',{ids:selection.map(e=>e.id)})
   checks=new Map(result.map(row=>[row.id,row.status]))
  }catch(code){error=code===-32800?t('Cancelled'):t('Operation incomplete. Check permissions and rescan.')}
  finally{events.removeEventListener('vault.progress',progress);busy=''}
 }
 async function refresh(){
  resetSelection();checks=new Map()
  entries=[];vaultBytes=undefined;count=0
  const result=await call<{entries:Entry[],unresolved:boolean}>('vault')
  entries=result.entries
  unresolved=result.unresolved
  if(!entries.some(e=>e.kind===kind))kind=''
  count=total(entries,'count');vaultBytes=total(entries,'bytes')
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
  busy=mode;error='';feedback=''
  try{await fn()}catch(e){
   error=e===-32001?t('Item changed. Scan again.'):e===-32003?t('Alternate data streams (ADS) are not supported.'):
    e===-32002?t('Restore conflict'):e===-32800?t('Cancelled'):t('Operation incomplete. Check permissions and rescan.')}
  finally{busy=''}
 }
 onMount(()=>{if(mode==='vault')void run(refresh)})
 export function pick(method:string,files?:File[],folder?:string){void run(async()=>{
  ids=[]
  if(dup){photo=undefined;groups=undefined;groups=await call<Group[]>(method,{},files)}
  else{file=undefined;file=await call<Target>(method,folder?{folder}:{},files)}
 })}
 function drop(e:DragEvent){
  if(mode==='vault')return
  e.preventDefault()
  if(e.dataTransfer?.files.length===1)pick(dup?'duplicates.drop':'unlock.drop',[e.dataTransfer.files[0]])
 }
 function act(action:string,list:string[]){void run(async()=>{
  try{
   const targets=new Set(list)
   const originals=action==='copies'?groups?.filter(g=>g.rows.some(r=>targets.has(r.id))).map(g=>{
    const keepers=g.rows.filter(r=>r.keep)
    if(keepers.length!==1||targets.has(keepers[0].id))throw -32602
    return keepers[0].id
   }):undefined
   const result=await perform(action,list,originals)
   feedback=action.startsWith('purge')?(result?.delta==null?t('Space change unknown'):t('Freed on quarantine volume (measured)')+' · '+size(Math.max(0,result.delta))):['copies','file'].includes(action)?t('Quarantined · space not freed'):''
   if(action==='copies')groups=groups?.map(g=>({...g,rows:g.rows.filter(r=>!targets.has(r.id))})).filter(g=>g.rows.length>1)
   if(action==='file')file=undefined
   if(action==='close')file=await call<Target>('unlock.refresh')
  }catch(e){
   if(action==='copies'){groups=undefined;photo=undefined}
   if(action==='file')file=undefined
   if(action!=='show'&&action!=='close')await refresh().catch(()=>{feedback=t('Operation unavailable or failed')})
   throw e
  }
  if(action!=='show'&&action!=='close')await refresh()
 })}
 function selectCopies(){ids=groups?.filter(g=>!g.rows.some(r=>r.blocked)).flatMap(g=>g.rows.filter(r=>!r.keep&&!r.blocked).map(r=>r.id))??[]}
</script>
<svelte:window ondrop={drop} onkeydown={e=>{if(review&&e.key==='Escape'){e.preventDefault();void cancelReview()}}}/>
<div class="heading"><h1>{#if dup}<CopyIcon/>{:else if mode==='vault'}<ShieldCheck/>{:else}<LockOpen/>{/if}{dup?t('Duplicates'):mode==='vault'?t('Quarantine'):t('Unlocker')}</h1></div>
{#if error}<p role="alert">{error}</p>{/if}
{#if feedback}<p role="status">{feedback}</p>{/if}
{#if busy==='verifyVault'}
 <div class="actions">
  <strong role="status">{t('Checking…')} {inspected} / {selection.length}</strong>
  <progress aria-label={t('Check selected')} value={inspected} max={selection.length}></progress>
  <button onclick={()=>call('cancel')}>{t('Cancel')}</button>
 </div>
{/if}
<fieldset disabled={!!busy}>
{#if mode==='vault'}
 {#if unresolved}<p class="review" role="alert">{t('Quarantine recovery is incomplete. Close apps using these files and refresh. Changes are blocked.')}</p>{/if}
 <div class="summary">
  <div>{t('Items')}<strong>{total(entries,'count').toLocaleString(document.documentElement.lang)}</strong></div>
  <div>{t('Size')}<strong>{size(total(entries,'bytes'))}</strong></div>
  <div>{t('Oldest')}<strong>{oldest?new Date(oldest).toLocaleDateString(document.documentElement.lang):'—'}</strong></div>
 </div>
 {#if review}
  <div class="review" data-preview>
   <strong>{t('Delete permanently?')} · {review.days?t('Purge older than')+' '+days(review.days):t('Selected')}</strong>
   <p role="status">{t('Items')} {total(review.rows,'count')} · {t('Files')} {total(review.rows,'files')} · {t('Total bytes')} {total(review.rows,'bytes').toLocaleString(document.documentElement.lang)} ({size(total(review.rows,'bytes'))})</p>
   <div class="actions">
    <button bind:this={cancelButton} onclick={cancelReview}>{t('Cancel')}</button>
    <button class="danger" data-confirm onclick={confirmPurge}>{t('Delete permanently')}</button>
   </div>
  </div>
 {/if}
 <div hidden={!!review}>
  <div class="actions filters">
   {#if !privacy}<input type="search" aria-label={t('Search path')} placeholder={t('Search path')} bind:value={query} oninput={resetSelection}/>{/if}
   <select aria-label={t('All types')} bind:value={kind} onchange={resetSelection}><option value="">{t('All types')}</option>
    {#each [...new Set(entries.map(e=>e.kind))] as k}<option value={k}>{typeName(k)}</option>{/each}
   </select>
   <select aria-label={t('Sort by')} bind:value={order}><option value="date">{t('Date')} ↓</option><option value="bytes">{t('Largest first')}</option></select>
   <button onclick={()=>run(refresh)}><RefreshCw/>{unresolved?t('Retry recovery'):t('Refresh')}</button>
  </div>
  <div class="actions">
   <button disabled={!visible.length} onclick={()=>ids=selection.length===visible.length?[]:visible.map(e=>e.id)}>{visible.length&&selection.length===visible.length?t('Clear'):t('Select all')} · {visible.length}</button>
   {#each [14,30] as n}
    <button data-days={n} disabled={unresolved||!visible.some(e=>eligible(e,n))} onclick={event=>previewPurge(event.currentTarget,n)}>{t('Purge older than')} {days(n)}</button>
   {/each}
  </div>
  <div class="actions">
   <strong aria-live="polite">{t('Selected')} {total(selection,'count')} · {size(total(selection,'bytes'))}</strong>
   <button class="verify" disabled={!selection.length} onclick={inspect}><ShieldCheck/>{t('Check selected')}</button>
   {#each [['restore',t('Restore')],['folder',t('Restore to…')]] as a}
    <button disabled={unresolved||!selection.length||(a[0]==='folder'&&selection.some(e=>e.grouped))} onclick={()=>act(a[0],selection.map(e=>e.id))}>{a[1]}</button>
   {/each}
   <button disabled={unresolved||!selection.length} onclick={event=>previewPurge(event.currentTarget)}>{t('Delete permanently')}</button>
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
 {#each review?.rows??visible as e (e.id)}
 {const state=$derived(checks.get(e.id))}
 <label>{#if !review}<input type="checkbox" checked={chosen.has(e.id)} onchange={event=>chooseId(e.id,event.currentTarget.checked)}/>{/if}<span>{mask(e.name)}<small>{typeName(e.kind)} · {age(e.date)} · {dateTime.format(new Date(e.date))} {e.expired?t('· TTL expired'):''}</small>
 {#if state}<small class={{ verified: state==='verified' }} data-integrity={state}>{statusText[state]}</small>{/if}</span>{size(e.bytes)}</label>
 {:else}
  {#if busy}<p role="status">{t('Working…')}</p>
  {:else if !error&&!unresolved}<p role="status">{entries.length?t('No matches'):t('No entries')}</p>{/if}
 {/each}
{:else}
 <article class="drop">
 {#if dup}<CopyIcon/>{:else}<LockOpen/>{/if}<strong>{dup?t('Drop a folder here · 1 MiB and up'):t('Drop a file to check for locks')}</strong>
 <p>{dup?t('Equal sizes are sampled at the start, middle and end (64 KiB each). Copies require a full SHA-256 match.'):t('Inspect locks before requesting an app to close.')}</p>
 <button class="primary" onclick={()=>pick(dup?'duplicates.pick':'unlock.pick')}><FolderOpen/>{dup?t('Choose folder'):t('Choose file')}</button></article>
 {#if !groups&&!file}<FolderPreview {size} {busy} choose={key=>dup?pick(key):pick('unlock.pick',undefined,key)}/>{/if}
 {#if dup}
 {#if groups?.length}
 <div class="actions"><button onclick={selectCopies}>{t('Keep one per group')}</button>
 <button class="primary" disabled={!ids.length} onclick={()=>act('copies',ids)}><ShieldCheck/>{t('Move to Quarantine')} · {ids.length}</button></div>
 {#each groups as g}
 {const blocked=$derived(g.rows.some(x=>x.blocked))}
 <article><b>{size(g.rows[0].bytes)} · {g.hash.slice(0,16)}</b>
 {#each g.rows as r}
 <div class="line"><input type="checkbox" aria-label={t('Select copy')+' · '+mask(r.name)} disabled={r.keep||blocked} checked={chosen.has(r.id)} onchange={event=>chooseId(r.id,event.currentTarget.checked)}/>
 <button aria-pressed={r.keep} class={{ active: r.keep }} disabled={blocked} onclick={()=>{g.rows.forEach(x=>x.keep=x.id===r.id);ids=ids.filter(id=>id!==r.id)}}>{r.keep?t('Original'):t('Copy')}</button>
 <span>{mask(r.name)}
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
 {:else if groups}<p>{t('No duplicates')}</p>{/if}
 {:else if file}
 <div class="line"><span>{mask(file.name)}</span><button onclick={()=>pick('unlock.refresh')}><RefreshCw/>{t('Check again')}</button></div>
 {#each file.rows as r}
 <div class="line"><span>{mask(r.name)} · PID {r.pid} · {r.allowed?t('Application'):t('System or protected')}<small>{mask(r.path)}</small></span>
 <button disabled={!r.path} onclick={()=>act('show',[r.id])}>{t('Open location')}</button>
 <button disabled={!r.allowed} onclick={()=>act('close',[r.id])}>{t('Request close')}</button></div>
 {:else}<button onclick={()=>file&&act('file',[file.id])}>{t('Move to quarantine')}</button>{/each}
 {/if}
{/if}
</fieldset>
<style>
 fieldset{margin:0;padding:0;border:0;min-width:0}
 .actions,.line,label,.drop{display:flex;align-items:center;gap:10px;padding:12px 0}
 .actions{flex-wrap:wrap}
 .summary{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:10px;margin-bottom:8px}
 .summary div,.review{background:var(--panel);border:1px solid var(--line);border-radius:16px;padding:16px}
 .summary div{color:var(--muted);font-size:13px}
 .summary strong{display:block;color:var(--ink);font-size:20px;margin-top:5px;font-variant-numeric:tabular-nums}
 .summary div:nth-child(2) strong{color:var(--mint)}
 .filters input{flex:1;min-width:120px}
 .filters select{margin:0}
 .review{margin-top:16px;border-inline-start:4px solid #e58268}
 .review .actions{padding-bottom:0}
 .check-results{display:flex;flex-wrap:wrap;gap:8px;padding:10px 12px;background:var(--panel);border-radius:12px;font-size:13px}
 .check-results button{padding:6px 10px;font-size:13px;font-weight:600;border-radius:9px}
 .verified,.actions button.verify{color:var(--mint)}
 [data-integrity]{font-weight:600}
 .review button.danger{color:var(--ink);border-color:#e58268;background:color-mix(in srgb,#e58268 12%,var(--panel))}
 .review button.danger:hover{background:color-mix(in srgb,#e58268 28%,var(--panel))}
 .line span,label span{min-width:0;overflow-wrap:anywhere}
 .line,label{border-bottom:1px solid var(--line)}
 .drop{flex-direction:column;background:linear-gradient(140deg,var(--tint),var(--panel) 62%);border:1px dashed var(--mint);justify-content:center;padding:clamp(24px,8vh,82px) 24px;text-align:center}
 .drop :global(svg){color:var(--mint);width:38px;height:38px}
 .drop button{margin:6px auto}.drop button :global(svg){width:18px;height:18px;color:inherit}
 .drop p{max-width:54ch;margin:4px 0 10px}
 span{flex:1;overflow-wrap:anywhere}
 small{display:block;margin-top:5px}
 input[type=search]{padding:10px;border:1px solid var(--line);border-radius:8px;color:inherit;background:transparent}
</style>
