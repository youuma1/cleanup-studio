import {t} from './locale.svelte'
import {palette} from './StorageSpectrum.svelte'

export type CardTheme = 'emerald'|'midnight'|'sunset'|'light'
export type Card = {
 mode:'disk'|'ai'|'changes'|'delete'|'quarantine'|'preview'|'processed'
 bytes:number, count:number, seconds:number, parts:number[], caption?:string, style?:CardTheme
}

const themePresets:Record<CardTheme,{bg0:string,bg1:string,glow1:string,glow2:string,frame:string,ink:string,muted:string,accent:string,pillBg:string,pillStroke:string,barBg:string,dot:string}>={
 emerald:{bg0:'#0b1019',bg1:'#111a26',glow1:'rgba(45,212,191,0.18)',glow2:'rgba(110,148,255,0.12)',frame:'rgba(255,255,255,0.11)',ink:'#f8fafc',muted:'#9aa8bc',accent:'#63e1c4',pillBg:'#161e2b',pillStroke:'rgba(255,255,255,0.10)',barBg:'#161e2b',dot:'rgba(255,255,255,0.04)'},
 midnight:{bg0:'#0b0d24',bg1:'#151942',glow1:'rgba(167,139,250,0.22)',glow2:'rgba(96,165,250,0.14)',frame:'rgba(255,255,255,0.12)',ink:'#f5f6ff',muted:'#adb6de',accent:'#c4b5fd',pillBg:'#1a1f4b',pillStroke:'rgba(255,255,255,0.12)',barBg:'#181d45',dot:'rgba(255,255,255,0.045)'},
 sunset:{bg0:'#171019',bg1:'#231722',glow1:'rgba(251,146,60,0.20)',glow2:'rgba(244,114,182,0.14)',frame:'rgba(255,255,255,0.11)',ink:'#fff7ed',muted:'#cbb6c4',accent:'#fdba74',pillBg:'#2a1d28',pillStroke:'rgba(255,255,255,0.11)',barBg:'#281c26',dot:'rgba(255,255,255,0.04)'},
 light:{bg0:'#f5f8fc',bg1:'#e8f1f8',glow1:'rgba(13,148,136,0.13)',glow2:'rgba(59,130,246,0.11)',frame:'rgba(15,28,46,0.11)',ink:'#0f1c2e',muted:'#4b5f78',accent:'#007d68',pillBg:'#ffffff',pillStroke:'rgba(15,28,46,0.10)',barBg:'#dce6f2',dot:'rgba(15,28,46,0.045)'}
}

