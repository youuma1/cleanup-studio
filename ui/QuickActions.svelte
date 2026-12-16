<script lang="ts">
 import {call} from './rpc'
 import {t} from './locale.svelte'
 let {id}:{id:string}=$props()
 let status=$state('')
 async function act(method:string){
   try{status=await call<boolean>(method,{id})?'Done':'Skipped'}
   catch{status='Skipped'}
 }
</script>
<div class="quick">
 <button onclick={()=>act('shell.copyPath')}>{t('Copy path')}</button>
 <button onclick={()=>act('shell.openApprovedLocation')}>{t('Show in Explorer')}</button>
 <span role="status">{status?t(status):''}</span>
</div>
<style>
 .quick{display:flex;flex-wrap:wrap;gap:6px;grid-column:1/-1}
</style>
