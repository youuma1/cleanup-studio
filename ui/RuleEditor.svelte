<script lang="ts">
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {size,busy=$bindable()}:{size:(n:number)=>string,busy:string}=$props()
 type Rule={id:string,name:string,path:string,depth:number,days:number,mask:string,enabled:boolean}
 const fresh=()=>({id:'',name:'',days:30,depth:0,mask:'*.tmp',enabled:true})
 let form=$state(fresh()),rows=$state<Rule[]>([]),error=$state('')
 let result=$state<{plan:string,limited:boolean,count:number,bytes:number,skipped:number,excludedCount:number,excludedExamples:string[],examples:string[]}>()
 let offset=$state(0)
 async function move(){
  if(!result||busy)return
  busy='filters'
  try{
   const {moved}=await call<{moved:number}>('filters.move',{plan:result.plan})
   error=t('Quarantine')+' · '+moved+' / '+result.count
  }catch(e){if(e!==-32800)error=t('Operation unavailable or failed')}finally{result=undefined;busy=''}
 }
 async function run(action:string,id=''){
  if(busy)return
  busy='filters';error='';result=undefined;offset=0
  try{
   if(action==='preview')result=await call('filters.preview',{id})
   else{
    rows=await call('filters.'+action,action==='list'?{}:action==='save'?{...form}:{id})
    form=fresh()
   }
  }catch(e){if(e!==-32800)error=t('Operation unavailable or failed')}finally{busy=''}
 }
</script>
<details ontoggle={e=>{if(e.currentTarget.open)void run('list')}}>
 <summary>{t('Custom cleanup rules')} · {t('Dry run')}</summary>
 <div>{#each ['*.log','*.zip','*.png','*.dmp'] as mask}
  <button type="button" disabled={!!busy} onclick={()=>{form={...fresh(),name:mask,mask,days:90};result=undefined}}>{mask}</button>
 {/each}</div>
 <form onsubmit={e=>{e.preventDefault();void run('save')}}>
  <label>{t('Name')}<input required maxlength="48" bind:value={form.name}/></label>
  <label>{t('Mask')}<input required maxlength="64" bind:value={form.mask}/><small>{t('Excluded by rule')} · {'*.log;!keep*.log'}</small></label>
  <label>{t('Older than (days)')}<input type="number" min="1" max="36500" required bind:value={form.days}/></label>
  <label>{t('Subfolder depth')}<input type="number" min="0" max="8" required bind:value={form.depth}/></label>
  <label><input type="checkbox" bind:checked={form.enabled}/>{t('Enabled')}</label>
  <button disabled={!!busy}>{form.id?t('Save'):t('Choose folder')}</button>
  {#if form.id}<button type="button" onclick={()=>form=fresh()}>{t('Cancel')}</button>{/if}
 </form>
 {#each rows as r}
  <div><button disabled={!!busy} onclick={()=>{form={id:r.id,name:r.name,mask:r.mask,depth:r.depth,days:r.days,enabled:r.enabled};result=undefined}}>{r.name} · {r.mask} · {r.days}</button>
   <span>{r.path}</span>
   <button disabled={!!busy||!r.enabled} onclick={()=>run('preview',r.id)}>{r.enabled?t('Preview'):t('Disabled')}</button>
   <button disabled={!!busy} onclick={()=>run('remove',r.id)}>{t('Remove')}</button></div>
 {/each}
 {#if result}<p role="status">{t('Files')} {result.count} · {size(result.bytes)} · {t('Skipped')} {result.skipped}</p>
  {#if result.excludedCount}
   <details class="excluded"><summary>{t('Excluded by rule')} · {result.excludedCount}</summary>
    {#each result.excludedExamples as path}<p>{path}</p>{/each}
    {#if result.excludedCount>result.excludedExamples.length}…{/if}
   </details>
  {/if}
  {#each result.examples.slice(offset,offset+25) as path}<p>{path}</p>{/each}
  <div>
   {#if result.count>25}
    <button disabled={!offset} onclick={()=>offset-=25}>{t('Previous page')}</button>
    <button disabled={offset+25>=result.count} onclick={()=>offset+=25}>{t('Next page')}</button>
   {/if}
   {#if result.limited}{t('Partial list: some rows could not be read.')}
   {:else if result.count}<button disabled={!!busy} onclick={move}>{t('Move to Quarantine')} · {result.count}</button>{/if}
  </div>{/if}
 {#if error}<p role="alert">{error}</p>{/if}
</details>
<style>
 details{margin:12px 0;padding:12px;background:var(--panel);border-radius:14px;overflow-wrap:anywhere}
 summary{cursor:pointer;font-weight:600}
 form,div{display:flex;align-items:end;gap:8px;flex-wrap:wrap;margin:10px 0}
 label,span,p{font-size:13px;color:var(--muted)}
 input:not([type=checkbox]){display:block;width:145px;margin-top:5px}
 span{flex:1;align-self:center}
</style>
