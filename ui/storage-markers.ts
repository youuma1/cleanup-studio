import {t} from './locale.svelte'

type Usage={storageFlags?:number,bytes:number,physical?:number|null,cloudBytes?:number}

export function markers(flags=0){
 return [flags&1?t('Hard links deduplicated'):'',flags&2?t('Cloud-only'):'',flags&4?t('Sparse / compressed'):''].filter(Boolean).join(' · ')
}

export function usageLabel(row:Usage,size:(value:number)=>string){
 return [t('Logical size')+' '+size(row.bytes),t('On disk')+' '+size(row.physical??row.bytes),t('In the cloud')+' '+size(row.cloudBytes??0)].join(' · ')
}
