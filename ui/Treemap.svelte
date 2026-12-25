<script lang="ts">
 import {palette} from './StorageSpectrum.svelte'
 import {events} from './rpc'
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
 type Item={code?:string,id:string,name:string,bytes:number,delta?:number|null}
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
 $effect(()=>{
   const data=boxes,id=selected
   const w=width,h=height,dpr=ratio,ctx=canvas.getContext('2d')
   if(!ctx||!w||!h)return
   const frame=requestAnimationFrame(()=>{
     if(canvas.width!==Math.floor(w*dpr)||canvas.height!==Math.floor(h*dpr)){
       canvas.width=w*dpr;canvas.height=h*dpr
     }
     ctx.setTransform(dpr,0,0,dpr,0,0);ctx.clearRect(0,0,w,h)
     ctx.font='600 13px Segoe UI Variable Text, Segoe UI, sans-serif'
     for(const b of data){
       const {item,x,y,w,h}=b
       if(w<3||h<3)continue
       const hue=Array.from(item.id).reduce((a,c)=>a+c.charCodeAt(0),0)%160+145
       ctx.globalAlpha=id&&id!==item.id?.5:1
       ctx.fillStyle=palette[item.code??'']??'hsl('+hue+' 48% '+33+'%)'
       ctx.beginPath();ctx.roundRect(x+1.5,y+1.5,w-3,h-3,8);ctx.fill();ctx.globalAlpha=1
       if(id===item.id){ctx.strokeStyle='#afffeb';ctx.lineWidth=2.5;ctx.stroke()}
       ctx.save();ctx.clip();ctx.fillStyle=item.code?'#081526':'white'
       if(w>46&&h>25)ctx.fillText(item.name,x+10,y+20)
       if(w>76&&h>45){ctx.globalAlpha=.85;ctx.fillText(size(item.bytes),x+10,y+40);ctx.globalAlpha=1}
       ctx.restore()
     }
   })
   return ()=>cancelAnimationFrame(frame)
 })
 let hover=$derived(hit(pointer.x,pointer.y))
</script>
<div>
<!-- svelte-ignore a11y_no_static_element_interactions a11y_click_events_have_key_events (keyboard equivalent in the adjacent list) -->
<canvas aria-hidden="true" bind:this={canvas} bind:clientWidth={width} bind:clientHeight={height}
 onpointermove={e=>move(e.offsetX,e.offsetY)} onpointerleave={()=>move(-1,-1)}
 onclick={e=>click(e,choose)} ondblclick={e=>click(e,open)}></canvas>
{#if hover}<span class="tooltip" style:transform={'translate3d('+Math.max(0,Math.min(pointer.x+10,width-305))+'px,'+Math.min(pointer.y+10,height-65)+'px,0)'}>
 {hover.name}<br/>{size(hover.bytes)} · {(100*hover.bytes/(total||1)).toFixed(1)}% · Δ {hover.delta==null?'—':size(hover.delta)}
</span>{/if}
</div>
<style>
 div{position:relative}
 .tooltip{position:absolute;inset:0 auto auto 0;pointer-events:none;border-radius:12px;padding:10px 12px;background:rgba(14,18,24,.92);backdrop-filter:blur(8px);border:1px solid rgba(255,255,255,.12);box-shadow:0 8px 24px rgba(0,0,0,.45);color:white;width:min(305px,100%);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;font-size:13px}
 canvas{display:block;width:100%;height:300px;cursor:pointer;border-radius:12px}
 @media(prefers-reduced-motion:no-preference){canvas{animation:appear 160ms ease-out}}
 @keyframes appear{from{opacity:.35;transform:scale(.986)}}
</style>
