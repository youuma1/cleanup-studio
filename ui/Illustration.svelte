<script lang="ts">
 let {kind}:{kind:'vault'|'search'|'undo'|'dups'|'ai'|'welcome'}=$props()
</script>
<svg class="illus" viewBox="0 0 120 88" fill="none" aria-hidden="true">
 <defs>
  <linearGradient id={'ig-'+kind} x1="12" y1="8" x2="108" y2="80" gradientUnits="userSpaceOnUse">
   <stop offset="0%" stop-color="var(--mint)" stop-opacity=".28"/>
   <stop offset="100%" stop-color="var(--blue)" stop-opacity=".08"/>
  </linearGradient>
 </defs>
 <rect x="14" y="10" width="92" height="68" rx="18" fill={'url(#ig-'+kind+')'} stroke="var(--hairline)" stroke-width="1.2"/>
 {#if kind==='vault'}
  <path d="M60 22 80 30v15c0 13-8.4 22.8-20 27-11.6-4.2-20-14-20-27V30l20-8Z" fill="var(--panel)" stroke="var(--mint)" stroke-width="2" stroke-linejoin="round"/>
  <path d="m52 46 5.5 5.5L69 39" stroke="var(--mint)" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/>
 {:else if kind==='search'}
  <circle cx="55" cy="41" r="15" fill="var(--panel)" stroke="var(--blue)" stroke-width="2"/>
  <path d="m66.5 52.5 11 11" stroke="var(--mint)" stroke-width="2.6" stroke-linecap="round"/>
  <path d="M49 41h12" stroke="var(--muted)" stroke-width="2" stroke-linecap="round"/>
 {:else if kind==='undo'}
  <circle cx="60" cy="44" r="21" fill="var(--panel)" stroke="var(--hairline)" stroke-width="1.5"/>
  <path d="M46 40a15 15 0 1 1 3 14" stroke="var(--mint)" stroke-width="2.3" stroke-linecap="round"/>
  <path d="M45 32v9h9" stroke="var(--mint)" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round"/>
 {:else if kind==='dups'}
  <rect x="34" y="24" width="32" height="38" rx="7" fill="var(--panel)" stroke="var(--blue)" stroke-width="1.8"/>
  <rect x="54" y="30" width="32" height="38" rx="7" fill="var(--panel)" stroke="var(--mint)" stroke-width="2"/>
  <path d="M62 44h16M62 52h11" stroke="var(--muted)" stroke-width="2" stroke-linecap="round"/>
 {:else if kind==='ai'}
  <circle cx="42" cy="44" r="7" fill="var(--panel)" stroke="var(--c-violet, var(--blue))" stroke-width="2"/>
  <circle cx="78" cy="31" r="6" fill="var(--panel)" stroke="var(--mint)" stroke-width="2"/>
  <circle cx="78" cy="57" r="6" fill="var(--panel)" stroke="var(--blue)" stroke-width="2"/>
  <path d="M48.5 41.5 72.2 33M48.5 46.5 72.2 55" stroke="var(--mint)" stroke-width="1.8" stroke-dasharray="3 3"/>
 {:else}
  <path d="M36 33 60 20 84 33 60 46Z" fill="var(--panel)" stroke="var(--mint)" stroke-width="2.2" stroke-linejoin="round"/>
  <path d="M36 45 60 58 84 45M36 56 60 69 84 56" stroke="var(--blue)" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
 {/if}
</svg>
<style>
 .illus{width:112px;height:82px;display:block;flex:none}
</style>
