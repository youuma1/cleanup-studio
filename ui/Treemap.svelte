<script lang="ts">
 import {palette} from './StorageSpectrum.svelte'
 import {events} from './rpc'
 import {markers,usageLabel} from './storage-markers'
 let ratio=$state(window.devicePixelRatio), frame=0
 $effect(()=>{
   const media=matchMedia('(resolution: '+ratio+'dppx)')
   const refresh=()=>ratio=window.devicePixelRatio
   media.addEventListener('change',refresh)
   events.addEventListener('dpi',refresh)
   return ()=>{media.removeEventListener('change',refresh);events.removeEventListener('dpi',refresh);cancelAnimationFrame(frame)}
 })
 function move(x:number,y:number){
   cancelAnimationFrame(frame)
   frame=requestAnimationFrame(()=>pointer={x,y})
 }
 type Item={code?:string,id:string,name:string,bytes:number,delta?:number|null,storageFlags?:number,physical?:number|null,cloudBytes?:number}
 type Box={item:Item,x:number,y:number,w:number,h:number}
 let {items,total,selected,size,choose,open}:{
   items:Item[],total:number,selected:string,size:(v:number)=>string,choose:(id:string)=>void,open:(id:string)=>void
 }=$props()
 let canvas:HTMLCanvasElement,width=$state(0),height=$state(0),pointer=$state({x:-1,y:-1})
 function layout(data:Item[],w:number,h:number){
   let x=0,y=0
   const boxes:Box[]=[],scale=w*h/(data.reduce((s,i)=>s+i.bytes,0)||1)
   const queue=data.filter(i=>i.bytes>0).sort((a,b)=>b.bytes-a.bytes)
   while(queue.length){
     const vertical=w>=h,side=vertical?h:w
     let area=0,cost=Infinity,n=0
     for(const item of queue){
       const next=area+item.bytes*scale,ratio=next*next/(side*side)
       const score=Math.max(queue[0].bytes*scale/ratio,ratio/(item.bytes*scale))
       if(score>cost)break
       cost=score;area=next;n++
     }
     const thickness=area/side
     let offset=0
     for(const item of queue.splice(0,n||1)){
       const length=item.bytes*scale/thickness
       boxes.push({item,x:vertical?x:x+offset,y:vertical?y+offset:y,w:vertical?thickness:length,h:vertical?length:thickness})
       offset+=length
     }
     if(vertical){x+=thickness;w-=thickness}else{y+=thickness;h-=thickness}
   }
   return boxes
 }
 let boxes=$derived(layout(items,width,height))
 function hit(x:number,y:number){return boxes.find(b=>x>=b.x&&x<b.x+b.w&&y>=b.y&&y<b.y+b.h)?.item}
 function click(e:MouseEvent,action:(id:string)=>void){const i=hit(e.offsetX,e.offsetY);if(i&&!['self','other'].includes(i.id))action(i.id)}
 const folderSwatches=['#1f9d84','#4674e8','#7e5ce6','#d98236','#2498b8','#ce5582','#529c4a','#5b6e84']
 function lighten(hex:string,amount:number){
   const n=parseInt(hex.slice(1),16)
   const r=Math.min(255,((n>>16)&255)+amount)
   const g=Math.min(255,((n>>8)&255)+amount)
   const b=Math.min(255,(n&255)+amount)
   return 'rgb('+r+','+g+','+b+')'
 }
 let hover=$derived(hit(pointer.x,pointer.y))
 $effect(()=>{
   const data=boxes,id=selected,hoverId=hover?.id??''
   const w=width,h=height,dpr=ratio,ctx=canvas.getContext('2d')
   if(!ctx||!w||!h)return
   const raf=requestAnimationFrame(()=>{
     if(canvas.width!==Math.floor(w*dpr)||canvas.height!==Math.floor(h*dpr)){
       canvas.width=w*dpr;canvas.height=h*dpr
     }
     ctx.setTransform(dpr,0,0,dpr,0,0);ctx.clearRect(0,0,w,h)
     for(let i=0;i<data.length;i++){
       const {item,x,y,w,h}=data[i]
       if(w<3||h<3)continue
       const isBucket=item.id==='other'||item.id==='self'
       const isCategory=!isBucket&&!!item.code&&item.code!=='other'&&!!palette[item.code]
       const base=isBucket?'#4b5b6e':isCategory?palette[item.code!]:folderSwatches[i%folderSwatches.length]
       const grad=ctx.createLinearGradient(x,y,x,y+h)
       grad.addColorStop(0,lighten(base,18))
       grad.addColorStop(1,base)
       ctx.globalAlpha=id&&id!==item.id?.46:1
       ctx.fillStyle=grad
       ctx.beginPath();ctx.roundRect(x+1.5,y+1.5,w-3,h-3,8);ctx.fill()
       if(w>10&&h>10){
         ctx.strokeStyle='rgba(255,255,255,0.16)'
         ctx.lineWidth=1
         ctx.beginPath();ctx.moveTo(x+9,y+2.5);ctx.lineTo(x+w-9,y+2.5);ctx.stroke()
       }
       ctx.globalAlpha=1
       if(id===item.id){
         ctx.strokeStyle='#afffeb';ctx.lineWidth=2.5
         ctx.beginPath();ctx.roundRect(x+1.5,y+1.5,w-3,h-3,8);ctx.stroke()
       }else if(hoverId===item.id&&!isBucket){
         ctx.strokeStyle='rgba(255,255,255,0.45)';ctx.lineWidth=1.5
         ctx.beginPath();ctx.roundRect(x+1.5,y+1.5,w-3,h-3,8);ctx.stroke()
       }
       ctx.save()
       ctx.beginPath();ctx.roundRect(x+1.5,y+1.5,w-3,h-3,8);ctx.clip()
       if(item.storageFlags&&w>16&&h>16){
         ctx.fillStyle='#111827';ctx.fillRect(x+w-16,y+h-14,13,11)
         ctx.strokeStyle='#fff';ctx.lineWidth=1;ctx.beginPath()
         for(let stripe=0;stripe<3;stripe++){ctx.moveTo(x+w-14+stripe*3,y+h-5);ctx.lineTo(x+w-10+stripe*3,y+h-12)}
         ctx.stroke()
       }
       const label=(text:string,yOffset:number,font:string)=>{
         ctx.font=font
         const area=Math.min(w-17,Math.max(12,ctx.measureText(text).width+8))
         ctx.fillStyle='#111827'
         ctx.beginPath();ctx.roundRect(x+6,y+yOffset-12,area,16,3);ctx.fill()
         ctx.fillStyle='#fff'
         ctx.fillText(text,x+10,y+yOffset,Math.max(1,area-8))
       }
       if(w>46&&h>25){
         label(item.name,21,'600 13px "Segoe UI Variable Text", "Segoe UI", sans-serif')
       }
       if(w>76&&h>45){
         const text=w>130?size(item.bytes)+' · '+(100*item.bytes/(total||1)).toFixed(1)+'%':size(item.bytes)
         label(text,40,'500 12px "Segoe UI Variable Text", "Segoe UI", sans-serif')
       }
       ctx.restore()
     }
   })
   return ()=>cancelAnimationFrame(raf)
 })
