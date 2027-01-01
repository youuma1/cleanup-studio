<script lang="ts">
 import {t} from './locale.svelte'
 import type {QueuePreview} from './hub-contracts'
 let {queuePreview,running,size,copyText}:{queuePreview:QueuePreview,running:boolean,size:(n:number)=>string,copyText:(text:string)=>void}=$props()
</script>
<section data-queue-preview>
    <strong>{t('Execution plan')}</strong>
    <p>{t('Free space')} · {size(queuePreview.freeBytes)}</p>
    {#if queuePreview.commands?.length}<button type="button" onclick={()=>copyText(queuePreview.commands.join('\n'))}>{t('Copy commands')}</button>{/if}
    {#if running}<p class="wg-warn">{t('Running now')}</p>{/if}
    <ol>{#each queuePreview.order as step}<li>{step.manager} · {step.name}</li>{/each}</ol>
    {#if queuePreview.snapshots.length}<p>{t('Snapshots')} · {queuePreview.snapshots.join(' · ')}</p>{/if}
   </section>
<style>
 .wg-warn{margin:0;padding:8px 12px;border-radius:10px;background:var(--tint);color:var(--ink);font-size:12.5px}
</style>
