const units=['B','KB','MB','GB','TB']

export function formatSize(bytes:number,lang:string,t:(key:string)=>string){
 const n=Math.min(4,Math.max(0,Math.floor(Math.log10(Math.abs(bytes)||1)/3)))
 const value=(bytes/1000**n).toLocaleString(lang,{minimumFractionDigits:n?2:0,maximumFractionDigits:n?2:0})
 return value+' '+t(units[n])
}

// Live quarantine entries can be smaller than one kilobyte; keep them visible instead of 0 B.
export function quarantineSize(bytes:number,count:number,lang:string,t:(key:string)=>string){
 return count>0&&bytes<1000?'< 1 '+t('KB'):formatSize(bytes,lang,t)
}