</script>
<div>
<!-- svelte-ignore a11y_no_static_element_interactions a11y_click_events_have_key_events (keyboard equivalent in the adjacent list) -->
<canvas aria-hidden="true" bind:this={canvas} bind:clientWidth={width} bind:clientHeight={height}
 onpointermove={e=>move(e.offsetX,e.offsetY)} onpointerleave={()=>move(-1,-1)}
 onclick={e=>click(e,choose)} ondblclick={e=>click(e,open)}></canvas>
{#if hover}<span class="tooltip" style:transform={'translate3d('+Math.max(0,Math.min(pointer.x+10,width-305))+'px,'+Math.max(0,Math.min(pointer.y+10,height-(hover.storageFlags?120:65)))+'px,0)'}>
 {hover.name}<br/>{size(hover.bytes)} · {(100*hover.bytes/(total||1)).toFixed(1)}% · Δ {hover.delta==null?'—':(hover.delta>0?'+':hover.delta<0?'−':'')+size(Math.abs(hover.delta))}
 {#if hover.storageFlags}<br/>{markers(hover.storageFlags)}<br/>{usageLabel(hover,size)}{/if}
</span>{/if}
</div>
<style>
 div{position:relative}
 .tooltip{position:absolute;inset:0 auto auto 0;pointer-events:none;border-radius:12px;padding:10px 12px;background:#0e1218;border:1px solid rgba(255,255,255,.12);box-shadow:0 8px 24px rgba(0,0,0,.45);color:white;width:min(305px,100%);overflow-wrap:anywhere;font-size:13px}
 canvas{display:block;width:100%;height:300px;cursor:pointer;border-radius:12px}
 @media(prefers-reduced-motion:no-preference){canvas{animation:appear 160ms ease-out}}
 @keyframes appear{from{opacity:.35;transform:scale(.986)}}
</style>
