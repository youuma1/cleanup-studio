<script lang="ts">
 import {ChevronRight} from '@lucide/svelte'
 import {palette} from './StorageSpectrum.svelte'
 import {t} from './locale.svelte'
 import {buildSunburstSlices,sunburstArcPath,type SunburstInput} from './sunburst-math'
 let {items,total,selected,size,choose,open,canOpen}:{
  items:SunburstInput[],total:number,selected:string,size:(v:number)=>string,
  choose:(id:string)=>void,open:(id:string)=>void,canOpen?:(id:string)=>boolean
 }=$props()
 const swatches=['#25b89a','#5486ff','#916cf0','#e5953c','#32afd0','#e06392','#65b458','#6c7e95']
 let hovered=$state<SunburstInput>()
 const model=$derived(buildSunburstSlices(items,total,t('Other'),8))
 const slices=$derived(model.slices.map(s=>{
  const isCat=!s.bucket&&!!s.item.code&&s.item.code!=='other'&&!!palette[s.item.code]
  const color=s.bucket?'#4b5b6e':isCat?palette[s.item.code!]:swatches[s.colorIndex%swatches.length]
  return {...s,color}
 }))
 const active=$derived(hovered??slices.find(s=>s.item.id===selected)?.item)
 const activeFrac=$derived(active&&model.denominator>0?active.bytes/model.denominator:null)
</script>
<div class="sunburst">
 <svg viewBox="0 0 260 260" aria-hidden="true">
  {#each slices as s (s.item.id)}
   <path role="presentation" fill-rule="evenodd"
    d={sunburstArcPath(130,130,68,s.item.id===selected||hovered?.id===s.item.id?120:114,s.start,s.end,slices.length===1)}
    fill={s.color} opacity={selected&&selected!==s.item.id&&hovered?.id!==s.item.id?0.45:1}
    onpointerenter={()=>hovered=s.item} onpointerleave={()=>hovered=undefined}
    onclick={()=>!s.bucket&&choose(s.item.id)} ondblclick={()=>!s.bucket&&(!canOpen||canOpen(s.item.id))&&open(s.item.id)}/>
  {/each}
  <text x="130" y="124" text-anchor="middle" class="sb-val">{size(active?active.bytes:model.denominator)}</text>
  <text x="130" y="144" text-anchor="middle" class="sb-sub">{activeFrac!==null?(100*activeFrac).toFixed(1)+'%':slices.length+' ×'}</text>
 </svg>
 <div class="sb-legend" role="list" aria-label={t('Sunburst')}>
  {#each slices as s (s.item.id)}
   <div class="sb-row" role="listitem">
    <button type="button" class={{ active: selected===s.item.id }} aria-pressed={selected===s.item.id}
     disabled={s.bucket}
     onpointerenter={()=>hovered=s.item} onpointerleave={()=>hovered=undefined}
     onclick={()=>!s.bucket&&choose(s.item.id)}>
     <i style:background={s.color}></i>
     <span>{s.item.name}</span>
     <b>{size(s.item.bytes)}</b>
     <small>{(100*s.frac).toFixed(1)}%</small>
    </button>
    {#if !s.bucket&&(!canOpen||canOpen(s.item.id))}
     <button type="button" class="sb-open" title={t('Explore')} aria-label={t('Explore')+' · '+s.item.name}
      onclick={()=>open(s.item.id)}><ChevronRight/></button>
    {/if}
   </div>
  {/each}
 </div>
</div>
<style>
 .sunburst{display:grid;grid-template-columns:minmax(180px,240px) minmax(0,1fr);align-items:center;gap:18px;padding:6px 0}
 svg{width:100%;max-width:240px;height:auto;margin:0 auto;display:block}
 path{cursor:pointer;transition:opacity .15s,d .15s}
 .sb-val{fill:var(--ink);font-size:17px;font-weight:700;font-variant-numeric:tabular-nums}
 .sb-sub{fill:var(--muted);font-size:12px}
 .sb-legend{display:flex;flex-direction:column;gap:4px;min-width:0}
 .sb-row{display:flex;align-items:center;gap:4px;min-width:0}
 .sb-row>button:first-child{display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:10px;background:transparent;color:var(--ink);flex:1;min-width:0;text-align:left}
 .sb-row>button:first-child:hover:not(:disabled),.sb-row>button:first-child.active{background:var(--tint)}
 .sb-row>button:first-child:disabled{opacity:.78}
 .sb-open{flex:none;padding:6px;border-radius:9px;background:transparent;color:var(--muted)}
 .sb-open:hover{background:var(--hover);color:var(--ink)}
 .sb-legend i{width:9px;height:9px;border-radius:50%;flex:none}
 .sb-legend span{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:13px}
 .sb-legend b{font-size:13px;font-variant-numeric:tabular-nums}
 .sb-legend small{min-width:44px;text-align:right;font-size:12px;color:var(--muted)}
 @media(max-width:680px){.sunburst{grid-template-columns:minmax(0,1fr)}}
</style>
