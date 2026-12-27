<script lang="ts">
 import {t} from './locale.svelte'
 let {id}:{id:string}=$props()
 const supported=new Set([
  'extensions','hidden','explorer.launchToPc','explorer.classicMenu','explorer.compactMode',
  'explorer.fullPath','explorer.statusBar','explorer.noSyncAds','taskbar.alignLeft',
  'taskbar.hideWidgets','taskbar.hideSearch','taskbar.hideCopilotButton','taskbar.clockSeconds',
  'taskbar.endTask','input.noMouseAccel','privacy.noTips'
 ])
</script>
{#if supported.has(id)}
 <div class="tw-preview" aria-hidden="true">
  <div class="tw-box">
   <span class="tw-cap">{t('Before')}</span>
   <svg viewBox="0 0 112 46" fill="none">
    <rect x="1" y="1" width="110" height="44" rx="7" fill="var(--surface-recessed)" stroke="var(--hairline)"/>
    {#if id==='extensions'}
     <rect x="10" y="13" width="14" height="18" rx="3" fill="var(--panel)" stroke="var(--muted)" stroke-width="1.2"/>
     <text x="30" y="25" fill="var(--ink)" font-size="10" font-family="system-ui">{'report'}</text>
    {:else if id==='hidden'}
     <rect x="12" y="13" width="24" height="18" rx="4" fill="var(--panel)" stroke="var(--muted)"/>
     <rect x="44" y="13" width="24" height="18" rx="4" fill="var(--panel)" stroke="var(--muted)" stroke-dasharray="2 2" opacity=".55"/>
    {:else if id==='explorer.classicMenu'}
     <rect x="16" y="7" width="80" height="32" rx="5" fill="var(--panel)" stroke="var(--hairline)"/>
     <rect x="22" y="12" width="14" height="8" rx="2" fill="var(--hover)"/>
     <rect x="40" y="12" width="14" height="8" rx="2" fill="var(--hover)"/>
     <rect x="22" y="24" width="60" height="4" rx="2" fill="var(--muted)" opacity=".45"/>
     <rect x="22" y="31" width="44" height="4" rx="2" fill="var(--blue)" opacity=".6"/>
    {:else if id==='explorer.compactMode'}
     <rect x="10" y="8" width="92" height="12" rx="3" fill="var(--panel)"/>
     <rect x="10" y="25" width="92" height="12" rx="3" fill="var(--panel)"/>
    {:else if id==='explorer.fullPath'||id==='explorer.launchToPc'}
     <rect x="8" y="8" width="96" height="11" rx="3" fill="var(--panel)"/>
     <rect x="14" y="12" width="26" height="3" rx="1.5" fill="var(--muted)"/>
     <rect x="12" y="24" width="24" height="14" rx="3" fill="var(--hover)"/>
     <rect x="42" y="24" width="24" height="14" rx="3" fill="var(--hover)"/>
    {:else if id==='explorer.statusBar'}
     <rect x="8" y="8" width="96" height="30" rx="4" fill="var(--panel)"/>
     <rect x="14" y="14" width="40" height="4" rx="2" fill="var(--muted)" opacity=".5"/>
    {:else if id==='explorer.noSyncAds'||id==='privacy.noTips'}
     <rect x="8" y="7" width="96" height="13" rx="3" fill="color-mix(in srgb,#e5a03a 28%,var(--panel))" stroke="#e5a03a" stroke-opacity=".5"/>
     <rect x="14" y="12" width="54" height="3" rx="1.5" fill="#e5a03a"/>
     <rect x="8" y="25" width="96" height="13" rx="3" fill="var(--panel)"/>
    {:else if id==='taskbar.alignLeft'}
     <rect x="4" y="26" width="104" height="16" rx="4" fill="var(--panel)"/>
     <rect x="40" y="30" width="8" height="8" rx="2" fill="var(--blue)"/>
     <rect x="52" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".6"/>
     <rect x="64" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".6"/>
    {:else if id==='taskbar.hideWidgets'||id==='taskbar.hideSearch'||id==='taskbar.hideCopilotButton'}
     <rect x="4" y="26" width="104" height="16" rx="4" fill="var(--panel)"/>
     <rect x="10" y="30" width="12" height="8" rx="2" fill="#e5a03a" opacity=".75"/>
     <rect x="28" y="30" width="22" height="8" rx="4" fill="var(--hover)"/>
     <rect x="56" y="30" width="8" height="8" rx="2" fill="var(--blue)"/>
     <rect x="68" y="30" width="8" height="8" rx="2" fill="#a78bfa" opacity=".8"/>
    {:else if id==='taskbar.clockSeconds'}
     <rect x="4" y="22" width="104" height="20" rx="4" fill="var(--panel)"/>
     <text x="64" y="35" fill="var(--ink)" font-size="10" font-family="monospace">14:25</text>
    {:else if id==='taskbar.endTask'}
     <rect x="24" y="10" width="64" height="26" rx="5" fill="var(--panel)" stroke="var(--hairline)"/>
     <rect x="30" y="16" width="38" height="4" rx="2" fill="var(--muted)" opacity=".6"/>
     <rect x="30" y="25" width="46" height="4" rx="2" fill="var(--muted)" opacity=".4"/>
    {:else}
     <path d="M12 36 Q48 34 62 20 T100 10" stroke="#e5a03a" stroke-width="2" fill="none"/>
    {/if}
   </svg>
  </div>
  <span class="tw-arrow">→</span>
  <div class="tw-box after">
   <span class="tw-cap">{t('After')}</span>
   <svg viewBox="0 0 112 46" fill="none">
    <rect x="1" y="1" width="110" height="44" rx="7" fill="var(--surface-recessed)" stroke="color-mix(in srgb,var(--mint) 38%,var(--hairline))"/>
    {#if id==='extensions'}
     <rect x="10" y="13" width="14" height="18" rx="3" fill="var(--panel)" stroke="var(--mint)" stroke-width="1.3"/>
     <text x="30" y="25" fill="var(--ink)" font-size="10" font-family="system-ui">{'report'}<tspan fill="var(--mint)" font-weight="700">{'.pdf'}</tspan></text>
    {:else if id==='hidden'}
     <rect x="12" y="13" width="24" height="18" rx="4" fill="var(--panel)" stroke="var(--muted)"/>
     <rect x="44" y="13" width="24" height="18" rx="4" fill="var(--panel)" stroke="var(--mint)" stroke-width="1.3"/>
     <rect x="76" y="13" width="24" height="18" rx="4" fill="var(--panel)" stroke="var(--mint)" stroke-width="1.3"/>
    {:else if id==='explorer.classicMenu'}
     <rect x="16" y="5" width="80" height="36" rx="5" fill="var(--panel)" stroke="var(--mint)" stroke-opacity=".5"/>
     <rect x="22" y="10" width="52" height="3.5" rx="1.5" fill="var(--ink)" opacity=".8"/>
     <rect x="22" y="17" width="64" height="3.5" rx="1.5" fill="var(--mint)"/>
     <rect x="22" y="24" width="46" height="3.5" rx="1.5" fill="var(--ink)" opacity=".6"/>
     <rect x="22" y="31" width="56" height="3.5" rx="1.5" fill="var(--ink)" opacity=".6"/>
    {:else if id==='explorer.compactMode'}
     <rect x="10" y="6" width="92" height="8" rx="2.5" fill="var(--panel)"/>
     <rect x="10" y="17" width="92" height="8" rx="2.5" fill="var(--panel)"/>
     <rect x="10" y="28" width="92" height="8" rx="2.5" fill="var(--panel)"/>
    {:else if id==='explorer.fullPath'||id==='explorer.launchToPc'}
     <rect x="8" y="8" width="96" height="11" rx="3" fill="var(--panel)" stroke="var(--mint)" stroke-opacity=".4"/>
     <rect x="14" y="12" width="70" height="3" rx="1.5" fill="var(--mint)"/>
     <rect x="12" y="24" width="42" height="14" rx="3" fill="var(--tint)"/>
     <rect x="58" y="24" width="42" height="14" rx="3" fill="var(--tint)"/>
    {:else if id==='explorer.statusBar'}
     <rect x="8" y="6" width="96" height="24" rx="4" fill="var(--panel)"/>
     <rect x="8" y="32" width="96" height="8" rx="3" fill="var(--tint)"/>
     <rect x="14" y="35" width="38" height="2.5" rx="1" fill="var(--mint)"/>
    {:else if id==='explorer.noSyncAds'||id==='privacy.noTips'}
     <rect x="8" y="8" width="96" height="13" rx="3" fill="var(--panel)"/>
     <rect x="8" y="25" width="96" height="13" rx="3" fill="var(--panel)"/>
     <path d="m88 18 4 4 8-8" stroke="var(--mint)" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
    {:else if id==='taskbar.alignLeft'}
     <rect x="4" y="26" width="104" height="16" rx="4" fill="var(--panel)"/>
     <rect x="10" y="30" width="8" height="8" rx="2" fill="var(--mint)"/>
     <rect x="22" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".7"/>
     <rect x="34" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".7"/>
    {:else if id==='taskbar.hideWidgets'||id==='taskbar.hideSearch'||id==='taskbar.hideCopilotButton'}
     <rect x="4" y="26" width="104" height="16" rx="4" fill="var(--panel)"/>
     <rect x="44" y="30" width="8" height="8" rx="2" fill="var(--mint)"/>
     <rect x="56" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".7"/>
     <rect x="68" y="30" width="8" height="8" rx="2" fill="var(--muted)" opacity=".7"/>
    {:else if id==='taskbar.clockSeconds'}
     <rect x="4" y="22" width="104" height="20" rx="4" fill="var(--panel)"/>
     <text x="50" y="35" fill="var(--ink)" font-size="10" font-family="monospace">14:25:<tspan fill="var(--mint)" font-weight="700">09</tspan></text>
    {:else if id==='taskbar.endTask'}
     <rect x="24" y="7" width="64" height="32" rx="5" fill="var(--panel)" stroke="var(--mint)" stroke-opacity=".4"/>
     <rect x="30" y="13" width="38" height="4" rx="2" fill="var(--muted)" opacity=".6"/>
     <rect x="30" y="21" width="46" height="4" rx="2" fill="var(--muted)" opacity=".4"/>
     <rect x="30" y="29" width="42" height="5" rx="2" fill="var(--mint)"/>
    {:else}
     <line x1="12" y1="36" x2="100" y2="10" stroke="var(--mint)" stroke-width="2.2" stroke-linecap="round"/>
    {/if}
   </svg>
  </div>
 </div>
{/if}
<style>
 .tw-preview{display:flex;align-items:center;gap:8px;margin-top:8px;flex-wrap:wrap}
 .tw-box{display:flex;flex-direction:column;gap:3px;width:112px}
 .tw-cap{font-size:10.5px;font-weight:600;color:var(--muted);letter-spacing:.02em;text-transform:uppercase}
 .tw-box.after .tw-cap{color:var(--mint)}
 .tw-box svg{width:112px;height:46px;display:block}
 .tw-arrow{color:var(--mint);font-weight:700;font-size:13px;margin-top:14px}
</style>
