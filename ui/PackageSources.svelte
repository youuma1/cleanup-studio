<script lang="ts">
 import {t} from './locale.svelte'
 import type {ManagerConfig} from './hub-contracts'
 let {configs,busy,size,loadConfigs}:{configs:ManagerConfig[]|null,busy:string,size:(n:number)=>string,loadConfigs:()=>unknown}=$props()
</script>
<details class="source-diag" data-package-config>
    <summary>{t('Source diagnostics')} · {t('Local package configuration')}</summary>
    <button class="row-btn" disabled={!!busy} onclick={loadConfigs}>{t('Check')}</button>
    {#each configs??[] as config (config.manager)}
     <div class="source-diag-card">
      <b>{config.manager}{#if config.manager==='WinGet'} · {config.installMode==='packaged'?'MSIX':config.installMode==='unpackaged'?t('Unpackaged'):t('Unavailable')}{/if}</b>
      {#if !config.detected}<small>{t('Unavailable')}</small>{/if}
      {#if config.detected&&config.sourcesAvailable&&config.sources.length}<small>{config.sources.join(' · ')}</small>{/if}
      {#if config.detected&&!config.sourcesAvailable}<small>{t('Unavailable sources')}</small>{/if}
      {#if config.cacheBytes>0}<small>{t('Cache')} · {size(config.cacheBytes)}</small>{/if}
      {#each config.settings as flag}<small>{flag}</small>{/each}
     </div>
    {/each}
   </details>
