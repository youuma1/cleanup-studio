<script lang="ts">
 import {confirmationKeys} from './confirmation'
 import {shortcuts} from './shortcuts'
 import {t} from './locale.svelte'
 let dialog:HTMLDialogElement
 let opener:HTMLElement|null=null
 export function show(){
  opener=document.activeElement instanceof HTMLElement?document.activeElement:null
  dialog.showModal()
 }
 function onClose(){opener?.focus();opener=null}
</script>
<dialog {@attach confirmationKeys} bind:this={dialog} onclose={onClose} aria-labelledby="shortcut-heading">
 <h2 id="shortcut-heading">{t('Shortcuts')}</h2>
 {#each shortcuts as [,keys,label]}
  <p>{t(label)} <kbd>{keys}</kbd></p>
 {/each}
 <p>{t('Select item')} <kbd>{'Space'}</kbd></p>
 <p>{t('Navigate list')} <kbd>{'↑ / ↓'}</kbd></p>
 <button onclick={()=>dialog.close()}>{t('Close')}</button>
</dialog>
<style>
 p{display:flex;justify-content:space-between;gap:3rem}
</style>
