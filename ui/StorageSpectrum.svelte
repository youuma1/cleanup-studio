<script module lang="ts">
 export const palette:Record<string,string>={video:'#6e94ff',images:'#ac86ff',audio:'#f28abc',archives:'#eeae54',
  installers:'#54bfdf',documents:'#9ccc63',code:'#39c6a9',other:'#8b98ac'}
</script>
<script lang="ts">
 import {t} from './locale.svelte'
 type Segment={id:string,code:string,label:string,bytes:number}
 let {size,volume,segments=[],choose}:{
  size:(bytes:number)=>string,volume?:{free:number,total:number},segments?:Segment[],choose?:(id:string)=>void
 }=$props()
 let total=$derived(segments.reduce((n,c)=>n+c.bytes,0))
 let groups=$derived.by(()=>{
  const large=segments.filter(c=>c.code!=='other'&&c.bytes>=total*.03&&c.bytes>0)
  const rest=total-large.reduce((n,c)=>n+c.bytes,0)
  if(rest)large.push({id:'',code:'other',label:t('Other'),bytes:rest})
  return large
 })
 let active=$state('')
</script>
{#if volume}
 <meter min="0" max={volume.total||1} value={volume.free} aria-label={t('Free space')}></meter>
{:else}
 <article class="spectrum">
  <b>{t('Analyzed files')} · {t('Logical size')} · {size(total)}</b>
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
 meter{display:block;width:100%;height:22px;margin:6px 0 16px}
 meter::-webkit-meter-bar{background:var(--tint);border:none}
 meter::-webkit-meter-optimum-value{background:var(--mint)}
 .spectrum{margin:12px 0}
 .strip,.legend{display:flex;gap:0}
 .strip{margin:12px 0 6px}
 .strip button{height:32px;min-width:0;min-height:0;border:0;border-radius:0;padding:0}
 .strip button:first-child{border-radius:8px 0 0 8px}
 .strip button:last-child{border-top-right-radius:8px;border-bottom-right-radius:8px}
 .strip button:focus-visible{outline:2px solid var(--ink);outline-offset:2px;z-index:1}
 .dim{opacity:.55}
 @media(prefers-reduced-motion:no-preference){
  .strip{transform-origin:left;animation:fill 190ms ease-out}
  .strip button{transition:opacity 110ms,transform 120ms}
  .strip button:is(:hover,:focus-visible){transform:scaleY(1.09)}
 }
 @keyframes fill{from{transform:scaleX(.05);opacity:.2}}
 .legend{flex-wrap:wrap}
 .legend button{padding:6px;font-size:13px;white-space:normal}
 i{width:9px;height:9px;border-radius:3px;flex:none}
</style>
