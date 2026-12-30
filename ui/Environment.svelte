<script lang="ts">
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {busy=$bindable()}:{busy:string}=$props()
 const labels:Record<string,string>={clean:'Clean & Safe',dev:'Developer',gaming:'Gaming & Speed',privacy:'Fewer recommendations',minimal:'Minimalism',battery:'Laptop & Battery'}
 type Summary={items:{id:string,status:string}[],profiles:string[],rules:{mask:string,days:number,depth?:number}[],sets:number,pins:string[],skips:string[]}
 let profiles=$state<string[]>([]),result=$state<Summary>(),message=$state(''),limit=$state(40)
 let selected=$state<string[]>([])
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
 async function run(save:boolean){
  if(busy)return
  busy='environment';result=undefined;message='';limit=40;selected=[]
  try{
   result=save?await call<Summary>('env.export',{profiles}):await call<Summary>('env.preview')
   message=t(save?'Export preset':'Preview')
  }catch{message=t('Operation unavailable or failed')}finally{busy=''}
 }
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
 <div role="status">{busy==='environment'?t('Checking…'):message}</div>
 {#if result}
  <p>{t('Quick profiles')} · {result.profiles.map(x=>t(labels[x])).join(', ')||'—'} · {t('Cleanup')} × {result.sets}</p>
  <p>{t('Custom cleanup rules')} · {result.rules.map(r=>r.mask+' > '+r.days+' · '+t('Subfolder depth')+' '+(r.depth??0)).join(', ')||'—'}</p>
  {#each result.rules as rule}
   <button disabled={!!busy} onclick={()=>importRule(rule)}>{t('Choose folder')} · {rule.mask} · {rule.days} · {t('Disabled')}</button>
  {/each}
  <p>{t('Pinned')} · {result.pins.join(', ')||'—'}</p><p>{t('Skipped')} · {result.skips.join(', ')||'—'}</p>
  <button disabled={!!busy||!selected.length||selected.length>500} onclick={script}>{t('Save install script (.ps1)')} ({selected.length})</button>
  {#each result.items.slice(limit-40,limit) as item}<div class="entry"><label>{#if item.status==='Missing locally'}<input type="checkbox" value={item.id} bind:group={selected}/>{/if}<b>{item.id}</b></label><span>{t(item.status)}</span></div>{/each}
   {#if limit>40}<button onclick={()=>limit-=40}>{t('Previous page')}</button>{/if}
  {#if result.items.length>limit}<button onclick={()=>limit+=40}>+ {result.items.length-limit}</button>{/if}
 {/if}
</details>
<style>
 details{width:100%;overflow-wrap:anywhere}
 summary{font-weight:600;cursor:pointer}
 fieldset,.actions,.entry{display:flex;flex-wrap:wrap;gap:8px 16px;padding:8px 0;border:none}
 .entry{justify-content:space-between;border-top:1px solid var(--border)}
 label{display:flex;align-items:center;gap:5px}
</style>
