<script module lang="ts">
 export const palette:Record<string,string>={video:'#6e94ff',images:'#ac86ff',audio:'#f28abc',archives:'#eeae54',
  installers:'#54bfdf',documents:'#9ccc63',code:'#39c6a9',other:'#8b98ac'}
</script>
<script lang="ts">
 import {t} from './locale.svelte'
 type Segment={id:string,code:string,label:string,bytes:number}
 let {size,volume,segments=[],files,directories,choose}:{
  size:(bytes:number)=>string,volume?:{free:number,total:number},segments?:Segment[],files?:number,directories?:number,choose?:(id:string)=>void
 }=$props()
 let total=$derived(segments.reduce((n,c)=>n+c.bytes,0))
 let groups=$derived.by(()=>{
  const large=segments.filter(c=>c.code!=='other'&&c.bytes>=total*.03&&c.bytes>0)
  const rest=total-large.reduce((n,c)=>n+c.bytes,0)
  if(rest)large.push({id:'',code:'other',label:t('Other'),bytes:rest})
  return large
 })
 let countsText=$derived.by(()=>{
  const lang=document.documentElement.lang||'en'
  const parts:string[]=[]
  if(files!=null)parts.push(`${t('Files')} ${files.toLocaleString(lang)}`)
  if(directories!=null)parts.push(`${t('Folders')} ${directories.toLocaleString(lang)}`)
  return parts.join(' · ')
 })
 let active=$state('')
</script>
{#if volume}
 <meter min="0" max={volume.total||1} value={volume.free} aria-label={t('Free space')}></meter>
{:else}
 <article class="spectrum">
  <div class="spectrum-head">
   <b>{t('Analyzed files')} · {t('Logical size')} · {size(total)}</b>
   {#if countsText}<small class="spectrum-counts">{countsText}</small>{/if}
  </div>
  {#if total}
   <div class="strip">
    {#each groups as c}
     <button style:background={palette[c.code]} style:width={100*c.bytes/total+'%'}
      class={{ dim: !!active&&active!==c.code }} aria-label={c.label+' · '+size(c.bytes)}
      title={c.label+' · '+size(c.bytes)} onclick={()=>choose?.(c.id)}
      onmouseenter={()=>active=c.code} onmouseleave={()=>active=''}
      onfocus={()=>active=c.code} onblur={()=>active=''}></button>
    {/each}
   </div>
   <div class="legend">
    {#each groups as c}
     <button class={{ active: active===c.code }} onclick={()=>choose?.(c.id)}
      onmouseenter={()=>active=c.code} onmouseleave={()=>active=''}
      onfocus={()=>active=c.code} onblur={()=>active=''}>
      <i style:background={palette[c.code]}></i>{c.label} · {size(c.bytes)}
     </button>
    {/each}
   </div>
  {/if}
 </article>
{/if}
<style>
 meter{display:block;width:100%;height:12px;margin:10px 0 14px;border-radius:999px;overflow:hidden}
 meter::-webkit-meter-bar{background:var(--surface-recessed);border:none;border-radius:999px}
 meter::-webkit-meter-optimum-value{background:linear-gradient(90deg,var(--blue),var(--mint));border-radius:999px}
 .spectrum{margin:12px 0;padding:16px 20px}
 .spectrum-head{display:flex;align-items:baseline;justify-content:space-between;flex-wrap:wrap;gap:6px 12px}
 .spectrum-counts{color:var(--muted);font-size:12.5px;font-weight:500}
 .strip,.legend{display:flex}
 .strip{margin:12px 0 10px;gap:2px;background:var(--surface-recessed);padding:2px;border-radius:999px}
 .strip button{height:14px;min-width:4px;min-height:0;border:0;border-radius:3px;padding:0;background:transparent}
 .strip button:first-child{border-radius:999px 3px 3px 999px}
 .strip button:last-child{border-radius:3px 999px 999px 3px}
 .strip button:only-child{border-radius:999px}
 .strip button:focus-visible{outline:2px solid var(--ink);outline-offset:2px;z-index:1}
 .dim{opacity:.42}
 @media(prefers-reduced-motion:no-preference){
  .strip{transform-origin:left;animation:fill 190ms ease-out}
  .strip button{transition:opacity 120ms,transform 120ms}
  .strip button:is(:hover,:focus-visible){transform:scaleY(1.22)}
 }
 @keyframes fill{from{transform:scaleX(.05);opacity:.2}}
 .legend{flex-wrap:wrap;gap:4px 8px}
 .legend button{padding:5px 8px;font-size:12.5px;white-space:normal;background:transparent;border-radius:8px;color:var(--muted)}
 .legend button:hover,.legend button.active{background:var(--hover);color:var(--ink)}
 i{width:8px;height:8px;border-radius:50%;flex:none}
</style>
