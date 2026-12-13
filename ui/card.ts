export function renderCard(ru:boolean,bytes:number,seconds:number,groups:{group:number,bytes:number}[],mode:'found'|'clean'|'dev'|'ai'){
   const t=(en:string,r:string)=>ru?r:en
   const canvas=document.createElement('canvas')
   canvas.width=1200;canvas.height=630
   const c=canvas.getContext('2d')!
   const bg=c.createLinearGradient(0,630,1200,0)
   bg.addColorStop(0,'#0a111d');bg.addColorStop(.7,'#162339');bg.addColorStop(1,'#114341')
   c.fillStyle=bg;c.fillRect(0,0,1200,630)
   function line(text:string,x:number,y:number,n:number,color='#eff7ff'){
     c.fillStyle=color;c.font='600 '+n+'px Segoe UI';c.fillText(text,x,y,1080-x+60)
   }
   const mint='#61f2c4'
   line('Cleanup Studio   /   '+(mode==='ai'?'AI Radar':mode==='dev'?'Dev Space':mode==='found'?'Smart Scan':t('Cleanup','Очистка')),60,78,32,mint)
   line(mode==='found'?t('Found','Найдено'):mode==='dev'?t('Processed','Обработано'):mode==='ai'?t('Quarantined','В карантине'):t('Freed','Освобождено'),60,176,32)
   const gb=(v:number)=>v>0&&v<1e7?'< 0.01':(v/1e9).toFixed(2)
   line(gb(bytes)+t(' GB',' ГБ'),60,290,104)
   line(seconds.toFixed(2)+t(' seconds',' секунды'),60,356,32,mint)
   const names=ru?['Система','Браузеры','Графика и игры','Медиа и чаты','Разработка','Корзина','ИИ и ML']:['System','Browsers','Graphics & games','Media & chats','Development','Recycle Bin','AI & ML']
   const totals=names.map((name,i)=>({name,value:groups.reduce((sum,g)=>sum+(g.group===i?g.bytes:0),0)}))
   totals.sort((a,b)=>b.value-a.value).filter(x=>x.value>0).slice(0,4).forEach(({name,value},i)=>{
     const y=154+i*90
     line(name,700,y,24);line(gb(value)+t(' GB',' ГБ'),998,y,22,mint)
     c.fillStyle='#32455a';c.fillRect(700,y+18,430,8)
     c.fillStyle=mint;c.fillRect(700,y+18,430*value/(totals[0].value||1),8)
   })
   c.fillStyle='#254449';c.beginPath();c.roundRect(60,520,430,58,29);c.fill()
   line('Zero Telemetry · Open Source',88,558,26,mint)
   return canvas.toDataURL('image/png').split(',')[1]
 }
