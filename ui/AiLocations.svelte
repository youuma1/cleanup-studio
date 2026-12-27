<script module lang="ts">
 export type Location={platform:string,source:string,status:string,path:string,index:number}
</script>
<script lang="ts">
 import {t} from './locale.svelte'
 let {rows,disabled,privacy=false,remove}:{rows:Location[],disabled:boolean,privacy?:boolean,remove:(index:number)=>void}=$props()
 const missing=$derived(rows.filter(r=>r.status==='Path not found'&&r.index<0))
</script>
{#snippet location(row:Location)}
 <div>
  <strong>{row.platform} · {t(row.source)}</strong>
  <small>{privacy?'••••':row.path}</small>
  {#if row.status!=='Path not found'||row.index>=0}<span>{t(row.status)}</span>{/if}
  {#if row.index>=0}<button {disabled} onclick={()=>remove(row.index)}>{t('Remove')}</button>{/if}
 </div>
{/snippet}
<details>
 <summary>{t('Storage locations')} · {rows.length-missing.length} / {rows.length}</summary>
 {#each rows as row}{#if !missing.includes(row)}{@render location(row)}{/if}{/each}
 {#if missing.length}
  <details>
   <summary>{t('Path not found')} ({missing.length})</summary>
   {#each missing as row}{@render location(row)}{/each}
  </details>
 {/if}
</details>
<style>
 details{background:var(--panel);border-radius:14px;padding:10px 16px;border:1px solid var(--line);margin:10px 0}strong{font-size:14px}small{overflow-wrap:anywhere}summary{cursor:pointer;padding:5px 0}
 div{display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:4px 0;border-bottom:1px solid var(--line);overflow-wrap:anywhere;font-size:13px}
 small{flex:1 1 200px;min-width:0}
</style>
