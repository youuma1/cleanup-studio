<script lang="ts">
 import {call} from './rpc'
 import {Copy,Download} from '@lucide/svelte'
 let {ru,bytes,seconds,groups,mode}:{ru:boolean,bytes:number,seconds:number,groups:{group:number,bytes:number}[],mode:'found'|'clean'|'dev'|'ai'}=$props()
 let status=$state(''),pending=$state(false)
 const t=(en:string,r:string)=>ru?r:en
 import {renderCard} from './card'
 async function share(save:boolean){
   pending=true;status=''
   try{if(await call<boolean>('share.png',{png:renderCard(ru,bytes,seconds,groups,mode),save}))status=save?t('Saved','Сохранено'):t('Copied','Скопировано')}
   catch{status=t('Export failed','Ошибка экспорта')}finally{pending=false}
 }
</script>
<div>
 <button disabled={pending} onclick={()=>share(false)}><Copy/>{t('Copy card (PNG)','Копировать карточку (PNG)')}</button>
 <button disabled={pending} onclick={()=>share(true)}><Download/>{t('Save PNG','Сохранить PNG')}</button>
 <span role="status">{status}</span>
</div>
<style>div{display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin:0}</style>
