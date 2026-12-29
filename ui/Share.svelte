<script lang="ts">
 import {call} from './rpc'
 import {Copy,Download} from '@lucide/svelte'
 import {t} from './locale.svelte'
 import {renderCard,type Card,type CardTheme} from './card'
 import {tick} from 'svelte'
 let {bytes,seconds=0,count=0,groups=[],mode,caption=''}:{bytes:number,seconds?:number,count?:number,groups?:{group:number,bytes:number}[],mode:Card['mode'],caption?:string}=$props()
 let status=$state(''),pending=$state(false),png=$state(''),canvas=$state<HTMLCanvasElement>(),style=$state<CardTheme>('emerald')
 const styles:[CardTheme,string][]=[['emerald','Emerald'],['midnight','Midnight'],['sunset','Sunset'],['light','Light']]
 const input=$derived({mode,bytes,count,seconds,parts:Array.from({length:8},(_,i)=>groups.reduce((n,g)=>n+(g.group===i?g.bytes:0),0))})
 let snapshot=$state.raw<Card>()
 let verified=$state.raw<Card>()
 async function preview(){
   pending=true;status=''
   try{
     const current=input
     const data=await call<Card>('share.preview',current)
     if(current!==input)return
     verified=data
     snapshot=current
     await tick()
     png=renderCard({...data,caption:caption||undefined,style},canvas)
   }catch{snapshot=undefined;verified=undefined;status=t('Export failed')}finally{pending=false}
 }
 async function pickStyle(next:CardTheme){
   style=next
   if(snapshot===input&&verified){
     await tick()
     png=renderCard({...verified,caption:caption||undefined,style},canvas)
   }
 }
 async function share(save:boolean){
   if(snapshot!==input||!png)return
   pending=true;status=''
   try{if(await call<boolean>('share.png',{png,save}))status=save?t('Saved'):t('Copied')}
   catch{status=save?t('Export failed'):t('Copy failed')}finally{pending=false}
 }
</script>
<div class="share-wrap">
 <button disabled={pending} onclick={()=>snapshot===input?snapshot=undefined:preview()}><Copy/>{t('Preview PNG')}</button>
 {#if snapshot===input}
  <div class="share-panel">
   <div class="share-bar" role="group" aria-label={t('Card style')}>
    <small>{t('Card style')}</small>
    <div class="segmented">
     {#each styles as [key,label]}
      <button type="button" class={{ active: style===key }} aria-pressed={style===key} onclick={()=>pickStyle(key)}>{t(label)}</button>
     {/each}
    </div>
   </div>
   <canvas bind:this={canvas} aria-label={t('Preview')}></canvas>
   <div class="share-actions">
    <button class="primary" disabled={pending||!png} onclick={()=>share(false)}><Copy/>{t('Copy card (PNG)')}</button>
    <button disabled={pending||!png} onclick={()=>share(true)}><Download/>{t('Save PNG')}</button>
   </div>
  </div>
 {/if}
 <span role="status">{status}</span>
</div>
<style>
 .share-wrap{display:flex;align-items:center;gap:8px;flex-wrap:wrap;margin:0;min-width:0;max-width:100%}
 .share-panel{flex:1 0 100%;display:flex;flex-direction:column;gap:10px;padding:12px;border-radius:14px;background:var(--surface-recessed);border:1px solid var(--hairline);margin-top:4px}
 .share-bar,.share-actions{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
 canvas{width:100%;max-width:620px;height:auto;border-radius:12px;box-shadow:var(--shadow)}
</style>