export function renderCard(data:Card,canvas=document.createElement('canvas')){
 const {mode,bytes,count,seconds,parts,caption,style='emerald'}=data
 const p=themePresets[style]??themePresets.emerald
 const locale=document.documentElement.lang
 const number=(n:number)=>new Intl.NumberFormat(locale,{maximumFractionDigits:2}).format(n)
 const size=(n:number)=>{
   const i=Math.min(4,Math.max(0,Math.floor(Math.log10(Math.abs(n)||1)/3)))
   return new Intl.NumberFormat(locale,{style:'unit',unit:['byte','kilobyte','megabyte','gigabyte','terabyte'][i],maximumFractionDigits:2}).format(n/1000**i)
 }
 const titles={disk:t('Analyzed files'),ai:t('Logical size'),changes:t('Logical folder change'),
   quarantine:t('Quarantined · space not freed '),delete:t('Deleted '),preview:t('Preview'),processed:t('Processed')}
 const labels=mode==='disk'?[t('Video'),t('Images'),t('Audio'),t('Archives'),t('Images and installers'),t('Documents'),t('Code and builds'),t('Other')]:
   [t('System'),t('Browsers'),t('Graphics & games'),t('Media & chats'),t('Development'),t('Recycle Bin'),t('AI & ML'),t('Other')]
 const colors=Object.values(palette)
 const rows=parts.map((n,i)=>({n,label:labels[i],color:colors[i]})).filter(r=>r.n>0).sort((a,b)=>b.n-a.n)
 const total=rows.reduce((s,r)=>s+r.n,0)
 canvas.width=1200;canvas.height=630
 const c=canvas.getContext('2d')!
 const bg=c.createLinearGradient(0,0,1200,630)
 bg.addColorStop(0,p.bg0);bg.addColorStop(1,p.bg1)
 c.fillStyle=bg;c.fillRect(0,0,1200,630)
 const glow=c.createRadialGradient(1020,120,20,1020,120,480)
 glow.addColorStop(0,p.glow1);glow.addColorStop(1,'rgba(0,0,0,0)')
 c.fillStyle=glow;c.fillRect(0,0,1200,630)
 const glowBlue=c.createRadialGradient(180,520,20,180,520,440)
 glowBlue.addColorStop(0,p.glow2);glowBlue.addColorStop(1,'rgba(0,0,0,0)')
 c.fillStyle=glowBlue;c.fillRect(0,0,1200,630)
 c.fillStyle=p.dot
 for(let gx=720;gx<1160;gx+=28){
   for(let gy=48;gy<280;gy+=28){
     c.beginPath();c.arc(gx,gy,1.25,0,Math.PI*2);c.fill()
   }
 }
 c.strokeStyle=p.frame;c.lineWidth=1.5
 c.beginPath();c.roundRect(24,24,1152,582,26);c.stroke()
 function line(text:string,x:number,y:number,px:number,color=p.ink,width=1060,weight=600){
   c.fillStyle=color
   do{c.font=weight+' '+px--+'px "Segoe UI Variable Display","Segoe UI",sans-serif'}while(c.measureText(text).width>width&&px>14)
   c.fillText(text,x,y,width)
 }
 // Brand mark
 c.strokeStyle=p.accent;c.lineWidth=2.6;c.lineJoin='round'
 c.save();c.translate(70,60);c.scale(1.05,1.05)
 c.beginPath()
 c.moveTo(2,9);c.lineTo(15,2);c.lineTo(28,9);c.lineTo(15,16);c.closePath()
 c.moveTo(2,16);c.lineTo(15,23);c.lineTo(28,16)
 c.moveTo(2,23);c.lineTo(15,30);c.lineTo(28,23)
 c.stroke();c.restore()
 line('Cleanup Studio',114,88,28,p.ink,420,650)
 // Mode pill badge top-right
 const modeLabel=mode==='ai'?t('AI Radar'):mode==='disk'?t('X-Ray'):mode==='changes'?t('Where did my space go?'):t('Cleanup')
 c.font='600 20px "Segoe UI Variable Text","Segoe UI",sans-serif'
 const pillW=Math.min(460,c.measureText(modeLabel).width+44)
 c.fillStyle=p.pillBg;c.strokeStyle=p.accent;c.lineWidth=1.2
 c.beginPath();c.roundRect(1130-pillW,54,pillW,44,22);c.fill();c.stroke()
 c.textAlign='center'
 c.fillStyle=p.accent;c.fillText(modeLabel,1130-pillW/2,83,pillW-24)
 c.textAlign='left'
 // Hero metric
 line(titles[mode],70,184,30,p.muted,1000,520)
 line((mode==='changes'&&bytes>0?'+':bytes<0?'−':'')+size(Math.abs(bytes)),66,308,124,p.ink,1060,760)
 const detail=[caption??'',count?(mode==='ai'?t('Total models'):t('Files'))+'  '+number(count):'',seconds?number(seconds)+t(' s'):''].filter(Boolean)
 line(detail.join('   ·   '),70,366,25,p.muted,1060,500)
 // Spectrum bar
 const barY=412,barH=total?22:7,barW=1060
 c.fillStyle=p.barBg
 c.beginPath();c.roundRect(70,barY,barW,barH,barH/2);c.fill()
 const segs=total?rows:colors.map(color=>({color,n:1}))
 const gap=segs.length>1?3:0
 let x=70
 for(let i=0;i<segs.length;i++){
   const row=segs[i]
   const rawW=barW*row.n/(total||colors.length)
   const w=Math.max(4,rawW-gap)
   c.fillStyle=row.color
   c.beginPath();c.roundRect(x,barY,Math.min(w,70+barW-x),barH,barH/2);c.fill()
   x+=rawW
 }
 // Top 3 breakdown pills
 const pillY=466
 const pills=rows.length
   ? rows.slice(0,3).map(({label,n,color})=>({text:label+'  '+size(n),color}))
   : [{text:t('Local processing'),color:p.accent},{text:t('Standard user'),color:'#6e94ff'}]
 let px=70
 for(const {text:txt,color} of pills){
   c.font='500 20px "Segoe UI Variable Text","Segoe UI",sans-serif'
   const tw=Math.min(420,c.measureText(txt).width+52)
   if(px+tw>1140)break
   c.fillStyle=p.pillBg;c.strokeStyle=p.pillStroke;c.lineWidth=1
   c.beginPath();c.roundRect(px,pillY,tw,44,22);c.fill();c.stroke()
   c.fillStyle=color;c.beginPath();c.arc(px+20,pillY+22,5.5,0,Math.PI*2);c.fill()
   c.fillStyle=p.ink;c.fillText(txt,px+34,pillY+29,tw-46)
   px+=tw+14
 }
 // Footer
 c.strokeStyle=p.frame;c.lineWidth=1
 c.beginPath();c.moveTo(70,542);c.lineTo(1130,542);c.stroke()
 line(t('Zero Telemetry · Open Source'),70,578,21,p.muted,560,500)
 c.textAlign='right';line('github.com/youuma1/cleanup-studio',1130,578,21,p.accent,490,620)
 return canvas.toDataURL('image/png').split(',')[1]
}
