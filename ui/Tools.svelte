<script lang="ts">
 import {Copy as CopyIcon,FolderOpen,RefreshCw,LockOpen,ShieldCheck} from '@lucide/svelte'
 import FolderPreview from './FolderPreview.svelte'
 import {onMount} from 'svelte'
 import {call,perform} from './rpc'
 let feedback=$state('')
 type Entry={count:number,files:number,old14:boolean,old30:boolean,grouped:boolean,id:string,name:string,kind:string,bytes:number,date:string,expired:boolean}
 type Copy={id:string,name:string,bytes:number,keep:boolean,blocked:boolean}
 type Group={hash:string,rows:Copy[]}
 type Target={id:string,name:string,rows:{id:string,name:string,pid:number,path:string,allowed:boolean}[]}
 let {mode,privacy,ru,size,busy=$bindable(),count=$bindable(),vaultBytes=$bindable()}:{mode:string,privacy:boolean,ru:boolean,size:(n:number)=>string,busy:string,count:number,vaultBytes:number|undefined}=$props()
 import {t} from './locale.svelte'
 const mask=(s:string)=>privacy?'••••••':s
 let entries=$state<Entry[]>([]),query=$state(''),kind=$state(''),ids=$state<string[]>([])
 let threshold=$state(0)
 let selectedOld=$derived(entries.filter(e=>threshold===14?e.old14:threshold===30&&e.old30))
 let oldest=$derived(entries.map(e=>e.date).sort()[0])
 const total=(rows:Entry[],key:'count'|'files'|'bytes')=>rows.reduce((n,e)=>n+e[key],0)
 const age=(date:string)=>new Intl.RelativeTimeFormat(document.documentElement.lang,{numeric:'auto'}).format(-Math.floor((Date.now()-Date.parse(date))/86400000),'day')
 const days=(n:number)=>new Intl.NumberFormat(document.documentElement.lang,{style:'unit',unit:'day',unitDisplay:'long'}).format(n)
 let groups=$state<Group[]>(),file=$state<Target>(),error=$state('')
 let visible=$derived(entries.filter(e=>(!kind||kind===e.kind)&&(privacy||e.name.toLowerCase().includes(query.toLowerCase()))))
 let checked=$derived(visible.filter(e=>ids.includes(e.id)).map(e=>e.id))
 let dup=$derived(mode==='dup')
 function typeName(k:string){return k==='Duplicate'?t('Duplicate'):k==='Leftover'?t('Leftover'):t('Disk')}
 async function refresh(){threshold=0;entries=await call<Entry[]>('vault');count=total(entries,'count');vaultBytes=total(entries,'bytes');ids=[]}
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
  busy=mode;error=''
  try{await fn()}catch(e){error=e===-32002?t('Restore conflict'):e===-32800?t('Cancelled'):t('Operation incomplete. Check permissions and rescan.')}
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
   const originals=action==='copies'?groups?.filter(g=>g.rows.some(r=>list.includes(r.id))).map(g=>g.rows.find(r=>r.keep)!.id):undefined
   const result=await perform(action,list,originals)
   feedback=action.startsWith('purge')?(result?.delta==null?t('Space change unknown'):t('Freed on quarantine volume (measured)')+' · '+size(Math.max(0,result.delta))):['copies','file'].includes(action)?t('Quarantined · space not freed'):''
   if(action==='copies')groups=groups?.map(g=>({...g,rows:g.rows.filter(r=>!list.includes(r.id))})).filter(g=>g.rows.length>1)
   if(action==='file')file=undefined
   if(action==='close')file=await call<Target>('unlock.refresh')
  }catch(e){if(action==='copies'&&e!==-32800)groups=undefined;throw e}finally{
   if(action!=='show'&&action!=='close'){

    await refresh()
   }
  }
 })}
 function selectCopies(){ids=groups?.filter(g=>!g.rows.some(r=>r.blocked)).flatMap(g=>g.rows.filter(r=>!r.keep&&!r.blocked).map(r=>r.id))??[]}
