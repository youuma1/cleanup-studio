<script lang="ts">
 import {palette} from './StorageSpectrum.svelte'
 type Item={code?:string,id:string,name:string,bytes:number,delta?:number|null}
 let {items,total,selected,size,choose,open}:{
  items:Item[],total:number,selected:string,size:(v:number)=>string,choose:(id:string)=>void,open:(id:string)=>void
 }=$props()
 const swatches=['#25b89a','#5486ff','#916cf0','#e5953c','#32afd0','#e06392','#65b458','#6c7e95']
 let hovered=$state<Item>()
 const slices=$derived.by(()=>{
  const sorted=items.filter(i=>i.bytes>0).sort((a,b)=>b.bytes-a.bytes).slice(0,12)
  const sum=sorted.reduce((s,i)=>s+i.bytes,0)||1
  let angle=-Math.PI/2
  return sorted.map((item,i)=>{
   const frac=item.bytes/sum
   const sweep=Math.max(0.015,frac*Math.PI*2)
   const start=angle
   const end=angle+sweep
   angle=end
   const isBucket=item.id==='other'||item.id==='self'
   const isCat=!isBucket&&!!item.code&&item.code!=='other'&&!!palette[item.code]
   const color=isBucket?'#4b5b6e':isCat?palette[item.code!]:swatches[i%swatches.length]
   return {item,start,end,frac,color,bucket:isBucket}
  })
 })
 function arcPath(cx:number,cy:number,r1:number,r2:number,a0:number,a1:number){
  const gap=slices.length>1?0.012:0
  const s=a0+gap/2,e=Math.max(s+0.005,a1-gap/2)
  const large=e-s>Math.PI?1:0
  const x0=cx+r2*Math.cos(s),y0=cy+r2*Math.sin(s)
  const x1=cx+r2*Math.cos(e),y1=cy+r2*Math.sin(e)
  const x2=cx+r1*Math.cos(e),y2=cy+r1*Math.sin(e)
  const x3=cx+r1*Math.cos(s),y3=cy+r1*Math.sin(s)
  return `M${x0.toFixed(1)} ${y0.toFixed(1)}A${r2} ${r2} 0 ${large} 1 ${x1.toFixed(1)} ${y1.toFixed(1)}L${x2.toFixed(1)} ${y2.toFixed(1)}A${r1} ${r1} 0 ${large} 0 ${x3.toFixed(1)} ${y3.toFixed(1)}Z`
 }
 const active=$derived(hovered??slices.find(s=>s.item.id===selected)?.item)
</script>
<div class="sunburst">
 <svg viewBox="0 0 260 260" aria-hidden="true">
  {#each slices as s (s.item.id)}
   <path role="presentation" d={arcPath(130,130,68,s.item.id===selected||hovered?.id===s.item.id?120:114,s.start,s.end)}
    fill={s.color} opacity={selected&&selected!==s.item.id&&hovered?.id!==s.item.id?0.45:1}
    onpointerenter={()=>hovered=s.item} onpointerleave={()=>hovered=undefined}
    onclick={()=>!s.bucket&&choose(s.item.id)} ondblclick={()=>!s.bucket&&open(s.item.id)}/>
  {/each}
  <text x="130" y="124" text-anchor="middle" class="sb-val">{size(active?active.bytes:total)}</text>
  <text x="130" y="144" text-anchor="middle" class="sb-sub">{active?(100*active.bytes/(total||1)).toFixed(1)+'%':slices.length+' ×'}</text>
 </svg>
 <div class="sb-legend">
  {#each slices.slice(0,8) as s (s.item.id)}
   <button type="button" class={{ active: selected===s.item.id }}
    onpointerenter={()=>hovered=s.item} onpointerleave={()=>hovered=undefined}
    onclick={()=>!s.bucket&&choose(s.item.id)} ondblclick={()=>!s.bucket&&open(s.item.id)}>
    <i style:background={s.color}></i>
    <span>{s.item.name}</span>
    <b>{size(s.item.bytes)}</b>
    <small>{(100*s.item.bytes/(total||1)).toFixed(1)}%</small>
   </button>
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
 .sb-legend button{display:flex;align-items:center;gap:8px;padding:7px 10px;border-radius:10px;background:transparent;color:var(--ink);width:100%;text-align:left}
 .sb-legend button:hover,.sb-legend button.active{background:var(--tint)}
 .sb-legend i{width:9px;height:9px;border-radius:50%;flex:none}
 .sb-legend span{flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:13px}
 .sb-legend b{font-size:13px;font-variant-numeric:tabular-nums}
 .sb-legend small{min-width:42px;text-align:right;font-size:12px;color:var(--muted)}
 @media(max-width:680px){.sunburst{grid-template-columns:minmax(0,1fr)}}
</style>
