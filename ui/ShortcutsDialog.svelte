<script lang="ts">
 import {confirmationKeys} from './confirmation'
 import {shortcuts} from './shortcuts'
 import {t} from './locale.svelte'
 let dialog:HTMLDialogElement
 export function show(){dialog.showModal()}
</script>
<dialog {@attach confirmationKeys} bind:this={dialog} aria-labelledby="shortcut-heading">
 <h2 id="shortcut-heading">{t('Shortcuts')}</h2>
 {#each shortcuts as [,keys,label]}
  <p>{t(label)} <kbd>{keys}</kbd></p>
 {/each}
 <button onclick={()=>dialog.close()}>{t('Close')}</button>
</dialog>
<style>
 p{display:flex;justify-content:space-between;gap:3rem}
</style>
