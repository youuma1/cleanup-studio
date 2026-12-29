const units=['B','KB','MB','GB','TB']

// Retain the two precisions used by the current language, including during list redraws.
let cachedLanguage:string|undefined
let integral:Intl.NumberFormat,decimal:Intl.NumberFormat

export function formatSize(bytes:number,lang:string,t:(key:string)=>string){
 if(!Number.isFinite(bytes))bytes=0
 const n=Math.min(4,Math.max(0,Math.floor(Math.log10(Math.abs(bytes)||1)/3)))
 if(cachedLanguage!==lang){
  integral=new Intl.NumberFormat(lang,{maximumFractionDigits:0})
  decimal=new Intl.NumberFormat(lang,{minimumFractionDigits:2,maximumFractionDigits:2})
  cachedLanguage=lang
 }
 const value=(n?decimal:integral).format(bytes/1000**n)
 return value+' '+t(units[n])
}

// Live quarantine entries can be smaller than one kilobyte; keep them visible instead of 0 B.
export function quarantineSize(bytes:number,count:number,lang:string,t:(key:string)=>string){
 return count>0&&bytes<1000?'< 1 '+t('KB'):formatSize(bytes,lang,t)
}
