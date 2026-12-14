import {t} from './locale.svelte'
import {palette} from './StorageSpectrum.svelte'

export type Card = {
 mode:'disk'|'ai'|'changes'|'delete'|'quarantine'|'preview'|'processed'
 bytes:number, count:number, seconds:number, parts:number[]
}

export function renderCard(data:Card,canvas=document.createElement('canvas')){
 const {mode,bytes,count,seconds,parts}=data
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
 bg.addColorStop(0,'#091520');bg.addColorStop(1,'#172a43')
 c.fillStyle=bg;c.fillRect(0,0,1200,630)
 function line(text:string,x:number,y:number,px:number,color='#f4f9ff',width=1060){
   c.fillStyle=color
   do{c.font='600 '+px--+'px "Segoe UI",sans-serif'}while(c.measureText(text).width>width&&px>14)
   c.fillText(text,x,y,width)
 }
 const accent='#56e2c6',muted='#b6cae1'
 line('Cleanup Studio',70,84,36,accent)
 c.textAlign='right'
 line(mode==='ai'?t('AI Radar'):mode==='disk'?t('X-Ray'):mode==='changes'?t('Where did my space go?'):t('Cleanup'),1130,84,32,muted,690)
 c.textAlign='left'
 line(titles[mode],70,180,40,muted)
 line((mode==='changes'&&bytes>0?'+':'')+size(bytes),64,316,132)
 const detail=[count?(mode==='ai'?t('Total models'):t('Files'))+'  '+number(count):'',seconds?number(seconds)+t(' s'):''].filter(Boolean)
 line(detail.join('   /   '),70,381,30,muted)
 // Equal swatches are a decorative rule when no breakdown is available.
 let x=70
 for(const row of total?rows:colors.map(color=>({color,n:1}))){
   const w=1060*row.n/(total||colors.length)
   c.fillStyle=row.color;c.fillRect(x,431,w,total?26:6);x+=w
 }
 rows.slice(0,3).forEach(({label,n,color},i)=>line(label+'  '+size(n),70+i*358,506,24,color,341))
 line(t('Zero Telemetry · Open Source'),70,583,24,muted,560)
 c.textAlign='right';line('github.com/youuma1/cleanup-studio',1130,583,24,accent,490)
 return canvas.toDataURL('image/png').split(',')[1]
}