</script>
<svelte:window ondrop={drop}/>
<div class="heading"><h1>{#if dup}<CopyIcon/>{:else if mode==='vault'}<ShieldCheck/>{:else}<LockOpen/>{/if}{dup?t('Duplicates'):mode==='vault'?t('Quarantine'):t('Unlocker')}</h1></div>
{#if error}<p role="alert">{error}</p>{/if}
<p role="status">{feedback}</p>
<fieldset disabled={!!busy}>
{#if mode==='vault'}
 <p>{t('Items')} {total(entries,'count')} · {size(total(entries,'bytes'))}
 {#if oldest} · {t('Oldest')} {new Date(oldest).toLocaleDateString(document.documentElement.lang)}{/if}</p>
 <div class="actions">
  {#each [14,30] as n}
   <button data-days={n} disabled={!entries.some(e=>n===14?e.old14:e.old30)} onclick={()=>threshold=n}>{t('Purge older than')} {days(n)}</button>
  {/each}
 </div>
 {#if threshold}
  <div class="actions" data-preview>
   <strong>{t('Delete permanently?')} · {t('Purge older than')} {days(threshold)} · {t('Files')} {total(selectedOld,'files')} · {t('Total bytes')} {total(selectedOld,'bytes').toLocaleString(document.documentElement.lang)} ({size(total(selectedOld,'bytes'))})</strong>
   <button onclick={()=>threshold=0}>{t('Cancel')}</button>
   <button data-confirm onclick={()=>act('purge'+threshold,selectedOld.map(e=>e.id))}>{t('Delete permanently')}</button>
  </div>
 {/if}
 <div class="actions">
 {#if !privacy}<input type="search" placeholder={t('Search path')} bind:value={query}/>{/if}
 <select bind:value={kind}><option value="">{t('All types')}</option>
 {#each [...new Set(entries.map(e=>e.kind))] as k}<option value={k}>{typeName(k)}</option>{/each}</select>
 <button onclick={()=>ids=checked.length===visible.length?[]:visible.map(e=>e.id)}>{t('Select all')}</button>
 </div>
 <div class="actions">
 {#each [['restore',t('Restore')],['folder',t('Restore to…')],['purge',t('Delete permanently')]] as a}
 <button disabled={!checked.length||(a[0]==='folder'&&entries.some(e=>checked.includes(e.id)&&e.grouped))} onclick={()=>act(a[0],checked)}>{a[1]}</button>{/each} {checked.length}
 </div>
 {#each visible as e}
 <label><input type="checkbox"  value={e.id} bind:group={ids}/><span>{mask(e.name)}<small>{typeName(e.kind)} · {age(e.date)} · {new Date(e.date).toLocaleString(document.documentElement.lang)} {e.expired?t('· TTL expired'):''}</small></span>{size(e.bytes)}</label>
 {:else}<p>{t('No entries')}</p>{/each}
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
 <article><b>{size(g.rows[0].bytes)} · {g.hash.slice(0,16)}</b>
 {#each g.rows as r}
 <div class="line"><input type="checkbox" aria-label={t('Select copy')} disabled={r.keep||g.rows.some(x=>x.blocked)} value={r.id} bind:group={ids}/>
 <button class:active={r.keep} disabled={g.rows.some(x=>x.blocked)} onclick={()=>{g.rows.forEach(x=>x.keep=x.id===r.id);ids=ids.filter(id=>id!==r.id)}}>{r.keep?t('Original'):t('Copy')}</button>
 <span>{mask(r.name)}
 {#if !privacy&&photo?.id===r.id}
  {#if photo.thumb}<canvas width={photo.thumb.width} height={photo.thumb.height} use:paint={photo.thumb} style="display:block;max-width:100%;height:auto"></canvas>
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
 {:else}<button onclick={()=>act('file',[file!.id])}>{t('Move to quarantine')}</button>{/each}
 {/if}
{/if}
</fieldset>
<style>
 fieldset{margin:0;padding:0;border:0;min-width:0}
 .actions,.line,label,.drop{display:flex;align-items:center;gap:10px;padding:12px 0}
 .actions{flex-wrap:wrap}
 .line,label{border-bottom:1px solid var(--line)}
 .drop{flex-direction:column;background:linear-gradient(140deg,var(--tint),var(--panel) 62%);border:1px dashed var(--mint);justify-content:center;padding:clamp(24px,8vh,82px) 24px;text-align:center}
 .drop :global(svg){color:var(--mint);width:38px;height:38px}
 .drop button{margin:6px auto}.drop button :global(svg){width:18px;height:18px;color:inherit}
 .drop p{max-width:54ch;margin:4px 0 10px}
 span{flex:1;overflow-wrap:anywhere}
 small{display:block;margin-top:5px}
 input[type=search]{padding:10px;border:1px solid var(--line);border-radius:8px;color:inherit;background:transparent}
</style>
