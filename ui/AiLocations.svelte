<script module lang="ts">
 export type Location={platform:string,source:string,status:string,path:string,index:number}
</script>
<script lang="ts">
 import {t} from './locale.svelte'
 let {rows,disabled,remove}:{rows:Location[],disabled:boolean,remove:(index:number)=>void}=$props()
</script>
<details>
 <summary>{t('Storage locations')} ({rows.length})</summary>
 {#each rows as row}
  <div>
   <strong>{row.platform} · {t(row.source)}</strong> — {t(row.status)}
   {#if row.index>=0}<button {disabled} onclick={()=>remove(row.index)}>{t('Remove')}</button>{/if}
   <small>{row.path}</small>
  </div>
 {/each}
</details>
<style>
 summary{cursor:pointer}
 div{padding:6px;border-bottom:1px solid var(--line);overflow-wrap:anywhere}
 small{display:block}
</style>
