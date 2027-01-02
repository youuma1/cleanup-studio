<script lang="ts">
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {busy=$bindable(),initial='',privacy=false}:{busy:string,initial?:'history'|'compare'|'',privacy?:boolean}=$props()
 let opened=$state(false),initialized=$state(false)
 $effect(()=>{
  if(initial&&!privacy&&!initialized&&!busy){
   initialized=true;opened=true
   void load(initial==='compare'?'driftDiff':'list')
  }
 })
 type Delta={name:string,source:string,change:string,before:boolean|null,after:boolean|null}
 type Timeline={date:string,pinned:boolean,added:number,removed:number,changed:number}
 let timeline=$state<Timeline[]>([]),exported=$state(false),currentDiff=$state(false)
 let offset=$state(0)
 let dates=$state<string[]>([]),a=$state(''),b=$state(''),rows=$state<Delta[]>(),error=$state('')
 async function load(action:string){
  if(busy)return
  busy='boot';offset=0;error='';rows=undefined;exported=false;currentDiff=action==='driftDiff'
  try{
   if(action==='compare')rows=await call('boot.compare',{a,b})
   else if(action==='driftDiff')rows=await call('boot.driftDiff')
   else{
    dates=await call('boot.'+action,action==='pin'?{date:a}:{})
    a=dates.find(d=>d.startsWith('!'))??dates.at(-2)??dates[0]??'';b=dates.at(-1)??''
   }
   timeline=await call<Timeline[]>('boot.timeline')
  }catch{error=t('Operation unavailable or failed')}finally{busy=''}
 }
 async function exportDiff(markdown:boolean,live=currentDiff){
  if(busy||(!live&&(!a||!b||a===b)))return
  busy='boot';error='';exported=false
  try{exported=await (live?call<boolean>('boot.exportCurrent',{markdown}):call<boolean>('boot.export',{a,b,markdown}))}
  catch{error=t('Operation unavailable or failed')}finally{busy=''}
 }
 const describe=(v:boolean|null)=>v===null?'—':t(v?'Enabled':'Disabled')
</script>
<details open={opened} data-boot-history ontoggle={e=>{opened=e.currentTarget.open;if(opened&&!privacy&&!initialized)void load('list')}}>
 <summary>{t('Startup snapshots')} · {t('Read only')}</summary>
 <div class="bar">
  {#if privacy}
   <button disabled={!!busy} onclick={()=>exportDiff(false,true)}>{t('Export report')} · {'JSON'}</button>
   <button disabled={!!busy} onclick={()=>exportDiff(true,true)}>{t('Export report')} · {'Markdown'}</button>
  {:else}
  <button disabled={!!busy} onclick={()=>load('save')}>{t('Save')} · {dates.length}/12</button>
  {#if initial==='compare'&&!dates.length}<button disabled={!!busy} onclick={()=>load('list')}>{t('Startup snapshots')}</button>{/if}
  {#if currentDiff&&rows}
   <button disabled={!!busy} onclick={()=>exportDiff(false)}>{t('Export report')} · {'JSON'}</button>
   <button disabled={!!busy} onclick={()=>exportDiff(true)}>{t('Export report')} · {'Markdown'}</button>
  {/if}
  {#if dates.length}
   {#each ['A','B'] as id,i}
    <label>{id}<select value={i?b:a} disabled={!!busy} onchange={e=>{rows=undefined;currentDiff=false;if(i)b=e.currentTarget.value;else a=e.currentTarget.value}}>
     {#each dates as d}<option value={d}>{d.startsWith('!')?t('Clean start')+' · ':''}{new Date(d.replace('!','')).toLocaleString(document.documentElement.lang)}</option>{/each}
    </select></label>
   {/each}
   <button disabled={!!busy||a.startsWith('!')} onclick={()=>load('pin')}>{t('Clean start')} ← {t('Save')}</button>
   <button disabled={a===b||!!busy} onclick={()=>load('compare')}>{t('Compare')}</button>
   <button disabled={a===b||!!busy} onclick={()=>exportDiff(false)}>{t('Export report')} · {'JSON'}</button>
   <button disabled={a===b||!!busy} onclick={()=>exportDiff(true)}>{t('Export report')} · {'Markdown'}</button>
  {/if}
  {/if}
 </div>
 {#if exported}<p role="status">{t('Saved')}</p>{/if}
 {#if timeline.length}
  <ol data-boot-timeline>
   {#each timeline as row,i (row.date)}
    <li>{new Date(row.date).toLocaleString(document.documentElement.lang)}{row.pinned?' · '+t('Clean start'):''}
     {#if i>0} · {t('New')} {row.added} · {t('Removed')} {row.removed} · {t('Changed')} {row.changed}{/if}</li>
   {/each}
  </ol>
 {/if}
 {#if rows}<p>{t('Changed')} · {rows.length}</p>
   {#if offset}<button onclick={()=>offset-=40}>{t('Previous page')}</button>{/if}
  {#if offset+40<rows.length}<button onclick={()=>offset+=40}>{t('Next page')}</button>{/if}
  {#each rows.slice(offset,offset+40) as row}<p><b>{t(row.change)}</b> · {row.source} · {row.name} {#if row.before!==row.after}{describe(row.before)} → {describe(row.after)}{/if}</p>{/each}
 {/if}
 {#if error}<p role="alert">{error}</p>{/if}
</details>
<style>details{padding:10px;background:var(--panel);border-radius:12px;overflow-wrap:anywhere}summary{cursor:pointer}.bar{flex-wrap:wrap;margin-top:8px}p{font-size:13px}</style>
