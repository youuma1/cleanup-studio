<script lang="ts">
 import {Copy,FolderOpen} from '@lucide/svelte'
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
 <button onclick={()=>act('shell.copyPath')}><Copy/>{t('Copy path')}</button>
 <button onclick={()=>act('shell.openApprovedLocation')}><FolderOpen/>{t('Show in Explorer')}</button>
 <span role="status">{status?t(status):''}</span>
</div>
<style>
 .quick button{background:var(--hover);color:var(--ink);border:1px solid var(--line);padding:6px 10px;font-size:13px}.quick{display:flex;flex-wrap:wrap;gap:6px;grid-column:1/-1}
</style>
