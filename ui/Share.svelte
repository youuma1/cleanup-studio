<script lang="ts">
 import {call} from './rpc'
 import {Copy,Download} from '@lucide/svelte'
 import {t} from './locale.svelte'
 import {renderCard,type Card} from './card'
 import {tick} from 'svelte'
 let {bytes,seconds=0,count=0,groups=[],mode,caption=''}:{bytes:number,seconds?:number,count?:number,groups?:{group:number,bytes:number}[],mode:Card['mode'],caption?:string}=$props()
 let status=$state(''),pending=$state(false),png=$state(''),canvas=$state<HTMLCanvasElement>()
 const input=$derived({mode,bytes,count,seconds,parts:Array.from({length:8},(_,i)=>groups.reduce((n,g)=>n+(g.group===i?g.bytes:0),0))})
 let snapshot=$state.raw<Card>()
 async function preview(){
   pending=true;status=''
   try{
     const current=input
     const data=await call<Card>('share.preview',current)
     if(current!==input)return
     snapshot=current
     await tick()
     png=renderCard(data,canvas,caption)
   }catch{snapshot=undefined;status=t('Export failed')}finally{pending=false}
 }
 async function share(save:boolean){
   if(snapshot!==input||!png)return
   pending=true;status=''
   try{if(await call<boolean>('share.png',{png,save}))status=save?t('Saved'):t('Copied')}
   catch{status=t('Export failed')}finally{pending=false}
 }
</script>
<div>
 <button disabled={pending} onclick={()=>snapshot===input?snapshot=undefined:preview()}><Copy/>{t('Preview PNG')}</button>
 {#if snapshot===input}
  <canvas bind:this={canvas} aria-label={t('Preview')}></canvas>
 <button disabled={pending||!png} onclick={()=>share(false)}><Copy/>{t('Copy card (PNG)')}</button>
 <button disabled={pending||!png} onclick={()=>share(true)}><Download/>{t('Save PNG')}</button>
 {/if}
 <span role="status">{status}</span>
</div>
<style>canvas{width:100%;max-width:600px;height:auto}div{display:flex;align-items:center;gap:6px;flex-wrap:wrap;margin:0;min-width:0;max-width:100%}</style>
